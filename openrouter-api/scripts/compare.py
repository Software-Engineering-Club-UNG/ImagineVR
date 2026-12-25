"""Compare two configurations (models, prompts) on the same requests (#271).

    uv run scripts/compare.py a.records.json b.records.json            # from recordings: no network, no cost
    uv run scripts/compare.py --live --max-requests 60 --config a.json --config b.json --out runs/
                                                                       # asks the real models and records. COSTS MONEY.

A configuration is {"name": .., "model": .., "craft_model": .., "pass_model": .., "depth": 2, "prices": {model: [in, out]},
"prompt": "a prompt.md", "prompts": "a folder of sections"}; all but the name may be left out, and then the server's own
is used. --live needs OPENROUTER_API_KEY and stops before it has made more than --max-requests model requests.

The turns are the server's own (turn.run_turn), in this process. What is recorded is what the models answered, so a
recording played again goes through the server as it is now, and costs nothing. A change of prompt needs a live run.
Cases are in evals/cases.json. Exit code 0: a comparison was made. 1: nothing to compare, or a live run stopped short.
"""

from __future__ import annotations

import argparse
import asyncio
import contextlib
import json
import logging
import statistics
import sys
import time
from pathlib import Path

SERVER = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SERVER))

from imagine import budget, config, gen, llm, tts, turn
from imagine.catalog import Catalog
from imagine.playbook import Playbook
from imagine.prompts import Prompts
from imagine.session import Session

CASES = SERVER / "evals" / "cases.json"
CAPABILITIES = "structures-v1,structures-v2,play-v1,saves-v2,edits-v1,style-v1,prefs-v1,ready-v1,locks-v1,goal-v1"
PUTS = ("spawn", "scatter", "give", "ride", "make", "structure", "road")


class LimitReached(Exception):
    pass


def who_is_asked(content: str) -> str:
    """Which of a turn's writers a call is, by what it is told: the key a recorded answer is filed under."""
    for mark, who in (("CANNOT BE PLAYED AS IT IS", "repair"), ("MODEL THIS", "craft"), ("follow THE DETAIL PASS", "detail"),
                      ("follow THE PLAY PASS", "play"), ("not in the CATALOG", "missing")):
        if mark in content:
            return who
    return "director"


# ---------------------------------------------------------------------------- the providers

class Recorded:
    """Answers from a recording of one turn, each writer in the order it was asked. What was never recorded is missing."""

    def __init__(self, calls: list[dict]):
        self.left = list(calls)
        self.missing: list[str] = []

    async def __call__(self, system_prompt, content, model=None):
        who = who_is_asked(content)
        call = next((c for c in self.left if c["who"] == who), None)
        if call is None:
            self.missing.append(who)
            raise llm.LLMError("no answer was recorded for this request")
        self.left.remove(call)
        for line in call.get("lines", []):
            yield line
        if call.get("usage") and (tell := llm.on_usage.get()):
            tell(call["usage"])
        if call.get("error") == "timeout":
            raise llm.LLMTimeout("timed out (recorded)")
        if call.get("error"):
            raise llm.LLMError("failed (recorded)")


class Recording:
    """Asks `provider`, writes down what it answers, and lets no more than `limit` requests through."""

    def __init__(self, provider, limit: int):
        self.provider, self.limit, self.made, self.stopped = provider, limit, 0, False
        self.calls: list[dict] = []

    async def __call__(self, system_prompt, content, model=None):
        if self.made >= self.limit:
            self.stopped = True
            raise llm.LLMError("the request limit of this run is reached")
        self.made += 1
        call = {"who": who_is_asked(content), "model": model or config.MODEL, "lines": [], "usage": None, "error": None}
        self.calls.append(call)
        tell = llm.on_usage.get()

        def heard(usage: dict) -> None:
            call["usage"] = {**(call["usage"] or {}), **usage}
            if tell:
                tell(usage)

        llm.on_usage.set(heard)
        started = time.perf_counter()
        try:
            async for line in self.provider(system_prompt, content, model):
                call["lines"].append(line)
                yield line
        except llm.LLMTimeout:
            call["error"] = "timeout"
            raise
        except llm.LLMError as exc:
            call["error"] = type(exc).__name__
            raise
        finally:
            call["seconds"] = round(time.perf_counter() - started, 3)


