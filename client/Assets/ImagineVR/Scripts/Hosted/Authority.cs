using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace ImagineVR
{
    /// <summary>
    /// The one world there is, on the Mac: docs/hosted-play.md, "The lease" and "Commits". It is stepped 90 times a second while somebody lets it (`IUplink`) and else
    /// not at all, whatever the frames, the window or a camera do. What has changed in it for good is read out of it and told as commits, and what moves as motion.
    /// Has no rig, microphone or keys, and nobody has to look at it.
    /// </summary>
    [DefaultExecutionOrder(1000)]       // when everything else in the frame is done with
    public sealed partial class Authority : MonoBehaviour, IAuthority
    {
        public const float Step = 1f / 90f;
        /// <summary>The most that one frame makes good, of what a slow one before it took.</summary>
        const float Longest = 0.25f;
        /// <summary>In steps: how long changes are gathered, and how often it is said that the world goes on although nothing moves.</summary>
        const int Gather = 3, Beat = 6;
        /// <summary>Bytes of changes in one commit, so that it fits into a message with all that is round them; and how many rows are in one change.</summary>
        const int Room = 44000, Many = 100, Stood = 400;
        /// <summary>As many looks without a move, and it lies still.</summary>
        const int Still = 4;

        /// <summary>What the headset was told of one thing last, and where it was when this looked last.</summary>
        sealed class Known
        {
            public HostedState.Thing Told;
            public Vector3 At;
            public Quaternion Q;
            public int Quiet;
            public bool Here;
        }

        /// <summary>The same of a group of scenery.</summary>
        sealed class Standing
        {
            public Group Of;
            public int Changes = -1;
            public Color Tint;
            public float Scale;
            public Vector4 Motion;
            public readonly Dictionary<int, Placement> Items = new Dictionary<int, Placement>();
            public bool Here;
        }

        World _world;
        Ledger _ledger;
        Saves _history;
        bool _landed, _replaced, _heldByLocks, _blockedClear;
        string _replacing;
        Vector3 _historyFeet;
        float _historyYaw;
        IUplink _up;
        public event Action<string> Directed;
        /// <summary>Whoever plays in it.</summary>
        public Proxy Wearer { get; private set; }
        /// <summary>The toy car that a friend drives, or null (#289). It goes in the steps of this world and is no part of it: no look at what is there finds it, and nothing here is told of it but what moves.</summary>
        public RoverCar Rover { get; private set; }

        public RoverCar SetsDown(Rover.Call call)
        {
            TakesAway();
            return Rover = new RoverCar(_world, Wearer, call);
        }

        public void TakesAway()
        {
            Rover?.Release();
            Rover = null;
        }

        bool _goes;
        float _stepWas, _longestWas, _scaleWas;
        long _looked, _moved;

        readonly Dictionary<int, Known> _things = new Dictionary<int, Known>();
        readonly Dictionary<string, Standing> _stood = new Dictionary<string, Standing>();
        readonly Dictionary<int, (float Hp, float Max)> _hurt = new Dictionary<int, (float, float)>(), _hurtNow = new Dictionary<int, (float, float)>();
        Dictionary<string, (bool Open, bool Locked)> _doors = new Dictionary<string, (bool, bool)>();
        readonly Dictionary<string, string> _joints = new Dictionary<string, string>(), _game = new Dictionary<string, string>(), _vars = new Dictionary<string, string>();
        readonly Dictionary<string, (double Value, double Rate, float At)> _clocks = new Dictionary<string, (double, double, float)>();
        int _dug, _ridden;
        string _armed;      // what fires the guns of the ride, as it was told last
        string _gauge;      // and its dashboard, and the step at which that was told
        long _gauged;

        readonly List<HostedState.Thing> _now = new List<HostedState.Thing>();
        readonly HostedMotion _motion = new HostedMotion();
        readonly List<string> _puts = new List<string>(), _changes = new List<string>(), _events = new List<string>();
        readonly Stack<int> _open = new Stack<int>();

        string _request;            // whose line is being played, and which of its lines
        int _line;
        Statement _ready;
        bool _private;

        public long Generation { get; private set; } = 1;
        public long Revision { get; private set; }
        /// <summary>The clock of the world: steps really taken.</summary>
        public long Tick { get; private set; }
        public bool Stands => _replacing == null && !_world.Terrain.Generating;
        /// <summary>It goes on in this frame.</summary>
        public bool Goes => _goes;

        /// <summary>That world is this Mac's from now on, and stands until somebody lets it go on. `ledger` is what builds it.</summary>
        public static Authority Of(World world, Ledger ledger)
        {
            var it = world.gameObject.AddComponent<Authority>();
            it._world = world;
            it._ledger = ledger;
            it._history = world.gameObject.AddComponent<Saves>();
            it._history.InMemory(world, ledger);
            it._history.Stepped += _ => it._replaced = true;
            it.Wearer = Proxy.Of(world);
            return it;
        }

        /// <summary>Begins.</summary>
        public void Speaks(IUplink up)
        {
            _up = up;
            (_stepWas, _longestWas, _scaleWas) = (Time.fixedDeltaTime, Time.maximumDeltaTime, Time.timeScale);
            _world.Play.Paced = true;
            _world.Applying += Begins;
            _world.Applied += Ended;
            _world.Once += Happened;
            _world.Sent += Sent;
            _world.Play.Directed += Directs;
            Clock(Pace);
        }

        void Directs(string note) => Directed?.Invoke(note);

        void OnDestroy()
        {
            if (_up == null) return;
            Clock(null);
            _world.Applying -= Begins;
            _world.Applied -= Ended;
            _world.Once -= Happened;
            _world.Sent -= Sent;
            _world.Play.Directed -= Directs;
            _world.Play.Paced = false;
            (Time.fixedDeltaTime, Time.maximumDeltaTime, Time.timeScale) = (_stepWas, _longestWas, _scaleWas);
        }

        // ------------------------------------------------------------------ the steps

        /// <summary>`does` is done in each frame before Unity's clock moves on, so that nothing in the frame has moved yet if it is not to. Null: nothing is, any more.</summary>
        static void Clock(PlayerLoopSystem.UpdateFunction does)
        {
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                if (loop.subSystemList[i].type != typeof(TimeUpdate)) continue;
                var parts = new List<PlayerLoopSystem>(loop.subSystemList[i].subSystemList);
                parts.RemoveAll(part => part.type == typeof(Authority));
                if (does != null) parts.Insert(0, new PlayerLoopSystem { type = typeof(Authority), updateDelegate = does });
                loop.subSystemList[i].subSystemList = parts.ToArray();
            }
            PlayerLoop.SetPlayerLoop(loop);
        }

        void Pace()
        {
            _up.Tick();
            bool replacing = _replacing != null;
            if (replacing && _loading == null && !_history.Loading && !_world.Terrain.Generating) Replaced();
            bool goes = !replacing && _up.HasLease;
            if (_goes && !goes && !replacing) Look(true);     // what the last steps changed is kept until it is asked for
            // the frame before the first one that goes was none of the world's time
            Time.maximumDeltaTime = _goes ? Longest : Step;
            Time.timeScale = goes ? _world.Play.Rate : 0f;
            Time.fixedDeltaTime = Step * _world.Play.Rate;
            _goes = goes;
            if (goes) Wearer.PutsDownUntracked();
        }

        void FixedUpdate()
        {
            if (!_goes) return;
            Tick++;
            if (_world.Vehicle.Riding) _world.Vehicle.Drive(Time.fixedDeltaTime);
            Rover?.Step(Step);
        }

        void LateUpdate()
        {
            if (!_goes || Tick - _looked < Gather) return;
            Look();
            Move();
        }

        // ------------------------------------------------------------------ what a wish does

        public WorldWishQueue.Applied Play(Statement s, string request, int line)
        {
            if (request != _request)
            {
                EndHistoryTurn();
                _ready = null;
                _private = _landed = _heldByLocks = _blockedClear = false;
                _history.BeginTurn(null);
            }
            (_request, _line) = (request, line);
            _private |= s.Flag("private");
            string said = s.LogLine();
            SessionLog.Write("play", "op", s.Op, "statement", _private ? "(" + said.Length + " letters)" : said);
            bool landed = false;
            if (s.Op == "ready" && !_blockedClear) _ready = s;
            else if (s.IsWorld && !Told(s.Op) && !_blockedClear)
            {
                s.Line = line;
                var left = new List<string>();
                foreach (Statement each in _world.Locks.Within(s, left, out _blockedClear))
                {
                    _history.Mark();
                    landed |= Build(each);
                }
                _landed |= landed;
                if (left.Count > 0)
                {
                    _heldByLocks = true;
                    string names = string.Join(", ", left.ConvertAll(id => id.Replace('_', ' ')));
                    _world.Note(_blockedClear ? "locked: " + names + ". Unlock it before asking for a new world." : "locked, and left as it was: " + names);
                }
                Look();
            }
            return new WorldWishQueue.Applied(landed, _ready != null && _world.Outcomes.Wanting(_ready.StrList("needs")) == null, Generation, Revision, _heldByLocks);
        }

        /// <summary>What is the wearer's to hear, or the service's to see to.</summary>
        internal static bool Told(string op) => op == "say" || op == "saves" || op == "history" || op == "prefs";

        /// <summary>As Conductor.Build does it for a player at this Mac. False: it changed nothing.</summary>
        bool Build(Statement s)
        {
            string id = s.Str("id");
            // (what has an id that is in use takes the place of what had it, even where it finds no room itself)
            bool over = (s.Op == "spawn" || s.Op == "scatter" || s.Op == "give") && _ledger.Has(id);
            bool vain = s.Op == "remove" && !_ledger.Names(id) && _world.Objects.Targets(id).Count == 0 && id != _world.Structures.Id;
            _world.Apply(s);
            _ledger.Record(s);
            return over || !vain && !_world.Outcomes.Idle;
        }

        public void Ends()
        {
            if (_request == null) return;
            _request = null;
            _world.EndTurn();
            EndHistoryTurn(true);
            _puts.Add("{\"c\":\"ends\"}");
            Look();
        }

        void EndHistoryTurn(bool ending = false)
        {
            if (_request == null && !ending) return;
            if (!_landed) _history.Unmark();
            _history.TurnEnded();
        }

        public void Retrace(Statement history, string request)
        {
            string what = history.Str("act") == "redo" ? "redo" : "undo";
            string result = Replace(what, history, request);
            if (result == "no_such") _world.Note(what == "undo" ? _history.NoUndo : _history.NoRedo);
            if (result == "not_tracked") _world.Note("Tracking was lost. Look around and ask again.");
        }

        string Replace(string what, Statement history = null, string request = null)
        {
            if (!Wearer.Here) return "not_tracked";
            if (what == "undo" && !_history.CanUndo || what == "redo" && !_history.CanRedo) return "no_such";
            if (_request != null)
            {
                EndHistoryTurn();
                _request = null;
            }
            _replacing = what == "reset" ? "reset" : "history";
            _replaceRequest = request;
            _historyFeet = Wearer.Feet;
            _historyYaw = Wearer.transform.eulerAngles.y;
            _world.RebuildingHosted = true;
            if (what == "reset")
            {
                _world.ResetEverything(0.1f);
                _history.ForgetUndo();
                _replaced = true;
            }
            else if (history != null) _history.Retrace(history);
            else if (what == "undo") _history.Undo();
            else _history.Redo();
            return "done";
        }

        void Replaced()
        {
            string why = _replacing, loadId = _loadId, request = _replaceRequest;
            long loadedTick = _loadedTick;
            _replacing = _loadId = _replaceRequest = null;
            _loadedTick = 0;
            _world.RebuildingHosted = false;
            if (!_replaced) return;
            _replaced = false;
            Generation++;
            Revision = _moved = 0;
            Tick = _looked = why == "load" ? loadedTick : 0;
            _dug = _ridden = 0;
            _armed = null;
            _things.Clear();
            _stood.Clear();
            _hurt.Clear();
            _doors.Clear();
            _unready.Clear();
            _unsure.Clear();
            _joints.Clear();
            _game.Clear();
            _vars.Clear();
            _clocks.Clear();
            _puts.Clear();
            _changes.Clear();
            _events.Clear();
            _actions.Clear();
            if (why == "load") SeedLoadedBaseline();
            if (why == "history") Wearer.Goes(_historyFeet, _historyYaw);
            Wearer.Unposed();
            _up.NewWorld(Generation, why, loadId, request);
        }

        /// <summary>Syncs the diff trackers to the freshly loaded world so revision 1 only reports subsequent changes.</summary>
        void SeedLoadedBaseline()
        {
            _dug = _world.Terrain.Changes.Count;
            _ridden = Wearer.Ride;
            _armed = _world.Vehicle.Guns;
            Ground();
            Scenery();
            Loose(true);
            Rest();
            Presses(true);
            Game();
            _puts.Clear();
            _changes.Clear();
            _events.Clear();
        }

        public BuilderContext Context(BuilderPosition place = default) => new BuilderContext(BuilderContext.State(_world, Wearer, _history, place), _world.Play.Header(), _history.History(), _ledger.Count > 0, _world.Outcomes.Header);

        public BuilderPosition Position() => BuilderContext.Where(_world, Wearer, Generation, Wearer.Ride, Wearer.Repositioned);

        public string Statements() => Saves.ForServer(_ledger.Lines(true));

        public void Posed(in Wearer wearer, long t) { Wearer.Posed(wearer, t); }

        public void Holding(long? left, long? right)
        {
            foreach (Prop p in new List<Prop>(_world.Props.All))
                if (p != null && p.Held && p.Number != (p.Holder.Right ? right : left)) p.Holder.ForceRelease();
            Look();
        }

        // ------------------------------------------------------------------ what has changed

        void Begins(Statement s)
        {
            _open.Push(_puts.Count);
            _puts.Add(null);        // before what it does, though it isn't known until then what it settles
            if (s.Op == "clear") _dug = 0;
        }

        void Ended(Statement s)
        {
            int at = _open.Pop();
            if (s.Op == "terrain") _dug = 0;
            if (s.Op == "speak" || s.Op == "narrate" || s.Op == "sculpt") return;       // that is heard and leaves nothing, or is what is dug
            var fields = new Dictionary<string, object>(s.Fields) { ["op"] = s.Op };
            fields.Remove("private");
            if (s.AutoId != null && !s.Has("id")) fields["_id"] = s.AutoId;
            _puts[at] = MiniJson.Serialize(new Dictionary<string, object>
            {
                ["c"] = "put", ["s"] = fields, ["by"] = s.Turn < 0 || _request == null ? null : new List<object> { _request, (double)_line }
            });
        }

        void Happened(Dictionary<string, object> once) { _events.Add(MiniJson.Serialize(once)); }

        void Sent(Vector3 feet, float yaw)
        {
            Wearer.Goes(feet, yaw);
            _puts.Add(MiniJson.Serialize(new Dictionary<string, object> { ["c"] = "player", ["at"] = HostedState.Numbers(feet.x, feet.y, feet.z), ["yaw"] = float.IsNaN(yaw) ? null : (object)Math.Round(yaw, 2) }));
        }

        void Change(string c, params object[] more)
        {
            var change = new Dictionary<string, object> { ["c"] = c };
            for (int i = 0; i < more.Length; i += 2) change[(string)more[i]] = more[i + 1];
            _changes.Add(MiniJson.Serialize(change));
        }

        /// <summary>
        /// Finds what is not as it was told last, and tells it: as one commit, or as several of the same step if it is too much for one. When the world comes to
        /// `stand`, that is also where everything is that was on its way.
        /// </summary>
        void Look(bool stand = false, long? act = null)
        {
            _looked = Tick;
            Ground();
            Scenery();
            Loose(stand);
            Ride();
            Rest();
            Presses(_puts.Count > 0);
            Game();
            _puts.RemoveAll(put => put == null);
            _puts.AddRange(_changes);
            _changes.Clear();
            var changes = new StringBuilder();
            var events = new StringBuilder();
            int bytes = 0;
            void Add(List<string> all, StringBuilder to)
            {
                foreach (string each in all)
                {
                    int more = Encoding.UTF8.GetByteCount(each) + 1;
                    if (bytes > 0 && bytes + more > Room) Commit();
                    if (to.Length > 0) to.Append(',');
                    to.Append(each);
                    bytes += more;
                }
                all.Clear();
            }
            void Commit(long? action = null)
            {
                Revision++;
                _up.Commit(Revision, "{\"k\":\"commit\",\"g\":" + Generation + ",\"prev\":" + (Revision - 1) + ",\"rev\":" + Revision + ",\"tick\":" + Tick + ",\"acts\":[" + action + "],\"changes\":[" + changes + "],\"events\":[" + events + "]}");
                changes.Clear();
                events.Clear();
                bytes = 0;
            }
            Add(_puts, changes);
            Add(_events, events);
            if (bytes > 0 || act.HasValue) Commit(act);
        }

        /// <summary>What the wearer rides, as the headset is told of it.</summary>
        Dictionary<string, object> Rides()
        {
            Vector3 seat = -_world.Vehicle.BodyRest;
            DriveModel drive = _world.Vehicle.Model;
            return new Dictionary<string, object>
            {
                ["i"] = (double)Wearer.Ride, ["seat"] = HostedState.Numbers(seat.x, seat.y, seat.z), ["guns"] = _world.Vehicle.Guns,
                ["drive"] = drive?.Kind ?? "simple", ["flies"] = drive != null && drive.Flies, ["rails"] = _world.Vehicle.OnRails, ["gauge"] = _world.Play.Gauge
            };
        }

        void Ride()
        {
            int riding = Wearer.Ride;
            if (riding == 0 && _ridden == 0) return;        // (who gets off is put on their feet, and who rode nothing stays where they are)
            string armed = _world.Vehicle.Guns, gauge = riding != 0 ? _world.Play.Gauge : "";
            // (the dashboard changes all the time: twice a second is enough for that)
            if (riding == _ridden && armed == _armed && (gauge == _gauge || Tick - _gauged < 45)) return;
            (_ridden, _armed, _gauge, _gauged) = (riding, armed, gauge, Tick);
            if (riding != 0) _changes.Add(MiniJson.Serialize(new Dictionary<string, object>(Rides()) { ["c"] = "ride" }));
            else
            {
                Change("ride", "i", null, "seat", null);
                Vector3 feet = Wearer.Feet;
                float yaw = Wearer.transform.eulerAngles.y;
                Wearer.Goes(feet, yaw);
                Change("player", "at", HostedState.Numbers(feet.x, feet.y, feet.z), "yaw", Math.Round(yaw, 2));
            }
        }

        void Ground()
        {
            List<float[]> all = _world.Terrain.Changes;
            if (all.Count > _dug)
            {
                var edits = new List<object>();
                for (int i = _dug; i < all.Count; i++) edits.Add(HostedState.Numbers(all[i]));
                Change("ground", "edits", edits);
            }
            _dug = Math.Max(_dug, all.Count);
        }

        void Scenery()
        {
            var gone = new List<object>();
            foreach (Standing known in _stood.Values) known.Here = false;
            foreach (Group g in _world.Objects.Groups)
            {
                if (HostedState.Covers(g)) continue;
                if (!_stood.TryGetValue(g.Id, out Standing known) || known.Of != g)
                {
                    if (known != null) foreach (int i in known.Items.Keys) gone.Add((double)i);
                    // (one in which nothing stands begins as what made it says)
                    _stood[g.Id] = known = new Standing { Of = g, Tint = g.Tint, Scale = g.Scale, Motion = g.Motion };
                }
                known.Here = true;
                bool looks = known.Tint != g.Tint || known.Scale != g.Scale || known.Motion != g.Motion;
                (known.Tint, known.Scale, known.Motion) = (g.Tint, g.Scale, g.Motion);
                if (known.Changes == g.Changes) { if (looks) Row(g, 0, new List<object>()); continue; }
                known.Changes = g.Changes;
                var left = new HashSet<int>(known.Items.Keys);
                var rows = new List<object>();
                int first = 0;
                foreach (Placement p in g.Items)
                {
                    left.Remove(p.Number);
                    if (known.Items.TryGetValue(p.Number, out Placement was) && Same(was, p)) continue;
                    known.Items[p.Number] = p;
                    if (rows.Count == Stood || rows.Count > 0 && p.Number != first + rows.Count) { Row(g, first, rows); looks = false; rows = new List<object>(); }
                    if (rows.Count == 0) first = p.Number;
                    rows.Add(HostedState.Row(p));
                }
                if (rows.Count > 0 || looks) Row(g, first, rows);
                foreach (int i in left) { known.Items.Remove(i); gone.Add((double)i); }
            }
            foreach (string id in new List<string>(_stood.Keys))
            {
                if (_stood[id].Here) continue;
                foreach (int i in _stood[id].Items.Keys) gone.Add((double)i);
                _stood.Remove(id);
            }
            if (gone.Count > 0) _changes.Insert(0, MiniJson.Serialize(new Dictionary<string, object> { ["c"] = "gone", ["list"] = gone }));
        }

        static bool Same(in Placement a, in Placement b) => a.Position == b.Position && a.Scale == b.Scale && a.Rotation == b.Rotation;

        void Row(Group g, int first, List<object> rows)
        {
            Dictionary<string, object> change = Run(g, first, rows);
            change["c"] = "scenery";
            _changes.Add(MiniJson.Serialize(change));
        }

        /// <summary>A run of what stands, with what all of its group have in common.</summary>
        static Dictionary<string, object> Run(Group g, int first, List<object> rows)
        {
            var change = new Dictionary<string, object> { ["of"] = g.Id, ["asset"] = g.Asset, ["first"] = (double)first, ["list"] = rows };
            if (g.Tint != Color.white) change["tint"] = HostedState.Hex(g.Tint);
            if (g.Scale != 1f) change["scale"] = Math.Round(g.Scale, 3);
            if (g.Motion != Vector4.zero) change["motion"] = HostedState.Numbers(g.Motion.x, g.Motion.y, g.Motion.z, g.Motion.w);
            return change;
        }

        void Loose(bool stand)
        {
            HostedState.Things(_world, _now);
            foreach (Known known in _things.Values) known.Here = false;
            var made = new List<object>();
            foreach (HostedState.Thing now in _now)
            {
                if (!_things.TryGetValue(now.I, out Known known))
                {
                    _things[now.I] = new Known { Told = now, At = now.At, Q = now.Q, Here = true };
                    if (made.Count == Many) { Change("made", "list", made); made = new List<object>(); }
                    made.Add(now.Row());
                    continue;
                }
                known.Here = true;
                bool moves = (now.At - known.At).sqrMagnitude > 0.0005f * 0.0005f || Quaternion.Angle(now.Q, known.Q) > 0.05f;
                known.Quiet = moves || now.Held != null ? 0 : Math.Min(known.Quiet + 1, Still);
                (known.At, known.Q) = (now.At, now.Q);
                Set(known, now, stand);
            }
            if (made.Count > 0) Change("made", "list", made);
            var gone = new List<object>();
            foreach (int i in new List<int>(_things.Keys)) if (!_things[i].Here) { _things.Remove(i); gone.Add((double)i); }
            if (gone.Count > 0) Change("gone", "list", gone);
        }

        /// <summary>What of a thing is not as it was told. Where it is only when it has come to rest there, or been let go of: until then that is motion.</summary>
        void Set(Known known, in HostedState.Thing now, bool stand)
        {
            ref HostedState.Thing told = ref known.Told;
            var set = new Dictionary<string, object> { ["c"] = "set", ["i"] = (double)now.I };
            bool let = told.Held != null && now.Held == null;
            if (let || (known.Quiet == Still || stand && now.Held == null) && ((now.At - told.At).sqrMagnitude > 0.003f * 0.003f || Quaternion.Angle(now.Q, told.Q) > 0.3f))
            {
                set["at"] = HostedState.Numbers(now.At.x, now.At.y, now.At.z);
                set["q"] = HostedState.Turn(now.Q);
                set["v"] = let ? HostedState.Numbers(now.V.x, now.V.y, now.V.z) : null;
                (told.At, told.Q) = (now.At, now.Q);
            }
            if (told.Held != now.Held) set["held"] = told.Held = now.Held;
            if ((told.Size - now.Size).sqrMagnitude > 1e-6f) { told.Size = now.Size; set["size"] = HostedState.Numbers(now.Size.x, now.Size.y, now.Size.z); }
            if (told.Tint != now.Tint) { told.Tint = now.Tint; set["tint"] = HostedState.Hex(now.Tint); }
            if (told.Flags != now.Flags) { told.Flags = now.Flags; set["flags"] = (double)now.Flags; }
            // (whether it walks or strikes is seen in the motion as long as it does)
            if (told.Does != now.Does && (now.Does > 2 || told.Does > 2 || known.Quiet == Still)) { told.Does = now.Does; set["does"] = (double)now.Does; }
            if (told.Hp != now.Hp || told.Max != now.Max) { (told.Hp, told.Max) = (now.Hp, now.Max); set["hp"] = now.Max > 0f ? HostedState.Numbers(now.Hp, now.Max) : null; }
            if (told.Role != now.Role) set["role"] = told.Role = now.Role;
            if (told.Of != now.Of) set["of"] = told.Of = now.Of;
            if (told.Asset != now.Asset) set["asset"] = told.Asset = now.Asset;
            if (set.Count > 2) _changes.Add(MiniJson.Serialize(set));
        }

        /// <summary>Doors, joints, and what is hurt of the scenery.</summary>
        void Rest()
        {
            HostedState.Hurt(_world, _hurtNow);
            foreach (var each in _hurtNow)
            {
                if (_hurt.TryGetValue(each.Key, out var was) && was == each.Value) continue;
                _hurt[each.Key] = each.Value;
                Change("set", "i", (double)each.Key, "hp", HostedState.Numbers(each.Value.Hp, each.Value.Max));
            }
            foreach (int i in new List<int>(_hurt.Keys))
            {
                if (_hurtNow.ContainsKey(i)) continue;
                float most = _hurt[i].Max;
                _hurt.Remove(i);
                foreach (Standing known in _stood.Values) if (known.Items.ContainsKey(i)) { Change("set", "i", (double)i, "hp", HostedState.Numbers(most, most)); break; }
            }

            Dictionary<string, (bool Open, bool Locked)> doors = HostedState.Doors(_world);
            foreach (var door in doors) if (!_doors.TryGetValue(door.Key, out var was) || was != door.Value) Change("door", "id", door.Key, "open", door.Value.Open, "locked", door.Value.Locked);
            foreach (string id in _doors.Keys) if (!doors.ContainsKey(id)) Change("door", "id", id, "open", false, "locked", false);
            _doors = doors;

            Dictionary<string, object> joints = _world.Joints.Holds();
            foreach (var joint in joints)
            {
                string holds = Words(joint.Value);
                if (_joints.TryGetValue(joint.Key, out string was) && was == holds) continue;
                _joints[joint.Key] = holds;
                Change("joint", "id", joint.Key, "holds", joint.Value);
            }
            foreach (string id in new List<string>(_joints.Keys)) if (!joints.ContainsKey(id)) { _joints.Remove(id); Change("joint", "id", id, "holds", new List<object>()); }
        }

        /// <summary>
        /// Which switches would not work now. The headset says so before one is pressed. Another word for one is told when it has been so for a moment: a condition near its
        /// limit (how far, how fast, the time) can change many times in a second, and each would be a commit. What a press comes to is asked when it is pressed.
        /// </summary>
        /// <param name="now">Something new is told anyway, and this with it.</param>
        void Presses(bool now)
        {
            _world.Rules.Unready(_unreadyNow);
            Dictionary<string, object> changed = null;
            void Say(string id, string code)
            {
                if ((_unready.TryGetValue(id, out string told) ? told : null) == code) { _unsure.Remove(id); return; }
                if (!_unsure.TryGetValue(id, out var was) || was.Code != code) _unsure[id] = was = (code, Tick);
                if (now || Tick - was.Since >= Sure) (changed ??= new Dictionary<string, object>())[id] = code;
            }
            _asked.Clear();
            _asked.UnionWith(_unreadyNow.Keys);
            _asked.UnionWith(_unready.Keys);
            _asked.UnionWith(_unsure.Keys);
            foreach (string id in _asked) Say(id, _unreadyNow.TryGetValue(id, out string code) ? code : null);
            if (changed == null) return;
            foreach (var each in changed)
            {
                _unsure.Remove(each.Key);
                if (each.Value is string code) _unready[each.Key] = code; else _unready.Remove(each.Key);
            }
            Change("press", "rules", changed);
        }
        const int Sure = 18;
        readonly Dictionary<string, string> _unready = new Dictionary<string, string>(), _unreadyNow = new Dictionary<string, string>();
        readonly Dictionary<string, (string Code, long Since)> _unsure = new Dictionary<string, (string, long)>();
        readonly HashSet<string> _asked = new HashSet<string>();

        static string Words(object value) => MiniJson.Serialize(new Dictionary<string, object> { ["v"] = value });

        /// <summary>
        /// The game. What goes by itself, a clock or the time a stage has lasted, is told when it doesn't stand where it would have got to by itself: the headset
        /// goes on counting as well.
        /// </summary>
        void Game()
        {
            var changed = new Dictionary<string, object>();
            Dictionary<string, object> now = _world.Play.Progress();
            var vars = (Dictionary<string, object>)now["vars"];
            now.Remove("vars");
            if (!_world.Sky.IsDark) now["hour"] = (double)_world.Sky.Hour;
            var counts = new Dictionary<string, object>();
            foreach (var each in vars) if (Differs("var " + each.Key, each.Value, _world.Play.RateOf(each.Key), _vars)) counts[each.Key] = each.Value;
            foreach (string name in Left(_vars, vars, "var ")) counts[name] = null;
            if (counts.Count > 0) changed["vars"] = counts;
            foreach (var each in now)
            {
                double rate = each.Key == "elapsed" ? 1.0 : each.Key == "down" ? -1.0 : each.Key == "hour" && _world.Sky.DayLength > 0f ? 24.0 / _world.Sky.DayLength : 0.0;
                if (Differs(each.Key, each.Value, rate, _game)) changed[each.Key] = each.Value;
            }
            foreach (string name in Left(_game, now, "")) changed[name] = null;
            if (changed.Count == 0) return;
            changed["c"] = "game";
            _changes.Add(MiniJson.Serialize(changed));
        }

        /// <summary>The names of what was told and isn't there any more.</summary>
        List<string> Left(Dictionary<string, string> told, Dictionary<string, object> now, string kind)
        {
            var left = new List<string>();
            foreach (string name in told.Keys) if (!now.ContainsKey(name.Substring(kind.Length))) left.Add(name);
            foreach (string name in left) { told.Remove(name); _clocks.Remove(name); }
            return left.ConvertAll(name => name.Substring(kind.Length));
        }

        bool Differs(string name, object value, double rate, Dictionary<string, string> told)
        {
            string words = Words(value);
            if (told.TryGetValue(name, out string last) && last == words) return false;     // (a clock at the end of its range as well)
            if (rate != 0.0 && value is double v)
            {
                if (last != null && _clocks.TryGetValue(name, out var was) && was.Rate == rate)
                {
                    double off = Math.Abs(v - was.Value - rate * (Time.time - was.At));
                    if (name == "hour") off = Math.Min(off % 24.0, 24.0 - off % 24.0);
                    if (off <= Math.Abs(rate) * 0.02 + 1e-4) return false;
                }
                _clocks[name] = (v, rate, Time.time);
            }
            else _clocks.Remove(name);
            told[name] = words;
            return true;
        }

        // ------------------------------------------------------------------ what moves

        void Move()
        {
            int count = 0;
            if (Rover != null) _motion.Things[count++] = Rover.Moves();
            foreach (HostedState.Thing now in _now)
            {
                if (count == 511) break;        // as many as one message holds
                if (now.Held != null || _things[now.I].Quiet == Still) continue;
                if (count == _motion.Things.Length) Array.Resize(ref _motion.Things, 511);
                _motion.Things[count++] = new HostedMotion.Thing { I = now.I, At = now.At, Turn = now.Q, Speed = now.V, Does = now.Does };
            }
            if ((count == 0 || count == 1 && Rover != null && !Rover.Flies && Rover.Speed == 0f) && Tick - _moved < Beat) return;
            _moved = Tick;
            (_motion.G, _motion.Tick, _motion.Rev, _motion.Rate, _motion.Count) = (Generation, Tick, Revision, _world.Play.Rate, count);
            _up.Moves(_motion);
        }

        // ------------------------------------------------------------------ all of it

        public byte[] Snapshot()
        {
            Look();
            var lines = new List<string>(_ledger.Lines());
            void Line(string kind, Dictionary<string, object> fields)
            {
                fields["op"] = "state";
                fields["k"] = kind;
                lines.Add(MiniJson.Serialize(fields));
            }
            // what a rule or a stage made is in no line of the ledger, nor what it put in the place of something that is
            var things = new HashSet<string>(_ledger.Things());
            Dictionary<string, int> index = _ledger.Index();
            var told = new HashSet<string>();
            void Source(string id, Statement source)
            {
                if (source == null || !told.Add(id) || things.Contains(id) && _ledger.Makes(id, source, index)) return;
                Line("thing", new Dictionary<string, object> { ["id"] = id, ["src"] = new Dictionary<string, object>(source.Fields) { ["op"] = source.Op } });
            }
            foreach (Group g in _world.Objects.Groups) if (!HostedState.Covers(g)) Source(g.Id, g.Source);
            foreach (HostedState.Thing thing in _now) if (thing.Of != null) Source(thing.Of, _world.Play.Source(thing.Of));

            Dictionary<string, object> game = _world.Play.Progress();
            foreach (var pair in _world.Rules.History()) game[pair.Key] = pair.Value;
            if (!_world.Sky.IsDark) game["hour"] = (double)_world.Sky.Hour;
            Line("game", game);
            if (Wearer.Known)
            {
                Vector3 feet = Wearer.Feet;
                var player = new Dictionary<string, object> { ["at"] = HostedState.Numbers(feet.x, feet.y, feet.z), ["yaw"] = Math.Round(Wearer.transform.eulerAngles.y, 2) };
                if (Wearer.Put) player["put"] = true;
                Line("player", player);
            }
            if (Wearer.Ride != 0) Line("ride", Rides());
            Line("joints", new Dictionary<string, object> { ["holds"] = _world.Joints.Holds() });
            var open = new List<object>();
            var locked = new List<object>();
            _world.Structures.LeftDoors(open, locked);
            Line("doors", new Dictionary<string, object> { ["open"] = open, ["locked"] = locked });
            if (_unready.Count > 0)
            {
                var rules = new Dictionary<string, object>();
                foreach (var each in _unready) rules[each.Key] = each.Value;
                Line("press", new Dictionary<string, object> { ["rules"] = rules });
            }
            List<float[]> dug = _world.Terrain.Changes;
            if (dug.Count > 0) Line("ground", new Dictionary<string, object> { ["edits"] = dug.ConvertAll(edit => (object)HostedState.Numbers(edit)) });
            foreach (Group g in _world.Objects.Groups)
            {
                if (HostedState.Covers(g)) continue;
                var rows = new List<object>();
                int first = 0;
                foreach (Placement p in g.Items)
                {
                    if (rows.Count == Stood || rows.Count > 0 && p.Number != first + rows.Count) { Line("scenery", Run(g, first, rows)); rows = new List<object>(); }
                    if (rows.Count == 0) first = p.Number;
                    rows.Add(HostedState.Row(p));
                }
                if (rows.Count > 0 || g.Extras.Count > 0) Line("scenery", Run(g, first, rows));
            }
            var hurt = new List<object>();
            foreach (var each in _hurt)
            {
                List<object> one = HostedState.Numbers(0f, each.Value.Hp, each.Value.Max);
                one[0] = (double)each.Key;      // (as a float it might be another one)
                hurt.Add(one);
            }
            if (hurt.Count > 0) Line("hurt", new Dictionary<string, object> { ["list"] = hurt });
            List<object> later = _world.Rules.Waiting(s =>
            {
                var who = new Dictionary<string, object> { ["group"] = s.Group, ["asset"] = s.Asset, ["at"] = HostedState.Numbers(s.Position.x, s.Position.y, s.Position.z) };
                if (s.Routine) who["routine"] = true;
                if (s.Player) who["player"] = true;
                else if (s.Prop != null) who["num"] = (double)s.Prop.Number;
                else if (s.Creature != null) who["num"] = (double)s.Creature.Number;
                else if (s.Item > 0) who["num"] = (double)s.Item;
                else if (s.Object != null || _world.Rules.Gone(s)) who["gone"] = true;
                return who;
            });
            if (later.Count > 0) Line("later", new Dictionary<string, object> { ["list"] = later });
            for (int from = 0; from < _now.Count; from += Many) Line("now", new Dictionary<string, object> { ["list"] = _now.GetRange(from, Math.Min(Many, _now.Count - from)).ConvertAll(thing => (object)thing.Row()) });
            TextAsset catalog = Resources.Load<TextAsset>("CatalogVersion");
            lines.Insert(0, MiniJson.Serialize(new Dictionary<string, object>
            {
                ["op"] = "snapshot", ["v"] = 1.0, ["g"] = (double)Generation, ["rev"] = (double)Revision, ["tick"] = (double)Tick,
                ["catalog"] = catalog != null ? catalog.text.Trim() : "", ["language"] = (double)Statement.Language, ["lines"] = (double)lines.Count
            }));
            return Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n");
        }
    }
}
