using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// `when`: the world reacting. A rule is an event, what it is about, and a list of things to do.
    /// Rules live here in the headset and nowhere else: the server remembers the statement that
    /// made each one, and that is all. (Their predecessor mirrored its whole state to the server
    /// before every turn, and a server restart then refused every turn until the user reset.)
    ///
    /// The third version of the language adds: events for places (`enter`, `exit`), for things
    /// falling and settling (`tip`, `rest`), for health (`hurt`, `die`), `press`, `strike`,
    /// `collide`, `drop`, `lap`, `stage`, and `becomes` (an expression turning true); a condition
    /// (`if`) on any rule and on any action; rules scoped to a stage; and the actions that keep
    /// score, move the story on and win or lose. See openrouter-api/imagine/v3.py for every field.
    /// </summary>
    public sealed partial class Rules
    {
        sealed class Rule
        {
            public string Id, Event, Target, Zone, With, Stage;
            public Expr Test, If;
            public float Seconds, Radius, Next, Cooldown, LastFired = -999f;
            public int Times, Fired;
            public bool Once, Spent, Inside, WasTrue, Disabled;
            public Press Told = Press.Works;        // in a headset: what the Mac says of it
            public Subject Reached;     // `near`: what they last came near, and the number of the last thing made by then
            public int Since;
            public Pose Frame = Pose.identity;
            public List<Dictionary<string, object>> Do;
        }

        struct Pending { public float At; public int Order; public Dictionary<string, object> Action; public Subject Subject; public Pose Frame; }

        /// <summary>What an event happened to. Any of these may be missing.</summary>
        public struct Subject
        {
            public Creature Creature;
            public Prop Prop;
            public Hittable Hit;
            public string Asset, Group;
            /// <summary>Which of its group it is (Placement.Number), for scenery the user came near. 0: the group as a whole.</summary>
            public int Item;
            public Vector3 Position;
            /// <summary>How hard it was hit: damage for `health`. 0 means one hit.</summary>
            public float Amount;
            public bool Player;
            /// <summary>What the user did it on: the road lapped. A rule may be about that instead of about them.</summary>
            public string On;
            /// <summary>Nothing happened to it: it was time (`every`).</summary>
            public bool Routine;
            /// <summary>It was one thing, and that did not come back with the place it was in: it is gone, whatever else goes by its name.</summary>
            public bool Lost;
            public GameObject Object => Creature != null ? Creature.gameObject : Prop != null ? Prop.gameObject : Hit != null ? Hit.gameObject : null;
        }

        readonly World _world;
        readonly List<Rule> _rules = new List<Rule>();
        readonly List<Pending> _pending = new List<Pending>();      // by when it is due, and as it was put off where that is the same
        int _spawned;
        /// <summary>What a rule makes without a name is called this and a number.</summary>
        const string Nameless = "rule_spawn";
        // rules and stages can set themselves off (a stage that goes to itself, a `hurt` rule that hurts):
        // only so deep and so many at once, the rest waits for the next frame, and only so much can wait
        const int MaxDepth = 6, MaxAtOnce = 200, MaxPending = 256;
        int _depth, _acted, _actedFrame, _putOff, _cleared;
        float _testAt;
        bool _changed;

        /// <summary>The old running score: the counter `score`, kept for headsets and rules from before counters.</summary>
        public int Score => Mathf.RoundToInt((float)_world.Play.Number("score"));
        public int Count => _rules.Count;

        static int _made;
        /// <summary>
        /// Things are numbered as they are made: a number is one thing for good, and says which of two is the older. A headset that shows the
        /// world of a Mac gives each of them the number that it has there.
        /// </summary>
        public static int NextNumber() => ++_made;

        /// <summary>From now on the numbers drawn here are none that a world on another machine has given.</summary>
        public static void Elsewhere() { _made = System.Math.Max(_made, 1 << 29); }

        public Rules(World world) { _world = world; }

        public void Install(Statement s)
        {
            string id = s.Str("id") ?? "rule" + _rules.Count;
            Rule was = s.Flag("keep") ? _rules.Find(r => r.Id == id) : null;       // only put right by the server: it may have gone off already
            Remove(id);
            string ev = s.Str("event", "hit");
            var rule = new Rule
            {
                // a zone is for the user unless the rule says who, as the server has it
                Id = id, Event = ev, Target = s.Str("target", ev == "enter" || ev == "exit" ? "player" : "any"), Zone = s.Str("zone"), With = s.Str("with"), Stage = s.Str("stage"),
                Seconds = Mathf.Max(s.Num("seconds", 5f), 0.2f), Radius = Mathf.Max(s.Num("radius", 3f), 0.3f),
                Once = s.Flag("once"), Do = s.ObjList("do"), Cooldown = s.Num("cooldown", 0f), Times = s.Int("times", 0), Frame = s.Frame(),
                Test = s.Has("test") ? Expr.Of(s.Str("test")) : null, If = s.Has("if") ? Expr.Of(s.Str("if")) : null,
            };
            rule.Next = Time.time + rule.Seconds;
            if (was != null) { rule.Spent = was.Spent; rule.Fired = was.Fired; rule.LastFired = was.LastFired; rule.Disabled = was.Disabled; }
            // a test already true when the rule arrives fires only once it has been false: "when all pins are down" must not fire on an empty lane
            if (rule.Test != null) rule.WasTrue = rule.Test.Truth(_world.Play);
            if (_world.Follows && _said.TryGetValue(id, out Press press)) rule.Told = press;
            _rules.Add(rule);
            SessionLog.Write("rule", "id", id, "event", rule.Event, "target", rule.Target, "zone", rule.Zone, "actions", rule.Do.Count,
                "test", rule.Test != null ? rule.Test.Source : null, "valid", rule.Test == null || rule.Test.Valid);
            // once, now, if its condition and stage allow; not when a save puts it back
            if (rule.Event == "start" && was == null) { rule.Spent = true; if (Ready(rule)) Run(rule, Nearest(rule.Target)); }
            // something a rule is about can be struck, pressed and counted even when it is plain scenery
            if (rule.Event == "hit" || rule.Event == "strike" || rule.Event == "press" || rule.Event == "die" || rule.Event == "hurt") _world.Play.MakeHittable(rule.Target);
        }

        public bool Remove(string id) => _rules.RemoveAll(r => r.Id == id) > 0;

        public void Clear(bool keepScore = false)
        {
            _rules.Clear();
            _pending.Clear();
            _cleared++;
            if (!keepScore) _world.Play.Set("score", 0.0);
        }

        public void Enable(string id, bool on)
        {
            foreach (Rule r in _rules) if (r.Id == id || r.Id.StartsWith(id + "_", System.StringComparison.Ordinal)) r.Disabled = !on;
        }

        /// <summary>What a press on something would come to now. Of several rules about it the one that comes to most counts.</summary>
        public enum Press
        {
            /// <summary>No rule is about it.</summary>
            None,
            /// <summary>It has gone off as often as it may.</summary>
            Used,
            /// <summary>What it needs is not so.</summary>
            Locked,
            /// <summary>It has just gone off.</summary>
            Soon,
            Works
        }

        /// <summary>
        /// What pressing it would come to. It asks what firing asks, and nothing is used up by asking. What is left to chance is open until it is pressed: nothing is rolled here. `named`: only what a rule names is meant, and not
        /// everything there is because one is about `any`.
        /// </summary>
        public Press PressOf(in Subject subject, bool named = false)
        {
            Press most = Press.None;
            foreach (Rule r in _rules)
            {
                if (r.Event != "press" || r.Disabled || named && (string.IsNullOrEmpty(r.Target) || r.Target == "any") || !Names(r.Target, subject) || r.Stage != null && r.Stage != _world.Play.Stage) continue;
                Press now = PressOf(r);
                if (now > most) most = now;
            }
            return most;
        }

        Press PressOf(Rule r)
        {
            if (_world.Follows) return r.Told;
            if (r.Spent || Exhausted(r)) return Press.Used;
            if (r.If != null && !r.If.May(_world.Play) || !Comes(r)) return Press.Locked;
            return Cools(r) ? Press.Soon : Press.Works;
        }

        static readonly Dictionary<string, Press> Codes = new Dictionary<string, Press> { ["used"] = Press.Used, ["locked"] = Press.Locked, ["soon"] = Press.Soon, ["off"] = Press.None };

        /// <summary>The rules about a press that would not fire now, by their names, and why: for a headset, which runs none (docs/hosted-play.md, "Commits").</summary>
        public void Unready(Dictionary<string, string> into)
        {
            into.Clear();
            foreach (Rule r in _rules)
            {
                if (r.Event != "press") continue;
                Press now = r.Disabled ? Press.None : PressOf(r);
                if (now != Press.Works) into[r.Id] = now == Press.Used ? "used" : now == Press.Locked ? "locked" : now == Press.Soon ? "soon" : "off";
            }
        }

        /// <summary>In a headset: what the Mac says of them. What it has a word for that is not known here would fire, for all that is known.</summary>
        public void Hear(Dictionary<string, object> said)
        {
            if (said == null) return;
            foreach (var each in said) _said[each.Key] = each.Value is string code && Codes.TryGetValue(code, out Press press) ? press : Press.Works;
            foreach (Rule r in _rules) if (_said.TryGetValue(r.Id, out Press press)) r.Told = press;
        }
        // It is as the Mac keeps it, which tells only what is another. So a place that is cleared leaves it alone: a rule that comes after it by the same name is still
        // told of, or told of anew. A baseline is always a world of its own, and begins with nothing here.
        readonly Dictionary<string, Press> _said = new Dictionary<string, Press>();

        /// <summary>Would anything happen if this event happened to this thing? (A press is only taken when it would.)</summary>
        public bool Handles(string ev, in Subject subject)
        {
            foreach (Rule r in _rules)
                if (!r.Spent && !r.Disabled && r.Event == ev && Names(r.Target, subject) && (r.Stage == null || r.Stage == _world.Play.Stage)) return true;
            return false;
        }

        /// <summary>Something counted changed: tests are looked at again on the next frame.</summary>
        public void Changed() { _changed = true; }

        /// <summary>Is `target` (an id, an asset name, `any`, or `player`) a name for this thing?</summary>
        public static bool Names(string target, in Subject subject)
        {
            if (string.IsNullOrEmpty(target) || target == "any") return true;
            if (target == "player") return subject.Player;
            if (subject.Player) return subject.On != null && Names(target, new Subject { Asset = subject.On, Group = subject.On });
            if (target == subject.Asset || Goes(target, subject.Group)) return true;
            // The name of one thing is not what another is called: "bullseye_far" is one target, and a bullseye any of them.
            // (What a rule has made has no name of its own, and goes by what it is.)
            PlaySystem play = World.Instance != null ? World.Instance.Play : null;
            if (play != null && play.Source(target) != null && play.Source(subject.Group) != null) return false;
            // "zombies" for zombie, "sheep" for a made "fluffy_sheep"
            AssetDef named = Named(target);
            return named != null && Library.Answers(named, subject.Asset) || subject.Asset != null && subject.Asset.Contains(target);
        }

        /// <summary>Is it called that, or one of several that are: `pins` names pins_1 and pins_2, `robot` names robot.head.</summary>
        static bool Goes(string by, string id) =>
            id != null && id.StartsWith(by, System.StringComparison.Ordinal) && (id.Length == by.Length || id[by.Length] == '.' || id[by.Length] == '_');

        /// <summary>
        /// Is it what an objective marks by this name? That is narrower than `Names`: when the key has been taken, the mark isn't to go over to the cellar's key. Only what a
        /// rule has made without giving it a name goes by what it is. It follows from the thing alone, so that every app that shows this world finds the same.
        /// </summary>
        static bool Marks(string name, in Subject thing) =>
            Goes(name, thing.Group) || thing.Group != null && thing.Group.StartsWith(Nameless + "_", System.StringComparison.Ordinal) &&
            (name == thing.Asset || Named(name) is AssetDef named && Library.Answers(named, thing.Asset));

        // What asset a rule's target names, remembered for a few seconds. Looking a name up is a
        // search of the whole library by spelling, and a `near` rule asks it of everything in the
        // world several times a second: with one such rule about a thing's id ("van_gogh") the
        // 01:15 session ran at 11 frames a second until the place was cleared.
        static readonly Dictionary<string, (AssetDef def, float until)> NamesCache = new Dictionary<string, (AssetDef, float)>();

        static AssetDef Named(string target)
        {
            if (NamesCache.TryGetValue(target, out var known) && Time.realtimeSinceStartup < known.until) return known.def;
            if (NamesCache.Count > 64) NamesCache.Clear();
            AssetDef def = Library.Meant(target);
            NamesCache[target] = (def, Time.realtimeSinceStartup + 3f);
            return def;
        }

        public static Subject Of(Creature c) => new Subject { Creature = c, Asset = c.Def.Id, Group = c.GroupId, Position = c.transform.position + Vector3.up * (c.Height * 0.6f) };
        public static Subject Of(Prop p) => new Subject { Prop = p, Asset = p.Def.Id, Group = p.GroupId, Position = p.transform.position };
        public static Subject Of(Hittable h) => new Subject { Hit = h, Asset = h.Asset, Group = h.Group, Position = h.transform.position };
        public Subject OfPlayer()
        {
            return new Subject { Player = true, Asset = "player", Group = "player", Position = _world.Player.Eyes };
        }

        /// <summary>
        /// Something happened to something. Runs every rule about it, and says whether one of them
        /// took the thing over (removed, respawned, exploded or launched it, or its health took the
        /// blow), in which case whatever would ordinarily have happened to it should not.
        /// `zone` is the place entered or left; `with` is what it collided with.
        /// </summary>
        public bool Fire(string ev, in Subject subject, string zone = null, string with = null)
        {
            bool took = false;
            if (_world.Restoring) return false;      // things being put back as a save left them: nothing has happened to them
            // a blow to something with health is damage before it is anything else
            if (ev == "hit" && !subject.Player) took |= Health.Strike(_world, subject);
            for (int i = 0; i < _rules.Count; i++)
            {
                Rule rule = _rules[i];
                if (rule.Spent || rule.Disabled || rule.Event != ev) continue;
                if (rule.Zone != null && rule.Zone != zone) continue;
                if (rule.With != null && !NamesThing(rule.With, with)) continue;
                if (!Names(rule.Target, subject)) continue;
                if (!Ready(rule)) continue;
                took |= Run(rule, subject);
            }
            return took;
        }

        static bool NamesThing(string target, string other)
        {
            if (other == null) return false;
            int bar = other.IndexOf('|');
            if (bar >= 0) return NamesThing(target, other.Substring(0, bar)) || NamesThing(target, other.Substring(bar + 1));
            if (other == target || other.StartsWith(target + "_", System.StringComparison.Ordinal) || other.StartsWith(target + ".", System.StringComparison.Ordinal)) return true;
            AssetDef named = Named(target);
            return named != null && Library.Answers(named, other) || other.Contains(target);
        }

        /// <summary>The checks every rule passes before it runs: its stage, its cooldown, how often, its condition.</summary>
        bool Ready(Rule rule)
        {
            if (_world.Restoring) return false;
            if (rule.Stage != null && rule.Stage != _world.Play.Stage) return false;
            // (its own condition is asked once: chance has one say in it)
            return !Cools(rule) && !Exhausted(rule) && (rule.If == null || rule.If.Truth(_world.Play)) && Comes(rule);
        }

        static bool Cools(Rule rule) => rule.Cooldown > 0f && Time.time - rule.LastFired < rule.Cooldown;
        static bool Exhausted(Rule rule) => rule.Times > 0 && rule.Fired >= rule.Times;

        /// <summary>
        /// Something can come of it. A press for which everything that it would do has a condition of its own, and none of them can be met, comes to nothing. What chance
        /// has a say in is asked when it is done, and not here.
        /// </summary>
        bool Comes(Rule rule)
        {
            if (rule.Event != "press" || rule.Do.Count == 0) return true;
            foreach (Dictionary<string, object> action in rule.Do)
            {
                Statement a = Statement.Wrap(action);
                if (!a.Has("if") || Expr.Of(a.Str("if")).May(_world.Play)) return true;
            }
            return false;
        }

        bool Allowed(Statement action) => !action.Has("if") || Expr.Of(action.Str("if")).Truth(_world.Play);

        bool Run(Rule rule, in Subject subject)
        {
            bool took = false;
            if (rule.Once) rule.Spent = true;       // used up before it does anything: what it does may be the very thing it waited for
            rule.LastFired = Time.time;
            rule.Fired++;
            SessionLog.Write("rule_fired", "id", rule.Id, "event", rule.Event, "asset", subject.Asset, "group", subject.Group, "at", subject.Position);
            // every condition is asked first, of the world as it was when the rule fired: a "STRIKE!" banner
            // conditioned on the throw count must not see the count the same rule then resets
            var allowed = new bool[rule.Do.Count];
            for (int i = 0; i < rule.Do.Count; i++)
            {
                allowed[i] = Allowed(Statement.Wrap(rule.Do[i]));
            }
            int cleared = _cleared;
            for (int i = 0; i < rule.Do.Count && cleared == _cleared; i++)      // (what it did may have cleared the place it was a rule of)
            {
                if (!allowed[i]) continue;
                took |= Schedule(rule.Do[i], subject, rule.Frame);
            }
            return took;
        }

        /// <summary>Runs a list of actions that is not a rule's: a stage's `enter`.</summary>
        public void RunActions(List<Dictionary<string, object>> actions, Pose frame)
        {
            Subject here = OfPlayer();
            int cleared = _cleared;
            foreach (Dictionary<string, object> action in actions)
            {
                if (cleared != _cleared) return;
                Statement a = Statement.Wrap(action);
                if (a.Has("if") && !Expr.Of(a.Str("if")).Truth(_world.Play)) continue;
                Schedule(action, here, frame);
            }
        }

        bool Schedule(Dictionary<string, object> action, in Subject subject, Pose frame)
        {
            Statement a = Statement.Wrap(action);
            string act = a.Str("act", "");
            bool took = act == "remove" || act == "respawn" || act == "explode" || act == "launch";
            float delay = Mathf.Max(a.Num("delay", 0f), 0f);
            if (delay > 0.01f || _depth >= MaxDepth || !Room())
            {
                PutOff(new Pending { At = Time.time + delay, Action = action, Subject = subject, Frame = frame });
            }
            else Do(a, subject, frame);
            return took && !a.Has("target");
        }

        /// <summary>Is there any more to be done this frame? What was put off and what was not are counted together.</summary>
        bool Room()
        {
            if (_actedFrame != Time.frameCount) { _actedFrame = Time.frameCount; _acted = 0; }
            return _acted < MaxAtOnce;
        }

        void Do(Statement a, in Subject subject, Pose frame)
        {
            _acted++;
            _depth++;
            try { Act(a, subject, frame); }
            finally { _depth--; }
        }

        void PutOff(Pending p)
        {
            if (_pending.Count >= MaxPending) return;
            p.Order = _putOff++;
            int i = _pending.Count;
            while (i > 0 && _pending[i - 1].At > p.At) i--;
            _pending.Insert(i, p);
            Statement a = Statement.Wrap(p.Action);
            if (p.Subject.Creature != null && a.Str("act") == "respawn" && !a.Has("target")) p.Subject.Creature.Awaited = true;
        }

        /// <summary>What is loose, or scenery, is stood up again as it was in a moment. That waits with the rest, and so is not lost if the place is left before.</summary>
        void StandAgain(in Subject subject, float delay) =>
            PutOff(new Pending { At = Time.time + delay, Action = new Dictionary<string, object> { ["act"] = "reset", ["delay"] = (double)delay }, Subject = subject, Frame = Pose.identity });

        public void Tick(float dt)
        {
            // What is due, soonest first. An action may clear the list, or put more off: what is put off
            // from here on waits for the next frame, even if it is due at once, or a stage that goes to
            // itself would use up every frame.
            int from = _putOff;
            if (_world.Restoring) Hold(dt);
            else while (_pending.Count > 0 && _pending[0].At <= Time.time && _pending[0].Order < from && Room())
            {
                Pending p = _pending[0];
                _pending.RemoveAt(0);
                Do(Statement.Wrap(p.Action), p.Subject, p.Frame);
            }
            if (_rules.Count == 0) return;
            Player player = _world.Player;
            bool testNow = _changed || Time.time >= _testAt;
            if (testNow) { _changed = false; _testAt = Time.time + 0.2f; }
            for (int i = 0; i < _rules.Count; i++)
            {
                Rule rule = _rules[i];
                if (rule.Spent || rule.Disabled) continue;
                if (rule.Event == "every" && Time.time >= rule.Next)
                {
                    rule.Next = Time.time + rule.Seconds;
                    if (rule.Target == "player" && !player.Here || !Ready(rule)) continue;
                    Subject due = Nearest(rule.Target);
                    due.Routine = true;
                    Run(rule, due);
                }
                else if (rule.Event == "near" && Time.frameCount % 6 == i % 6)
                {
                    if (!player.Here) continue;     // nobody comes near anything, or goes from it
                    Subject nearest = Nearest(rule.Target, true, out bool found);
                    Vector3 to = nearest.Position - player.Eyes;
                    to.y = 0f;
                    bool inside = found && to.magnitude < rule.Radius;
                    // what they came near is gone (picked up, broken): the next one in reach is come near in its turn,
                    // if it was there already. One that took its place is not, or a rule that swaps a thing would never stop.
                    if (inside && rule.Inside && Gone(rule.Reached) && NumberOf(nearest) > 0 && NumberOf(nearest) <= rule.Since) rule.Inside = false;
                    if (inside && !rule.Inside)
                    {
                        rule.Reached = nearest;
                        rule.Since = _made;
                        if (!player.JustBack && Ready(rule)) Run(rule, nearest);
                    }
                    rule.Inside = inside;
                }
                else if (rule.Event == "becomes" && testNow && rule.Test != null)
                {
                    // on the rising edge only: it fires when it turns true, and again only after it has been false
                    _world.Play.AskedOfPlayer = false;
                    bool now = (rule.Stage == null || rule.Stage == _world.Play.Stage) && rule.Test.Truth(_world.Play);
                    bool theirs = _world.Play.AskedOfPlayer;
                    if (theirs && !player.Here) continue;       // it is about somebody who is not here: it stays what it was
                    if (now && !rule.WasTrue && !(theirs && player.JustBack) && Ready(rule))
                    {
                        rule.WasTrue = true;
                        Run(rule, OfPlayer());
                    }
                    else rule.WasTrue = now;
                }
            }
        }

        static int NumberOf(in Subject s) => s.Item > 0 ? s.Item : s.Creature != null ? s.Creature.Number : s.Prop != null ? s.Prop.Number : s.Hit != null ? s.Hit.Number : 0;

        /// <summary>Was it a thing, and is it no longer there? (A zone and the user are not things.)</summary>
        public bool Gone(in Subject s)
        {
            if (s.Lost) return true;
            if (s.Item > 0) { Group g = _world.Objects.Get(s.Group); return g == null || g.IndexOf(s.Item) < 0; }
            return s.Object == null && (!(s.Creature is null) || !(s.Prop is null) || !(s.Hit is null));
        }

        public Subject Nearest(string target) => Nearest(target, out _);

        /// <summary>
        /// The one thing a name means: what has it for its id, before anything else it could name, or
        /// a `gate` would be the `gate_key` in their hand. Failing that the nearest it does name, or
        /// the zone of that name; and with none, a spot a few metres in front of the user.
        /// </summary>
        public Subject Nearest(string target, out bool found) => Nearest(target, false, out found);

        /// <summary>`any`: not the one thing meant but whichever of all it names is nearest, and which of its group that is: what the user came near.</summary>
        Subject Nearest(string target, bool any, out bool found)
        {
            Vector3 user = _world.Player.Eyes;
            Subject best = NearestThing(target, out found, any);
            if (target == "player") return best;
            float bestD = !found ? float.MaxValue : !any && best.Group == target ? -1f : Across(best.Position, user);
            if (target != "any" && !string.IsNullOrEmpty(target) && _world.Play.ZoneCentre(target, out Vector3 zoneAt) && Across(zoneAt, user) < bestD)
            {
                found = true;
                return new Subject { Asset = target, Group = target, Position = zoneAt };
            }
            if (!found)
            {
                Vector3 ahead = _world.Player.Look;
                ahead.y = 0f;
                ahead = ahead.sqrMagnitude > 0.01f ? ahead.normalized : Vector3.forward;
                Vector3 spot = user + ahead * 7f;
                spot.y = _world.Terrain.HeightAt(spot.x, spot.z) + 1f;
                best = new Subject { Position = spot };
            }
            return best;
        }

        /// <summary>How far apart over the ground, squared.</summary>
        static float Across(Vector3 a, Vector3 b) { a -= b; a.y = 0f; return a.sqrMagnitude; }

        /// <summary>
        /// The same of things only, or the user: never a zone. It is what a zone is fixed to, and a
        /// zone's place must not be looked for in the places of zones: one fixed to itself, or two to
        /// each other, would never stop looking.
        /// </summary>
        public Subject NearestThing(string target, out bool found, bool any = false) => NearestThing(target, out found, any, false, out _, out _);

        /// <summary>The nearest of what an objective marks by this name (`Marks`), but for what they hold: that they have already.</summary>
        /// <param name="its">The thing of that very id is there, if only in their hand.</param>
        /// <returns>Which one it is of all there are, scenery as well. 0: there is none.</returns>
        internal int NearestMarked(string name, out bool its)
        {
            NearestThing(name, out bool found, false, true, out int number, out its);
            return found ? number : 0;
        }

        Subject NearestThing(string target, out bool found, bool any, bool marks, out int number, out bool called)
        {
            Vector3 user = _world.Player.Eyes;
            Subject best = default;
            float bestD = float.MaxValue;
            bool own = false;
            Group standing = null;      // the scenery it is, when it is that, and which of it
            int which = -1;
            number = 0;
            called = false;
            if (target == "player") { found = _world.Player.Here; return OfPlayer(); }
            void Offer(in Subject s)
            {
                bool its = !any && s.Group == target;
                if (!its && (own || !(marks ? Marks(target, s) : Names(target, s)))) return;
                if (its && !own) { own = true; bestD = float.MaxValue; }
                if (marks && s.Prop != null && s.Prop.Held) return;
                float d = Across(s.Position, user);
                if (d < bestD) { bestD = d; best = s; }
            }
            // All of a group go by one name, and how far off each is does not depend on how high the ground is there: a
            // forest that is not meant costs one look, and the ground is asked once, about the one that is it.
            void OfferAll(Group g)
            {
                if (g.Items.Count == 0) return;
                bool its = !any && g.Id == target;
                var all = new Subject { Asset = g.Asset, Group = g.Id };
                if (!its && (own || !(marks ? Marks(target, all) : Names(target, all)))) return;
                if (its && !own) { own = true; bestD = float.MaxValue; }
                for (int i = 0; i < g.Items.Count; i++)
                {
                    float d = Across(g.Items[i].Position, user);
                    if (d < bestD) { bestD = d; standing = g; which = i; }
                }
            }
            if (target != "any" && !string.IsNullOrEmpty(target))
            {
                foreach (Creature c in Creature.All) if (c != null && c.Up) Offer(Of(c));
                foreach (Prop p in _world.Props.All) if (p != null && p.GroupId != "shot") Offer(Of(p));
                foreach (Hittable h in Hittable.All) if (h != null) Offer(Of(h));
                foreach (Group g in _world.Objects.Groups) OfferAll(g);
            }
            if (standing != null)
            {
                Placement p = standing.Items[which];
                var at = new Vector3(p.Position.x, _world.Terrain.HeightAt(p.Position.x, p.Position.z) + p.Position.y, p.Position.z);
                best = new Subject { Asset = standing.Asset, Group = standing.Id, Position = at, Item = any ? p.Number : 0 };
                number = p.Number;
            }
            else number = World.NumberOf(best);
            found = bestD < float.MaxValue;
            called = own;
            return best;
        }

        /// <summary>Where an action names a place: a position written as the user saw it, or the id of something.</summary>
        bool Where(Statement a, string key, Pose frame, out Vector3 at)
        {
            if (a.TryVec3(key, out Vector3 local))
            {
                at = Statement.InWorld(frame, local);
                at.y += _world.SurfaceHeight(at.x, at.z);
                return true;
            }
            string name = a.Str(key);
            if (!string.IsNullOrEmpty(name))
            {
                Subject s = Nearest(name, out bool found);
                at = s.Position;
                if (found) return true;
                if (_world.Play.ZoneCentre(name, out at)) return true;
            }
            at = default;
            return false;
        }

        /// <summary>Where the user's feet are; `otherwise` is where it is asked from when there is no user at all.</summary>
        Vector3 Feet(Vector3 otherwise)
        {
            if (_world.Vehicle != null) return _world.Vehicle.Foothold;
            Vector3 feet = _world.Player.Here ? _world.Player.Eyes : otherwise;
            feet.y = _world.SurfaceHeight(feet.x, feet.z);
            return feet;
        }

        /// <summary>Where the thing or zone of this name is: the foot of whoever or whatever stands there, the middle of a zone. False when there is none.</summary>
        bool Anchor(string name, out Vector3 at)
        {
            if (name == "player")
            {
                at = Feet(_world.Player.Eyes);
                return _world.Player.Here;
            }
            Subject s = Nearest(name, out bool found);
            at = s.Creature != null ? s.Creature.transform.position : s.Position;
            return found || _world.Play.ZoneCentre(name, out at);
        }

        // ------------------------------------------------------------------ actions

        void Act(Statement a, Subject subject, Pose frame)
        {
            // a joint is not a thing that is anywhere: `remove` of one cuts it
            if (a.Str("act") == "remove" && a.Has("target") && _world.Joints.LetGo(a.Str("target"))) return;
            bool routine = subject.Routine;
            // `target`: done to that thing in place of the one the event happened to
            if (a.Has("target") && a.Str("act") != "reset" && a.Str("act") != "modify" && a.Str("act") != "teleport")
            {
                Subject named = Nearest(a.Str("target"), out bool found);
                if (!found) return;
                subject = named;
            }
            Vector3 at = subject.Object != null ? (subject.Creature != null ? Of(subject.Creature).Position : subject.Object.transform.position) : subject.Position;
            PlaySystem play = _world.Play;
            switch (a.Str("act", ""))
            {
                case "lightning": _world.Weather.Strike(subject); break;
                case "burst": Burst(a.Str("kind", "confetti"), at, a.TryColor("color", out Color bc) ? bc : (Color?)null); break;
                case "sound": if (a.Str("name", "pop") != "none") Sfx.Play(a.Str("name", "pop"), at, 0.9f); break;
                case "remove":
                    if (subject.Creature != null) Object.Destroy(subject.Creature.gameObject);
                    else if (subject.Prop != null) _world.Props.Destroy(subject.Prop);
                    else if (subject.Hit != null) subject.Hit.Remove();
                    else if (subject.Item > 0)
                    {
                        // one coin of a row: that one, if nothing has taken it yet, and never its neighbour
                        Group row = _world.Objects.Get(subject.Group);
                        int index = row != null ? row.IndexOf(subject.Item) : -1;
                        if (index >= 0) _world.Objects.Take(row, index);
                    }
                    else if (subject.Group != null && !subject.Player && !Gone(subject)) _world.Objects.Remove(subject.Group, 0.4f);
                    break;
                case "respawn":
                    if (subject.Creature != null) subject.Creature.Respawn();
                    else if (subject.Prop != null) { _world.Props.Destroy(subject.Prop); StandAgain(subject, 1.5f); }
                    else if (subject.Group != null && !subject.Player) StandAgain(subject, 0.1f);
                    break;
                case "spawn": Spawn(a, at, frame); break;
                case "tint":
                    if (a.TryColor("color", out Color tint))
                    {
                        if (subject.Creature != null) subject.Creature.SetTint(tint);
                        else if (subject.Prop != null) subject.Prop.SetTint(tint);
                        else if (subject.Group != null && !Gone(subject)) { Group g = _world.Objects.Get(subject.Group); if (g != null) g.Tint = tint; }
                    }
                    break;
                case "scale":
                    if (subject.Object == null || subject.Hit != null && subject.Hit.GetComponent<Mover>() == null)
                    {
                        // still scenery: the one that was hit, or the whole group named
                        Group still = subject.Group != null && !subject.Player && !Gone(subject) ? _world.Objects.Get(subject.Group) : null;
                        if (still != null) _world.Objects.Scale(still, Mathf.Clamp(a.Num("by", 1.5f), 0.1f, 10f), subject.Hit != null ? subject.Hit.transform.position : (Vector3?)null);
                    }
                    else
                    {
                        Vector3 s = subject.Object.transform.localScale * Mathf.Clamp(a.Num("by", 1.5f), 0.1f, 10f);
                        float biggest = Mathf.Max(s.x, s.y, s.z);
                        if (biggest > 0.02f && biggest < 40f) subject.Object.transform.localScale = s;
                    }
                    break;
                case "explode":
                    Explode(at, Mathf.Clamp(a.Num("force", 12f), 0f, 40f), a.TryColor("color", out Color ec) ? ec : new Color(1f, 0.6f, 0.2f), subject,
                        a.Num("damage", 0f), Mathf.Clamp(a.Num("radius", 6f), 0.5f, 40f));
                    break;
                case "sculpt":
                {
                    Vector3 spot = at;
                    if (a.Has("at") && !Where(a, "at", frame, out spot)) break;
                    _world.Terrain.Sculpt(TerrainSystem.ModeOf(a.Str("mode")), spot.x, spot.z, a.Num("radius", 3f), a.Num("depth", 1f));
                    break;
                }
                case "launch":
                    if (subject.Prop != null) subject.Prop.Unpark();
                    if (subject.Prop != null && subject.Prop.Body != null && !subject.Prop.Body.isKinematic)
                        subject.Prop.Body.AddForce(Vector3.up * Mathf.Clamp(a.Num("force", 8f), 0f, 40f) + Random.insideUnitSphere * 2f, ForceMode.VelocityChange);
                    else if (subject.Creature != null) subject.Creature.Knock(Random.insideUnitSphere);
                    break;
                case "score":
                    play.Add("score", Mathf.RoundToInt(a.Num("add", 1f)));
                    Sfx.Play("score", at, 0.8f, Mathf.Clamp(1f + Score * 0.01f, 1f, 1.6f));
                    if (!play.Labelled("score")) _world.Emit("score " + Score);
                    break;
                case "say":
                    if (!string.IsNullOrEmpty(a.Str("text"))) _world.Emit(Expr.Fill(a.Str("text"), play));
                    break;

                // ---- the third version
                case "set":
                    if (a.Has("text")) play.Set(a.Str("var"), Expr.Fill(a.Str("text"), play));
                    else play.Set(a.Str("var"), Expr.Value(a.Fields.TryGetValue("to", out object to) ? to : 0.0, play));
                    break;
                case "add":
                    play.Add(a.Str("var"), Expr.Value(a.Fields.TryGetValue("by", out object by) ? by : 1.0, play, 1.0));
                    break;
                case "banner":
                    play.Banner(Expr.Fill(a.Str("text", ""), play), a.Num("seconds", 2.5f), a.TryColor("color", out Color banner) ? banner : (Color?)null);
                    if (a.Has("sound")) Sfx.Play(a.Str("sound"), _world.Player.Here ? _world.Player.Eyes : at, 0.8f);
                    break;
                case "objective": play.SetObjective(Expr.Fill(a.Str("text", ""), play), a.Has("at") ? a.Str("at") : null); break;
                case "win": play.Finish(true, Expr.Fill(a.Str("text", "You win!"), play), a.Has("sound") ? a.Str("sound") : "fanfare"); break;
                case "lose": play.Finish(false, Expr.Fill(a.Str("text", "Game over"), play), a.Has("sound") ? a.Str("sound") : "lose"); break;
                case "reset": play.Reset(a.Str("target") ?? subject.Group); break;
                case "stage": play.GoStage(a.Str("go", "next")); break;
                case "checkpoint":
                    // a place written is over the ground there, as `teleport` takes it; with none, it is where they stand
                    play.Checkpoint = Where(a, "at", frame, out Vector3 cp) ? cp : Feet(at);
                    break;
                case "teleport":
                {
                    if (!Where(a, "to", frame, out Vector3 dest)) break;
                    string who = a.Str("who", subject.Player ? "player" : null);
                    float face = a.Has("face") ? a.Num("face") + frame.rotation.eulerAngles.y : float.NaN;   // written as the user faced when the rule was made
                    if (who == "player" || (who == null && subject.Player)) play.MovePlayer(dest, face);
                    else
                    {
                        bool found = true;
                        Subject thing = who != null ? Nearest(who, out found) : subject;
                        if (!found) break;
                        Move(thing, dest);
                    }
                    break;
                }
                case "give":
                {
                    Statement give = Statement.Make("give", "asset", a.Str("asset", "cube"), "id", a.Str("asset", "cube") + "_given" + (_spawned++ % 8));
                    if (a.Has("tint")) give.Fields["tint"] = a.Str("tint");
                    _world.Props.Give(give);
                    break;
                }
                case "take": play.Take(a.Str("asset", "all")); break;
                case "damage":
                case "heal":
                {
                    float amount = a.Num("amount", a.Str("act") == "damage" ? 1f : 25f) * (a.Str("act") == "heal" ? -1f : 1f);
                    float radius = a.Num("radius", 0f);
                    string who = a.Str("who");
                    if (radius > 0f) Health.Area(_world, at, radius, amount, null, routine);
                    else if (who == "player" || (who == null && subject.Player)) play.HurtPlayer(amount, at, routine);
                    else
                    {
                        bool found = true;
                        Subject thing = who != null ? Nearest(who, out found) : subject;
                        if (!found) break;
                        thing.Amount = amount;
                        if (amount > 0f) Health.Strike(_world, thing); else Health.Heal(thing, -amount);
                    }
                    break;
                }
                case "enable": Enable(a.Str("rule"), true); break;
                case "disable": Enable(a.Str("rule"), false); break;
                case "speak": play.Speak(a.Str("id"), Expr.Fill(a.Str("text", ""), play), a.Str("voice")); break;
                case "narrate": play.Speak(null, Expr.Fill(a.Str("text", ""), play), a.Str("voice", "narrator")); break;
                case "music":
                {
                    var music = new Dictionary<string, object>(a.Fields) { ["op"] = "music" };
                    music.Remove("act");
                    _world.ApplyOwn(Statement.Wrap(music).WithOp("music"));
                    break;
                }
                case "fade": play.Fade(a.Num("seconds", 1f), a.TryColor("color", out Color fc) ? fc : Color.black); break;
                case "slowmo": play.SlowMotion(a.Num("scale", 0.3f), a.Num("seconds", 2f)); break;
                case "shake": play.Shake(a.Num("amount", 0.5f)); break;
                case "door":
                    _world.Structures.Door(Statement.Make("door", "id", a.Str("id"), "state", a.Str("state", "toggle")));
                    break;
                case "modify":
                {
                    var change = new Dictionary<string, object>(a.Fields) { ["op"] = "modify", ["id"] = a.Str("target") ?? subject.Group };
                    change.Remove("act");
                    change.Remove("target");
                    change.Remove("delay");
                    change.Remove("if");
                    if (change["id"] != null) _world.ApplyOwn(Statement.Wrap(change).WithOp("modify"));
                    break;
                }
                case "direct": play.Direct(Expr.Fill(a.Str("note", ""), play)); break;
                case "fx": Emitters.Timed(_world, a.Str("kind", "sparks"), at, a.Num("seconds", 6f), a.Num("size", 1f), a.TryColor("color", out Color xc) ? xc : (Color?)null); break;
                case "ride":
                {
                    var ride = new Dictionary<string, object>(a.Fields) { ["op"] = "ride" };
                    ride.Remove("act");
                    _world.ApplyOwn(Statement.Wrap(ride).WithOp("ride"));
                    break;
                }
            }
        }

        void Move(Subject thing, Vector3 to)
        {
            if (thing.Creature != null) thing.Creature.transform.position = to;
            else if (thing.Prop != null && thing.Prop.Body != null)
            {
                if (thing.Prop.Holder != null) thing.Prop.Holder.ForceRelease();
                thing.Prop.Unpark();
                thing.Prop.Body.linearVelocity = Vector3.zero;
                thing.Prop.Body.angularVelocity = Vector3.zero;
                thing.Prop.Body.position = to + Vector3.up * 0.1f;
                thing.Prop.transform.position = to + Vector3.up * 0.1f;
            }
        }

        public static bool IsBurst(string kind)
        {
            switch (kind)
            {
                case "confetti": case "sparks": case "smoke": case "sparkles": case "dust": case "splash": case "fire": return true;
                default: return false;
            }
        }

        public static void Burst(string kind, Vector3 at, Color? color = null)
        {
            switch (kind)
            {
                case "sparks": Fx.Burst(at, color ?? new Color(1f, 0.85f, 0.4f), Color.white, 28, 5f, 0.03f, 0.5f, 1f, true); break;
                case "smoke": Fx.Burst(at, color ?? new Color(0.35f, 0.35f, 0.38f, 0.7f), new Color(0.6f, 0.6f, 0.62f, 0.4f), 18, 1.2f, 0.35f, 1.6f, -0.15f, false); break;
                case "sparkles": Fx.Burst(at, color ?? new Color(1f, 0.9f, 0.6f), Color.white, 26, 1.6f, 0.035f, 0.9f, 0f, true); break;
                case "dust": Fx.Burst(at, color ?? new Color(0.7f, 0.62f, 0.5f, 0.7f), new Color(0.85f, 0.8f, 0.7f, 0.4f), 16, 1.5f, 0.2f, 1.1f, 0.1f, false); break;
                case "splash": Fx.Burst(at, color ?? new Color(0.55f, 0.8f, 1f, 0.8f), Color.white, 30, 4f, 0.05f, 0.8f, 1f, false); break;
                case "fire": Fx.Burst(at, color ?? new Color(1f, 0.55f, 0.15f), new Color(1f, 0.9f, 0.4f), 30, 2.2f, 0.12f, 0.7f, -0.6f, true); break;
                default: Fx.Confetti(at, 80, 2.6f, 0.06f, color); break;
            }
        }

        void Explode(Vector3 at, float force, Color color, in Subject source, float damage, float radius)
        {
            Fx.Burst(at, color, new Color(1f, 0.95f, 0.6f), 46, 7f, 0.16f, 0.7f, 0.4f, true);
            Burst("smoke", at);
            Sfx.Play("boom", at, 1f, Random.Range(0.9f, 1.1f));
            foreach (Prop p in _world.Props.All)
            {
                if (p == null || p.Body == null || p.Held || (p.transform.position - at).magnitude >= radius) continue;
                p.Unpark();
                if (!p.Body.isKinematic) p.Body.AddExplosionForce(force, at, radius, 0.6f, ForceMode.VelocityChange);
            }
            foreach (Creature c in new List<Creature>(Creature.All))
            {
                if (c == null || c == source.Creature) continue;
                Vector3 away = c.transform.position - at;
                if (away.magnitude < radius && (damage <= 0f || c.GetComponent<Health>() == null)) c.Knock(away);
            }
            if (damage > 0f) Health.Area(_world, at, radius, damage, source.Object);
            else Health.Smash(_world, at, radius, force, source.Object);
            if (source.Creature != null) source.Creature.Vanish();
            else if (source.Prop != null) _world.Props.Destroy(source.Prop);
            if (_world.Player.Here && (_world.Player.Eyes - at).magnitude < 25f)
            {
                _world.Pulse(true, 1f, 0.18f);
                _world.Pulse(false, 1f, 0.18f);
            }
        }

        /// <summary>New things where it happened, or `at` a place, or round the user (`near`). They take their turn in a ring of ids, so a rule that spawns for ever does not fill the world.</summary>
        void Spawn(Statement a, Vector3 at, Pose frame)
        {
            int count = Mathf.Clamp(a.Int("count", 1), 1, 12);
            bool aroundUser = a.Str("near") == "player";
            float ring = a.Num("radius", aroundUser ? 18f : 1.2f);
            // how high over the ground a place that was named asks them to be; each of several keeps that over its own ground
            float? over = null;
            if (!aroundUser && a.Has("at"))
            {
                if (a.TryVec3("at", out Vector3 local))
                {
                    at = Statement.InWorld(frame, local);
                    over = local.y;
                }
                else if (!string.IsNullOrEmpty(a.Str("at")))
                {
                    if (!Anchor(a.Str("at"), out at))
                    {
                        SessionLog.Write("spawn_skipped", "asset", a.Str("asset", "cube"), "at", a.Str("at"), "reason", "there is nothing of that name");
                        return;
                    }
                    AssetDef def = Library.FindAsset(a.Str("asset", "cube"));
                    over = at.y - _world.Objects.Foot(new Vector3(at.x, 0f, at.z), def != null && def.OnWater).y;
                }
            }
            if (aroundUser && !_world.Player.Here)
            {
                SessionLog.Write("spawn_skipped", "asset", a.Str("asset", "cube"), "near", "player", "reason", "nobody is here");
                return;
            }
            Vector3 user = _world.Player.Eyes;
            string id = a.Str("id");
            int most = a.Int("max", 40);
            if (Creature.All.Count >= most && a.Has("behavior")) return;
            for (int i = 0; i < count; i++)
            {
                Vector3 p = at;
                if (aroundUser)
                {
                    float angle = Random.Range(0f, Mathf.PI * 2f);
                    p = user + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * ring * Random.Range(0.8f, 1.1f);
                }
                else if (count > 1) { Vector2 off = Random.insideUnitCircle * ring; p += new Vector3(off.x, 0f, off.y); }
                bool loose = a.Flag("physics");
                float ground = _world.SurfaceHeight(p.x, p.z);
                string name = id != null && count == 1 ? id : (id ?? Nameless) + "_" + (_spawned++ % 24);
                Statement s = Statement.Make("spawn", "id", name, "asset", a.Str("asset", "cube"),
                    "at", new List<object> { (double)p.x, (double)(loose ? Mathf.Max(over ?? p.y - ground, 0.2f) : over ?? 0f), (double)p.z });
                foreach (string key in new[] { "scale", "behavior", "tint", "health", "team", "speed", "damage", "sight", "finish", "pattern", "pattern_color", "pattern_scale" })
                    if (a.Fields.TryGetValue(key, out object v)) s.Fields[key] = v;
                if (loose) s.Fields["physics"] = true;
                _world.ApplyOwn(s);
            }
        }
    }
}