# ---------------------------------------------------------------------------- turns

@contextlib.contextmanager
def settings(configuration: dict):
    """The server set as a configuration says, with no voice and no pictures, and put back after."""
    model = configuration.get("model") or config.MODEL
    wanted = [(config, "MODEL", model), (config, "CRAFT_MODEL", configuration.get("craft_model") or model),
              (config, "PASS_MODEL", configuration.get("pass_model") or model), (config, "DEPTH", configuration.get("depth", config.DEPTH)),
              (config, "OFFLINE", False), (budget, "PRICES", budget.prices(json.dumps(configuration.get("prices") or {}))),
              (tts, "enabled", lambda: False), (gen, "enabled", lambda: False), (llm, "stream_lines", llm.stream_lines)]
    was = [(owner, name, getattr(owner, name)) for owner, name, _ in wanted]
    try:
        for owner, name, value in wanted:
            setattr(owner, name, value)
        yield
    finally:
        for owner, name, value in was:
            setattr(owner, name, value)


class _Used(logging.Handler):
    """The server's one line about what a turn used (budget.py)."""

    def __init__(self):
        super().__init__(logging.INFO)
        self.summary = None

    def emit(self, record):
        if record.msg == "turn of %.8s used %s":
            self.summary = json.loads(record.args[1])


@contextlib.contextmanager
def used():
    handler, log = _Used(), logging.getLogger("imagine.turn")
    level = log.level
    log.addHandler(handler)
    log.setLevel(logging.INFO)
    try:
        yield handler
    finally:
        log.removeHandler(handler)
        log.setLevel(level)


def load(configuration: dict):
    catalog = Catalog.load(config.CATALOG_PATH)
    prompts = Prompts.load(Path(configuration.get("prompt") or config.PROMPT_PATH), Path(configuration.get("prompts") or config.PROMPTS_DIR), catalog)
    return catalog, prompts, Playbook.load(config.playbook_path())


async def play_turn(session, files, provider, say: str) -> tuple[list[dict], dict]:
    catalog, prompts, playbook = files
    llm.stream_lines = provider
    with used() as ledger:
        statements = [s async for s in turn.run_turn(session, catalog, prompts, text=say, capabilities=CAPABILITIES, playbook=playbook)]
    return statements, ledger.summary


# ---------------------------------------------------------------------------- what came of a turn

def called(stmt: dict, words: list[str]) -> bool:
    text = " ".join(str(stmt.get(key, "")) for key in ("id", "asset", "name")).lower()
    return any(word in text for word in words)


def met(need: dict, statements: list[dict], before: dict, world) -> bool:
    if "any" in need:
        return any(s["op"] in PUTS and called(s, need["any"]) for s in statements)
    if "op" in need:
        return any(s["op"] == need["op"] for s in statements)
    if "changed" in need:
        return any(called(thing, need["changed"]) and key in world.things and world.things[key] != thing for key, thing in before["things"].items())
    return (any(called(thing, need["gone"]) for thing in before["things"].values())
            and not any(called(thing, need["gone"]) for thing in world.things.values()))


def unnecessary(wanted: dict, before: dict, world) -> list[str]:
    """What stood before a turn and was changed or taken away by it, though nothing asked for that."""
    may = list(wanted.get("may", []))
    for need in wanted.get("need", []):
        may += need.get("changed", []) + need.get("gone", []) + need.get("any", [])
        may += [need["op"]] if "op" in need else []
    out = [key for key, thing in before["things"].items() if world.things.get(key) != thing and not called(thing, may)]
    out += [name for name, stmt in before["globals"].items() if world.globals.get(name) != stmt and name not in may]
    return out


