using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR
{
    /// <summary>
    /// The Mac's world as the headset shows it: docs/hosted-play.md, "Commits" and "The one frame". What was said there is built here as well, by the same code, and then
    /// each thing gets the number that it has there and is put where it is there. What this built and the Mac knows nothing of goes; what is lacking is made.
    /// All of it on Unity's thread.
    /// </summary>
    public sealed class Follower : IReplica, IDisposable
    {
        /// <summary>In steps of the Mac's world, a 90th of a second each: how far behind the newest things are drawn, and how much longer they go on by their speed.</summary>
        const double Behind = 9, On = 9;
        /// <summary>Seconds of one frame that go into building a world aside, and after which nothing more is said to belong to a commit.</summary>
        const float Share = 0.005f, Rest = 0.5f;

        struct Sample
        {
            public double Tick;
            public Vector3 At, V;
            public Quaternion Q;
            public int Does;
            /// <summary>It lies there: a commit said so, and no speed takes it on.</summary>
            public bool Lies;
        }

        /// <summary>One of what is loose, alive or travels, as a commit had it last; what shows it here; and where it was of late.</summary>
        sealed class Known
        {
            public HostedState.Thing Is;
            public Component Shown;
            public readonly List<Sample> Was = new List<Sample>();
            public (Vector3 Speed, Vector3 Spin, float Age)? Flight;
        }

        /// <summary>A group of scenery as the commits have it.</summary>
        sealed class Standing
        {
            public string Asset;
            public Color Tint = Color.white;
            public float Scale = 1f;
            public Vector4 Motion;
            public readonly Dictionary<int, Placement> Items = new Dictionary<int, Placement>();
        }

        /// <summary>One world, and what is known of the one that it follows.</summary>
        sealed class Place
        {
            public readonly World World;
            byte[] _lines;      // that build it, and how far they are read
            int _read;
            public long G, Rev;
            readonly Dictionary<int, Known> _things = new Dictionary<int, Known>();
            readonly Dictionary<string, Standing> _stood = new Dictionary<string, Standing>();
            readonly Dictionary<int, string> _where = new Dictionary<int, string>();
            readonly HashSet<string> _touched = new HashSet<string>();
            readonly HashSet<string> _shownRequests = new HashSet<string>();
            readonly Dictionary<string, List<object>> _holds = new Dictionary<string, List<object>>();
            readonly Dictionary<int, (float Hp, float Max)> _hurt = new Dictionary<int, (float, float)>();
            double _newest, _head, _clock;      // the last step that was heard of, the one that it may be at by now, and the one that is shown
            float _rate = 1f, _restAt = float.MaxValue;     // when to look at everything: not before something was built here again

            public Place(World world, HostedSnapshot from)
            {
                World = world;
                _lines = from.Lines;
                (G, Rev, _newest, _head, _clock) = (from.G, from.Rev, from.Tick, from.Tick, from.Tick);
            }

            public bool Stands => !World.Terrain.Generating;
            /// <summary>Where the wearer stands on the Mac, and which way: null if it knows of none. `Put`: it put them there itself, and they have not been there yet.</summary>
            public (Vector3 Feet, float Yaw, bool Put)? Wearer;
            public double Clock => _clock;
            int _ride;
            public string Guns, Drive, Gauge;
            public bool Flies, Rails;
            Vector3 _seat;

            /// <summary>The toy car that a friend drives, or null. No commit knows of it: it is where `motion` says.</summary>
            public RoverSeen Rover;

            public (int I, Transform Frame, Vector3 Seat)? Riding =>
                _ride > 0 && _things.TryGetValue(_ride, out Known known) && known.Shown != null
                    ? (_ride, known.Shown.transform, _seat) : null;

            // -------------------------------------------------------------- what is told

            public void Commit(HostedCommit commit, Action<Dictionary<string, object>> happened, Action<string, long, long> firstShown = null, Action<string, string> built = null, Action<World, Statement, string, bool> wished = null)
            {
                Rev = commit.Rev;
                _newest = Math.Max(_newest, commit.Tick);
                World.Quiet = true;
                try
                {
                    foreach (object change in commit.Changes)
                        if (change is Dictionary<string, object> c)
                        {
                            if (c.Text("c") == "put" && c.Get("by") is List<object> by && by.Count > 0 && by[0] is string req && _shownRequests.Add(req))
                                firstShown?.Invoke(req, G, Rev);
                            string request = c.Get("by") is List<object> of && of.Count > 0 ? of[0] as string : null;
                            Change(c.Text("c"), c, commit.Tick, request, wished);
                            if (c.Text("c") == "put" && c.Get("by") is List<object> && c.Under("s") is Dictionary<string, object> put) built?.Invoke(put.Text("op"), put.Text("id"));
                        }
                }
                finally { World.Quiet = false; }
                Settle(false);
                foreach (object once in commit.Events) if (once is Dictionary<string, object> e) Happens(e, happened);
                // (what doesn't fit into one goes on in the next: whether all is told is known when what moves is of this one, or when nothing more comes)
                if (_restAt < float.MaxValue) _restAt = Time.unscaledTime + Rest;
            }

            void Change(string c, Dictionary<string, object> said, double tick, string request, Action<World, Statement, string, bool> wished)
            {
                Statement s = Statement.Wrap(said);
                switch (c)
                {
                    // (only these two build something here, of which the Mac may have no more by now)
                    case "put": _restAt = 0f; if (s.Obj("s") is Dictionary<string, object> put) Put(put, request, wished); break;
                    case "ends": _restAt = 0f; World.EndTurn(); break;
                    case "made": foreach (Dictionary<string, object> row in said.Each("list")) Made(row, tick); break;
                    case "scenery": Stood(said); break;
                    case "set": Set(said, tick); break;
                    case "gone": foreach (object i in List(said, "list")) if (i is double n) Gone((int)n); break;
                    case "door": World.Structures.KeepDoor(s.Str("id", ""), s.Flag("open"), s.Flag("locked")); break;
                    case "joint": _holds[s.Str("id", "")] = List(said, "holds"); break;
                    case "press": World.Rules.Hear(said.Under("rules")); break;
                    case "ground": Dig(said); break;
                    case "game": World.Play.Keep(said, (float)((_clock - tick) / 90.0)); break;
                    case "ride": Ride(said); break;
                    case "player": if (s.TryVec3("at", out Vector3 at)) World.Send(at, s.Has("yaw") ? s.Num("yaw") : float.NaN); break;
                }
            }

            void Ride(Dictionary<string, object> said)
            {
                _ride = (int)(said.Number("i") ?? 0);
                _seat = Statement.Wrap(said).Vec("seat", Vector3.zero);
                Guns = said.Text("guns");
                (Drive, Flies, Rails, Gauge) = (said.Text("drive"), said.Yes("flies"), said.Yes("rails"), said.Text("gauge"));
            }

            static List<object> List(Dictionary<string, object> said, string name) => said.Get(name) as List<object> ?? new List<object>();

            static string Said(Statement s) => s == null ? null : MiniJson.Serialize(new Dictionary<string, object>(s.Fields) { ["op"] = s.Op });

            /// <summary>A statement as the Mac's world has played it, with the name that it made up for what has none.</summary>
            void Put(Dictionary<string, object> said, string request = null, Action<World, Statement, string, bool> wished = null)
            {
                var fields = new Dictionary<string, object>(said);
                string op = fields.Text("op"), name = fields.Text("_id");
                fields.Remove("op");
                fields.Remove("_id");
                var statement = new Statement { Op = op ?? "", Fields = fields, AutoId = name };
                if (request != null) wished?.Invoke(World, statement, request, false);
                World.ApplyAgain(statement);
                if (request != null) wished?.Invoke(World, statement, request, true);
            }

            void Made(Dictionary<string, object> row, double tick)
            {
                HostedState.Thing thing = HostedState.Read(row);
                if (!_things.TryGetValue(thing.I, out Known known)) _things[thing.I] = known = new Known();
                known.Is = thing;
                Lies(known, tick);
                if (known.Shown != null) Dress(known);
            }

            void Set(Dictionary<string, object> said, double tick)
            {
                int i = (int)(said.Number("i") ?? 0);
                if (_things.TryGetValue(i, out Known known))
                {
                    string held = known.Is.Held;
                    known.Is = HostedState.Read(said, known.Is);
                    if (held != null && known.Is.Held == null)
                    {
                        known.Was.Clear();
                        known.Flight = null;
                    }
                    if (said.Get("at") != null) Lies(known, tick, said.Get("v") == null);
                    if (known.Shown != null) Dress(known);
                }
                else if (_where.TryGetValue(i, out string of) && List(said, "hp") is List<object> hp && hp.Count == 2)
                {
                    _hurt[i] = (HostedState.Number(hp, 0), HostedState.Number(hp, 1));
                    _touched.Add(of);
                }
            }

            /// <summary>It is there from that step on, whatever was heard of where it was before.</summary>
            static void Lies(Known known, double tick, bool lies = true)
            {
                known.Was.RemoveAll(was => was.Tick == tick);
                int after = known.Was.FindIndex(was => was.Tick > tick);
                known.Was.Insert(after < 0 ? known.Was.Count : after, new Sample { Tick = tick, At = known.Is.At, Q = known.Is.Q, V = lies ? Vector3.zero : known.Is.V, Does = known.Is.Does, Lies = lies });
            }

            void Stood(Dictionary<string, object> said)
            {
                Statement s = Statement.Wrap(said);
                string of = s.Str("of", "");
                if (!_stood.TryGetValue(of, out Standing standing)) _stood[of] = standing = new Standing();
                standing.Asset = s.Str("asset", standing.Asset);
                standing.Tint = s.TryColor("tint", out Color tint) ? tint : Color.white;
                standing.Scale = s.Num("scale", 1f);
                List<object> motion = List(said, "motion");
                standing.Motion = new Vector4(HostedState.Number(motion, 0), HostedState.Number(motion, 1), HostedState.Number(motion, 2), HostedState.Number(motion, 3));
                int number = (int)(said.Number("first") ?? 0);
                foreach (object each in List(said, "list"))
                {
                    if (each is List<object> row) { standing.Items[number] = HostedState.Stands(row, number); _where[number] = of; }
                    number++;
                }
                _touched.Add(of);
            }

            void Gone(int i)
            {
                if (_things.TryGetValue(i, out Known known))
                {
                    _things.Remove(i);
                    Remove(known.Shown);
                }
                else if (_where.TryGetValue(i, out string of))
                {
                    _where.Remove(i);
                    _hurt.Remove(i);
                    if (_stood[of].Items.Remove(i) && _stood[of].Items.Count == 0) _stood.Remove(of);
                    Group g = World.Objects.Get(of);
                    int at = g != null ? g.IndexOf(i) : -1;
                    if (at >= 0) World.Objects.Take(g, at);
                }
            }

            void Dig(Dictionary<string, object> said)
            {
                foreach (object each in List(said, "edits"))
                    if (each is List<object> e && e.Count >= 5)
                        World.Terrain.Redo((GroundEdit)Mathf.Clamp((int)HostedState.Number(e, 0), 0, 4), HostedState.Number(e, 1), HostedState.Number(e, 2), HostedState.Number(e, 3), HostedState.Number(e, 4));
            }

            /// <summary>What is heard or seen once, by what makes it here. Whatever has no one here is for whoever shows this world.</summary>
            void Happens(Dictionary<string, object> once, Action<Dictionary<string, object>> happened)
            {
                Statement s = Statement.Wrap(once);
                Vector3 at = s.Vec("at", Vector3.zero);
                Color Of(string name) => HostedState.Seen(s.Str(name));
                switch (once.Text("act"))
                {
                    case "sound": Sfx.Play(s.Str("name", ""), at, s.Num("volume", 1f), s.Num("pitch", 1f)); break;
                    case "particles": Fx.Burst(at, Of("from"), Of("to"), Mathf.Clamp(s.Int("count"), 0, 400), s.Num("speed"), s.Num("size"), s.Num("life"), s.Num("gravity"), s.Flag("additive")); break;
                    case "confetti": Fx.Confetti(at, Mathf.Clamp(s.Int("count", 80), 0, 400), s.Num("life", 2.6f), s.Num("size", 0.06f), s.Has("color") ? Of("color") : (Color?)null); break;
                    case "banner": World.Play.Banner(s.Str("text"), s.Num("seconds", 2.5f), s.Has("color") ? Of("color") : (Color?)null); break;
                    case "fade": World.Play.Fade(s.Num("seconds", 1f), Of("color")); break;
                    case "shake": World.Play.Shake(s.Num("amount")); break;
                    case "speak":
                        if (s.Flag("passing")) World.Play.CallOut(s.Str("id"), s.Str("text"), s.Str("voice"));
                        else World.Play.Speak(s.Str("id"), s.Str("text"), s.Str("voice"), s.Str("audio"));
                        break;
                    case "photo": World.Photograph(once.Text("hand") == "r"); break;
                    case "note": if (s.Flag("news")) happened?.Invoke(once); else World.Note(s.Str("text", "")); break;
                    case "hurt": if (World.Play.Hud != null) World.Play.Hud.Hurt(at); happened?.Invoke(once); break;
                    default: happened?.Invoke(once); break;
                }
            }

            public void Moves(HostedMotion moves)
            {
                if (moves.G != G) return;
                if (moves.Tick > _newest)
                {
                    // so late that nothing is left to draw from: it begins anew. Else those that come late don't count, and one that is ahead finds back by and by
                    _head = _head > moves.Tick + Behind ? moves.Tick : Math.Max(moves.Tick, _head + (moves.Tick - _head) * 0.1);
                    _newest = moves.Tick;
                }
                _rate = moves.Rate;
                for (int k = 0; k < moves.Count; k++)
                {
                    HostedMotion.Thing thing = moves.Things[k];
                    if (thing.I == ImagineVR.Rover.Number) { Rover?.Hears(moves.Tick, thing); continue; }
                    if (!_things.TryGetValue((int)thing.I, out Known known)) continue;
                    List<Sample> was = known.Was;
                    if (was.Count > 0 && was[was.Count - 1].Tick >= moves.Tick) continue;       // a commit has put it somewhere since
                    was.Add(new Sample { Tick = moves.Tick, At = thing.At, Q = thing.Turn, V = thing.Speed, Does = thing.Does });
                }
                if (_restAt < float.MaxValue && moves.Rev == Rev) _restAt = 0f;
            }

            // -------------------------------------------------------------- what is shown

            /// <summary>Once a frame.</summary>
            public void Tick(float dt)
            {
                _head = Math.Min(_head + dt * 90.0 * _rate, _newest + Behind + On);
                double shows = Math.Max(_clock, Math.Min(_head - Behind, _newest));
                World.Passes = (float)((shows - _clock) / 90.0);
                _clock = shows;
                if (Time.unscaledTime >= _restAt) { _restAt = float.MaxValue; Settle(true); }
                World.Joints.Hold(_holds);
                foreach (Known known in _things.Values) Show(known, Math.Max(_clock, _head - Behind), dt);
                Rover?.Show(Math.Max(_clock, _head - Behind), dt);
                World.Ridden = _ride > 0 && _things.TryGetValue(_ride, out Known ride) ? ride.Shown as Mover : null;
            }

            void Show(Known known, double tick, float dt)
            {
                if (known.Shown is Prop prop)
                {
                    if (prop.Held) return;
                    if (known.Flight is { } flight)
                    {
                        var (speed, spin, age) = flight;
                        float step = Mathf.Min(dt, Mathf.Max(0f, 0.35f - age));
                        Transform t = prop.transform;
                        Vector3 at = t.position + (speed + Physics.gravity * (step * 0.5f)) * step;
                        Quaternion q = spin.sqrMagnitude > 0f ? Quaternion.AngleAxis(spin.magnitude * step * Mathf.Rad2Deg, spin) * t.rotation : t.rotation;
                        t.SetPositionAndRotation(at, q);
                        (prop.Body.position, prop.Body.rotation) = (at, q);
                        known.Flight = (speed + Physics.gravity * step, spin, age + step);
                        return;
                    }
                }
                List<Sample> was = known.Was;
                while (was.Count > 1 && was[1].Tick <= tick) was.RemoveAt(0);
                if (known.Shown == null || was.Count == 0) return;
                Sample now = was[0];
                if (was.Count > 1 && tick > now.Tick)
                {
                    Sample next = was[1];
                    float f = (float)((tick - now.Tick) / (next.Tick - now.Tick));
                    now.At = Vector3.Lerp(now.At, next.At, f);
                    now.Q = Quaternion.Slerp(now.Q, next.Q, f);
                    if (now.Lies) (now.V, now.Does) = (next.V, next.Does);
                }
                else if (!now.Lies && tick > now.Tick) now.At += now.V * (float)(Math.Min(tick - now.Tick, On) / 90.0);
                float pace = new Vector2(now.V.x, now.V.z).magnitude;
                switch (known.Shown)
                {
                    case Prop p:
                        if (known.Is.Held != null || p.transform.position == now.At && p.transform.rotation == now.Q) return;
                        p.transform.SetPositionAndRotation(now.At, now.Q);
                        (p.Body.position, p.Body.rotation) = (now.At, now.Q);
                        return;
                    case Creature c:
                        c.transform.SetPositionAndRotation(now.At, now.Q);
                        c.Follow(now.Does, now.Does == 1 ? pace : 0f, dt);
                        return;
                    case Mover m:
                        m.transform.SetPositionAndRotation(now.At, now.Q);
                        m.Follow(pace);
                        return;
                }
            }

            public Prop HeldBy(bool right)
            {
                string side = right ? "r" : "l";
                foreach (Known known in _things.Values) if (known.Is.Held == side) return known.Shown as Prop;
                return Rover != null && Rover.HeldBy(right) ? Rover.Prop : null;
            }

            public void Throws(Prop prop, Vector3 speed, Vector3 spin)
            {
                if (prop.Number == ImagineVR.Rover.Number) Rover?.Throws(speed, spin);
                else if (_things.TryGetValue(prop.Number, out Known known)) known.Flight = (speed, spin, 0f);
            }

            public void Restore(int number)
            {
                if (number == ImagineVR.Rover.Number) Rover?.Restore();
                if (!_things.TryGetValue(number, out Known known)) return;
                known.Flight = null;
                known.Was.Clear();
                Lies(known, _newest);
                Show(known, _newest, 0f);
            }

            /// <summary>It looks as a commit has it, but for where it is.</summary>
            void Dress(Known known)
            {
                HostedState.Thing thing = known.Is;
                GameObject shown = known.Shown.gameObject;
                switch (known.Shown)
                {
                    case Prop p:
                        p.Number = thing.I;
                        p.Follow(thing.Flags);
                        p.transform.localScale = thing.Size;
                        if (p.Tint != thing.Tint) p.SetTint(thing.Tint);
                        break;
                    case Creature c:
                        c.Number = thing.I;
                        if (Mathf.Abs(c.Size - thing.Size.x) > 0.001f) c.Resize(thing.Size.x / c.Size);
                        if (c.Tint != thing.Tint) c.SetTint(thing.Tint);
                        if (c.Role != thing.Role) c.SetBehavior(thing.Role);
                        break;
                    case Mover m:
                        m.Number = thing.I;
                        m.enabled = false;
                        m.transform.localScale = thing.Size;
                        m.SetTint(thing.Tint);
                        break;
                }
                if (thing.Max > 0f) Hurt(shown, thing.Hp, thing.Max);
            }

            static void Hurt(GameObject shown, float hp, float max)
            {
                Health life = shown.TryGetComponent(out Health there) ? there : Health.Give(shown, max);
                (life.Hp, life.Max, life.Dead) = (hp, max, hp <= 0f);
            }

            void Remove(Component shown)
            {
                if (shown == null) return;
                if (shown is Prop p) { World.Props.Destroy(p); return; }
                foreach (Group g in World.Objects.Groups) if (g.Extras.Remove(shown.gameObject)) break;
                shown.gameObject.SetActive(false);
                Object.Destroy(shown.gameObject);
            }

            // -------------------------------------------------------------- which of what is here is which

            readonly List<Component> _free = new List<Component>();

            /// <summary>Each that is known is shown by something. With `all` that is everything there is: what was built here besides goes.</summary>
            public void Settle(bool all)
            {
                foreach (string of in all ? new List<string>(_stood.Keys) : new List<string>(_touched)) Settle(of);
                _touched.Clear();
                if (all)
                    foreach (Group g in new List<Group>(World.Objects.Groups))
                    {
                        if (HostedState.Covers(g)) continue;
                        _stood.TryGetValue(g.Id, out Standing known);
                        for (int i = g.Items.Count - 1; i >= 0; i--) if (known == null || !known.Items.ContainsKey(g.Items[i].Number)) World.Objects.Take(g, i);
                    }

                Free();
                foreach (Known known in _things.Values)
                {
                    if (known.Shown != null) continue;
                    HostedState.Thing thing = known.Is;
                    int at = _free.FindIndex(each => Like(each, thing));
                    known.Shown = at >= 0 ? _free[at] : Make(thing);
                    if (known.Shown == null) continue;
                    if (at >= 0) _free.RemoveAt(at);
                    Dress(known);
                    Show(known, _clock, 0f);
                }
                foreach (Component left in _free)
                {
                    if (all) Remove(left);
                    else if (left is Prop p) p.Follow(0);
                    else ((Behaviour)left).enabled = false;
                }
                _free.Clear();
            }

            /// <summary>What is loose, alive or travels here, and is nothing that is known.</summary>
            void Free()
            {
                _free.Clear();
                bool Known(int number, Component shown) => _things.TryGetValue(number, out Known known) && known.Shown == shown;
                foreach (Prop p in World.Props.All) if (p != null && !Known(p.Number, p)) _free.Add(p);
                foreach (Creature c in Creature.All) if (HostedState.Of(World, c) && c.gameObject.activeSelf && !Known(c.Number, c)) _free.Add(c);
                foreach (Group g in World.Objects.Groups) foreach (GameObject extra in g.Extras) if (extra != null && extra.TryGetComponent(out Mover m) && !Known(m.Number, m)) _free.Add(m);
            }

            bool Like(Component shown, in HostedState.Thing thing)
            {
                switch (shown)
                {
                    case Prop p: return thing.As == "prop" && p.GroupId == thing.Of && p.Def.Id == thing.Asset;
                    case Creature c: return thing.As == "creature" && c.GroupId == thing.Of && c.Def.Id == thing.Asset;
                    case Mover m: return thing.As == "mover" && m.Def.Id == thing.Asset && World.Objects.Get(thing.Of) is Group g && g.Extras.Contains(m.gameObject);
                    default: return false;
                }
            }

            /// <summary>Something for which nothing was built here.</summary>
            Component Make(in HostedState.Thing thing)
            {
                AssetDef def = Library.FindAsset(thing.Asset ?? "");
                if (def == null) return null;
                if (thing.As == "prop") return World.Props.SpawnLoose(thing.Of, def, thing.At, thing.Q, thing.Size, thing.Tint);
                Group g = World.Objects.Get(thing.Of);
                if (g == null) { g = World.Objects.Begin(thing.Of, "spawn", null, 0.3f); g.Asset = def.Id; }
                GameObject made = thing.As == "creature"
                    ? Creature.Create(World, def, thing.At, thing.Size.x, thing.Tint, thing.Role ?? "still", thing.Of)
                    : Mover.Create(World, def, new Route(new List<Vector3> { thing.At, thing.At + thing.Q * Vector3.forward }, false), 0f, 0f, thing.Size, thing.Tint, thing.Of);
                g.Extras.Add(made);
                if (thing.As != "creature") return made.GetComponent<Mover>();
                Creature it = made.GetComponent<Creature>();
                it.Talks = Creature.IsSomeone(g.Source);
                return it;
            }

            void Settle(string of)
            {
                if (!_stood.TryGetValue(of, out Standing known)) return;
                Group g = World.Objects.Get(of);
                if (g == null) { g = World.Objects.Begin(of, "spawn", null, 0.3f); g.Asset = known.Asset; }
                var left = new Dictionary<int, Placement>(known.Items);
                for (int i = 0; i < g.Items.Count; i++)
                    if (left.TryGetValue(g.Items[i].Number, out Placement to)) { left.Remove(to.Number); World.Objects.Put(g, i, to); }
                int from = 0;
                foreach (int number in Sorted(left.Keys))
                {
                    Placement to = left[number];
                    // as a rule they are the same ones in the same order. Else the one that stands there, or any
                    int at = -1;
                    for (int k = 0; k < g.Items.Count; k++)
                    {
                        int i = (from + k) % g.Items.Count;
                        if (known.Items.ContainsKey(g.Items[i].Number)) continue;
                        if (at < 0) at = i;
                        if ((g.Items[i].Position - to.Position).sqrMagnitude > 0.0001f) continue;
                        at = i;
                        break;
                    }
                    if (at >= 0) { World.Objects.Put(g, at, to); from = at + 1; }
                    else World.Objects.Put(g, to);
                }
                if (g.Tint != known.Tint) g.Tint = known.Tint;
                if (g.Scale != known.Scale) { g.Scale = known.Scale; g.Dirty = true; }
                if (g.Motion != known.Motion) g.Motion = known.Motion;
                foreach (Placement p in g.Items)
                {
                    if (!_hurt.TryGetValue(p.Number, out var life)) continue;
                    foreach (GameObject extra in g.Extras) if (extra != null && extra.TryGetComponent(out Hittable _) && Footing.For(extra, p)) { Hurt(extra, life.Hp, life.Max); break; }
                }
            }

            static List<int> Sorted(IEnumerable<int> numbers)
            {
                var all = new List<int>(numbers);
                all.Sort();
                return all;
            }

            // -------------------------------------------------------------- all of it at once

            public bool Built => _lines == null;

            /// <summary>Goes on building for so many seconds, or until there is new ground to wait for. Read is each line when it is its turn: all of them take longer than a frame has.</summary>
            public void Build(float seconds)
            {
                float until = Time.realtimeSinceStartup + seconds;
                while (_lines != null && Stands && Time.realtimeSinceStartup < until)
                {
                    int end = Array.IndexOf(_lines, (byte)'\n', _read);
                    if (end < 0) end = _lines.Length;
                    if (end > _read) Line(MiniJson.ParseObject(Encoding.UTF8.GetString(_lines, _read, end - _read)) ?? throw new WireFault("not_understood"));
                    _read = end + 1;
                    if (_read >= _lines.Length) _lines = null;
                }
            }

            /// <summary>One line of a snapshot.</summary>
            void Line(Dictionary<string, object> line)
            {
                string op = line.Text("op");
                World.Quiet = true;
                try
                {
                    if (op == "sky" || op == "terrain") line["t"] = 0.1;
                    if (op != "state") { if (op != "snapshot") Put(line); return; }
                    switch (line.Text("k"))
                    {
                        case "thing":
                            // (what a road or a structure brings with it is there already)
                            string id = line.Text("id") ?? "";
                            if (line.Get("src") is Dictionary<string, object> source && MiniJson.Serialize(source) != Said(World.Objects.Get(id)?.Source ?? World.Play.Source(id))) Put(source);
                            break;
                        case "game": World.Play.Keep(line, 0f); break;
                        case "ride": Ride(line); break;
                        case "player": if (Statement.Wrap(line) is Statement p && p.TryVec3("at", out Vector3 at)) Wearer = (at, p.Num("yaw"), p.Flag("put")); break;
                        case "joints":
                            if (line.Get("holds") is Dictionary<string, object> holds) foreach (var each in holds) if (each.Value is List<object> links) _holds[each.Key] = links;
                            break;
                        case "doors": World.Structures.KeepDoors(List(line, "open").ConvertAll(id => id as string), List(line, "locked").ConvertAll(id => id as string)); break;
                        case "press": World.Rules.Hear(line.Under("rules")); break;
                        case "ground": Dig(line); break;
                        case "scenery": Stood(line); break;
                        case "hurt":
                            foreach (object each in List(line, "list")) if (each is List<object> h && h.Count == 3 && h[0] is double i) _hurt[(int)i] = (HostedState.Number(h, 1), HostedState.Number(h, 2));
                            break;
                        case "now": foreach (Dictionary<string, object> row in line.Each("list")) Made(row, _newest); break;
                    }
                }
                finally { World.Quiet = false; }
            }
        }

        readonly Func<World> _make;
        readonly Rig _rig;
        readonly List<(HostedAct Act, Grabber Hand, int Prop)> _hands = new List<(HostedAct, Grabber, int)>();
        readonly List<HostedAct> _answers = new List<HostedAct>();
        readonly int[] _letGo = new int[2];
        readonly bool[] _sendDrop = new bool[2];
        readonly Queue<HostedCommit> _waits = new Queue<HostedCommit>();
        Place _shown, _next;
        Action<bool> _then;

        /// <summary>The world that is shown, or null.</summary>
        public World World => _shown?.World;
        /// <summary>Which of the Mac's worlds that is: another number, another place.</summary>
        public long G => _shown?.G ?? 0;
        /// <summary>Where the wearer stood in it when it was put down, and which way: null if the Mac knew of none. `Put`: it had put them there itself, and they were not there yet.</summary>
        public (Vector3 Feet, float Yaw, bool Put)? Wearer => _shown?.Wearer;
        /// <summary>The step of the Mac's world that its clocks are at.</summary>
        public double Clock => _shown != null ? _shown.Clock : 0;
        public (int I, Transform Frame, Vector3 Seat)? Riding => _shown?.Riding;
        /// <summary>What fires the guns of what they ride: `b`, `trigger`, or null if it has none (Vehicle.Guns).</summary>
        public string Guns => _shown?.Riding != null ? _shown.Guns : null;
        /// <summary>Another one is shown from now on.</summary>
        public event Action<World> Shown;
        /// <summary>Something that happens once, and is not for the world to show: a pulse in a hand.</summary>
        public event Action<Dictionary<string, object>> Happened;
        public event Action<HostedAct> Refused;
        /// <summary>Fired once per request when its first accepted `put` is shown on this headset (#305 #310).</summary>
        public event Action<string, long, long> FirstShown;
        /// <summary>A wish, and no rule, has put that into the world: what it does, and the name of what it is about, if it has one.</summary>
        public event Action<string, string> Built;
        /// <summary>A statement of the wish of that name is about to be played here (false), and has been (true). Not when a whole world is put up.</summary>
        public event Action<World, Statement, string, bool> Wished;
        /// <summary>Everything that has come is played.</summary>
        public bool CaughtUp => _waits.Count == 0;
        public string RideDrive => _shown?.Drive;
        public bool RideFlies => _shown != null && _shown.Flies;
        public bool RideOnRails => _shown != null && _shown.Rails;
        /// <summary>The dashboard of what they ride, as the Mac has it, or empty.</summary>
        public string Gauge => _shown?.Riding != null ? _shown.Gauge ?? "" : "";

        /// <param name="make">A world with nothing in it, as the app has one.</param>
        public Follower(Func<World> make, Rig rig = null)
        {
            _make = make;
            _rig = rig;
            Rules.Elsewhere();
        }

        public void Whole(HostedSnapshot snapshot, Action<bool> then)
        {
            Drop();
            _waits.Clear();
            _then = then;
            World was = World.Instance;
            World world = _make();
            world.Follows = true;
            world.Aside = true;
            if (was != null) was.Shows();
            _next = new Place(world, snapshot);
        }

        public void Commit(HostedCommit commit) { _waits.Enqueue(commit); Plays(); }

        /// <summary>One after another. What comes after new ground waits until that is there.</summary>
        void Plays()
        {
            while (_shown != null && _waits.Count > 0 && _shown.Stands) _shown.Commit(_waits.Dequeue(), Happened, FirstShown, Built, Wished);
            Answers();
            Hands();
        }

        public void Moves(HostedMotion motion) { _shown?.Moves(motion); }

        /// <summary>The toy car that a friend drives here, or null.</summary>
        public RoverSeen Rover => _shown?.Rover;

        /// <summary>One is set down in the world that is shown; or with null there is none any more. A hand that had it is empty then, and waits for nothing.</summary>
        public void Drives(Rover.Call call)
        {
            if (_shown?.Rover is RoverSeen was)
            {
                foreach (Grabber hand in _rig != null ? new[] { _rig.LeftGrabber, _rig.RightGrabber } : Array.Empty<Grabber>())
                {
                    if (hand.Held == was.Prop) hand.HideHold(false, false);
                    int side = hand.Right ? 1 : 0;
                    if (_letGo[side] == ImagineVR.Rover.Number) (_letGo[side], _sendDrop[side]) = (0, false);
                }
                _hands.RemoveAll(input => input.Prop == ImagineVR.Rover.Number);
                _shown.Rover = null;
                was.Release(true);
            }
            if (call != null && _shown != null && _shown.G == call.G) _shown.Rover = new RoverSeen(_shown.World, call);
            Hands();
        }

        public void Came(HostedAct act)
        {
            _answers.Add(act);
            Answers();
            Hands();
        }

        internal void Takes(HostedAct act, Grabber hand, Prop prop)
        {
            _hands.Add((act, hand, prop.Number));
            // that it was let go of just before is over: the Mac may answer both at once, and it would be taken out of the hand that has it again
            int side = hand.Right ? 1 : 0;
            _letGo[side] = 0;
            _sendDrop[side] = false;
            hand.ShowHold(prop, true);
        }

        internal void Drops(HostedAct act, Grabber hand, Prop prop, bool thrown, Vector3 speed, Vector3 spin)
        {
            int side = hand.Right ? 1 : 0;
            _letGo[side] = prop.Number;
            _sendDrop[side] = act == null;
            if (act != null)
            {
                _hands.Add((act, hand, prop.Number));
                if (thrown) _shown?.Throws(prop, speed, spin);
            }
            hand.HideHold(act != null, thrown);
        }

        internal int OwesDrop(bool right)
        {
            int side = right ? 1 : 0;
            if (!_sendDrop[side]) return 0;
            Prop prop = _shown?.HeldBy(right);
            return prop != null && prop.Number == _letGo[side] ? prop.Number : 0;
        }

        internal void SentDrop(HostedAct act, Grabber hand, int number)
        {
            _sendDrop[hand.Right ? 1 : 0] = false;
            _hands.Add((act, hand, number));
        }

        void Answers()
        {
            for (int i = 0; i < _answers.Count;)
            {
                HostedAct act = _answers[i];
                if (act.Rev.HasValue && (_shown == null || _shown.G == act.G && _shown.Rev < act.Rev.Value)) { i++; continue; }
                _answers.RemoveAt(i);
                int pending = _hands.FindIndex(input => input.Act == act);
                if (pending >= 0)
                {
                    var (_, hand, number) = _hands[pending];
                    _hands.RemoveAt(pending);
                    int side = hand.Right ? 1 : 0;
                    if (number == ImagineVR.Rover.Number && act.Code == "done") _shown?.Rover?.Did(act.Do == "grab", hand.Right);
                    if (act.Do == "release" && _letGo[side] == number && act.Code is "not_now" or "missing" or "given_up") _sendDrop[side] = true;
                    if (act.Code != "done" && _shown?.G == act.G && !_hands.Exists(input => input.Hand == hand))
                    {
                        if (act.Do == "grab" && hand.Held != null && hand.Held.Number == number) hand.HideHold(false, false);
                        _shown.Restore(number);
                    }
                }
                if (act.Code != "done" && _shown?.G == act.G) Refused?.Invoke(act);
            }
        }

        void Hands()
        {
            if (_rig == null || _shown == null) return;
            Hand(_rig.LeftGrabber);
            Hand(_rig.RightGrabber);
        }

        void Hand(Grabber hand)
        {
            if (_hands.Exists(input => input.Hand == hand)) return;
            Prop prop = _shown.HeldBy(hand.Right);
            int side = hand.Right ? 1 : 0;
            if (prop == null || prop.Number != _letGo[side])
            {
                _letGo[side] = 0;
                _sendDrop[side] = false;
            }
            if (prop != null && prop.Number == _letGo[side]) prop = null;
            if (prop == hand.Held) return;
            Prop old = hand.Held;
            hand.HideHold(false, false);
            if (old != null) _shown.Restore(old.Number);
            if (prop != null && !prop.Held) hand.ShowHold(prop, false);
        }

        void ClearsHands()
        {
            if (_rig != null)
            {
                _rig.LeftGrabber.HideHold(false, false);
                _rig.RightGrabber.HideHold(false, false);
            }
            _hands.Clear();
            _answers.Clear();
            Array.Clear(_letGo, 0, _letGo.Length);
            Array.Clear(_sendDrop, 0, _sendDrop.Length);
        }

        public void Gone()
        {
            Drop();
            _waits.Clear();
            ClearsHands();
            if (_shown != null && _shown.World != null) Object.Destroy(_shown.World.gameObject);
            _shown = null;
        }

        void Drop()
        {
            if (_next != null && _next.World != null) Object.Destroy(_next.World.gameObject);
            _next = null;
        }

        /// <summary>Once in each frame, after the link has told what there is to tell.</summary>
        public void Tick(float dt)
        {
            if (_next != null) Builds();
            if (_shown == null) return;
            Plays();
            _shown.Tick(dt);
        }

        void Builds()
        {
            World was = World.Instance;
            _next.World.Shows();
            bool good = true, done = false;
            try
            {
                _next.Build(Share);
                if (done = _next.Built && _next.Stands && !_next.World.Terrain.Settling) _next.Settle(true);
            }
            catch (Exception e)
            {
                SessionLog.Write("replica", "what", "not_built", "error", e.GetType().Name, "message", e.Message);
                Debug.LogException(e);
                good = false;
            }
            finally { if (was != null) was.Shows(); }
            if (good && !done)
            {
                _next.World.Hide(true);
                _shown?.World.Structures.Lit();
                return;
            }
            Action<bool> then = _then;
            if (good)
            {
                Place old = _shown;
                ClearsHands();
                (_shown, _next) = (_next, null);
                if (old != null)
                {
                    old.World.gameObject.SetActive(false);
                    Object.Destroy(old.World.gameObject);
                }
                _shown.World.Shows();
                _shown.World.Aside = false;
                _shown.World.Hide(false);
                _shown.World.Structures.Lit();
                Shown?.Invoke(_shown.World);
                Hands();
            }
            else Drop();
            then(good);
        }

        public void Dispose() { Gone(); }
    }
}
