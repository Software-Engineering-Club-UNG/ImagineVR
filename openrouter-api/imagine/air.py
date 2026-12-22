"""Weather and time that do something: one wind, lightning, and a clock that runs.

Only a headset of the third version is sent any of it. `weather` may carry `wind`, `wind_dir`,
`gusts`, `lightning` and `strike`, with or without a `type`; `sky` may carry `cycle` and `hour`;
rules may listen for `lightning`, `dawn` and `dusk`, and call `lightning` down.
"""

from __future__ import annotations

from .fix import name_of, num

EVENTS = ("lightning", "dawn", "dusk")
EVENT_ALIASES = {"thunder": "lightning", "struck_by_lightning": "lightning", "sunrise": "dawn", "daybreak": "dawn",
                 "sunset": "dusk", "nightfall": "dusk"}
ACTIONS = ("lightning",)
ACTION_ALIASES = {"smite": "lightning", "bolt": "lightning", "strike_lightning": "lightning"}
OP_ALIASES = {"wind": "weather", "lightning": "weather", "storm": "weather"}

STORMS = ("storm", "thunderstorm", "thunder", "lightning", "tempest")
WINDS = ("wind", "windy", "breeze", "gale")
STRENGTHS = {"calm": 0.0, "still": 0.0, "none": 0.0, "light": 0.25, "gentle": 0.25, "breeze": 0.25, "medium": 0.5,
             "strong": 0.75, "gale": 1.0, "storm": 1.0}
SHORTEST_DAY = 30.0     # a faster day would strobe


def _amount(value, default: float) -> float | None:
    """0..1, however it was said."""
    if value is None:
        return None
    if isinstance(value, bool):
        return default if value else 0.0
    if isinstance(value, str) and value.strip().lower() in STRENGTHS:
        return STRENGTHS[value.strip().lower()]
    return num(value, 0, 1, default)


def weather(raw: dict, out: dict, catalog) -> None:
    """Adds wind and lightning to a checked `weather`, in place. With only those, `type` is left out."""
    op = str(raw.get("op") or "").strip().lower()
    said = str(raw.get("type") or "").strip().lower()
    wind = raw.get("wind", raw.get("strength") if op == "wind" else None)
    if wind is None and (op == "wind" or said in WINDS):
        wind = raw.get("intensity", 0.6)
    lightning = raw.get("lightning")
    if lightning is None and (op == "storm" or said in STORMS):
        lightning = 0.5
    strike = raw.get("strike")
    if strike is None and op == "lightning":
        strike = raw.get("target")
        if strike is None and lightning is None and not said:
            strike = True
    extras = {
        "wind": _amount(wind, 0.6),
        "wind_dir": num(raw.get("wind_dir", raw.get("direction") if op == "wind" else None), -360, 360),
        "gusts": _amount(raw.get("gusts"), 0.6),
        "lightning": _amount(lightning, 0.5),
        "strike": None if strike is None or strike is False else "any" if strike is True else name_of(strike) or "any",
    }
    extras = {k: v for k, v in extras.items() if v is not None}
    if not extras:
        return
    if said in STORMS or op == "storm" and not said:
        out["type"] = catalog.resolve("weather", "rain")[0]
    elif said in WINDS or not said:
        del out["type"]
    out.update(extras)


def remember(globals_: dict, stmt: dict) -> None:
    """What the weather now is, for the model's next turn. A strike happens once and is not kept."""
    new = {k: v for k, v in stmt.items() if k != "strike"}
    old = globals_.get("weather", {})
    if new.get("type") == "none":
        globals_.pop("weather", None)
        old = {}
        if not any(k in new for k in ("wind", "lightning")):
            return
    elif "type" not in new:
        new = {**old, **new}
    else:
        kept = ("wind", "wind_dir", "gusts") + (("lightning",) if new["type"] == "rain" else ())
        new = {**{k: old[k] for k in kept if k in old}, **new}
    if len(new) > 1:
        globals_["weather"] = new


def clock(raw: dict, out: dict) -> None:
    """The time of day on a `sky`."""
    if out.get("cycle"):
        out["cycle"] = max(out["cycle"], SHORTEST_DAY)
    out["hour"] = num(raw.get("hour"), 0, 24)
    # a sun put somewhere by hand stops the clock in the headset, so say so
    if out.get("sun_elevation") is not None and out.get("cycle") is None and out["hour"] is None:
        out["cycle"] = 0.0


def strike_action(raw: dict, out: dict) -> None:
    target = raw.get("target") or raw.get("at") or raw.get("id")
    if isinstance(target, str) and name_of(target):
        out["target"] = name_of(target)