def snapshot(world) -> dict:
    return json.loads(json.dumps({"things": world.things, "globals": world.globals}))


def scored(case: dict, repeat: int, turns: list[tuple]) -> dict:
    """One run of a case. `turns`: (what was wanted, statements, the ledger's summary, the world before, after, calls, seconds)."""
    needs = found = 0
    out = {"case": case["id"], "category": case["category"], "repeat": repeat, "failures": [], "unnecessary": [], "seconds": 0.0,
           "cost": 0.0, "estimated": False, "requests": 0}
    for number, (wanted, statements, summary, before, world, calls, seconds, missing) in enumerate(turns, 1):
        done = [s for s in statements if s["op"] == "done"]
        if any(c.get("error") == "timeout" for c in calls):
            out["failures"].append(f"turn {number}: a request timed out")
        if missing:
            out["failures"].append(f"turn {number}: no completion for {', '.join(sorted(set(missing)))}")
        if len(done) != 1 or done[0].get("outcome") in ("failed", "not_understood") or any(s["op"] == "error" for s in statements):
            out["failures"].append(f"turn {number}: the turn failed")
        needs += len(wanted.get("need", []))
        found += sum(met(need, statements, before, world) for need in wanted.get("need", []))
        out["unnecessary"] += unnecessary(wanted, before, world)
        out["seconds"] += seconds
        out["requests"] += len(calls)
        if summary is None or summary["cost"] is None or summary["unpriced"]:
            out["cost"] = None
        elif out["cost"] is not None:
            out["cost"] += summary["cost"]
        out["estimated"] |= bool(summary and summary["estimated"])
    out["failed"] = bool(out["failures"]) or len(turns) != len(case["turns"])
    out["coverage"] = 0.0 if out["failed"] or not needs else found / needs
    return out


async def run_case(case: dict, repeat: int, files, providers, on_turn=None) -> dict:
    """`providers`: for each turn, what answers it."""
    session, turns = Session(f"compare-{case['id']}-{repeat}"), []
    for number, (wanted, provider) in enumerate(zip(case["turns"], providers)):
        before = snapshot(session.world)
        started = time.perf_counter()
        statements, summary = await play_turn(session, files, provider, wanted["say"])
        seconds = time.perf_counter() - started
        calls, seconds, missing = on_turn(number, provider, seconds)
        turns.append((wanted, statements, summary, before, session.world if number + 1 == len(case["turns"]) else _Held(session.world),
                      calls, seconds, missing))
    return scored(case, repeat, turns)


class _Held:
    """The world as it was after a turn, whatever later turns do to it."""

    def __init__(self, world):
        now = snapshot(world)
        self.things, self.globals = now["things"], now["globals"]


def replay(recording: dict, cases: list[dict]) -> list[dict]:
    """The runs of a recording, scored by the server as it is now. Nothing is asked of anyone."""
    by_id, runs = {c["id"]: c for c in cases}, []
    with settings(recording["config"]):
        files = load(recording["config"])
        for run in recording["runs"]:
            case = by_id.get(run["case"])
            if case is None or [t["say"] for t in run["turns"]] != [t["say"] for t in case["turns"]]:
                continue        # the case has changed since: its answers are to other words
            recorded = run["turns"]

            def after(number, provider, _seconds, recorded=recorded):
                return recorded[number]["calls"], recorded[number]["seconds"], provider.missing

            runs.append(asyncio.run(run_case(case, run["repeat"], files, [Recorded(t["calls"]) for t in recorded], after)))
    return runs


