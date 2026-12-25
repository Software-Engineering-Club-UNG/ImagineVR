using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The user's surroundings. Applies ImagineScript world statements by handing them to the
    /// system that owns that part of the world. With every system at zero, this is the dark room.
    /// </summary>
    public sealed class World : MonoBehaviour
    {
        public const float SafeRadius = 3f;
        /// <summary>How far from the middle the user may go: 120 m, more on wide or vast ground (`terrain.size`).</summary>
        public static float Radius { get; set; } = 120f;
        public StructureSystem Structures { get; private set; }
        public float SurfaceHeight(float x, float z)
        {
            float floor = Structures != null ? Structures.FloorAt(new Vector3(x, 0, z)) : float.NaN;
            return float.IsNaN(floor) ? Terrain.HeightAt(x, z) : floor;
        }

        /// <summary>How far up something can go from where it stands without having to be lifted.</summary>
        public const float Step = 0.6f;

        /// <summary>
        /// What something with its feet at this height stands on: the deck of a raised road, when that is
        /// under its feet or no more than `step` above them, or else `ground`. So what is on a bridge is
        /// held up by it, and what is under one stays there.
        /// </summary>
        public float Footing(Vector3 feet, float ground, float step = Step) =>
            Roads != null && Roads.HasDecks && Roads.Deck(feet.x, feet.z, feet.y + step, out float deck, out _) && deck > ground ? deck : ground;

        /// <summary>What the ground is here, `point` being on it or a little over it: a road, or the ground's own material.</summary>
        public string MaterialAt(Vector3 point, float reach = 0.5f) => (Roads != null ? Roads.Surface(point, reach) : null) ?? Terrain.MaterialAt(point.x, point.z);

        /// <summary>A route through points written in a `path`: along a road, when they are on one.</summary>
        public Route RouteThrough(List<Vector3> points, bool loop) => Roads != null ? Roads.Along(points, loop) : new Route(points, loop);

        public static World Instance { get; private set; }

        public SkySystem Sky { get; private set; }
        public TerrainSystem Terrain { get; private set; }
        public ObjectSystem Objects { get; private set; }
        public PropSystem Props { get; private set; }
        public WeatherSystem Weather { get; private set; }
        public AmbienceSystem Ambience { get; private set; }
        public Rules Rules { get; private set; }
        /// <summary>Welds, hinges, ropes, springs and sliders between things.</summary>
        public Joints Joints { get; private set; }
        /// <summary>Counters, stages, zones, the user's health: what makes a place a game (the third version of the language).</summary>
        public PlaySystem Play { get; private set; }

        /// <summary>Generated pictures on shapes and as the sky (gen-v1).</summary>
        public Pictures Pictures { get; private set; }

        /// <summary>The user's head. Used to place things in reach and to aim sounds.</summary>
        public Transform Head;
        public TMP_FontAsset Font;
        /// <summary>What carries the user about. Null when the world is drawn without a rig.</summary>
        public Vehicle Vehicle;

        /// <summary>Dim terminal lines, e.g. a substitution or a limit being applied.</summary>
        public event Action<string> Noted;
        /// <summary>Things that happen in the world and deserve a line in the terminal.</summary>
        public event Action<string> Happened;
        /// <summary>Something was put in reach for the user to take.</summary>
        public event Action<Prop> Given;
        /// <summary>The world went back to the dark room with nothing left in it.</summary>
        public event Action Emptied;
        /// <summary>A statement, as the world begins with it, and again when it is done with it and has written into it what it settled: a rule's as well, and one within another.</summary>
        public event Action<Statement> Applying, Applied;
        /// <summary>What is heard or seen once and leaves nothing behind it, written as an action of a rule is. Asked for only where somebody else has to be told of it.</summary>
        public event Action<Dictionary<string, object>> Once;
        /// <summary>The user is to be somewhere else, and nothing here carries them about: their feet, and which way they face or NaN.</summary>
        public event Action<Vector3, float> Sent;

        /// <summary>What became of the statements given to `Apply`, for the server to be told.</summary>
        public readonly Outcomes Outcomes = new Outcomes();
        /// <summary>What no builder may change.</summary>
        public Locks Locks { get; private set; }
        /// <summary>Whether anyone is here, and where. `Head` is only what they are moved by.</summary>
        public Player Player { get; private set; }

        /// <summary>A saved world is going back up: things are being put where they were, so no rule fires and nobody is hurt.</summary>
        public bool Restoring { get => Follows || _restoring; set => _restoring = value; }
        bool _restoring;

        /// <summary>
        /// It only shows another one, on the Mac (docs/hosted-play.md, Follower.cs). No rule fires here, nobody is hurt, nothing falls, thinks or travels: all of that is told.
        /// </summary>
        public bool Follows;
        /// <summary>In such a world what the wearer rides is one of its things. (In any other it is the `Vehicle`'s own, and hangs from their rig.)</summary>
        public Mover Ridden;
        internal bool RebuildingHosted;
        /// <summary>The seconds that went by in that other world since the frame before: its clocks run here as well.</summary>
        public float Passes;
        /// <summary>It is being built while another one is shown: nobody sees or hears it yet, and `Instance` is the other.</summary>
        public bool Aside;
        /// <summary>What is done just now was told of with its sounds and its sparks, and makes none itself.</summary>
        public bool Quiet;

        /// <summary>The name that the other world made up for what has none.</summary>
        public string Name(Statement s) => Follows ? s?.AutoId : null;

        /// <summary>Nobody sees or hears it, or everybody does.</summary>
        public void Hide(bool hidden)
        {
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true)) r.forceRenderingOff = hidden;
            foreach (AudioSource a in GetComponentsInChildren<AudioSource>(true)) a.mute = hidden;
        }

        /// <summary>This is the world from now on.</summary>
        public void Shows() { Instance = this; }

        bool _clearGroundAtTurnEnd, _clearSkyAtTurnEnd;
        bool _everLit;

        /// <summary>True in the dark room before anything has been built: the next place is built around wherever the user is looking.</summary>
        public bool Unbuilt => Sky.IsDark && !Structures.Active && Objects.Count == 0 && !Terrain.HasGround && !Terrain.Generating;

        internal void OnGiven(Prop prop) { Given?.Invoke(prop); }

        /// <summary>
        /// Records, for the session log, where something asked for actually ended up and what stood
        /// in for it: the first thing to read when "it said it made one but I can't see it".
        /// `moved` is where it is, by the measure of its own statement, when it had to give way.
        /// </summary>
        public void Placed(Statement s, string asked, AssetDef used, bool standIn, Vector3 position, string problem, int still = -1, int alive = -1, Vector3? moved = null)
        {
            float distance = 0f, bearing = 0f;
            if (Player.Here)
            {
                Vector3 to = position - Player.Eyes, look = Player.Look;
                to.y = 0f;
                look.y = 0f;
                distance = to.magnitude;
                if (to.sqrMagnitude > 0.0001f && look.sqrMagnitude > 0.0001f) bearing = Vector3.SignedAngle(look, to, Vector3.up);
            }
            SessionLog.Write("placed", "op", s.Op, "id", s.Str("id"), "asked", asked, "used", used != null ? used.Id : null,
                "stand_in", standIn, "at", position, "metres_from_user", Math.Round(distance, 2), "degrees_from_gaze", Math.Round(bearing, 1),
                "in_view", Mathf.Abs(bearing) < 45f && distance < 60f, "problem", problem,
                "still", still < 0 ? (object)null : still, "alive", alive < 0 ? (object)null : alive, "made", used != null && used.Made, "moved", moved.HasValue);
            Outcomes.Placed(s, asked, used, standIn, position, problem, still > 0 ? still : alive, moved);
        }

        /// <summary>True until the first sky statement brings light into the dark room.</summary>
        public bool IsDark => Sky.IsDark && !Structures.Active;

        public void Init(Transform head, TMP_FontAsset font)
        {
            Instance = this;
            Head = head;
            Player = new Player(this);
            Font = font;
            Library.EnsureLoaded();
            Lights.Of(this);
            Locks = new Locks(this);
            Sky = new SkySystem();
            Pictures = gameObject.Ensure<Pictures>();
            Sky.SetWorldRadius(Radius);
            Terrain = new TerrainSystem(transform, SafeRadius);
            Objects = new ObjectSystem(this);
            Structures = new StructureSystem(this);
            Props = new PropSystem(this);
            Weather = new WeatherSystem(this);
            Ambience = new AmbienceSystem(this);
            Play = new PlaySystem(this);
            Rules = new Rules(this);
            Joints = new Joints(this);
            Sky.Turned += turn => Rules.Fire(turn, Rules.OfPlayer());
            Terrain.Changed += OnGroundChanged;
            Terrain.Editing += area => GroundSettle.Note(this, area);
            Terrain.Edited += area => GroundSettle.Settle(this, area);
        }

        void OnGroundChanged()
        {
            if (Roads != null) Roads.Relay();
            Objects.Resettle();
            Play.Zones.Resettle();
        }

        public void Note(string text) { if (Quiet) return; SessionLog.Write("note", "text", text); Noted?.Invoke(text); Tell("note", null, "text", text); }
        public void Emit(string text) { if (Quiet) return; Happened?.Invoke(text); Tell("note", null, "text", text, "news", true); }

        /// <summary>A camera in that hand (true: the right one) was used. The picture is for whoever shows this world to them to take (Photos).</summary>
        public event Action<bool> Photographed;
        public void Photograph(bool right) { if (Quiet) return; Photographed?.Invoke(right); Tell("photo", null, "hand", right ? "r" : "l"); }

        /// <summary>Somebody is told of what happens once, and so of all that nobody sees or hears here.</summary>
        public bool Told => Once != null;

        /// <summary>Tells of something that happens once. Null among `more` is left out.</summary>
        public void Tell(string act, Vector3? at, params object[] more)
        {
            if (Once == null) return;
            var said = new Dictionary<string, object> { ["act"] = act };
            if (at is Vector3 p) said["at"] = HostedState.Numbers(p.x, p.y, p.z);
            for (int i = 0; i < more.Length; i += 2)
                if (more[i + 1] != null) said[(string)more[i]] = more[i + 1] is float f ? Math.Round(f, 3) : more[i + 1] is Color c ? "#" + ColorUtility.ToHtmlStringRGBA(c) : more[i + 1];
            Once(said);
        }

        internal void Send(Vector3 feet, float yaw) { Sent?.Invoke(feet, yaw); }

        readonly Dictionary<string, object> _ofPlayer = new Dictionary<string, object>();      // said of the player while there was none here

        /// <summary>
        /// Somebody comes into this world who was in another: they are as big as this one has them, and may do here what it lets them. A headset builds the Mac's world
        /// before it shows it to them, so that was said when there was nobody to hear it.
        /// </summary>
        public void Walks(Vehicle player)
        {
            Vehicle = player;
            Statement said = Statement.Wrap(new Dictionary<string, object>(_ofPlayer) { ["op"] = "player" });
            _ofPlayer.Clear();
            player.ForgetAbilities();
            player.Abilities(said);
            if (said.Num("scale", 1f) != player.Size) player.Resize(said.Num("scale", 1f));
        }

        /// <summary>
        /// Applies one world statement. Unknown operations are ignored. A fault in what a statement
        /// does is written to the session log and the turn goes on: one bad line must never cost the
        /// user everything after it.
        /// </summary>
        public void Apply(Statement s)
        {
            object outer = Outcomes.Begin(s);
            Applying?.Invoke(s);
            try { ApplyOne(s); }
            catch (Exception e)
            {
                Outcomes.Failed(e.GetType().Name + ": " + e.Message, false, true);
                SessionLog.Write("fault", "op", s.Op, "error", e.GetType().Name, "message", e.Message, "at", e.StackTrace != null && e.StackTrace.Length > 300 ? e.StackTrace.Substring(0, 300) : e.StackTrace);
                Debug.LogException(e);
            }
            finally { Outcomes.End(outer); Applied?.Invoke(s); }
        }

        /// <summary>
        /// What built this place is being played to it again: a load, an undo, a `reset`. Each thing goes where it went then,
        /// and nothing gives way: neither to what has been put there since nor to the user, wherever they stand by now.
        /// </summary>
        public bool Again { get; private set; }

        public void ApplyAgain(Statement s)
        {
            bool was = Again;
            Again = true;
            try { Apply(s); }
            finally { Again = was; }
        }

        /// <summary>The same for what a rule does, which is no statement of the server's.</summary>
        public void ApplyOwn(Statement s)
        {
            s.Turn = -1;
            Apply(s);
        }

        void ApplyOne(Statement s)
        {
            // The first thing built in the dark room is built around the user as they stand: they
            // are brought to the middle of the world facing along it, whichever way they were turned.
            if (Unbuilt && Builds(s.Op)) Home();
            switch (s.Op)
            {
                case "sky":
                    if (Sky.IsDark && !s.Has("t")) s.Fields["t"] = 4.0;   // the first light takes its time
                    Sky.ApplySky(s);
                    Pictures.ApplySky(s, Sky.Material);
                    if (s.Has("fog") || s.Has("fog_color"))
                    {
                        // `fog` on a sky is the same thing as a `fog` statement after it
                        Statement fog = Statement.Make("fog", "t", (double)s.T(1.5f));
                        if (s.Has("fog")) fog.Fields["density"] = (double)s.Num("fog");
                        if (s.Has("fog_color")) fog.Fields["color"] = s.Str("fog_color");
                        Sky.ApplyFog(fog);
                    }
                    _everLit = true;
                    _clearSkyAtTurnEnd = false;
                    break;
                case "light": Sky.ApplyLight(s); break;
                case "fog": Sky.ApplyFog(s); break;
                case "terrain":
                    bool anew = _clearGroundAtTurnEnd;
                    _clearGroundAtTurnEnd = false;
                    EnsureLight();
                    TerrainType type = s.Has("type") ? Library.Resolve(Library.TerrainTypes, s.Str("type")) : null;
                    if (type != null && type.Shape == TerrainShape.None) Terrain.Clear(s.T(2f));
                    else { Terrain.Apply(s, false, anew); DressGround(); }
                    break;
                case "sculpt": Terrain.Sculpt(s); break;
                case "weather": Weather.Apply(s); break;
                case "physics": Props.SetGravity(s.Num("gravity", 1f)); break;
                case "make": Make(s); break;
                case "structure": if (Structures.Build(s)) { EnsureLight(); _clearSkyAtTurnEnd = false; } break;
                case "door": Structures.Door(s); break;
                case "spawn": EnsureLight(); Pictures.Hang(this, s, Objects.Spawn(s)); Structures.TrackFurnishing(s); Play.AfterSpawn(s); break;
                case "scatter": EnsureLight(); Pictures.Hang(this, s, Objects.Scatter(s)); Play.AfterSpawn(s); break;
                case "give": EnsureLight(); Props.Give(s); break;
                case "ride": EnsureLight(); if (!Follows && Vehicle != null) Vehicle.Apply(s); break;
                case "player":
                    if (Vehicle != null && s.Has("scale")) Vehicle.Resize(s.Num("scale", 1f));
                    if (Vehicle != null) Vehicle.Abilities(s);
                    else foreach (var each in s.Fields) _ofPlayer[each.Key] = each.Value;
                    Play.SetPlayer(s);
                    break;
                case "modify":
                    if (s.Str("id") == "ride") { if (Vehicle != null) Vehicle.Tune(s); break; }
                    Objects.Modify(s); Climbable.Modify(this, s);
                    break;
                case "arrange": Objects.Arrange(s); break;
                case "remove":
                {
                    string gone = s.Str("id");
                    if (string.IsNullOrEmpty(gone)) break;      // nothing named
                    Joints.Remove(gone); Structures.Remove(gone); Objects.Remove(s); Props.Remove(gone); Rules.Remove(gone);
                    Emitters.Remove(gone); Play.Remove(gone); if (Roads != null) Roads.Remove(gone);
                    break;
                }
                // the third version
                case "var": case "hud": case "stage": case "zone": case "story": case "speak": case "narrate": Play.Apply(s); break;
                case "fx": Emitters.Apply(this, s); break;
                case "sfx": Synth.Define(s); break;
                case "music": if (Music != null) Music.Apply(s); break;
                case "road": EnsureLight(); if (Roads != null) { Roads.Build(s); ClearCover(); } break;
                case "ambience": Ambience.Apply(s); break;
                case "clear": Clear(s); break;
                case "when": Rules.Install(s); break;
                case "joint": EnsureLight(); Joints.Apply(s); break;
            }
        }

        /// <summary>The user is brought to the middle of the world. Where it only shows another one, that says so.</summary>
        void Home()
        {
            if (Follows) return;
            if (Vehicle != null && !(Rig is Proxy)) { Vehicle.Home(); return; }
            // as they stand in their own room they are to look along the place
            Rig rig = Rig;
            Vector3 look = rig != null ? Quaternion.Inverse(rig.transform.rotation) * Head.forward : Vector3.forward;
            Send(Vector3.zero, new Vector2(look.x, look.z).sqrMagnitude < 0.01f ? 0f : -Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg);
        }

        /// <summary>The one that `Head` is of: whoever plays here, or stands here for one who wears a headset elsewhere. Null in a world drawn without.</summary>
        public Rig Rig => Head == null ? null : _rig != null && _rig.Head == Head ? _rig : _rig = Head.GetComponentInParent<Rig>();
        Rig _rig;

        /// <summary>Felt in a hand of theirs.</summary>
        public void Pulse(bool right, float amplitude, float seconds)
        {
            Rig rig = Rig;
            if (rig != null) rig.Haptic(right, amplitude, seconds);
        }

        /// <summary>Defines a thing, and makes what already goes by that name into it where it stands.</summary>
        void Make(Statement s)
        {
            AssetDef was = Library.Asset(Maker.NameOf(s)), now = Maker.Make(s);
            if (was != null && was.Made && Library.Asset(now.Id) == now) Objects.Refit(was, now);
        }

        /// <summary>
        /// An empty hand pointed at something to ride, and the trigger pulled: the user is in or on it,
        /// where it stood. A car parked by a `spawn`, one of a scattered herd, a creature walking past.
        /// </summary>
        public bool TryBoard(Transform hand, int? expected = null, float allowance = 0f)
        {
            if (Vehicle == null || Vehicle.Riding || hand == null) return false;
            int number = PointedRide(hand, out Group group, out int index, out Creature creature, allowance);
            if (number == 0 || expected.HasValue && expected.Value != number) return false;
            if (group != null)
            {
                AssetDef def = Library.FindAsset(group.Asset);
                Placement p = Objects.Take(group, index);
                Vector3 at = new Vector3(p.Position.x, SurfaceHeight(p.Position.x, p.Position.z) + p.Position.y, p.Position.z);
                Vehicle.Board(def, group.Tint, at, p.Rotation.eulerAngles.y, number);
            }
            else
            {
                Vector3 at = creature.transform.position;
                float yaw = creature.transform.eulerAngles.y;
                AssetDef def = creature.Def;
                creature.Vanish();
                Vehicle.Board(def, Color.white, at, yaw, number);
            }
            return true;
        }

        internal int PointedRide(Transform hand) => PointedRide(hand, out _, out _, out _);

        int PointedRide(Transform hand, out Group group, out int index, out Creature creature, float allowance = 0f)
        {
            creature = null;
            float reach = 3.5f + allowance;
            if (Objects.PointedAt(hand.position, hand.forward, reach, out group, out index)) return group.Items[index].Number;
            foreach (Creature c in Creature.All)
            {
                if (c == null || !c.Up || !HostedState.Of(this, c) || !ObjectSystem.Rideable(c.Def)) continue;
                Vector3 centre = c.transform.position + Vector3.up * (c.Height * 0.5f);
                float along = Vector3.Dot(centre - hand.position, hand.forward), radius = Mathf.Max(c.Height * 0.7f, 0.5f);
                if (along < -radius || along > reach + radius || (hand.position + hand.forward * Mathf.Max(along, 0f) - centre).magnitude > radius) continue;
                creature = c;
                return c.Number;
            }
            return 0;
        }

        /// <summary>Ids of what grows on the ground by itself. Not the model's: it never sees, counts or removes them.</summary>
        public const string Cover = "ground.";

        static readonly string[] Covers = { "near", "far", "extra", "stones" };

        /// <summary>Where nothing grows: on a road, or on a patch painted as something other than the ground round it.</summary>
        public bool Bare(Vector3 at) => Terrain.MaterialAt(at.x, at.z) != Terrain.MaterialId || Roads != null && Roads.OnAnyRoad(at, 1f);

        /// <summary>Takes up what had already grown where a road has since been laid.</summary>
        void ClearCover()
        {
            foreach (string id in Covers)
            {
                Group g = Objects.Get(Cover + id);
                if (g == null) continue;
                for (int i = g.Items.Count - 1; i >= 0; i--) if (Bare(g.Items[i].Position)) Objects.Take(g, i);
            }
        }

        /// <summary>
        /// Bare ground looks unfinished, and the model cannot be relied on to cover it: asked for a
        /// pasture in the 20:45 session it scattered thirty tufts over half a hectare. So ground that
        /// would have something growing or lying on it gets it, thick underfoot and thinning away,
        /// whatever else is built. Level ground is left clear: that is what people build on.
        /// </summary>
        void DressGround()
        {
            foreach (string id in Covers) Objects.Remove(Cover + id, 0.4f);
            if (Terrain.Shape == TerrainShape.None || Terrain.Shape == TerrainShape.Flat) return;
            void Lay(string id, string asset, int count, float from, float to, string tint = null, float small = 0.7f, float big = 1.3f, int clusters = 0)
            {
                Statement cover = Statement.Make("scatter", "id", Cover + id, "asset", asset, "count", (double)count, "area", "around", "t", 2.5,
                    "radius", new List<object> { (double)from, (double)to }, "scale", new List<object> { (double)small, (double)big }, "seed", 7.0);
                if (tint != null) cover.Fields["tint"] = tint;
                if (clusters > 0) cover.Fields["clusters"] = (double)clusters;
                Objects.Scatter(cover);
            }
            switch (Terrain.MaterialId)
            {
                case "grass":
                    Lay("near", "tall_grass", 170, 1.5f, 16f); Lay("far", "tall_grass", 150, 16f, 55f, null, 0.9f, 1.6f);
                    Lay("extra", "flower_patch", 40, 3f, 45f, null, 0.7f, 1.2f, 9); Lay("stones", "rock", 14, 5f, 55f, null, 0.2f, 0.5f);
                    break;
                case "dry_grass":
                    Lay("near", "tall_grass", 150, 1.5f, 16f, "#D2C078"); Lay("far", "tall_grass", 130, 16f, 55f, "#C8B468", 0.9f, 1.6f);
                    Lay("stones", "rock", 22, 4f, 55f, "#B0A080", 0.2f, 0.6f);
                    break;
                case "forest_floor":
                    Lay("near", "fern", 110, 2f, 18f); Lay("far", "fern", 110, 18f, 55f, null, 0.9f, 1.5f);
                    Lay("extra", "mushroom", 36, 2f, 30f, null, 0.6f, 1.1f, 8); Lay("stones", "rock", 18, 5f, 50f, "#6A7060", 0.25f, 0.7f);
                    break;
                case "swamp":
                    Lay("near", "tall_grass", 130, 2f, 18f, "#6A7A3A", 0.9f, 1.5f); Lay("far", "tall_grass", 110, 18f, 55f, "#5A6A34", 1f, 1.8f);
                    Lay("extra", "mushroom", 24, 2f, 28f, null, 0.6f, 1.1f, 6);
                    break;
                case "sand":
                    Lay("stones", "rock", 26, 3f, 55f, "#D8C8A0", 0.15f, 0.45f); Lay("extra", "seashell", 22, 2f, 28f, null, 0.8f, 1.4f);
                    break;
                case "snow":
                    Lay("stones", "rock", 22, 4f, 55f, "#C6CED8", 0.25f, 0.8f); Lay("extra", "ice_crystal", 12, 5f, 40f, null, 0.4f, 0.9f, 4);
                    break;
                case "dirt": case "rock":
                    Lay("near", "rock", 60, 2f, 20f, null, 0.12f, 0.4f); Lay("stones", "rock", 50, 20f, 60f, null, 0.3f, 1f); Lay("extra", "tall_grass", 50, 3f, 45f, "#8A9060", 0.6f, 1f, 10);
                    break;
                case "mars":
                    Lay("near", "rock", 60, 2f, 20f, "#A85A40", 0.12f, 0.4f); Lay("stones", "rock", 50, 20f, 60f, "#9A4E38", 0.3f, 1.1f);
                    break;
                case "moon":
                    Lay("near", "rock", 60, 2f, 20f, "#9A9AA0", 0.1f, 0.35f); Lay("stones", "rock", 50, 20f, 60f, "#8A8A90", 0.3f, 1.1f);
                    break;
                case "lava_rock":
                    Lay("near", "rock", 60, 2f, 20f, "#3A2E30", 0.15f, 0.45f); Lay("stones", "rock", 50, 20f, 60f, "#2E2426", 0.4f, 1.3f);
                    break;
            }
        }

        static bool Builds(string op)
        {
            return op == "sky" || op == "terrain" || op == "spawn" || op == "scatter" || op == "ride" || op == "structure";
        }

        /// <summary>Things should never be built in total darkness: give them a default sky to be seen by.</summary>
        void EnsureLight()
        {
            if (!Sky.IsDark) return;
            Sky.ApplySky(Statement.Make("sky", "preset", "morning", "t", 3.0));
            _everLit = true;
        }

        void Clear(Statement s)
        {
            Structures.Clear();
            float t = s.T(1.2f);
            if (s.Flag("everything"))
            {
                // "reset everything": the dark room, and nothing left, not even what is in their hands
                ResetEverything(Mathf.Max(t, 1.5f));
                return;
            }
            List<string> keep = s.StrList("keep");
            Terrain.Restore();      // holes and mounds go even where the ground itself is kept
            Joints.Clear();
            Rules.Clear();
            Play.Clear();
            Emitters.Clear(this);
            if (Roads != null) Roads.Clear();
            if (Music != null && !keep.Contains("ambience")) Music.Stop(t);
            Objects.Clear(t);
            Props.ClearLoose();
            // A new place is a new start on foot. (The ride used to survive: asked for a maze after a
            // drive round New York, the user found themselves still sitting in the taxi.)
            if (Vehicle != null) { Vehicle.Dismount(); Vehicle.ForgetAbilities(); }
            else foreach (string may in new[] { "jump", "fly", "climb", "speed" }) _ofPlayer.Remove(may);
            if (!keep.Contains("weather")) Weather.Stop();
            if (!keep.Contains("ambience")) Ambience.Stop(t);
            Props.SetGravity(1f);
            // The ground is only removed if nothing replaces it before the turn ends, so that a
            // new terrain statement can sweep over the old ground instead of popping it away.
            if (!keep.Contains("terrain")) _clearGroundAtTurnEnd = true;
            // Likewise the sky: it stays if anything is built under it this turn, and goes dark
            // (which is the user's own room again, in a headset that shows it) if nothing is.
            if (!keep.Contains("sky")) { _clearSkyAtTurnEnd = true; Pictures.DropSky(); }
            Home();     // the next place is built around the middle of the world
        }

        /// <summary>Called when a turn's `done` arrives.</summary>
        public void EndTurn()
        {
            if (Roads != null) Roads.EndTurn();
            bool empty = !Structures.Active && Objects.Count == 0 && (_clearGroundAtTurnEnd || (!Terrain.HasGround && !Terrain.Generating));
            if (_clearGroundAtTurnEnd)
            {
                _clearGroundAtTurnEnd = false;
                Terrain.Clear(1.5f);
            }
            if (_clearSkyAtTurnEnd)
            {
                _clearSkyAtTurnEnd = false;
                if (empty && !Sky.IsDark) Sky.Reset(2f);
            }
        }

        /// <summary>Back to the dark room.</summary>
        public void ResetToDark(float seconds)
        {
            Restoring = false;
            Structures.Clear();
            Joints.Clear();
            Rules.Clear();
            Play.Clear();
            Emitters.Clear(this);
            if (Roads != null) Roads.Clear();
            if (Music != null) Music.Stop(seconds);
            Objects.Clear(seconds);
            Props.ClearLoose();
            Weather.Stop();
            Ambience.Stop(seconds);
            Props.SetGravity(1f);
            Terrain.Clear(seconds);
            Sky.Reset(seconds);
            Pictures.DropSky();
            _clearGroundAtTurnEnd = _clearSkyAtTurnEnd = false;
            if (Vehicle != null) { Vehicle.Dismount(); Vehicle.ForgetAbilities(); Vehicle.Resize(1f); }
            Home();
        }

        /// <summary>
        /// The dark room exactly as the app starts in it: nothing built, nothing given, nothing in
        /// the hands, no paint in the air, and (in a headset that can show it) the user's own room.
        /// </summary>
        public void ResetEverything(float seconds)
        {
            ResetToDark(seconds);
            Props.ClearAll();
            Library.ForgetMade();
            Outcomes.Clear();
            SessionLog.Write("reset", "what", "world");
            Emptied?.Invoke();
        }

        /// <summary>A floating name tag, used above stand-in shapes.</summary>
        public void AddLabel(Group group, string text, Vector3 position, float height, float size = 2.2f)
        {
            if (Font == null) return;
            GameObject go = Objects.Stand("Label", position + Vector3.up * height, Quaternion.identity, false);
            var tmp = go.AddComponent<TextMeshPro>();
            tmp.font = Font;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(1f, 0.85f, 0.6f);
            tmp.rectTransform.sizeDelta = new Vector2(4f, 0.6f);
            go.AddComponent<ReadableLabel>();
            group.Extras.Add(go);
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (Aside)
            {
                World shown = Instance;
                Instance = this;
                try { Terrain.Tick(dt); Objects.Tick(dt); }
                finally { Instance = shown; }
                Hide(true);
                return;
            }
            if (RebuildingHosted)
            {
                Terrain.Tick(Time.unscaledDeltaTime);
                Objects.Tick(Time.unscaledDeltaTime);
                return;
            }
            Player.Tick();
            Structures.Tick();
            Sky.Tick(dt, Follows ? Passes : dt);
            Terrain.Tick(dt);
            Objects.Tick(dt);
            if (Follows) Props.Debris.Tick(dt);
            else Props.Tick(dt);
            Weather.Tick(dt);
            Ambience.Tick(dt);

            // In a headset that can show the real room, the dark room is the user's own room.
            _real = Mathf.MoveTowards(_real, QuestFeature.Passthrough && IsDark ? 1f : 0f, dt / 2.5f);
            Shader.SetGlobalFloat(RealId, _real);
            if (!Follows) Rules.Tick(dt);
            Play.Tick(dt);
            Joints.Tick();
            if (Roads != null) Roads.Tick(dt);
            if (Music != null) Music.Tick(dt);
        }

        /// <summary>The road system and the music, when the third version is played. Null in a world drawn without them.</summary>
        public RoadSystem Roads;
        public Music Music;

        /// <summary>
        /// An empty hand pointed at something and the trigger pulled: `press`. A lever, a button, a
        /// chest, a planet in a museum. Only things a `press` rule is about answer; anything else is
        /// left to the next use of the trigger (getting into a car, opening a door). One that doesn't work
        /// now has been pressed all the same: it gives a dull sound, and nothing else happens.
        /// </summary>
        public bool TryPress(Transform hand, int? expected = null, float allowance = 0f) => Press(hand, expected, allowance) != Rules.Press.None;

        /// <summary>The same, and what it came to.</summary>
        public Rules.Press Press(Transform hand, int? expected = null, float allowance = 0f)
        {
            Rules.Press now = PointedPress(hand, out Rules.Subject subject, out RaycastHit hit, allowance);
            if (now == Rules.Press.None || expected.HasValue && expected.Value != NumberOf(subject)) return Rules.Press.None;
            if (now == Rules.Press.Works)
            {
                Rules.Fire("press", subject);
                Sfx.Play("click", hit.point, 0.6f);
            }
            else
            {
                SessionLog.Write("press_nothing", "id", subject.Group, "why", now.ToString().ToLowerInvariant());
                Sfx.Play("thud", hit.point, 0.35f, 1.7f);
            }
            return now;
        }

        internal int PointedSwitch(Transform hand) => PointedPress(hand, out Rules.Subject subject, out _) != Rules.Press.None ? NumberOf(subject) : 0;

        internal static int NumberOf(in Rules.Subject subject) => subject.Prop?.Number ?? subject.Creature?.Number ?? subject.Hit?.Number ?? 0;

        /// <summary>What a hand points at within its reach, with nothing before it, that a rule about a press is about; and what pressing it would come to. It only looks.</summary>
        internal Rules.Press PointedPress(Transform hand, out Rules.Subject subject, out RaycastHit hit, float allowance = 0f, bool named = false)
        {
            (subject, hit) = (default, default);
            if (hand == null || Rules.Count == 0) return Rules.Press.None;
            if (!Physics.SphereCast(hand.position, 0.06f, hand.forward, out hit, 3.5f + allowance, ~0, QueryTriggerInteraction.Ignore)) return Rules.Press.None;
            Prop prop = hit.collider.GetComponentInParent<Prop>();
            Creature creature = hit.collider.GetComponentInParent<Creature>();
            Hittable h = hit.collider.GetComponentInParent<Hittable>();
            if (prop != null && !prop.Held) subject = Rules.Of(prop);
            else if (creature != null) subject = Rules.Of(creature);
            else if (h != null) subject = Rules.Of(h);
            else return Rules.Press.None;
            Rules.Press now = Rules.PressOf(subject, named);
            // (a cart whose rule doesn't fire now can still be got into)
            return now != Rules.Press.None && now != Rules.Press.Works && PointedRide(hand, out _, out _, out _, allowance) != 0 ? Rules.Press.None : now;
        }

        static readonly int RealId = Shader.PropertyToID("_ImReal");
        float _real;

        void LateUpdate()
        {
            if (Aside) return;
            Shadows.Render(this, Time.deltaTime);
            Objects.Render();
        }

        readonly List<UnityEngine.Object> _own = new List<UnityEngine.Object>();
        /// <summary>Made once for this world: it goes when the world does.</summary>
        internal T Own<T>(T it) where T : UnityEngine.Object { _own.Add(it); return it; }

        void OnDestroy()
        {
            Lights.Leave(this);
            Music?.Dispose();
            Structures?.Dispose();
            Terrain?.Dispose();
            Objects?.Dispose();
            Sky?.Dispose();
            Roads?.Dispose();
            Play?.Zones.Dispose();
            foreach (UnityEngine.Object each in _own) if (each != null) Destroy(each);
            if (Instance == this) Instance = null;
        }
    }

    /// <summary>Keeps a label turned towards the user.</summary>
    public sealed class FaceUser : MonoBehaviour
    {
        void LateUpdate()
        {
            Player player = World.Instance != null ? World.Instance.Player : null;
            if (player == null || !player.Here) return;
            Vector3 away = transform.position - player.Eyes;
            away.y = 0f;
            if (away.sqrMagnitude > 0.001f) transform.rotation = Quaternion.LookRotation(away);
        }
    }
}
