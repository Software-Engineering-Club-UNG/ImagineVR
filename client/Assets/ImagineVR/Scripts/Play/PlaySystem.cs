using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ImagineVR
{
    /// <summary>
    /// What makes a place a game: counters (`var`), the line that says what to do, stages,
    /// places that trigger (`zone`), the user's own health, and what has fallen over or come to rest.
    /// None of it knows any game by name. Bowling is a slippery lane, heavy pins, a zone behind
    /// them and a rule about what is still standing; this class only keeps the numbers.
    ///
    /// It is also what expressions ask (`IExprHost`), and what the headset tells the server of
    /// the game each turn (`Header`, sent as X-Play-State).
    /// </summary>
    public sealed partial class PlaySystem : IExprHost
    {
        sealed class VarDef { public string Label, As; public double Rate, Min = double.MinValue, Max = double.MaxValue; }

        sealed class StageDef
        {
            public string Id, Goal, At, Next, Fail;
            public float Timeout;
            public Pose Frame;
            public List<Dictionary<string, object>> Enter;
        }

        sealed class Track { public bool Tipped, Moved, Propped; public float Still; public Vector3 Up; }

        readonly World _world;
        readonly Dictionary<string, object> _vars = new Dictionary<string, object>();
        readonly Dictionary<string, VarDef> _defs = new Dictionary<string, VarDef>();
        readonly List<string> _order = new List<string>();
        readonly Dictionary<string, StageDef> _stages = new Dictionary<string, StageDef>();
        readonly Dictionary<string, Statement> _sources = new Dictionary<string, Statement>();
        readonly Dictionary<Prop, Track> _tracks = new Dictionary<Prop, Track>();
        readonly HashSet<string> _hittable = new HashSet<string>();
        readonly Zones _zones;
        bool _goal;         // what the line says to do is a stage's goal, and nothing else has been said since
        /// <summary>How long whoever has fallen lies there, if no rule brings them back.</summary>
        const float Fallen = 2.5f;
        float _stageStarted, _deadUntil = -1f, _slow, _baseFixed = 1f / 90f;
        int _frame, _deaths;

        /// <summary>The headset's own view of the game, drawn in front of the user. Null in tests and without a rig.</summary>
        public Hud Hud;
        /// <summary>Asks the director what happens next in a story: the text of a `direct` note. Wired to the server by the app.</summary>
        public event Action<string> Directed;
        /// <summary>A character (`id`, null for the narrator) says a line: (id, text, voice). Wired to speech by the app.</summary>
        public event Action<string, string, string> Spoke;
        /// <summary>The line `Spoke` is raised for is only called out in passing (Chatter), and is no part of a story.</summary>
        public bool InPassing { get; private set; }

        public string Stage { get; private set; }
        /// <summary>The dashboard of what they drive or fly, set by the Vehicle a few times a second. Empty on foot.</summary>
        public string Gauge
        {
            get => _gauge;
            set { if (value != _gauge) { _gauge = value ?? ""; if (Hud != null) Hud.Changed(); } }
        }
        string _gauge = "";
        public string Objective { get; private set; } = "";
        /// <summary>The name of the thing or the zone that the objective is about, or null (#262). Where that is, `Goal` looks for.</summary>
        public string Mark { get; private set; }
        public Goal Goal { get; }
        public float PlayerHealth { get; private set; }
        public float PlayerMax { get; private set; }
        /// <summary>Where the fallen wake: where their feet go.</summary>
        public Vector3 Checkpoint
        {
            get => _checkpoint;
            set { _checkpoint = value; _asEyes = false; }
        }
        Vector3 _checkpoint;
        bool _asEyes;       // it is from a save made before a checkpoint said where the feet are: its height may be their eyes', or heed no ground

        /// <summary>The checkpoint as a place to stand. One from an old save is what is under it there, looked for only now that the place is all back.</summary>
        Vector3 WakingPlace()
        {
            Vector3 at = Checkpoint;
            if (_asEyes && _world.Vehicle != null) at.y = _world.Vehicle.Landing(at);
            return at;
        }
        /// <summary>Whose side the user is on: `player`, unless a `player` statement gives them a `team`.</summary>
        public string Team { get; private set; } = "player";
        public bool Active => _order.Count > 0 || Stage != null || PlayerMax > 0f || Objective.Length > 0 || _zones.Count > 0;

        public PlaySystem(World world)
        {
            _world = world;
            _zones = new Zones(world, this);
            Goal = new Goal(world, this);
        }

        // ------------------------------------------------------------------ counters

        public object Var(string name)
        {
            switch (name)
            {
                case "time": return (double)(Time.time - _stageStarted);
                case "stage": return Stage ?? "";
                case "health": return (double)PlayerHealth;
            }
            if (_vars.TryGetValue(name, out object v)) return v;
            switch (name)     // readable of the world, unless a counter has the name
            {
                case "hour": return (double)_world.Sky.Hour;
                case "night": return (double)_world.Sky.Current.Night;
                case "wind": return (double)Wind.Strength;
            }
            return 0.0;
        }

        public double Number(string name)
        {
            object v = Var(name);
            return v is double d ? d : 0.0;
        }

        /// <summary>What a counter is called by whoever made it, or null.</summary>
        public string LabelOf(string name) => _defs.TryGetValue(name, out VarDef d) && !string.IsNullOrEmpty(d.Label) ? d.Label : null;
        public bool Labelled(string name) => _defs.TryGetValue(name, out VarDef d) && !string.IsNullOrEmpty(d.Label);

        public void Set(string name, object value)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (value is float f) value = (double)f;
            else if (value is int i) value = (double)i;
            // a sum gone to infinity, or a clock past what can be written as a time, would fault every frame
            if (value is double n) value = double.IsNaN(n) ? 0.0 : Math.Min(Math.Max(n, -1e11), 1e11);
            if (value is double d && _defs.TryGetValue(name, out VarDef def)) value = Math.Min(Math.Max(d, def.Min), def.Max);
            if (!_vars.ContainsKey(name)) _order.Add(name);
            object was = _vars.TryGetValue(name, out object old) ? old : null;
            _vars[name] = value;
            if (!Equals(was, value)) { _world.Rules.Changed(); if (Hud != null) Hud.Changed(); }
        }

        public void Add(string name, double by) => Set(name, Number(name) + by);

        void DefineVar(Statement s)
        {
            string name = s.Str("name");
            if (string.IsNullOrEmpty(name)) return;
            var def = new VarDef
            {
                Label = s.Str("label"), As = s.Str("as", "number"), Rate = s.Num("rate", 0f),
                Min = s.Has("min") ? s.Num("min") : double.MinValue, Max = s.Has("max") && s.Str("as") != "bar" ? s.Num("max") : double.MaxValue,
            };
            if (s.Has("max") && def.As == "bar") def.Max = s.Num("max");
            bool goesOn = s.Flag("keep") && _vars.ContainsKey(name);       // only put right by the server: they may have been counting already
            _defs[name] = def;
            if (goesOn) Set(name, _vars[name]);
            else if (s.Has("text")) Set(name, s.Str("text"));
            else Set(name, (double)s.Num("value", 0f));
            if (def.As == "bar" && !s.Has("max")) def.Max = Math.Max(1.0, Number(name));
        }

        /// <summary>The counters to show, in the order they were made, with their labels and values.</summary>
        public List<(string name, string label, string value, float fill)> Shown()
        {
            var list = new List<(string, string, string, float)>();
            foreach (string name in _order)
            {
                if (!_defs.TryGetValue(name, out VarDef def) || string.IsNullOrEmpty(def.Label)) continue;
                object v = Var(name);
                string text;
                float fill = -1f;
                if (v is string s) text = s;
                else
                {
                    double d = (double)v;
                    if (def.As == "time") text = ClockFace(name);
                    else text = Math.Abs(d - Math.Round(d)) < 0.01 ? ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture) : d.ToString("0.0", CultureInfo.InvariantCulture);
                    if (def.As == "bar" && def.Max > 0 && def.Max < double.MaxValue) fill = Mathf.Clamp01((float)(d / def.Max));
                    else if (def.Max < double.MaxValue && def.Max > 0 && def.As == "number") text += "/" + ((long)def.Max).ToString(CultureInfo.InvariantCulture);
                }
                list.Add((name, def.Label, text, fill));
            }
            return list;
        }

        /// <summary>
        /// The second a clock shows. What is left of a countdown is rounded up, so that it shows 0:00 only when it
        /// has run out; time gone by is rounded down. What is shown and when it is drawn again both go by this.
        /// </summary>
        static long ShownSecond(double seconds, double rate)
        {
            const double Drift = 1e-6;      // a second added up frame by frame may miss being whole by a hair
            return (long)Math.Max(0.0, rate < 0 ? Math.Ceiling(seconds - Drift) : Math.Floor(seconds + Drift));
        }

        /// <summary>A counter that is a clock as it is written, "4:05" or "1:00:00", on the strip and on a board; null for any other.</summary>
        public string ClockFace(string name)
        {
            if (!_defs.TryGetValue(name, out VarDef def) || def.As != "time" || !(Var(name) is double seconds)) return null;
            long s = ShownSecond(seconds, def.Rate);
            // (split once it is rounded, or 59:59.5 left is 60:00)
            return (s < 3600 ? (s / 60).ToString(CultureInfo.InvariantCulture) : (s / 3600).ToString(CultureInfo.InvariantCulture) + ":" + (s / 60 % 60).ToString("00"))
                + ":" + (s % 60).ToString("00");
        }

        /// <summary>What the headset tells the server of the game: "score 3; frame 2; stage wave_2; health 80".</summary>
        public string Header()
        {
            if (!Active) return "";
            var parts = new List<string>();
            foreach (string name in _order)
            {
                object v = _vars[name];
                parts.Add(name + " " + (v is double d ? (Math.Abs(d - Math.Round(d)) < 0.01 ? ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture) : d.ToString("0.#", CultureInfo.InvariantCulture)) : v.ToString()));
                if (parts.Count >= 16) break;
            }
            if (Stage != null) parts.Add("stage " + Stage);
            if (PlayerMax > 0f) parts.Add("health " + Mathf.RoundToInt(PlayerHealth) + "/" + Mathf.RoundToInt(PlayerMax));
            if (Objective.Length > 0) parts.Add("objective " + Objective);
            return string.Join("; ", parts);
        }

        // ------------------------------------------------------------------ statements

        /// <summary>Applies a statement of the third version that belongs to the game rather than to the scenery.</summary>
        public void Apply(Statement s)
        {
            switch (s.Op)
            {
                case "var": DefineVar(s); break;
                case "hud": ApplyHud(s); break;
                case "stage": DefineStage(s); break;
                case "zone": _zones.Define(s); break;
                case "story": if (s.Has("title")) Banner(s.Str("title"), 4f, null); break;
                case "speak": Speak(s.Str("id"), s.Str("text", ""), s.Str("voice"), s.Str("audio")); break;
                case "narrate": Speak(null, s.Str("text", ""), s.Str("voice", "narrator"), s.Str("audio")); break;
            }
        }

        void ApplyHud(Statement s)
        {
            if (s.Flag("hide")) { SetObjective(""); if (Hud != null) Hud.ShowOnly(null); }
            if (s.Has("objective")) SetObjective(s.Str("objective"), Named(s));
            if (s.Has("banner")) Banner(Expr.Fill(s.Str("banner"), this), s.Num("seconds", 2.5f), s.TryColor("color", out Color c) ? c : (Color?)null);
            if (s.Has("show") && Hud != null) Hud.ShowOnly(s.StrList("show"));
            Dictionary<string, object> board = s.Obj("board");
            if (board != null && Hud != null)
            {
                Statement b = Statement.Wrap(board);
                Vector3 at = Statement.InWorld(s.Frame(), b.Vec("at", new Vector3(0f, 2.5f, 8f)));
                at.y += _world.SurfaceHeight(at.x, at.z);
                Quaternion facing = s.Frame().rotation * Quaternion.Euler(0f, b.Num("rot_y", 0f), 0f);
                Hud.Board(b.Str("id", "board"), at, facing, b.Num("size", 1.5f), b.Str("title", ""), b.StrList("show"));
            }
        }

        /// <summary>What an objective says that it is about. (A place that is written as numbers is no name.)</summary>
        static string Named(Statement s) => s.Fields.TryGetValue("at", out object at) && at is string name && name.Length > 0 ? name : null;

        /// <param name="mark">What it is about, if it says so: every objective has its own mark or none.</param>
        public void SetObjective(string text, string mark = null)
        {
            Objective = text ?? "";
            Mark = Objective.Length > 0 ? mark : null;
            _goal = false;
            if (Hud != null) Hud.Changed();
            if (Objective.Length > 0) SessionLog.Write("objective", "text", Objective);
        }

        public void Banner(string text, float seconds, Color? color)
        {
            if (string.IsNullOrEmpty(text)) return;
            SessionLog.Write("banner", "text", text);
            _world.Tell("banner", null, "text", text, "seconds", seconds, "color", color);
            if (Hud != null) Hud.Banner(text, seconds, color);
            else if (!_world.Told) _world.Emit(text);
        }

        public void Finish(bool won, string text, string sound)
        {
            Banner(text, 5f, won ? new Color(1f, 0.85f, 0.3f) : new Color(1f, 0.35f, 0.3f));
            Vector3 at = _world.Player.Eyes + _world.Player.Look * 2f;
            if (!string.IsNullOrEmpty(sound)) Sfx.Play(sound, at, 0.9f);
            if (won) { Fx.Confetti(at + Vector3.up, 140, 3f, 0.07f); Shake(0.4f); }
            Set(won ? "wins" : "losses", Number(won ? "wins" : "losses") + 1);
        }

        // ------------------------------------------------------------------ stages

        void DefineStage(Statement s)
        {
            if (s.Has("go") && !s.Has("id")) { GoStage(s.Str("go")); return; }
            string id = s.Str("id");
            if (string.IsNullOrEmpty(id)) return;
            _stages[id] = new StageDef
            {
                Id = id, Goal = s.Str("goal"), At = Named(s), Next = s.Str("next"), Fail = s.Str("fail"), Timeout = s.Num("timeout", 0f),
                Enter = s.ObjList("enter"), Frame = s.Frame(),
            };
            if (s.Flag("first") || Stage == null) GoStage(id);
        }

        public void GoStage(string go)
        {
            if (string.IsNullOrEmpty(go)) return;
            if (go == "next")
            {
                if (Stage == null || !_stages.TryGetValue(Stage, out StageDef current) || string.IsNullOrEmpty(current.Next)) return;
                go = current.Next;
            }
            if (!_stages.TryGetValue(go, out StageDef stage)) { SessionLog.Write("stage_missing", "id", go); return; }
            Stage = stage.Id;
            _stageStarted = Time.time;
            SessionLog.Write("stage", "id", stage.Id);
            if (!string.IsNullOrEmpty(stage.Goal)) { SetObjective(stage.Goal, stage.At); _goal = true; if (!_world.Restoring) Banner(stage.Goal, 3f, null); }
            if (!_world.Restoring && stage.Enter != null && stage.Enter.Count > 0) _world.Rules.RunActions(stage.Enter, stage.Frame);
            _world.Rules.Fire("stage", new Rules.Subject { Asset = stage.Id, Group = stage.Id, Position = _world.Player.Eyes });
            _world.Rules.Changed();
            if (Hud != null) Hud.Changed();
        }

        /// <summary>
        /// The stage they are in has been taken away, and its goal with it. They are in none until one is gone to
        /// or the next is defined: none of those that are left begins by itself, and what was counted stays.
        /// </summary>
        void LeaveStage()
        {
            SessionLog.Write("stage_removed", "id", Stage);
            Stage = null;
            _stageStarted = Time.time;
            if (_goal) SetObjective("");
            _world.Rules.Changed();
            if (Hud != null) Hud.Changed();
        }

        // ------------------------------------------------------------------ the user

        public void SetPlayer(Statement s)
        {
            if (s.Has("team")) Team = s.Str("team", "player");
            if (s.Has("health"))
            {
                PlayerMax = Mathf.Max(0f, s.Num("health"));
                PlayerHealth = PlayerMax;
                _deadUntil = -1f;
                if (Hud != null) Hud.Changed();
            }
            if (s.TryVec3("at", out Vector3 local))
            {
                Vector3 at = Statement.InWorld(s.Frame(), local);
                at.y += _world.SurfaceHeight(at.x, at.z);
                MovePlayer(at, s.Has("face") ? s.Num("face") + s.Frame().rotation.eulerAngles.y : float.NaN);
            }
        }

        /// <summary>
        /// Takes so much of the user's health, or gives it back when the amount is negative. The fallen feel no
        /// more, but may be brought back, and are then not fetched to the checkpoint. That is for what something
        /// has set off: the healing that comes round by itself (`routine`), a zone's or an `every` rule's, is for
        /// the living, or a place that slowly mends them would have them up at once with next to nothing.
        /// </summary>
        public void HurtPlayer(float amount, Vector3 from, bool routine = false)
        {
            if (PlayerMax <= 0f || amount == 0f || _world.Restoring || !_world.Player.Here || _deadUntil > 0f && (amount > 0f || routine)) return;
            _deadUntil = -1f;
            PlayerHealth = Mathf.Clamp(PlayerHealth - amount, 0f, PlayerMax);
            if (Hud != null) { Hud.Changed(); if (amount > 0f) Hud.Hurt(from); }
            if (amount > 0f) _world.Tell("hurt", from);
            if (amount > 0f) { _world.Pulse(true, 0.8f, 0.12f); _world.Pulse(false, 0.8f, 0.12f); }
            if (amount > 0f) { Sfx.Play("hurt", _world.Player.Eyes, 0.7f); _world.Rules.Fire("hurt", _world.Rules.OfPlayer()); }
            _world.Rules.Changed();
            // (what a `hurt` rule did may have healed them, killed them already, or cleared the place)
            if (PlayerHealth > 0f || _deadUntil > 0f || PlayerMax <= 0f) return;
            // down: a rule may say what happens; if none brings them back, they wake at the last checkpoint
            _deaths++;
            _deadUntil = Time.time + Fallen;
            Fade(2.4f, new Color(0.35f, 0f, 0f));
            _world.Rules.Fire("die", _world.Rules.OfPlayer());
        }

        public void MovePlayer(Vector3 feet, float yaw)
        {
            if (_world.Vehicle == null) { _world.Send(feet, yaw); return; }
            Transform rig = _world.Vehicle.transform;
            _world.Vehicle.PlaceAt(feet, float.IsNaN(yaw) ? rig.eulerAngles.y : yaw);
        }

        /// <summary>Takes from the user what they were given or have in their hands (a key they found, used up in its lock): an asset, or `all`.</summary>
        public void Take(string asset)
        {
            foreach (Prop p in new List<Prop>(_world.Props.All))
                if (p != null && (p.Given || p.Held) && (asset == "all" || Rules.Names(asset, Rules.Of(p)))) _world.Props.Destroy(p);
        }

        // ------------------------------------------------------------------ moments

        public void Fade(float seconds, Color color) { if (Hud != null) Hud.Fade(seconds, color); _world.Tell("fade", null, "seconds", seconds, "color", color); }

        public void Shake(float amount)
        {
            _world.Tell("shake", null, "amount", amount);
            if (_world.Told) return;        // whoever is told of it does this for themselves
            // never a moving camera in a headset: it is felt in both hands instead
            _world.Pulse(true, Mathf.Clamp01(amount), 0.25f);
            _world.Pulse(false, Mathf.Clamp01(amount), 0.25f);
        }

        public void SlowMotion(float scale, float seconds)
        {
            if (_slow <= 0f && !Paced) _baseFixed = Time.fixedDeltaTime;
            _slow = Mathf.Clamp(seconds, 0.2f, 10f);
            Go(Mathf.Clamp(scale, 0.1f, 1f));
        }

        /// <summary>How fast the world goes: 1, or less in slow motion.</summary>
        public float Rate { get; private set; } = 1f;
        /// <summary>Somebody else runs Unity's clock, and goes by `Rate` (Authority.cs).</summary>
        public bool Paced;

        void Go(float rate)
        {
            Rate = rate;
            if (Paced) return;
            Time.timeScale = rate;
            Time.fixedDeltaTime = _baseFixed * rate;
        }

        public void Speak(string id, string text, string voice, string audio = null)
        {
            if (string.IsNullOrEmpty(text)) return;
            SessionLog.Write("speak", "id", id, "text", text);
            _world.Tell("speak", null, "id", id, "text", text, "voice", voice, "audio", audio, "passing", InPassing ? true : (object)null);
            if (Hud != null) Hud.Speech(id, text, Speaker(id));
            Spoke?.Invoke(id, text, string.IsNullOrEmpty(audio) ? voice : "url:" + audio);
        }

        /// <summary>Someone calls something out as the user goes by: heard whenever its voice comes, whatever else is being said.</summary>
        public void CallOut(string id, string text, string voice)
        {
            InPassing = true;
            try { Speak(id, text, voice); }
            finally { InPassing = false; }
        }

        /// <summary>Who is speaking, for a bubble over them and their voice to come from. Null for the narrator, or someone not there.</summary>
        public Transform Speaker(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            Rules.Subject s = _world.Rules.Nearest(id, out bool found);
            return found && s.Object != null ? s.Object.transform : null;
        }

        public void Direct(string note)
        {
            if (string.IsNullOrEmpty(note)) return;
            SessionLog.Write("direct", "note", note);
            Directed?.Invoke(note);
        }

        // ------------------------------------------------------------------ things in the world

        /// <summary>
        /// What a spawn or scatter of the third version says about the things it made, laid on them
        /// once they exist: health, team, how they bounce and slide, a label, a light. Also kept, so
        /// `reset` can stand them back where they began.
        /// </summary>
        public void AfterSpawn(Statement s)
        {
            string id = s.Str("id");
            if (string.IsNullOrEmpty(id) || id.StartsWith(ImagineVR.World.Cover, StringComparison.Ordinal)) return;
            if (!id.StartsWith("rule_spawn", StringComparison.Ordinal)) _sources[id] = s;
            ThingSettings.Apply(_world, s, id, _hittable.Contains(id) || HittableByRule(id));
        }

        /// <summary>The spawn or scatter that made a thing, where it is remembered.</summary>
        public Statement Source(string id) => id != null && _sources.TryGetValue(id, out Statement s) ? s : null;

        /// <summary>Something that no spawn or scatter made has this id now: a `reset` does not bring back what had it before.</summary>
        public void Outdate(string id) => _sources.Remove(id);

        /// <summary>Lays on a thing what has been changed about it since.</summary>
        public void Redress(string id, Statement changes) => ThingSettings.Apply(_world, changes, id, _hittable.Contains(id) || HittableByRule(id));

        /// <summary>What a spawn said of its things, laid on them again: scenery a joint made loose.</summary>
        public void Dress(string id)
        {
            if (_sources.TryGetValue(id, out Statement s)) ThingSettings.Apply(_world, s, id, _hittable.Contains(id) || HittableByRule(id));
        }

        bool HittableByRule(string id)
        {
            var probe = new Rules.Subject { Group = id };
            foreach (string target in _hittable) if (Rules.Names(target, probe)) return true;
            return false;
        }

        /// <summary>Plain scenery a rule is about can be hit, pressed and counted: it is given a body that says what it is.</summary>
        public void MakeHittable(string target)
        {
            if (string.IsNullOrEmpty(target) || target == "any" || target == "player") return;
            _hittable.Add(target);
            foreach (Group g in _world.Objects.Groups)
                if (Rules.Names(target, new Rules.Subject { Group = g.Id, Asset = g.Asset })) ThingSettings.Hittables(_world, g);
        }

        /// <summary>Stands a group (or every group an id is the root of) back where it began, remaking whatever was lost.</summary>
        public void Reset(string target)
        {
            if (string.IsNullOrEmpty(target)) return;
            var ids = new List<string>();
            var probe = new Rules.Subject();
            foreach (string id in _sources.Keys) { probe.Group = id; probe.Asset = _sources[id].Str("asset"); if (id == target || Rules.Names(target, probe) && id.StartsWith(target, StringComparison.Ordinal)) ids.Add(id); }
            _world.Joints.Ends(target, ids);
            ids.RemoveAll(id => !_sources.ContainsKey(id));
            foreach (string id in ids)
            {
                Statement source = _sources[id];
                _world.Props.Remove(id);
                _world.Objects.Remove(id, 0.15f);
                _world.ApplyAgain(Statement.Wrap(new Dictionary<string, object>(source.Fields)).WithOp(source.Op));
            }
            _world.Joints.Reset(target, ids);
            if (ids.Count > 0) SessionLog.Write("reset", "target", target, "groups", ids.Count);
        }

        public Zones Zones => _zones;
        public bool ZoneCentre(string id, out Vector3 at) => _zones.Centre(id, out at);

        /// <summary>`remove` of a zone, a stage, or a counter.</summary>
        public void Remove(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            _zones.Remove(id);
            if (_stages.Remove(id) && id == Stage) LeaveStage();
            _sources.Remove(id);
            if (_vars.Remove(id)) { _defs.Remove(id); _order.Remove(id); if (Hud != null) Hud.Changed(); }
        }

        // ------------------------------------------------------------------ the world, as expressions ask it

        /// <summary>Set when what is asked here is about the user, whether or not they are here to be asked about.</summary>
        public bool AskedOfPlayer;
        /// <summary>Something about the user is wanted. False with nobody here.</summary>
        internal bool AskOfPlayer() { AskedOfPlayer = true; return _world.Player.Here; }

        public double World(string function, IReadOnlyList<string> args)
        {
            string a = args.Count > 0 ? args[0] : null;
            switch (function)
            {
                case "count": return CountOf(a, false, false, false);
                case "alive": return CountOf(a, true, false, false);
                case "standing": return CountOf(a, false, true, false);
                case "tipped": return CountOf(a, false, false, true);
                case "moving": return Moving(a);
                case "dist":
                {
                    if (!PositionOf(a, out Vector3 p) || !PositionOf(args.Count > 1 ? args[1] : "player", out Vector3 q)) return 9999;
                    return Vector3.Distance(p, q);
                }
                case "inside": return _zones.Inside(a, args.Count > 1 ? args[1] : "player") ? 1 : 0;
                case "holding":
                {
                    Rig rig = _world.Rig;
                    if (!AskOfPlayer() || rig == null) return 0;
                    foreach (Grabber g in new[] { rig.LeftGrabber, rig.RightGrabber })
                        if (g != null && g.Held != null && (a == null || Rules.Names(a, Rules.Of(g.Held)))) return 1;
                    return 0;
                }
                case "riding":
                    return AskOfPlayer() && _world.Vehicle != null && _world.Vehicle.Riding && (a == null || Rules.Names(a, new Rules.Subject { Asset = _world.Vehicle.Asset, Group = _world.Vehicle.Asset })) ? 1 : 0;
                case "speed":
                    if (a == null || a == "player") return AskOfPlayer() && _world.Vehicle != null ? _world.Vehicle.Speed : 0;
                    return SpeedOf(a);
                case "height":
                {
                    Vector3 p;
                    if (a == null || a == "player")
                    {
                        if (!AskOfPlayer() || _world.Vehicle == null) return 0;
                        p = _world.Vehicle.transform.position;
                    }
                    else if (!PositionOf(a, out p)) return 0;
                    float ground = _world.SurfaceHeight(p.x, p.z), water = _world.Terrain.WaterY;
                    if (!float.IsNaN(water) && water > ground) ground = water;
                    return p.y - ground;
                }
                case "health":
                    if (a == null || a == "player") return PlayerHealth;
                    Rules.Subject s = _world.Rules.Nearest(a, out bool found);
                    Health h = found && s.Object != null ? s.Object.GetComponent<Health>() : null;
                    return h != null ? h.Hp : found ? 1 : 0;
            }
            return 0;
        }

        double CountOf(string name, bool alive, bool standing, bool tipped)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            int n = 0;
            if (!standing && !tipped)
                foreach (Creature c in Creature.All)
                    if (c != null && Rules.Names(name, Rules.Of(c)) && (!alive || (c.Up && !Health.IsDead(c.gameObject)))) n++;
            foreach (Prop p in _world.Props.All)
            {
                if (p == null || p.GroupId == "shot" || !Rules.Names(name, Rules.Of(p))) continue;
                if (alive) { if (p.GetComponent<Health>() != null && !Health.IsDead(p.gameObject)) n++; continue; }
                bool down = IsTipped(p);
                if (standing && down || tipped && !down) continue;
                n++;
            }
            if (alive)
            {
                foreach (Hittable h in Hittable.All)
                    if (h != null && Rules.Names(name, Rules.Of(h)) && h.GetComponent<Health>() != null && !Health.IsDead(h.gameObject)) n++;
            }
            else if (!standing && !tipped)
                // scenery: what stands there and what travels. Whatever is beside those (their bodies, labels, lights,
                // turning pieces) is part of one of them, and living things are counted above.
                foreach (Group g in _world.Objects.Groups)
                {
                    if (!Rules.Names(name, new Rules.Subject { Group = g.Id, Asset = g.Asset })) continue;
                    n += g.Items.Count;
                    foreach (GameObject extra in g.Extras)
                        if (extra != null && extra.TryGetComponent(out Mover _)) n++;
                }
            return n;
        }

        double Moving(string name)
        {
            int n = 0;
            foreach (Prop p in _world.Props.All)
                if (p != null && p.Body != null && p.GroupId != "shot" && Rules.Names(name, Rules.Of(p)) && p.Body.linearVelocity.magnitude > 0.3f) n++;
            return n;
        }

        double SpeedOf(string name)
        {
            foreach (Prop p in _world.Props.All)
                if (p != null && p.Body != null && Rules.Names(name, Rules.Of(p))) return p.Body.linearVelocity.magnitude;
            return 0;
        }

        bool PositionOf(string name, out Vector3 at)
        {
            at = default;
            if (string.IsNullOrEmpty(name)) return false;
            if (name == "player") { at = _world.Player.Eyes; at.y = _world.Vehicle != null ? _world.Vehicle.transform.position.y : at.y; return AskOfPlayer(); }
            if (_zones.Centre(name, out at)) return true;
            Rules.Subject s = _world.Rules.Nearest(name, out bool found);
            at = s.Object != null ? s.Object.transform.position : s.Position;
            return found;
        }

        /// <summary>Lying down, or come to rest leaning on something (dominoes hold one another up).</summary>
        bool IsTipped(Prop p) => Vector3.Angle(p.transform.up, Vector3.up) > 55f || _tracks.TryGetValue(p, out Track t) && t.Propped;

        /// <summary>Well off how it stood, and not because the ground under it slopes.</summary>
        bool Leans(Prop p, Track t)
        {
            Vector3 up = p.transform.up;
            if (Vector3.Angle(up, t.Up) < 15f) return false;
            Vector3 at = p.transform.position;
            float h = _world.SurfaceHeight(at.x, at.z);
            var ground = new Vector3(h - _world.SurfaceHeight(at.x + 0.5f, at.z), 0.5f, h - _world.SurfaceHeight(at.x, at.z + 0.5f));
            return Vector3.Angle(up, ground) > 15f;
        }

        // ------------------------------------------------------------------ every frame

        public void Tick(float dt)
        {
            _frame++;
            if (_world.Follows)
            {
                // the clocks of the other world. What comes of them there is told
                float stands = dt - _world.Passes;
                _stageStarted += stands;
                if (_deadUntil > 0f) _deadUntil += stands;
                Counters(_world.Passes);
                _zones.Tick(dt, _frame);
                Surfaces.Tick(_world, _frame);
                return;
            }
            // slow motion lasts by the clock on the wall, but no longer than the world goes: one that stands isn't in it
            if (_slow > 0f && dt > 0f && (_slow -= Mathf.Min(Time.unscaledDeltaTime, Time.maximumDeltaTime)) <= 0f) Go(1f);
            // while a saved place is put back no time goes by in it: nothing runs out before it can be played
            if (!_world.Restoring) Clocks(dt);
            else { _stageStarted += dt; if (_deadUntil > 0f) _deadUntil += dt; }

            _zones.Tick(dt, _frame);
            Watch(dt);
            Surfaces.Tick(_world, _frame);
            DesktopPress();
        }

        void Counters(float dt)
        {
            foreach (string name in _order)
                if (_defs.TryGetValue(name, out VarDef def) && def.Rate != 0 && _vars[name] is double v)
                {
                    double next = Math.Min(Math.Max(v + def.Rate * dt, def.Min), def.Max);
                    if (def.As == "time" && def.Rate < 0) next = Math.Max(next, 0);
                    _vars[name] = next;
                    // a clock is a change worth testing for, or drawing, only when its whole seconds change, or the one it shows
                    if (Math.Floor(next) != Math.Floor(v) || def.As == "time" && ShownSecond(next, def.Rate) != ShownSecond(v, def.Rate)) { _world.Rules.Changed(); if (Hud != null) Hud.Changed(); }
                }
        }

        /// <summary>What goes by the clock: counters that run, a stage's time, and how long the fallen lie there.</summary>
        void Clocks(float dt)
        {
            Counters(dt);
            if (Stage != null && _stages.TryGetValue(Stage, out StageDef stage) && stage.Timeout > 0f && Time.time - _stageStarted > stage.Timeout)
                GoStage(!string.IsNullOrEmpty(stage.Fail) ? stage.Fail : stage.Next ?? Stage);

            if (_deadUntil > 0f && Time.time >= _deadUntil)
            {
                _deadUntil = -1f;
                if (PlayerHealth <= 0f)
                {
                    PlayerHealth = PlayerMax;
                    MovePlayer(WakingPlace(), float.NaN);
                    if (Hud != null) Hud.Changed();
                }
            }
        }

        readonly List<Prop> _watched = new List<Prop>(), _struck = new List<Prop>();

        /// <summary>How fast a thing turns, as far as that can still take it anywhere: a ball spinning like a top stays where it is, and next to nothing slows it.</summary>
        static float Turning(Prop p)
        {
            Vector3 turn = p.Body.angularVelocity;
            if (p.Def != null && p.Def.Shape == ColliderShape.Sphere) turn.y = 0f;
            return turn.magnitude;
        }

        /// <summary>What has fallen over, and what has come to rest after moving: `tip` and `rest`.</summary>
        void Watch(float dt)
        {
            bool here = _world.Player.Here;
            Vector3 head = _world.Player.Eyes;
            _struck.Clear();
            _watched.Clear();
            _watched.AddRange(_world.Props.All);      // a copy: a rule may add to or take from the world
            foreach (Prop p in _watched)
            {
                // a shot fired at the user reaches them: they are hurt (only when they can be)
                if (here && p != null && p.Hostile && (p.transform.position - head).sqrMagnitude < 0.22f) { _struck.Add(p); continue; }
                if (p == null || p.Body == null || p.GroupId == "shot" || p.Held || p.Floating) continue;
                if (!_tracks.TryGetValue(p, out Track t)) { _tracks[p] = new Track { Tipped = IsTipped(p), Up = p.transform.up }; continue; }
                if (t.Propped && !Leans(p, t)) t.Propped = false;      // stood up again
                bool tipped = IsTipped(p);
                if (tipped && !t.Tipped) { _world.Rules.Fire("tip", Rules.Of(p)); _world.Rules.Changed(); }
                else if (!tipped && t.Tipped) _world.Rules.Changed();
                t.Tipped = tipped;
                float speed = p.Body.linearVelocity.magnitude;
                if (speed > 0.3f) { t.Moved = true; t.Still = 0f; }
                else if (t.Moved && speed < 0.06f && Turning(p) < 0.5f)
                {
                    t.Still += dt;
                    if (t.Still > 0.5f) { t.Moved = false; t.Still = 0f; t.Propped = Leans(p, t); _world.Rules.Fire("rest", Rules.Of(p)); _world.Rules.Changed(); }
                }
            }
            if (_struck.Count > 0) Strike(head);
            if (_frame % 120 == 0)
            {
                var gone = new List<Prop>();
                foreach (Prop p in _tracks.Keys) if (p == null) gone.Add(p);
                foreach (Prop p in gone) _tracks.Remove(p);
            }
        }

        /// <summary>
        /// The shots that have reached the user, the nearest first and of two as near the harder, so that it is the
        /// same whichever was fired first. Each is spent before it hurts: a rule about that may take the others
        /// away, or the whole place. Those that come with the one that kills them are spent on that, even if a
        /// rule has them up again at once.
        /// </summary>
        void Strike(Vector3 head)
        {
            float Far(Prop p) => (p.transform.position - head).sqrMagnitude;
            _struck.Sort((a, b) =>
            {
                int order = Far(a).CompareTo(Far(b));
                if (order == 0) order = b.Damage.CompareTo(a.Damage);
                return order != 0 ? order : a.Number.CompareTo(b.Number);
            });
            int deaths = _deaths;
            foreach (Prop shot in _struck)
            {
                if (shot == null || !_world.Props.All.Contains(shot)) continue;
                Vector3 at = shot.transform.position;
                _world.Props.Destroy(shot);
                Fx.Burst(at, new Color(1f, 0.3f, 0.2f), Color.white, 10, 2f, 0.04f, 0.3f, 0f, true);
                if (deaths == _deaths) HurtPlayer(shot.Damage, at);
            }
            _struck.Clear();
        }

        void DesktopPress()
        {
            ImagineApp app = ImagineApp.Instance;
            if (app == null || app.Rig == null || app.Rig.XrActive || ImagineApp.Typing || Keyboard.current == null) return;
            if (Keyboard.current.fKey.wasPressedThisFrame) _world.TryPress(app.Rig.Head);
        }

        // ------------------------------------------------------------------ starting over

        /// <summary>A new place: no counters, stages, zones, objective or health left from the last one.</summary>
        public void Clear()
        {
            _vars.Clear();
            _defs.Clear();
            _order.Clear();
            _stages.Clear();
            _sources.Clear();
            _tracks.Clear();
            _hittable.Clear();
            _zones.Clear();
            Stage = null;
            Objective = "";
            Mark = null;
            _goal = false;
            PlayerMax = PlayerHealth = 0f;
            Checkpoint = Vector3.zero;
            Team = "player";
            _deadUntil = -1f;
            if (_slow > 0f) { _slow = 0f; Go(1f); }
            if (Hud != null) Hud.Clear();
        }
    }
}