def record(configuration: dict, cases: list[dict], provider, limit: int, repeats: int) -> dict:
    """A live run of every case, `repeats` times, of at most `limit` requests. A run the limit cuts into is left out."""
    recording = {"config": configuration, "runs": [], "stopped": False}
    asking = Recording(provider, limit)
    with settings(configuration):
        files = load(configuration)
        for repeat in range(1, repeats + 1):
            for case in cases:
                turns = []

                def after(number, _provider, seconds, case=case):
                    calls, asking.calls = asking.calls, []
                    turns.append({"say": case["turns"][number]["say"], "seconds": round(seconds, 3), "calls": calls})
                    return calls, seconds, []

                asyncio.run(run_case(case, repeat, files, [asking] * len(case["turns"]), after))
                if asking.stopped:
                    recording["stopped"] = True
                    return recording
                recording["runs"].append({"case": case["id"], "repeat": repeat, "turns": turns})
    return recording


# ---------------------------------------------------------------------------- the report

def total(runs: list[dict]) -> dict:
    costs = [r["cost"] for r in runs]
    return {
        "samples": len(runs), "failed": sum(r["failed"] for r in runs),
        "coverage": round(statistics.mean(r["coverage"] for r in runs), 3),
        "unnecessary": round(statistics.mean(len(r["unnecessary"]) for r in runs), 3),
        "seconds": round(statistics.median(r["seconds"] for r in runs), 2),
        "requests": sum(r["requests"] for r in runs),
        # a sum with something missing from it is not that much money
        "cost": None if None in costs else round(sum(costs), 6), "estimated": sum(r["estimated"] for r in runs),
    }


# (what is compared, whether more of it is better)
MEASURES = (("failed", False), ("coverage", True), ("unnecessary", False), ("seconds", False), ("cost", False))


def verdict(a: dict, b: dict) -> dict:
    """What got better and what got worse from `a` to `b`. Unknown is neither, and a tenth of a second or a twentieth of the time is none."""
    out = {"better": [], "worse": []}
    for key, more in MEASURES:
        x, y = a[key], b[key]
        if x is None or y is None or abs(x - y) <= (max(0.1, 0.05 * max(x, y)) if key == "seconds" else 1e-9):
            continue
        out["better" if (y > x) == more else "worse"].append(key)
    return out


def rank(totals: dict[str, dict]) -> list[str]:
    """Fewest failures, then most of what was asked, fewest changes nobody asked for, quickest; money only when all of it is known."""
    money = all(t["cost"] is not None for t in totals.values())
    return sorted(totals, key=lambda n: (totals[n]["failed"], -totals[n]["coverage"], totals[n]["unnecessary"], totals[n]["seconds"],
                                         totals[n]["cost"] if money else 0))


def compare(names: tuple[str, str], runs: tuple[list[dict], list[dict]]) -> dict:
    """Only what both ran, the same case the same number of times."""
    keys = [{(r["case"], r["repeat"]) for r in each} for each in runs]
    both = keys[0] & keys[1]
    a, b = ([r for r in each if (r["case"], r["repeat"]) in both] for each in runs)
    report = {"configurations": list(names), "left_out": sorted(f"{case} #{n}" for case, n in keys[0] ^ keys[1]), "cases": {}, "categories": {}}
    for field, group in (("cases", "case"), ("categories", "category")):
        for name in dict.fromkeys(r[group] for r in a):
            x, y = total([r for r in a if r[group] == name]), total([r for r in b if r[group] == name])
            report[field][name] = {names[0]: x, names[1]: y, **verdict(x, y)}
    if both:
        report["totals"] = {names[0]: total(a), names[1]: total(b)}
        report["ranking"] = rank(report["totals"])
        report["failures"] = {name: [f"{r['case']} #{r['repeat']} {why}" for r in each for why in r["failures"]] for name, each in zip(names, (a, b))}
    return report


def shown(numbers: dict) -> str:
    cost = "unknown" if numbers["cost"] is None else f"${numbers['cost']:.4f}" + (f" ({numbers['estimated']} of {numbers['samples']} estimated)" if numbers["estimated"] else "")
    return (f"n={numbers['samples']} failed={numbers['failed']} coverage={numbers['coverage']:.0%} unnecessary={numbers['unnecessary']:g} "
            f"seconds={numbers['seconds']:g} requests={numbers['requests']} cost={cost}")


def text(report: dict) -> str:
    a, b = report["configurations"]
    out = [f"A = {a}, B = {b}. 'better' and 'worse' are B against A."]
    for field in ("cases", "categories"):
        out.append(f"\nby {'case' if field == 'cases' else 'category'}")
        for name, row in report[field].items():
            marks = "; ".join(f"{word}: {', '.join(row[word])}" for word in ("better", "worse") if row[word]) or "same"
            out += [f"  {name}  [{marks}]", f"    A {shown(row[a])}", f"    B {shown(row[b])}"]
    if "totals" not in report:
        return "\n".join(out + ["\nnothing was run by both: there is nothing to compare"])
    out += ["\ntotals", f"  {a}: {shown(report['totals'][a])}", f"  {b}: {shown(report['totals'][b])}",
            "ranked (failures, coverage, unnecessary changes, seconds, then cost if all of it is known): " + ", ".join(report["ranking"])]
    out += [f"  {name} failed: {why}" for name, whys in report["failures"].items() for why in whys]
    if report["left_out"]:
        out.append("left out, as only one of the two ran it: " + ", ".join(report["left_out"]))
    return "\n".join(out)


def main(argv: list[str] | None = None, provider=None) -> int:
    args = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    args.add_argument("recordings", nargs="*", type=Path, help="two recordings to compare")
    args.add_argument("--live", action="store_true", help="ask the real models: costs money")
    args.add_argument("--max-requests", type=int, help="with --live: the most model requests of the whole run")
    args.add_argument("--config", action="append", type=Path, default=[], help="with --live: a configuration, twice")
    args.add_argument("--out", type=Path, help="with --live: where the recordings are written")
    args.add_argument("--repeats", type=int, default=1)
    args.add_argument("--cases", type=Path, default=CASES)
    args.add_argument("--json", action="store_true", help="the report as JSON")
    options = args.parse_args(argv)
    cases = json.loads(options.cases.read_text(encoding="utf-8"))["cases"]
    stopped = False
    if options.live:
        if not options.max_requests or options.max_requests < 1:
            args.error("--live needs --max-requests, the most it may ask")
        if len(options.config) != 2 or not options.out or options.recordings:
            args.error("--live needs --config twice and --out, and no recordings")
        if provider is None:
            if not config.OPENROUTER_API_KEY:
                args.error("--live needs OPENROUTER_API_KEY")
            provider = llm.stream_lines
        configurations = [json.loads(p.read_text(encoding="utf-8")) for p in options.config]
        if len({c["name"] for c in configurations}) != 2:
            args.error("the two configurations need names of their own")
        options.out.mkdir(parents=True, exist_ok=True)
        recordings, left = [], options.max_requests
        for index, configuration in enumerate(configurations):
            # each has its share, so that the first cannot use up what the second needs for the same cases
            share = left // (2 - index)
            recording = record(configuration, cases, provider, share, options.repeats)
            left -= sum(len(t["calls"]) for r in recording["runs"] for t in r["turns"]) if not recording["stopped"] else share
            stopped |= recording["stopped"]
            (options.out / f"{configuration['name']}.records.json").write_text(json.dumps(recording, indent=1), encoding="utf-8")
            recordings.append(recording)
    else:
        if len(options.recordings) != 2 or options.config or options.max_requests:
            args.error("give two recordings, or --live")
        recordings = [json.loads(p.read_text(encoding="utf-8")) for p in options.recordings]
    names = tuple(r["config"]["name"] for r in recordings)
    if names[0] == names[1]:
        names = (names[0] + " (A)", names[1] + " (B)")
    report = compare(names, tuple(replay(r, cases) for r in recordings))
    print(json.dumps(report, indent=1) if options.json else text(report))
    if stopped:
        print("STOPPED at the request limit: what was not run is not in this")
    return 1 if stopped or "totals" not in report else 0


if __name__ == "__main__":
    sys.exit(main())
