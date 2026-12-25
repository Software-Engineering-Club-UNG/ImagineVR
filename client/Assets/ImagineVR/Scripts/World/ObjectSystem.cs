using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>One thing standing in the world: which mesh, where, how big, what colour.</summary>
    public struct Placement
    {
        public Mesh Mesh;
        public Vector3 Position;     // y is height above the ground when Grounded, absolute otherwise
        public Quaternion Rotation;
        public Vector3 Scale;
        public Color Tint;
        public bool Grounded;
        public bool OnWater;
        public bool AbsoluteTint;
        public int Number;           // which one it is, however its group changes (Rules.NextNumber)

        public Placement(Mesh mesh, Vector3 position, float yaw, float scale, Color tint, bool grounded = true)
        {
            Mesh = mesh; Position = position; Rotation = Quaternion.Euler(0f, yaw, 0f);
            Scale = new Vector3(scale, scale, scale); Tint = tint; Grounded = grounded; OnWater = false;
            AbsoluteTint = false; Number = 0;
        }
    }

    /// <summary>
    /// What is stood beside the combined scenery for one placement of it: its body, the holder of its
    /// label and its light, the pieces of it that turn. It remembers how high above the ground the
    /// placement is, so that both find the same new place when the ground changes (ObjectSystem.Settle).
    /// </summary>
    public sealed class Footing : MonoBehaviour
    {
        public float Above;
        public bool OnWater;
        public int Boxes;       // how many its body is made of

        /// <summary>Is this the one for that placement? In a stack they differ only in height.</summary>
        public static bool For(GameObject extra, in Placement p)
        {
            if (extra == null || !extra.TryGetComponent(out Footing f)) return false;
            Vector3 at = extra.transform.position;
            return new Vector2(at.x - p.Position.x, at.z - p.Position.z).sqrMagnitude < 0.01f && Mathf.Abs(f.Above - p.Position.y) < 0.05f;
        }
    }

    /// <summary>
    /// Everything one statement created: a spawned object or a whole scatter. Its still items are
    /// combined into a few ordinary meshes on ordinary renderers (see ObjectSystem.Rebuild).
    /// </summary>
    public sealed class Group
    {
        public string Id;
        public string Kind;                 // spawn, scatter
        public Statement Source;
        public string Asset;                // the asset its items are copies of
        public readonly List<Placement> Items = new List<Placement>();
        public readonly List<GameObject> Extras = new List<GameObject>();   // creatures, movers, labels, colliders

        public float Appear, AppearTarget = 1f, AppearSeconds = 1.5f;
        public bool Removing;
        public Vector4 Motion;              // orbit speed, bob height, bob speed, spin speed
        public float Sway = 1f;
        public Color Tint = Color.white;
        public float Scale = 1f;
        public bool Taken;                  // some of what it made has been taken or broken: a save lists what is left
        /// <summary>Its meshes need combining again. Setting it also has the triangle budget looked at again.</summary>
        public bool Dirty { get => _dirty; set { _dirty = value; if (value) { Changed = true; Changes++; } } }
        /// <summary>How often that has been: whoever finds the same number finds the same items.</summary>
        public int Changes { get; private set; }
        bool _dirty = true;
        internal bool Changed = true;
        /// <summary>How each item is drawn when the scene is over its budget (see ObjectSystem.Budget); null: all in full.</summary>
        internal byte[] Detail;

        internal GameObject Root;
        internal readonly List<MeshRenderer> Renderers = new List<MeshRenderer>();
        internal MeshRenderer Shadow;
        internal readonly List<Mesh> Combined = new List<Mesh>();
        internal readonly MaterialPropertyBlock Props = new MaterialPropertyBlock();
        internal float ShownAppear = -1f;
        internal Color ShownTint;
        internal Vector4 ShownMotion;
        /// <summary>How many items and triangles are really in the renderers: what the session log reports.</summary>
        public int Drawn, Triangles;

        public void Add(Placement p) { p.Number = Rules.NextNumber(); Items.Add(p); Dirty = true; }
        /// <summary>Where the item of that number is now, or -1 when it has been taken.</summary>
        public int IndexOf(int number)
        {
            for (int i = 0; i < Items.Count; i++) if (Items[i].Number == number) return i;
            return -1;
        }
    }

    /// <summary>Spawns, scatters, modifies, removes and draws everything that is not ground, sky or a physics prop.</summary>
    public sealed partial class ObjectSystem
    {
        static readonly int AppearId = Shader.PropertyToID("_Appear"), TintId = Shader.PropertyToID("_Tint");
        static readonly int MotionId = Shader.PropertyToID("_Motion"), SwayId = Shader.PropertyToID("_Sway");

        public const int MaxSpawned = 140, MaxScatterCount = 300, MaxScatterTotal = 2500;

        readonly World _world;
        readonly Transform _root;
        // the same for every world: play with a Mac makes a new one of those each time that they begin anew, and nothing is ever set on these for one of them
        static Material _lit, _glow, _litBaked, _glowBaked;
        static Material _litPlus, _litPlusBaked;     // for meshes with a finish or a pattern; the plain ones where the headset cannot run it
        readonly Dictionary<string, Group> _groups = new Dictionary<string, Group>();
        readonly List<Group> _order = new List<Group>();
        readonly List<Group> _dying = new List<Group>();
        int _auto;

        public List<Group> Groups => _order;   // to be read only; the list itself, so walking it makes no garbage
        public Material LitMaterial => _lit;
        public Material GlowMaterial => _glow;
        /// <summary>What draws this mesh: the plain material, unless something on it has a finish or a pattern.</summary>
        public Material LitFor(Mesh mesh) => Finishes.On(mesh) ? _litPlus : _lit;
        /// <summary>For a mesh drawn on its own: one for what is solid, and one for what glows if anything on it does.</summary>
        public Material[] MaterialsFor(Mesh mesh) => mesh.subMeshCount > 1 ? new[] { LitFor(mesh), _glow } : new[] { LitFor(mesh) };
        public int Count => _order.Count;

        public ObjectSystem(World world)
        {
            _world = world;
            _root = new GameObject("Scenery").transform;
            _root.SetParent(world.transform, false);
            if (_lit != null) return;
            _lit = new Material(Shader.Find("ImagineVR/Lit")) { name = "ImagineLit" };
            _glow = new Material(Shader.Find("ImagineVR/Glow")) { name = "ImagineGlow" };
            _litBaked = new Material(_lit) { name = "ImagineLitBaked" };
            _glowBaked = new Material(_glow) { name = "ImagineGlowBaked" };
            _litBaked.EnableKeyword("IM_BAKED");
            _glowBaked.EnableKeyword("IM_BAKED");
            Shader plus = Shader.Find("ImagineVR/LitPlus");
            bool able = plus != null && plus.isSupported;
            _litPlus = able ? new Material(plus) { name = "ImagineLitPlus" } : _lit;
            _litPlusBaked = able ? new Material(plus) { name = "ImagineLitPlusBaked" } : _litBaked;
            if (able) _litPlusBaked.EnableKeyword("IM_BAKED");
        }

        // ------------------------------------------------------------------ bookkeeping

        public Group Get(string id) => id != null && _groups.TryGetValue(id, out Group g) ? g : null;

        /// <summary>The exact id, or every "id.part" piece of a sculpture.</summary>
        public List<Group> Matching(string id)
        {
            var result = new List<Group>();
            if (string.IsNullOrEmpty(id)) return result;
            if (_groups.TryGetValue(id, out Group exact)) { result.Add(exact); return result; }
            string prefix = id + ".";
            foreach (Group g in _order) if (g.Id.StartsWith(prefix, StringComparison.Ordinal)) result.Add(g);
            return result;
        }

        string NextId(string kind)
        {
            string id;
            do { id = kind + (++_auto); } while (_groups.ContainsKey(id));
            return id;
        }

        /// <summary>
        /// One id is one thing, or one asked-for group of copies, whatever it is made of: scenery,
        /// loose things, something given to hold. Whatever has the id now goes before the next is put
        /// there, by every way of making one. Scenery fades where it stood, with no body left to it.
        /// Only this very id: its "id.part" pieces are things of their own, as the server has it.
        /// </summary>
        public void Supersede(string id)
        {
            if (_groups.TryGetValue(id, out Group old)) Retire(old, 0.4f);
            _world.Props.Supersede(id);
        }

        public Group Begin(string id, string kind, Statement source, float seconds)
        {
            if (string.IsNullOrEmpty(id))
            {
                id = _world.Name(source) ?? NextId(kind);
                if (source != null) source.AutoId = id;
            }
            Supersede(id);
            var g = new Group { Id = id, Kind = kind, Source = source, AppearSeconds = Mathf.Max(0.2f, seconds) };
            _groups[id] = g;
            _order.Add(g);
            return g;
        }

        void Retire(Group g, float seconds)
        {
            if (g.Removing) return;
            g.Removing = true;
            g.AppearTarget = 0f;
            g.AppearSeconds = Mathf.Max(0.2f, seconds);
            if (_groups.TryGetValue(g.Id, out Group current) && current == g) _groups.Remove(g.Id);
            _order.Remove(g);
            _dying.Add(g);
            _replan = true;
            foreach (GameObject extra in g.Extras) if (extra != null) UnityEngine.Object.Destroy(extra);
            g.Extras.Clear();
        }

        /// <summary>How many things of a kind there are. The pieces of one sculpture ("robot.head", "robot.body") are one thing.</summary>
        public int CountKind(string kind)
        {
            var roots = new HashSet<string>();
            foreach (Group g in _order)
            {
                if (g.Kind != kind) continue;
                int dot = g.Id.IndexOf('.');
                roots.Add(dot > 0 ? g.Id.Substring(0, dot) : g.Id);
            }
            return roots.Count;
        }

        /// <summary>
        /// How high the tallest thing standing on the ground reaches, in metres above it. Something
        /// that flies has to clear this to be "over" a place and not in among it.
        /// </summary>
        public float Skyline()
        {
            float top = 0f;
            foreach (Group g in _order)
                foreach (Placement p in g.Items)
                    if (p.Mesh != null && p.Grounded) top = Mathf.Max(top, p.Position.y + p.Mesh.bounds.max.y * p.Scale.y);
            return top;
        }

        public int ScatterTotal()
        {
            int n = 0;
            // what grows on the ground by itself is not charged to what the user may ask for
            foreach (Group g in _order) if (g.Kind == "scatter" && !g.Id.StartsWith(World.Cover, System.StringComparison.Ordinal)) n += g.Items.Count;
            return n;
        }

        // ------------------------------------------------------------------ statements

        static Vector4 MotionFor(string name, AssetDef def)
        {
            switch (name)
            {
                case "bob": return new Vector4(0f, 0.25f, 1.4f, 0f);
                case "spin": return new Vector4(0f, 0f, 0f, 0.8f);
                case "hover": return new Vector4(0f, 0.18f, 1.1f, 0.35f);
                case "orbit": return new Vector4(0.12f, 0.4f, 0.7f, 0f);
                case "drift": return new Vector4(0.02f, 0.1f, 0.4f, 0f);
                default: return Vector4.zero;
            }
        }

        /// <summary>
        /// Living things get an object of their own that moves, in place of an instanced placement.
        /// `behavior` comes from the statement; some assets (a zombie) are alive without being told.
        /// Returns false when this one is not alive. Once the world has enough of them the rest are
        /// quietly left out, since one that stood frozen and could not be hit would look broken.
        /// </summary>
        public bool Enliven(Group g, AssetDef def, Vector3 position, float scale, string behavior = null)
        {
            if (!Lives(def, behavior) || !Application.isPlaying) return false;
            if (string.IsNullOrEmpty(behavior)) behavior = Creature.DefaultFor(def);
            int alive = 0;
            foreach (Group other in _order) foreach (GameObject extra in other.Extras) if (extra != null && extra.GetComponent<Creature>() != null) alive++;
            if (alive >= Creature.MaxLive) return true;
            g.Extras.Add(Creature.Create(_world, def, position, scale, g.Tint, behavior, g.Id));
            return true;
        }

        public const int MaxSolids = 240;
        /// <summary>The most boxes all those bodies are made of: once they are used up, what could be gone through is one box again.</summary>
        public const int MaxBoxes = 480;

        /// <summary>
        /// Gives one placement a body, so the user cannot walk or drive through it and thrown things
        /// bounce off it. Scenery has none by default: a forest of colliders would cost too much.
        /// </summary>
        public void Solidify(Group g, AssetDef def, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            if (!Application.isPlaying) return;
            Bodies(out int solids, out int boxes);
            if (solids >= MaxSolids) return;
            GameObject go = Stand("Solid", position, rotation, def.OnWater);
            go.transform.localScale = scale;
            Embody(go, def, MaxBoxes - boxes, PropSystem.Bouncy(0.2f));
            go.AddComponent<MadeOf>().Def = def;
            g.Extras.Add(go);
        }

        /// <summary>How many bodies scenery has been given, and the boxes they are made of.</summary>
        void Bodies(out int solids, out int boxes)
        {
            solids = boxes = 0;
            foreach (Group g in _order)
                foreach (GameObject extra in g.Extras)
                    if (extra != null && extra.name == "Solid") { solids++; if (extra.TryGetComponent(out Footing f)) boxes += f.Boxes; }
        }

        /// <summary>
        /// Gives a standing thing its body: one box round all of it, or, when there is a way through it,
        /// a box round each thing it is built of (while the world has boxes to spare for that). One that
        /// has a body keeps those of its boxes there is a use for, and what they feel like.
        /// </summary>
        static void Embody(GameObject go, AssetDef def, int spare, PhysicsMaterial feel)
        {
            List<Bounds> shapes = def.Shapes;
            bool open = shapes != null && shapes.Count <= spare;
            int count = open ? shapes.Count : 1;
            BoxCollider[] had = go.GetComponents<BoxCollider>();
            if (had.Length > 0) feel = had[0].sharedMaterial;
            for (int i = count; i < had.Length; i++) UnityEngine.Object.DestroyImmediate(had[i]);      // (at once: it may be made again in this same frame)
            for (int i = 0; i < count; i++)
            {
                Bounds b = open ? shapes[i] : def.Bounds;
                BoxCollider box = i < had.Length ? had[i] : go.AddComponent<BoxCollider>();
                box.center = b.center;
                box.size = open ? b.size : Vector3.Max(b.size, Vector3.one * 0.05f);
                box.sharedMaterial = feel;
            }
            if (go.TryGetComponent(out Footing f)) f.Boxes = count;
        }

        /// <summary>Where something at this place really is: its height is above the ground, the floor or (for what floats) the water there.</summary>
        public Vector3 Foot(Vector3 at, bool onWater)
        {
            float ground = _world.SurfaceHeight(at.x, at.z), water = _world.Terrain.WaterY;
            if (onWater && !float.IsNaN(water) && ground < water) ground = water;
            return new Vector3(at.x, ground + at.y, at.z);
        }

        /// <summary>An empty object to stand beside the scenery at a placement, and to stay with it when the ground changes.</summary>
        public GameObject Stand(string name, Vector3 at, Quaternion rotation, bool onWater)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_world.transform, false);
            go.transform.SetPositionAndRotation(Foot(at, onWater), rotation);
            Footing f = go.AddComponent<Footing>();
            f.Above = at.y;
            f.OnWater = onWater;
            return go;
        }

        /// <summary>Everything stood beside a group's scenery goes where the scenery is drawn.</summary>
        void Settle(Group g)
        {
            foreach (GameObject extra in g.Extras)
            {
                if (extra == null || !extra.TryGetComponent(out Footing f)) continue;
                Vector3 at = extra.transform.position, to = Foot(new Vector3(at.x, f.Above, at.z), f.OnWater);
                if (Mathf.Abs(to.y - at.y) > 0.0001f) extra.transform.position = to;
            }
        }

        static float Fit(AssetDef def)
        {
            Bounds b = def.Bounds;
            return Mathf.Max(b.extents.x, b.extents.z);
        }

        public Group Spawn(Statement s)
        {
            string name = s.Str("asset", "cube");
            AssetDef def = Library.FindAsset(name);
            bool standIn = def == null;
            if (standIn) def = Library.Asset("cube");
            def = Finishes.Dress(def, s);
            if (CountKind("spawn") >= MaxSpawned && Matching(RootOf(s.Str("id"))).Count == 0)
            {
                _world.Note("object limit reached, skipped one");
                _world.Placed(s, name, null, false, Vector3.zero, "there are as many things here as there can be");
                return null;
            }

            Vector3 scale = s.Scale("scale", 1f);
            float footprint = Fit(def) * Mathf.Max(scale.x, scale.z);
            Vector3 pos;
            bool free = false;   // exact position requested: do not push it out of the safe area
            if (s.TryVec3("at", out Vector3 at))
            {
                pos = at;
                free = true;
            }
            else
            {
                string place = s.Str("place", "front");
                float d = s.Num("distance", 4f);
                if (place != "center" && place != "above") d = Mathf.Max(d, Mathf.Min(footprint + 1.2f, 40f));
                switch (place)
                {
                    case "left": pos = new Vector3(-d, 0f, 0f); break;
                    case "right": pos = new Vector3(d, 0f, 0f); break;
                    case "behind": pos = new Vector3(0f, 0f, -d); break;
                    case "center": pos = Vector3.zero; free = true; break;
                    case "above": pos = new Vector3(0f, Mathf.Max(d, 3f), 0f); free = true; break;
                    default: pos = new Vector3(0f, 0f, d); break;
                }
                pos.y += s.Num("height", 0f);
            }
            if (!free && def.Airborne && pos.y < 1f) pos.y = 6f;

            // all of that is worked out around the user, and put where they actually are
            Pose frame = s.Frame(), room = frame;
            // a room that is not there is no reason to place nothing: the thing goes in front of the user as any other would
            bool indoors = s.Has("room") && _world.Structures.TryRoomPose(s.Str("room"), out room);
            if (indoors) frame = room;      // measured from the middle of its floor and along its walls

            // A thing turns to face the user. A plain shape does not: it is a building block (a lane, a
            // wall, a counter) and lies square to them, its width across and its depth away as written.
            // Turned to face them, every stretched block off to one side came out skewed. And in a room nothing
            // turns to the user: it stands square to the walls.
            s.TryVec3("rot", out Vector3 euler);
            Vector3 At(Vector3 put)
            {
                Vector3 at = Statement.InWorld(frame, put);
                if (indoors) at.y -= _world.SurfaceHeight(at.x, at.z);
                return at;
            }
            List<Pose> Lay(Vector3 put)
            {
                float yaw = (indoors || def.Primitive ? 0f : Mathf.Atan2(-put.x, -put.z) * Mathf.Rad2Deg) + s.Num("rot_y", 0f);
                return Copies(s, frame.rotation, At(put), frame.rotation * Quaternion.Euler(euler.x, yaw + euler.y, euler.z), RowClear(def, scale));
            }
            List<Pose> copies = Lay(pos);
            bool loose = (s.Flag("physics") || def.Held != null) && _world.Props != null && (def.Prop || def.Primitive);
            // someone with a persona or a name is alive even standing still: they turn to face the user and can be spoken to
            string behavior = (s.Has("persona") || s.Has("name") || s.Has("says")) && (!s.Has("behavior") || s.Str("behavior") == "still") ? "guard" : s.Str("behavior");

            // what has a body does not come up round the user: it is put beside them, or left out (see Beside)
            if (!_world.Again) s.Fields.Remove(TookKey);
            bool firm = loose ? Largest(def, scale) >= Kicked : s.Flag("solid") && !Lives(def, behavior) && !s.TryPath("path", out _);

            // what is to stand on something goes there or nowhere (see Rest)
            bool rests = !string.IsNullOrEmpty(s.Str("on"));
            if (rests && s.Str(TookKey) != LeftOut)
            {
                Pose spot = default;
                string why = !loose && Lives(def, behavior) ? "whoever walks about stands on the ground" : null;
                if (why == null && Rest(s, def, scale, loose, firm, out spot, out why)) { copies = new List<Pose> { spot }; pos = spot.position; }
                else
                {
                    s.Fields[TookKey] = LeftOut;
                    if (s.Has("id")) Supersede(s.Str("id"));
                    why = "it was not put on the " + s.Str("on").Replace('_', ' ') + ": " + why;
                    _world.Note("the " + name.Replace('_', ' ') + ": " + why);
                    _world.Placed(s, name, null, false, Vector3.zero, why);
                    return null;
                }
            }
            if (firm && !rests && copies.Exists(copy => InUser(def, Foot(copy.position, def.OnWater), copy.rotation, scale)))
            {
                if (Beside(s.Str("id"), def, scale, frame.rotation, Lay, ref pos))
                {
                    copies = Lay(pos);
                    foreach (string key in new[] { "place", "distance", "height" }) s.Fields.Remove(key);
                    s.Fields["at"] = List(pos);
                    s.Fields[TookKey] = Aside;
                }
                else
                {
                    s.Fields[TookKey] = LeftOut;
                    _world.Note("the " + name.Replace('_', ' ') + " was left out: it would have shut you in, and there is no room for it beside you");
                }
            }
            string took = s.Str(TookKey);
            if (took == LeftOut)
            {
                if (s.Has("id")) Supersede(s.Str("id"));
                _world.Placed(s, name, null, false, rests ? pos : At(pos), rests ? "there was nowhere on that for it" : "the user stands there, and there is no room for it beside them");
                return null;
            }
            Vector3 put = pos;
            if (!rests) pos = At(put);
            // where it went is told as its statement measures it: in a room by the room
            _world.Placed(s, name, def, standIn, pos, null, moved: rests ? Told(s, pos, def.OnWater) : took != Aside || indoors != s.Has("room") ? (Vector3?)null : indoors ? put : pos);

            if (loose)
            {
                _world.Props.SpawnPhysics(s, def, copies, scale, rests);
                return null;
            }

            Group g = Begin(s.Str("id"), "spawn", s, s.T(0.9f));
            g.Asset = def.Id;
            if (s.TryColor("tint", out Color tint)) g.Tint = tint;
            g.Motion = MotionFor(s.Str("motion", "none"), def);
            if (Application.isPlaying && s.TryPath("path", out List<Vector3> points))
            {
                // it travels: a car in traffic, a rival on a track, a ship crossing the bay. A row of them
                // travels the same route, each as far to the side of it as it stands in the row.
                var shifted = new List<Vector3>(points.Count);
                for (int i = 0; i < copies.Count && i < Creature.MaxLive; i++)
                {
                    shifted.Clear();
                    foreach (Vector3 point in points) shifted.Add(point + (copies[i].position - pos));
                    Route route = _world.RouteThrough(shifted, s.Flag("loop", true));
                    GameObject mover = Mover.Create(_world, def, route, Mathf.Clamp(s.Num("speed", 4f), 0.1f, 40f), s.Num("start", 0f), scale, g.Tint, g.Id);
                    mover.GetComponent<Mover>().Member = i;
                    g.Extras.Add(mover);
                }
            }
            else
            {
                foreach (Pose copy in copies)
                {
                    if (Enliven(g, def, copy.position, scale.y, behavior)) continue;     // as many creatures as copies
                    // a piece that turns on its own (sails, a fan) is drawn apart, turning; the rest goes in with the scenery
                    g.Add(new Placement { Mesh = def.SceneryMesh, Position = copy.position, Rotation = copy.rotation, Scale = scale, Tint = Color.white, Grounded = true, OnWater = def.OnWater });
                    if (s.Flag("solid")) Solidify(g, def, copy.position, copy.rotation, scale);
                }
            }
            if (standIn) _world.AddLabel(g, name.Replace('_', ' '), pos, def.Bounds.size.y * scale.y + 0.35f);
            if (!_world.Again) foreach (Group o in Standing(g.Id)) Reseat(o, s);      // (it takes the place of what they stood on)
            return g;
        }

        public const int MaxRepeat = 40;

        /// <summary>
        /// Where one `spawn` stands. Usually a single place, but `repeat` makes a run of copies,
        /// each a `step` on from the last, measured as the user sees it: right, up, away (a flight of
        /// stairs, a colonnade, a row of houses, a stack), and `ring` stands them in a circle of that
        /// radius, facing its middle (a stone circle, an arena of seats, a ring of torches). `facing`
        /// is which way that is: the user's, or for what is put in a room the room's.
        /// One statement, one object to the limits, however many copies.
        /// </summary>
        /// <summary>
        /// The least a row of copies of this may step along the ground without one standing inside
        /// the next. Nothing for a plain shape: those are stretched and stacked into steps, walls and
        /// floors on purpose.
        /// </summary>
        static float RowClear(AssetDef def, Vector3 scale)
        {
            if (def.Primitive) return 0f;
            Bounds b = def.Bounds;
            return Mathf.Min(b.size.x * scale.x, b.size.z * scale.z) * 0.95f;
        }

        static List<Pose> Copies(Statement s, Quaternion facing, Vector3 pos, Quaternion rot, float clear)
        {
            var copies = new List<Pose>();
            int n = Mathf.Clamp(s.Int("repeat", 1), 1, MaxRepeat);
            float ring = s.Num("ring", 0f);
            if (n < 2 || (ring <= 0f && !s.Has("step"))) { copies.Add(new Pose(pos, rot)); return copies; }
            s.TryVec3("step", out Vector3 step);
            // a row along the ground written tighter than the things are wide is opened out to fit them
            float run = new Vector2(step.x, step.z).magnitude;
            if (ring <= 0f && Mathf.Abs(step.y) < 0.01f && run > 0.01f && run < clear) step *= clear / run;
            if (ring > 0f && clear > 0f) ring = Mathf.Max(ring, clear * n / (2f * Mathf.PI));
            for (int i = 0; i < n; i++)
            {
                if (ring > 0f)
                {
                    Quaternion around = Quaternion.Euler(0f, i * 360f / n, 0f);
                    Vector3 spoke = facing * (around * Vector3.forward);
                    // each one turned to look at the middle, then by whatever turn the statement gave it
                    copies.Add(new Pose(pos + spoke * ring + Vector3.up * (step.y * i), Quaternion.LookRotation(-spoke) * Quaternion.Inverse(facing) * rot));
                }
                // (not in the object's own directions: it faces the user, so its right is their left)
                else copies.Add(new Pose(pos + facing * (step * i), rot));
            }
            return copies;
        }

        // ------------------------------------------------------------------ getting in and on things

        /// <summary>Something made to carry someone: a vehicle, an animal, anything that flies when ridden. A planet floats too, but is there to be looked at.</summary>
        public static bool Rideable(AssetDef def)
        {
            return def != null && !def.Primitive && !Library.IsBody(def.Id) && (def.Category == "vehicles" || def.Category == "animals" || def.FliesRidden);
        }

        /// <summary>
        /// The nearest thing to ride that a hand is pointing at: any parked car, tethered horse or
        /// landed saucer standing in the world, whichever statement put it there.
        /// </summary>
        public bool PointedAt(Vector3 origin, Vector3 direction, float reach, out Group group, out int index)
        {
            group = null; index = -1;
            float best = float.MaxValue;
            foreach (Group g in _order)
            {
                AssetDef def = g.Asset != null ? Library.FindAsset(g.Asset) : null;
                if (!Rideable(def)) continue;
                Bounds b = def.Bounds;
                for (int i = 0; i < g.Items.Count; i++)
                {
                    Placement p = g.Items[i];
                    if (!p.Grounded) continue;
                    float size = Mathf.Max(p.Scale.x, p.Scale.y, p.Scale.z) * g.Scale;
                    float radius = Mathf.Max(b.extents.magnitude * size * 0.6f, 0.5f);
                    Vector3 centre = Foot(p.Position, p.OnWater) + Vector3.up * (b.center.y * size);
                    float along = Vector3.Dot(centre - origin, direction);
                    if (along < -radius || along > reach + radius) continue;
                    float off = (origin + direction * Mathf.Max(along, 0f) - centre).magnitude;
                    if (off < radius && along < best) { best = along; group = g; index = i; }
                }
            }
            return group != null;
        }

        static bool Stacked(Group g, Vector3 at)
        {
            foreach (Placement other in g.Items) if (Flat(other.Position - at).sqrMagnitude < 0.01f) return true;
            return false;
        }

        /// <summary>Takes one standing thing out of the world (it is about to be ridden away), with the body it was given.</summary>
        public Placement Take(Group g, int index)
        {
            Placement p = g.Items[index];
            g.Items.RemoveAt(index);
            g.Dirty = g.Taken = true;
            for (int i = g.Extras.Count - 1; i >= 0; i--)
            {
                GameObject extra = g.Extras[i];
                if (extra == null || extra.name != "Solid" && !extra.name.StartsWith("Look_", System.StringComparison.Ordinal) && !extra.name.StartsWith("Turning_", System.StringComparison.Ordinal)) continue;
                if (Flat(extra.transform.position - p.Position).sqrMagnitude > 0.01f) continue;
                // of a stack, only the one taken: its neighbours above and below keep their bodies
                if (!Footing.For(extra, p) && Stacked(g, p.Position)) continue;
                UnityEngine.Object.Destroy(extra);
                g.Extras.RemoveAt(i);
            }
            return p;
        }

        /// <summary>Leaves a thing standing where its rider got off it, to be got back onto.</summary>
        public Group Park(AssetDef def, Vector3 position, float yaw, Color tint, float over = 0f, int number = 0)
        {
            Group g = Begin("parked_" + def.Id, "spawn", Statement.Make("spawn", "id", "parked_" + def.Id, "asset", def.Id), 0.3f);
            g.Asset = def.Id;
            g.Tint = tint;
            var parked = new Placement { Number = number, Mesh = def.Mesh, Position = new Vector3(position.x, over, position.z), Rotation = Quaternion.Euler(0f, yaw, 0f), Scale = Vector3.one, Tint = Color.white, Grounded = true, OnWater = def.OnWater };
            if (number > 0) Put(g, parked);
            else g.Add(parked);
            return g;
        }

        static string RootOf(string id)
        {
            int dot = id != null ? id.IndexOf('.') : -1;
            return dot > 0 ? id.Substring(0, dot) : id;
        }

        public Group Scatter(Statement s)
        {
            string name = s.Str("asset", "cube");
            AssetDef def = Library.FindAsset(name);
            bool standIn = def == null;
            if (def == null) def = Library.Asset("cube");
            def = Finishes.Dress(def, s);
            int count = Mathf.Clamp(s.Int("count", 12), 1, MaxScatterCount);

            if (s.Flag("physics") && _world.Props != null && (def.Prop || def.Primitive))
            {
                int stand = _world.Props.ScatterPhysics(s, def, count);
                _world.Placed(s, name, def, standIn, s.Frame().position, stand > 0 ? null : "there is no room for it there", stand);
                return null;
            }

            Group existing = Get(s.Str("id"));
            int room = MaxScatterTotal - ScatterTotal() + (existing != null ? existing.Items.Count : 0);
            if (count > room)
            {
                if (room <= 0)
                {
                    _world.Note("the world is full, skipped a scatter");
                    if (!s.Str("id", "").StartsWith(World.Cover, System.StringComparison.Ordinal)) _world.Placed(s, name, null, false, Vector3.zero, "the world is full");
                    return null;
                }
                count = room;
            }

            Group g = Begin(s.Str("id"), "scatter", s, s.T(1.6f));
            g.Asset = def.Id;
            if (s.TryColor("tint", out Color tint)) g.Tint = tint;
            g.Motion = MotionFor(s.Str("motion", def.Airborne ? "orbit" : "none"), def);
            string none = Populate(g, s, def, count);
            if (!g.Id.StartsWith(World.Cover, System.StringComparison.Ordinal))
            {
                // where the nearest one actually stands, not where the scatter was centred
                Vector3 nearest = s.Frame().position;
                float best = float.MaxValue;
                Vector3 user = _world.Player.Eyes;
                foreach (Placement p in g.Items) { float d = Flat(p.Position - user).sqrMagnitude; if (d < best) { best = d; nearest = p.Position; } }
                foreach (GameObject extra in g.Extras) if (extra != null) { float d = Flat(extra.transform.position - user).sqrMagnitude; if (d < best) { best = d; nearest = extra.transform.position; } }
                _world.Placed(s, name, def, standIn, nearest, none,
                    g.Items.Count, g.Extras.Count);
            }
            return g;
        }

        /// <summary>How much ground one of these takes: the radius of the circle it is kept clear by.</summary>
        static float Radius(AssetDef def)
        {
            Bounds b = def.Bounds;
            // something long and thin (a bus, a fence) is not given a circle as wide as it is long
            return Mathf.Lerp(Mathf.Min(b.extents.x, b.extents.z), Mathf.Max(b.extents.x, b.extents.z), 0.75f);
        }

        /// <summary>
        /// The circles of ground already taken by what other statements put down: x, z, radius. Only
        /// things of some size that stand up from the ground count: not grass, not a plain shape laid
        /// as a floor or a road, not what flies.
        /// </summary>
        List<Vector4> Standing(Group self)
        {
            var result = new List<Vector4>();
            foreach (Group g in _order)
            {
                if (g == self || g.Id.StartsWith(World.Cover, StringComparison.Ordinal)) continue;
                AssetDef def = g.Asset != null ? Library.FindAsset(g.Asset) : null;
                // what lies flat (a road, a rug, a marking) is stood on, not stood clear of
                if (def == null || def.Primitive || def.Airborne || def.Bounds.size.y < 0.3f) continue;
                float radius = Radius(def);
                foreach (Placement p in g.Items)
                {
                    float r = radius * Mathf.Max(p.Scale.x, p.Scale.z) * g.Scale;
                    if (r >= 0.5f && p.Grounded && p.Position.y < 1f) result.Add(new Vector4(p.Position.x, p.Position.z, r, 0f));
                }
            }
            return result;
        }

        static float Yaw(string side) => side == "east" ? 90f : side == "south" ? 180f : side == "west" ? 270f : 0f;

        /// <summary>
        /// Where many of one thing stand in a room. `rows`: a tidy grid across the floor, all facing
        /// one way, with an aisle down the middle when the room is wide enough for one (desks, seats,
        /// beds, pews). `walls`: lined up against the walls, facing in, clear of the doorways
        /// (lockers, shelves, machines). Otherwise spread over the floor, clear of each other and of
        /// the doorways. A grid depends only on the room and the count, so two scatters of the same
        /// count pair up: chairs shifted a little by `at` sit behind their desks.
        /// Any of them that would be in the way there goes elsewhere in the room, or is left out (see Fitted).
        /// Positions come back in the world, with y as height above the room's floor.
        /// </summary>
        public List<Pose> InRoom(StructureSystem.Room room, Pose pose, Statement s, AssetDef def, int count, float sMin, float sMax, System.Random rng)
        {
            List<Pose> spots = Arranged(room, pose, s, def, count, sMin, sMax, rng);
            bool walls = s.Str("arrange") == "walls";
            spots = Fitted(room, pose, s, def, spots, walls ? Mathf.Max(sMin, sMax) : (sMin + sMax) * 0.5f, Mathf.Max(sMin, sMax));
            if (spots.Count < count && !_world.Again) _world.Note((walls ? "the walls have room for " : "there is room for ") + spots.Count + " of the " + count + " (" + s.Str("asset", def.Id) + ")");
            return spots;
        }

        List<Pose> Arranged(StructureSystem.Room room, Pose pose, Statement s, AssetDef def, int count, float sMin, float sMax, System.Random rng)
        {
            string arrange = s.Str("arrange", "loose");
            float gap = s.Has("gap") ? Mathf.Clamp(s.Num("gap"), 0f, 40f) : -1f;
            // side by side along a wall there is no slack for the bigger ones
            float scale = arrange == "walls" ? Mathf.Max(sMin, sMax) : (sMin + sMax) * 0.5f;
            var spots = new List<Pose>();
            Bounds b = def.Bounds;
            float half = Mathf.Max(b.extents.x, b.extents.z) * scale, wide = b.size.x * scale, deep = b.size.z * scale;
            s.TryVec3("at", out Vector3 shift);
            void Put(float x, float z, float yaw)
            {
                var local = new Vector3(x + shift.x, 0f, z + shift.z);
                Vector3 world = pose.position + pose.rotation * local;
                spots.Add(new Pose(new Vector3(world.x, shift.y, world.z), pose.rotation * Quaternion.Euler(0f, yaw + s.Num("rot_y", 0f), 0f)));
            }

            if (arrange == "rows")
            {
                string face = s.Str("face", "north");
                bool sideways = face == "east" || face == "west";
                float across = (sideways ? room.Size.z : room.Size.x) - 1.2f, along = (sideways ? room.Size.x : room.Size.z) - 1.6f;
                across = Mathf.Max(across, 0.5f); along = Mathf.Max(along, 0.5f);
                int cols = Mathf.Clamp(Mathf.RoundToInt(Mathf.Sqrt(count * across / along)), 1, count);
                cols = Mathf.Min(cols, Mathf.Max(1, Mathf.FloorToInt(across / Mathf.Max(wide * 1.05f, 0.1f))));
                bool aisle = across >= 4f && cols >= 2;
                if (aisle) { across -= 1.1f; cols = Mathf.Max(2, cols - cols % 2); }
                int lines = Mathf.Min(Mathf.CeilToInt(count / (float)cols), Mathf.Max(1, Mathf.FloorToInt(along / Mathf.Max(deep * 1.05f, 0.1f))));
                float pitchX = Mathf.Min(across / cols, gap >= 0f ? wide + gap : 2.2f), pitchZ = Mathf.Min(along / lines, gap >= 0f ? deep + gap : 2.2f);
                Quaternion turn = Quaternion.Euler(0f, Yaw(face), 0f);
                for (int i = 0; i < Mathf.Min(count, cols * lines); i++)
                {
                    int c = i % cols, line = i / cols;
                    float x = (c - (cols - 1) * 0.5f) * pitchX;
                    if (aisle) x += x < 0f ? -0.55f : 0.55f;
                    // the first line is the one nearest what they all face
                    Vector3 at = turn * new Vector3(x, 0f, ((lines - 1) * 0.5f - line) * pitchZ);
                    Put(at.x, at.z, Yaw(face));
                }
                return spots;
            }

            if (arrange == "walls")
            {
                // every stretch of wall something can stand against: not the corners, not a doorway
                var runs = new List<(string side, float lo, float hi, int holds)>();
                float total = 0f, apiece = Mathf.Max(wide + (gap >= 0f ? gap : 0.06f), 0.01f), reach = deep + 0.14f;
                void Run(string side, float lo, float hi)
                {
                    if (hi - lo < wide) return;
                    // the gap is only between them: one needs no more wall than its own width
                    runs.Add((side, lo, hi, 1 + Mathf.FloorToInt((hi - lo - wide + 0.001f) / apiece)));
                    total += hi - lo;
                }
                // the wall ahead as they come in is filled first
                foreach (string side in new[] { "north", "west", "east", "south" })
                {
                    bool ends = side == "north" || side == "south";
                    float width = (ends ? room.Size.x : room.Size.z) - 0.6f - deep * 2f, across = ends ? room.Size.z : room.Size.x;
                    string opposite = side == "north" ? "south" : side == "south" ? "north" : side == "west" ? "east" : "west";
                    // too deep for the room, or for what already lines the wall across from this one
                    if (reach > across - 0.14f || (reach * 2f > across && runs.Exists(o => o.side == opposite))) continue;
                    // a doorway in this wall, or one across the room that they would reach
                    if (room.OpenSides.Contains(side) || (room.OpenSides.Contains(opposite) && reach > across - 1f)) { Run(side, -width / 2f, -1f); Run(side, 1f, width / 2f); }
                    else Run(side, -width / 2f, width / 2f);
                }
                // The count is shared out before anything is spaced: each goes where there is most wall
                // for one more. (Spaced first, one or two were less than one to every wall: an empty room.)
                var share = new int[runs.Count];
                int stood = 0;
                for (; stood < count; stood++)
                {
                    int most = -1;
                    float roomiest = 0f;
                    for (int k = 0; k < share.Length; k++)
                    {
                        float each = (runs[k].hi - runs[k].lo) / (share[k] + 1);
                        if (share[k] < runs[k].holds && each > roomiest + 0.001f) { most = k; roomiest = each; }
                    }
                    if (most < 0) break;
                    share[most]++;
                }
                for (int k = 0; k < share.Length; k++)
                {
                    var run = runs[k];
                    // the same distance apart on every wall, closer only where a wall has more than its even share
                    float pitch = Mathf.Max(Mathf.Min((run.hi - run.lo) / Mathf.Max(share[k], 1), total / count), apiece);
                    float off = (run.side == "north" || run.side == "south" ? room.Size.z : room.Size.x) / 2f - reach + deep / 2f;
                    for (int i = 0; i < share[k]; i++)
                    {
                        Vector3 at = Quaternion.Euler(0f, Yaw(run.side), 0f) * new Vector3((run.lo + run.hi) / 2f + (i - (share[k] - 1) / 2f) * pitch, 0f, off);
                        Put(at.x, at.z, Yaw(run.side) + 180f);   // its back to the wall
                    }
                }
                return spots;
            }

            // loose: anywhere on the floor that is clear of the others and of the ways in and out
            float spanX = Mathf.Max(room.Size.x / 2f - half - 0.3f, 0f), spanZ = Mathf.Max(room.Size.z / 2f - half - 0.3f, 0f);
            float apart = half * 2f + (gap >= 0f ? gap : Mathf.Min(half * 0.5f, 0.4f));
            var placed = new List<Vector2>();
            for (int i = 0; i < count; i++)
                for (int attempt = 0; attempt < 40; attempt++)
                {
                    var at = new Vector2(((float)rng.NextDouble() * 2f - 1f) * spanX, ((float)rng.NextDouble() * 2f - 1f) * spanZ);
                    bool clear = true;
                    foreach (Vector2 other in placed) if ((other - at).sqrMagnitude < apart * apart) { clear = false; break; }
                    foreach (string side in room.OpenSides)
                    {
                        Vector3 door = Quaternion.Euler(0f, Yaw(side), 0f) * new Vector3(0f, 0f, (side == "north" || side == "south" ? room.Size.z : room.Size.x) / 2f);
                        if ((new Vector2(door.x, door.z) - at).magnitude < 1.3f + half) clear = false;
                    }
                    if (!clear) continue;
                    placed.Add(at);
                    Put(at.x, at.y, (float)rng.NextDouble() * 360f);
                    break;
                }
            return spots;
        }

        /// <summary>How far from the user things are scattered when nobody says how far.</summary>
        const float Near = 108f;

        /// <summary>The furthest from the user that a scatter asked for out to `rMax` may be: no further than ever on ordinary ground, and as far as was asked where there is more of it.</summary>
        static float Outermost(float rMax) => World.Radius > 120f ? Mathf.Max(rMax, Near) : Near;

        // The pitch the first rows of big things were laid at. Later rows of a like size fall on the
        // same grid, so the lanes between one statement's blocks line up with the next one's.
        float _rowPitch;

        /// <summary>
        /// Rows over open ground: a square grid with lanes between, squared up to the way the user
        /// faced: city blocks with streets to drive down, an orchard, a car park, graves, tents, an
        /// army. The user stands where two lanes cross. Nearest places first.
        /// </summary>
        List<Pose> InRows(Pose frame, AssetDef def, int count, float gap, float scale, string area, float rMin, float rMax, System.Random rng)
        {
            Bounds b = def.Bounds;
            float span = Mathf.Max(b.size.x, b.size.z) * scale;
            float pitch = span + (gap >= 0f ? gap : Mathf.Clamp(span * 0.8f, 1f, 14f));
            if (gap < 0f && span >= 3f)
            {
                if (_rowPitch > 0f && span <= _rowPitch - 3f && span >= _rowPitch * 0.3f) pitch = _rowPitch;
                else _rowPitch = pitch;
            }
            float far = Outermost(rMax), rim = Mathf.Max(World.Radius - 8f - span * 0.5f, 0f);     // (the user may go no nearer to the edge than that)
            Vector3 middle = Quaternion.Inverse(frame.rotation) * -frame.position;     // of the world, as the user has it
            bool Lies(Vector3 cell, float d)
            {
                if (d + span * 0.5f > far || d < rMin || d > rMax || d < World.SafeRadius + span * 0.5f) return false;
                if ((area == "front" && cell.z < 0f) || (area == "behind" && cell.z > 0f) || (area == "left" && cell.x > 0f) || (area == "right" && cell.x < 0f)) return false;
                return area != "edges" || rMax < Near || d >= 60f;   // far off, unless a reach of its own was given
            }
            // more places than asked for are offered: some will turn out to be taken, or under water
            int reach = Mathf.Min(Mathf.CeilToInt(Near / pitch), 40), offered = count * 2 + 8;
            var cells = new List<Vector3>();
            for (int i = -reach; i < reach; i++)
                for (int j = -reach; j < reach; j++)
                {
                    var cell = new Vector3((i + 0.5f) * pitch, 0f, (j + 0.5f) * pitch);
                    float d = cell.magnitude;
                    if (d + span * 0.5f <= Near && Lies(cell, d)) cells.Add(cell);
                }
            cells.Sort((p, q) => p.sqrMagnitude.CompareTo(q.sqrMagnitude));
            cells.RemoveAll(cell => (cell - middle).sqrMagnitude > rim * rim);
            // that looks no further than so many lanes from the user, and no further than anyone sees on ordinary ground
            float seen = Mathf.Min(reach * pitch, Near - span * 0.5f);
            if (seen < Mathf.Min(rMax, far - span * 0.5f) && (cells.Count < offered || cells[offered - 1].magnitude > seen))
                cells = Further(Mathf.Max(pitch, 0.1f), Mathf.Max(rMin, World.SafeRadius + span * 0.5f), Mathf.Min(rMax, far - span * 0.5f), offered, middle, rim, Lies);
            var spots = new List<Pose>();
            for (int k = 0; k < cells.Count && k < offered; k++)
                spots.Add(new Pose(Statement.InWorld(frame, cells[k]), frame.rotation * Quaternion.Euler(0f, rng.Next(4) * 90f, 0f)));
            return spots;
        }

        /// <summary>
        /// The places of a grid between `from` and `to` from the user, nearest first and at least `enough` of them if there are.
        /// It goes outwards a ring at a time, and along each lane only as far as there is ground, so that it costs
        /// what so many places cost and not what so wide a world would.
        /// </summary>
        static List<Vector3> Further(float pitch, float from, float to, int enough, Vector3 middle, float rim, Func<Vector3, float, bool> lies)
        {
            var cells = new List<Vector3>();
            void Lane(float x, float low, float high, float near, float next)
            {
                float across = rim * rim - (x - middle.x) * (x - middle.x);
                if (across < 0f) return;
                across = Mathf.Sqrt(across);
                high = Mathf.Min(high, middle.z + across);
                for (int j = Mathf.CeilToInt(Mathf.Max(low, middle.z - across) / pitch - 0.5f); (j + 0.5f) * pitch <= high; j++)
                {
                    var cell = new Vector3(x, 0f, (j + 0.5f) * pitch);
                    float d = cell.magnitude;
                    if (d >= near && (d < next || next == to) && lies(cell, d)) cells.Add(cell);
                }
            }
            float ring = enough * pitch * pitch;       // of ground
            to = Mathf.Min(to, middle.magnitude + rim);
            for (float near = from, next; near < to && cells.Count < enough; near = next, ring *= 2f)
            {
                next = Mathf.Min(Mathf.Sqrt(near * near + ring), to);
                int lanes = Mathf.CeilToInt(next / pitch);
                for (int i = -lanes; i < lanes; i++)
                {
                    float x = (i + 0.5f) * pitch, outer = next * next - x * x, inner = near * near - x * x;
                    if (outer < 0f) continue;
                    outer = Mathf.Sqrt(outer);
                    inner = inner > 0f ? Mathf.Sqrt(inner) : 0f;
                    // (no place lies on the middle line, so none is met twice)
                    Lane(x, -outer - 0.01f, -inner + 0.01f, near, next);
                    Lane(x, inner - 0.01f, outer + 0.01f, near, next);
                }
            }
            // those as near as each other always in the same order
            cells.Sort((p, q) =>
            {
                int nearer = p.sqrMagnitude.CompareTo(q.sqrMagnitude);
                return nearer != 0 ? nearer : p.x != q.x ? p.x.CompareTo(q.x) : p.z.CompareTo(q.z);
            });
            return cells;
        }

        /// <summary>
        /// What a statement says of how it fell, once something had to give way: of a scatter how its things came to their places (see
        /// Populate) or in a room what they are (see Fitted), of a spawn that it was moved or left out. Only for the headset: neither
        /// the model nor the server hears of it.
        /// </summary>
        internal const string TookKey = "_took";
        /// <summary>How many more places are looked at for one thing when those it was offered were good but for what may not be blocked.</summary>
        internal const int Spare = 30;

        /// <summary>
        /// How each thing of a scatter came to its place, written down where something gave way: how many places it was offered, and
        /// after those how many `more`, for the one it had would have been in the way. Put up again they go there, whatever is in the
        /// way by then.
        /// </summary>
        internal sealed class Fall
        {
            /// <summary>In place of how many more: that there was nowhere for it, and that it would have been in the way wherever it went.</summary>
            public const int Nowhere = -1, Shut = -2;
            const string Tally = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
            readonly Statement _of;
            readonly bool _again;
            readonly string _told;
            readonly StringBuilder _took = new StringBuilder();
            int _read;
            public bool Gave;

            public Fall(Statement s, bool again) { _of = s; _again = again; _told = again ? s.Str(TookKey) : null; }

            /// <summary>Is it known of the next thing?</summary>
            public bool Next(out int offers, out int more)
            {
                offers = more = 0;
                if (_told == null || _read >= _told.Length) return false;
                offers = Mathf.Max(Tally.IndexOf(_told[_read++]), 0);
                char then = _read < _told.Length ? _told[_read] : '0';
                if (then != '-' && then != '!' && then != '+') return true;
                _read++;
                more = then == '-' ? Nowhere : then == '!' ? Shut : _read < _told.Length ? Mathf.Max(Tally.IndexOf(_told[_read++]), 0) : 0;
                return true;
            }

            public void Add(int offers, int more)
            {
                _took.Append(Tally[offers]);
                if (more < 0) _took.Append(more == Nowhere ? '-' : '!'); else if (more > 0) _took.Append('+').Append(Tally[more]);
            }

            /// <summary>What the further places for one thing are drawn from: of its own, so that the others go where they would have gone.</summary>
            public static System.Random More(int seed, int i) => new System.Random(unchecked(seed * 31 + i + 1));

            public void Write() { if (Gave) _of.Fields[TookKey] = _took.ToString(); else if (!_again) _of.Fields.Remove(TookKey); }
        }

        /// <summary>Would this be alive (see Enliven)?</summary>
        static bool Lives(AssetDef def, string behavior)
        {
            if (string.IsNullOrEmpty(behavior)) behavior = Creature.DefaultFor(def);
            return behavior != null && behavior != "still";
        }

        /// <summary>Fills a scatter. The same seed always gives the same first N positions, so raising the count only adds.</summary>
        /// <returns>Why there is not one of them, if there is not.</returns>
        string Populate(Group g, Statement s, AssetDef def, int count)
        {
            g.Items.Clear();
            foreach (GameObject extra in g.Extras) if (extra != null && (extra.name == "Solid" || extra.GetComponent<Creature>() != null)) UnityEngine.Object.Destroy(extra);
            g.Extras.RemoveAll(extra => extra == null || extra.name == "Solid" || extra.GetComponent<Creature>() != null);
            string area = s.Str("area", def.Airborne ? "sky" : "around");
            int seed = s.Seed(g.Id.GetHashCode() & 0x7FFFFFFF);
            var rng = new System.Random(seed);
            float footprint = Fit(def);
            Pose frame = s.Frame();   // scattered around where the user was standing when they asked

            float rMin, rMax, arcCenter = 0f, arcHalf = 180f;
            switch (area)
            {
                case "front": rMin = 5f; rMax = 45f; arcHalf = 50f; break;
                case "behind": rMin = 5f; rMax = 45f; arcCenter = 180f; arcHalf = 50f; break;
                case "left": rMin = 5f; rMax = 45f; arcCenter = -90f; arcHalf = 50f; break;
                case "right": rMin = 5f; rMax = 45f; arcCenter = 90f; arcHalf = 50f; break;
                case "ring": rMin = 10f; rMax = 13f; break;
                case "edges": rMin = 70f; rMax = Near; break;
                case "everywhere": rMin = 4f; rMax = Near; break;
                case "sky": rMin = 8f; rMax = 85f; break;
                default: rMin = 6f; rMax = 60f; break;
            }
            bool sky = area == "sky" || def.Airborne;
            bool cover = g.Id.StartsWith(World.Cover, StringComparison.Ordinal);
            float body = Radius(def);   // how much ground one of them takes, at scale 1

            // Inside an interior a scatter belongs to a room: the one it names, or (said without one
            // by someone standing indoors, and not flung further than the room is big) the one they are in.
            StructureSystem.Room room = null;
            Pose roomPose = Pose.identity;
            if (s.Has("room")) _world.Structures.TryRoom(s.Str("room"), out room, out roomPose);
            else if (!sky && area != "edges" && !cover && !s.Has("along"))
            {
                // (a scatter with no reach given, or a long one, is the country outside: trees round a house)
                StructureSystem.Room here = _world.Structures.RoomAt(frame.position);
                bool close = here != null && s.TryRange("radius", out _, out float furthest) && furthest <= Mathf.Max(here.Size.x, here.Size.z);
                if (close) _world.Structures.TryRoom(here.Id, out room, out roomPose);
            }
            if (room != null) _world.Structures.TrackFurnishing(g.Id);
            float hMin = sky ? 10f : 0f, hMax = sky ? 40f : 0f;
            if (sky && !def.Airborne)
            {
                // Birds and clouds are made to be seen high and far off. A pig is not: up there it
                // is a speck. Whatever else is put in the sky stays near enough to be recognised.
                float big = Mathf.Max(footprint, 0.3f);
                rMin = Mathf.Clamp(big * 4f, 3f, 12f); rMax = Mathf.Clamp(big * 22f, 12f, 85f);
                hMin = Mathf.Clamp(big * 4f, 3f, 12f); hMax = Mathf.Clamp(big * 11f, 6f, 40f);
            }
            if (s.TryRange("radius", out float a, out float b)) { rMin = a; rMax = Mathf.Max(b, a + 0.01f); }
            float safe = World.SafeRadius + Mathf.Min(footprint, 6f);
            if (s.TryRange("height", out a, out b)) { hMin = a; hMax = b; }
            if (hMin < 0.5f && hMax < 0.5f) rMin = Mathf.Max(rMin, Mathf.Min(safe, rMax - 0.01f));
            // what is arranged (furniture in a room, blocks in rows) is all one size unless a range is asked for
            string arrange = s.Str("arrange", "loose");
            bool rows = arrange == "rows" && !sky;
            float sMin = room != null || rows ? 1f : 0.8f, sMax = room != null || rows ? 1f : 1.25f;
            if (s.TryRange("scale", out a, out b)) { sMin = a; sMax = b; }
            float gap = s.Has("gap") ? Mathf.Clamp(s.Num("gap"), 0f, 40f) : -1f;

            // Nothing is put where something already stands. Each copy claims a circle of ground, and
            // so do the big things other statements put down (a tower from one scatter, an office
            // block from the next): asked for a city, the model used to get buildings inside each other.
            var taken = new List<Vector4>();
            List<Vector4> standing = cover || sky ? null : Standing(g);
            float crowd = Mathf.Clamp(s.Int("clusters", 0), 0, 24) > 0 ? 0.7f : body < 0.5f ? 0.95f : 1.05f;
            bool Free(Vector3 at, float radius, bool amongItsOwn = true)
            {
                if (amongItsOwn) foreach (Vector4 t in taken)
                {
                    float dx = at.x - t.x, dz = at.z - t.y, need = (radius + t.z) * crowd;
                    if (dx * dx + dz * dz < need * need) return false;
                }
                if (standing != null && radius >= 0.5f)
                    foreach (Vector4 t in standing)
                    {
                        float dx = at.x - t.x, dz = at.z - t.y, need = radius + t.z;
                        if (dx * dx + dz * dz < need * need) return false;
                    }
                // and nothing meant for outdoors is put down inside the walls of an interior
                return room != null || float.IsNaN(_world.Structures.FloorAt(at));
            }

            float waterY = _world.Terrain.WaterY;
            bool hasWater = !float.IsNaN(waterY);

            // Three ways a scatter stops looking like confetti thrown at a map:
            //   `along`    it follows a line: a fence, an avenue of trees, lamps down a street
            //   `clusters` it gathers: groves, herds, a boulder field, clumps of flowers
            //   `where`    it keeps to the ground that suits it: reeds on the shore, pines up high
            bool line = s.TryPath("along", out List<Vector3> route);
            float length = 0f;
            if (line) for (int k = 1; k < route.Count; k++) length += Flat(route[k] - route[k - 1]).magnitude;
            line &= length > 0.01f;
            line &= room == null;
            // a line holds only as many as fit along it side by side
            // (turned to run with the line, as they are unless told otherwise, it is their length that counts)
            float alongLine = s.Flag("align", line) ? def.Bounds.size.z : Mathf.Max(def.Bounds.size.x, def.Bounds.size.z);
            if (line && !cover) count = Mathf.Min(count, Mathf.Max(1, Mathf.FloorToInt(length / Mathf.Max(alongLine * (sMin + sMax) * 0.5f * 1.05f, 0.05f))));
            float spread = s.Has("spread") ? Mathf.Clamp(s.Num("spread"), 0f, 40f) : -1f;
            bool align = s.Flag("align", line);
            string where = sky ? "any" : s.Str("where", "any");
            if (where == "shore" && !hasWater) where = "low";
            _world.Terrain.Span(out float lowest, out float highest);
            int tries = where == "any" ? 8 : 30;

            int clusters = line ? 0 : Mathf.Clamp(s.Int("clusters", 0), 0, 24);
            var centres = new List<Vector3>();
            float clump = spread >= 0f ? Mathf.Max(spread, 0.5f) : Mathf.Clamp(footprint * 3f + count / Mathf.Max(clusters, 1) * 0.35f, 3f, 14f);

            // one place for the scatter's own shape to offer: somewhere in its area
            Vector3 Offer(int i, System.Random rng)
            {
                float angle, radius;
                if (area == "ring")
                {
                    angle = (i + (float)rng.NextDouble() * 0.3f) / count * 360f;
                    radius = Mathf.Lerp(rMin, rMax, (float)rng.NextDouble());
                }
                else
                {
                    angle = arcCenter + ((float)rng.NextDouble() * 2f - 1f) * arcHalf;
                    radius = Mathf.Lerp(rMin, rMax, Mathf.Pow((float)rng.NextDouble(), 0.75f));
                }
                float rad = angle * Mathf.Deg2Rad;
                return Statement.InWorld(frame, new Vector3(Mathf.Sin(rad) * radius, 0f, Mathf.Cos(rad) * radius));
            }

            for (int c = 0; c < clusters; c++)
            {
                Vector3 centre = Vector3.zero;
                for (int attempt = 0; attempt < tries; attempt++)
                {
                    centre = Offer(c, rng);
                    if (Suits(centre, where, def, hasWater, waterY, lowest, highest, sky)) break;
                }
                centres.Add(centre);
            }

            // Arranged: every place is worked out first, in a room or in rows over open ground.
            List<Pose> spots = null;
            if (room != null) spots = InRoom(room, roomPose, s, def, count, sMin, sMax, rng);
            else if (rows) spots = InRows(frame, def, count, gap, (sMin + sMax) * 0.5f, area, s.TryRange("radius", out _, out _) ? rMin : 0f, s.TryRange("radius", out _, out _) ? rMax : Near, rng);
            int wanted = count;
            if (spots != null) count = spots.Count;
            bool sizeable = body * sMax >= 0.6f && !cover;
            var fall = new Fall(s, _world.Again);
            if (sizeable && !line && clusters == 0) tries = Mathf.Max(tries, 30);

            // What is strewn over the country gives way to what drives through it. What is put down a line is where it was
            // meant to be, cones across a road too, and what is alive goes where it likes.
            string behavior = s.Str("behavior", s.Has("persona") || s.Has("says") ? "guard" : null);
            bool strewn = !_world.Again && !cover && !sky && !line && room == null && _world.Roads != null && !Lives(def, behavior);
            // What has a body gives way to the user as well, who may have walked on since they asked.
            bool firm = s.Flag("solid") && !sky && room == null && !Lives(def, behavior);
            bool Barred(Vector3 at, Quaternion turn, float size)
            {
                var big = new Vector3(size, size * (1f + def.Stretch), size);
                bool barred = strewn && _world.Roads.Bars(new Vector3(at.x, hMin, at.z), turn, big, def.Bounds) || firm && InUser(def, Foot(new Vector3(at.x, at.y + hMin, at.z), def.OnWater), turn, big);
                fall.Gave |= barred;
                return barred;
            }

            // What was offered another place is `aside`. To the rest it is still where it would have been, and so they go
            // where they would have gone; unless that is where it is now.
            var aside = new List<Vector4>();
            bool Apart(Vector3 at, float radius)
            {
                foreach (Vector4 t in aside) if (new Vector2(at.x - t.x, at.z - t.y).magnitude < (radius + t.z) * crowd) return false;
                return true;
            }

            for (int i = 0; i < count; i++)
            {
                Vector3 pos = Vector3.zero;
                float yaw = (float)rng.NextDouble() * 360f, lift = 0f;
                float scale = Mathf.Lerp(sMin, sMax, (float)rng.NextDouble());
                float claim = body * scale;
                Quaternion? turned = null;
                bool found = false, known = fall.Next(out int needed, out int more);
                int offers = 0;
                bool Good() => Suits(pos, where, def, hasWater, waterY, lowest, highest, sky) && (cover || sky || Free(pos, line ? Mathf.Min(claim, alongLine * scale * 0.5f) : claim, !line));
                if (spots != null)
                {
                    pos = spots[i].position; lift = pos.y; turned = spots[i].rotation;
                    // a place in an arrangement is not given up to the copy before it, only to what stood there already
                    if (!known && !(room != null || (standing == null || Free(pos, claim)) && Suits(pos, where, def, hasWater, waterY, lowest, highest, sky))) more = Fall.Nowhere;
                    else if (!known && Barred(pos, spots[i].rotation, scale)) more = Fall.Shut;
                    fall.Add(0, more);
                }
                else
                {
                    for (int attempt = 0; known ? attempt < needed : attempt < tries && !found; attempt++)
                    {
                        offers++;
                        // (a clump may reach over the user: never on top of them)
                        if (!Try(i, attempt, rng) || known) continue;
                        found = Good();
                    }
                    // with nowhere suitable found, a thing asked to keep to one kind of ground is left out,
                    // and so is anything of a size to be seen standing inside its neighbour: fewer, never overlapping
                    if (!known && !found && (where != "any" || sizeable)) more = Fall.Nowhere;
                    // and where it would be in the way, it is offered more places, of the same kind
                    else if (known ? more > 0 : Barred(pos, Quaternion.Euler(0f, yaw, 0f), scale) || !Apart(pos, claim))
                    {
                        taken.Add(new Vector4(pos.x, pos.z, claim, 0f));
                        System.Random others = Fall.More(seed, i);
                        int most = known ? more : Spare;
                        found = false;
                        for (more = 0; more < most && !found; more++)
                            found = Try(i, 1, others) && !known && Good() && Apart(pos, claim) && !Barred(pos, Quaternion.Euler(0f, yaw, 0f), scale);
                        if (!found && !known) more = Fall.Shut;
                    }
                    fall.Add(offers, more);
                }
                if (more == Fall.Shut)
                {
                    // (what it would have drawn, for the sake of the next)
                    if (spots == null) rng.NextDouble();
                    if (def.Stretch > 0f) rng.NextDouble();
                }
                if (more < 0) continue;

                // One place for this thing to go, by the shape the scatter has. False when it cannot be used at all.
                bool Try(int number, int attempt, System.Random rng)
                {
                    if (line)
                    {
                        // evenly spaced down the line, each nudged a little so it is not ruled
                        float along = (number + 0.5f + (attempt == 0 ? 0f : ((float)rng.NextDouble() - 0.5f))) / count * length;
                        Vector3 on = OnRoute(route, along, out Vector3 heading);
                        Vector3 side = new Vector3(heading.z, 0f, -heading.x);
                        pos = on + side * (((float)rng.NextDouble() * 2f - 1f) * Mathf.Max(spread, 0f));
                        lift = on.y;
                        if (align && heading.sqrMagnitude > 0.0001f) yaw = Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg;
                    }
                    else if (clusters > 0)
                    {
                        // thick in the middle of the clump, thinning outwards
                        float turn = (float)rng.NextDouble() * Mathf.PI * 2f, reach = clump * Mathf.Pow((float)rng.NextDouble(), 0.8f);
                        pos = centres[number % clusters] + new Vector3(Mathf.Sin(turn) * reach, 0f, Mathf.Cos(turn) * reach);
                        Vector3 fromUser = pos - frame.position;
                        if (hMin < 0.5f && hMax < 0.5f && Flat(fromUser).magnitude < safe) return false;   // never on top of the user
                    }
                    else
                    {
                        pos = Offer(number, rng);
                        // crowded out near the middle, a big thing looks further off before it gives up
                        if (sizeable && attempt >= tries / 2)
                        {
                            Vector3 outward = pos - frame.position;
                            pos = frame.position + outward * Mathf.Min(1f + 0.06f * (attempt - tries / 2 + 1), Outermost(rMax) / Mathf.Max(outward.magnitude, 1f));
                        }
                    }
                    return true;
                }
                if (cover && _world.Bare(pos)) continue;       // nothing grows through a road or a paved patch
                if (spots != null && taken.Count >= wanted) break;
                (more > 0 ? aside : taken).Add(new Vector4(pos.x, pos.z, claim, 0f));
                pos.y = lift + (spots != null ? 0f : Mathf.Lerp(hMin, hMax, (float)rng.NextDouble()));
                if (sky)
                {
                    // Overhead, something too big for how close it is stops being a shape and becomes
                    // the ceiling: it is kept to a size the eye can take in, and clear of the user's head.
                    Vector3 reach = def.Bounds.size;
                    float span = Mathf.Max(reach.x, Mathf.Max(reach.y, reach.z), 0.01f);
                    Vector3 off = pos - frame.position;
                    float away = Mathf.Sqrt(off.x * off.x + off.z * off.z + (pos.y - 1.6f) * (pos.y - 1.6f));
                    scale = Mathf.Min(scale, Mathf.Max(away, 3f) * 0.8f / span);
                    pos.y = Mathf.Max(pos.y, 2.6f + def.Bounds.extents.y * scale);
                }
                if (Enliven(g, def, pos, scale, behavior)) continue;
                var p = new Placement(def.Mesh, pos, yaw, scale, Color.white) { OnWater = def.OnWater };
                if (turned.HasValue) p.Rotation = turned.Value;
                // no two of a kind are quite the same height: a skyline, a wood, a crowd
                if (def.Stretch > 0f) p.Scale = new Vector3(scale, scale * (1f + def.Stretch * ((float)rng.NextDouble() * 2f - 1f)), scale);
                if (s.Flag("solid") && !sky) Solidify(g, def, pos, p.Rotation, p.Scale * g.Scale);
                g.Add(p);
            }
            g.Dirty = true;
            if (room == null) fall.Write();     // (InRoom has seen to what is in a room)
            return g.Items.Count + g.Extras.Count > 0 ? null : room != null ? "there is no room for it there" : spots != null && count == 0 && s.Has("radius") ? "no ground they can walk to is that far off" : "no ground suited it";
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        /// <summary>The point a distance down a line of points, and which way the line runs there. Heights carry through in y.</summary>
        static Vector3 OnRoute(List<Vector3> route, float distance, out Vector3 heading)
        {
            heading = Vector3.forward;
            for (int k = 1; k < route.Count; k++)
            {
                Vector3 leg = route[k] - route[k - 1];
                float run = Flat(leg).magnitude;
                if (run < 0.0001f) continue;
                heading = Flat(leg) / run;
                if (distance <= run || k == route.Count - 1) return route[k - 1] + leg * Mathf.Clamp01(distance / run);
                distance -= run;
            }
            return route[route.Count - 1];
        }

        /// <summary>
        /// Is this a place the thing would stand? Floating things want water and everything else
        /// wants land, as always; `where` narrows it to a kind of ground: `flat`, `steep`, `high`,
        /// `low`, or the `shore` (the strip of land along the water's edge).
        /// </summary>
        bool Suits(Vector3 pos, string where, AssetDef def, bool hasWater, float waterY, float lowest, float highest, bool sky)
        {
            if (sky) return true;
            TerrainSystem ground = _world.Terrain;
            float h = ground.HeightAt(pos.x, pos.z);
            if (hasWater && (h < waterY + 0.15f) != def.OnWater) return false;
            if (where == "any" || def.OnWater) return true;
            switch (where)
            {
                case "shore": return h < waterY + 1.3f;
                case "high": return h > Mathf.Lerp(lowest, highest, 0.55f) && highest - lowest > 2f;
                case "low": return h < Mathf.Lerp(Mathf.Max(lowest, hasWater ? waterY : lowest), highest, 0.3f) || highest - lowest <= 2f;
            }
            const float e = 1.5f;
            float dx = ground.HeightAt(pos.x + e, pos.z) - ground.HeightAt(pos.x - e, pos.z), dz = ground.HeightAt(pos.x, pos.z + e) - ground.HeightAt(pos.x, pos.z - e);
            float slope = Mathf.Sqrt(dx * dx + dz * dz) / (2f * e);
            return where == "steep" ? slope > 0.3f : where != "flat" || slope < 0.12f;
        }

        public void Remove(Statement s)
        {
            foreach (Group g in Matching(s.Str("id"))) Retire(g, s.T(0.8f));
        }

        public void Remove(string id, float seconds)
        {
            foreach (Group g in Matching(id)) Retire(g, seconds);
        }

        public void Clear(float seconds)
        {
            _rowPitch = 0f;
            _kept.Clear();
            foreach (Group g in new List<Group>(_order)) Retire(g, seconds);
        }

        /// <summary>The ground changed: everything standing on it settles onto the new heights.</summary>
        public void Resettle()
        {
            foreach (Group g in _order) { Settle(g); g.Dirty = true; }
            Reseat();
        }

        // ------------------------------------------------------------------ drawing
        //
        // Still scenery is combined, a group at a time, into ordinary meshes on ordinary
        // MeshRenderers: one for each quarter of the world the group reaches into, so that what is
        // behind the user is culled whole. A 300-tree forest is four draw calls.
        //
        // It was GPU-instanced once (Graphics.RenderMeshInstanced). That drew in the editor and
        // drew NOTHING in the headset build, for the whole of the first day: the build strips the
        // instancing variants of shaders that only runtime-made materials use. Creatures and props,
        // which were MeshRenderers, were all anyone ever saw. Do not go back to instancing without
        // checking a real build (see README, "Check a build, not the editor").

        sealed class Bucket
        {
            public readonly List<CombineInstance> Parts = new List<CombineInstance>();
            public readonly List<Vector4> Pivots = new List<Vector4>();
            public int Vertices, Triangles;
            public bool Finished;   // something in it has a finish or a pattern
        }

        static readonly Dictionary<long, Mesh> Singles = new Dictionary<long, Mesh>();
        readonly Dictionary<int, Bucket> _buckets = new Dictionary<int, Bucket>();
        readonly List<Matrix4x4> _shadowScratch = new List<Matrix4x4>();

        /// <summary>One submesh of a library mesh as a mesh of its own, so that combining copies exactly its vertices.</summary>
        static Mesh Single(Mesh mesh, int sub)
        {
            if (mesh.subMeshCount == 1) return mesh;
            long key = ((long)mesh.GetInstanceID() << 4) | (uint)sub;
            if (Singles.TryGetValue(key, out Mesh single) && single != null) return single;
            single = Cut(mesh, mesh.GetIndices(sub), mesh.name + "_" + sub);
            Singles[key] = single;
            return single;
        }

        /// <summary>A mesh of these triangles of another, with only the vertices they use.</summary>
        static Mesh Cut(Mesh mesh, IList<int> indices, string name)
        {
            Vector3[] verts = mesh.vertices, normals = mesh.normals;
            Color[] colors = mesh.colors;
            var uv0 = new List<Vector2>(); var uv1 = new List<Vector2>();
            mesh.GetUVs(0, uv0); mesh.GetUVs(1, uv1);
            var map = new Dictionary<int, int>();
            var v = new List<Vector3>(); var n = new List<Vector3>(); var c = new List<Color>(); var a = new List<Vector2>(); var b = new List<Vector2>();
            var tris = new int[indices.Count];
            for (int i = 0; i < indices.Count; i++)
            {
                int old = indices[i];
                if (!map.TryGetValue(old, out int now))
                {
                    now = v.Count; map[old] = now;
                    v.Add(verts[old]); n.Add(old < normals.Length ? normals[old] : Vector3.up); c.Add(old < colors.Length ? colors[old] : Color.white);
                    a.Add(old < uv0.Count ? uv0[old] : Vector2.zero); b.Add(old < uv1.Count ? uv1[old] : Vector2.zero);
                }
                tris[i] = now;
            }
            var single = new Mesh { name = name };
            if (v.Count > 65000) single.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            single.SetVertices(v); single.SetNormals(n); single.SetColors(c); single.SetUVs(0, a); single.SetUVs(1, b);
            single.SetTriangles(tris, 0, true);
            return single;
        }

        /// <summary>The world goes: what was put together for it is no object of its own, and would stay for ever.</summary>
        public void Dispose()
        {
            foreach (List<Group> all in new[] { _order, _dying }) foreach (Group g in all) { foreach (Mesh m in g.Combined) if (m != null) UnityEngine.Object.Destroy(m); g.Combined.Clear(); }
        }

        void Discard(Group g)
        {
            foreach (MeshRenderer r in g.Renderers) if (r != null) UnityEngine.Object.Destroy(r.gameObject);
            if (g.Shadow != null) UnityEngine.Object.Destroy(g.Shadow.gameObject);
            foreach (Mesh m in g.Combined) if (m != null) UnityEngine.Object.Destroy(m);
            g.Renderers.Clear();
            g.Combined.Clear();
            g.Shadow = null;
            g.Drawn = g.Triangles = 0;
            g.ShownAppear = -1f;
        }

        MeshRenderer Chunk(Group g, string name, Mesh mesh, Material material)
        {
            var go = new GameObject(name);
            go.transform.SetParent(g.Root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            g.Combined.Add(mesh);
            return r;
        }

        void Rebuild(Group g)
        {
            g.Dirty = false;
            Settle(g);      // drawn and solid in the same place, whatever has happened since either was put there
            Discard(g);
            if (g.Items.Count == 0) return;
            if (g.Root == null)
            {
                g.Root = new GameObject("Group_" + g.Id);
                g.Root.transform.SetParent(_root, false);
            }
            _buckets.Clear();
            _shadowScratch.Clear();
            bool moving = g.Motion.x != 0f;
            float waterY = _world.Terrain.WaterY;
            bool wild = g.Id.StartsWith(World.Cover, StringComparison.Ordinal);
            for (int index = 0; index < g.Items.Count; index++)
            {
                Placement p = g.Items[index];
                if (p.Mesh == null) continue;
                byte detail = g.Detail != null && index < g.Detail.Length ? g.Detail[index] : Full;
                if (detail == Left) continue;
                Vector3 pos = p.Position;
                // what grows on the ground by itself does not grow up through the floor of an interior
                if (wild && !float.IsNaN(_world.Structures.FloorAt(pos))) continue;
                if (p.Grounded) pos = Foot(pos, p.OnWater);
                Vector3 scale = p.Scale * g.Scale;
                Matrix4x4 matrix = Matrix4x4.TRS(pos, p.Rotation, scale);
                // split by quarter so the part of a group behind the user is culled as a whole
                int sector = moving ? 0 : (pos.x >= 0f ? 1 : 0) | (pos.z >= 0f ? 2 : 0);
                var pivot = new Vector4(pos.x, pos.y, pos.z, Mathf.Max(scale.x, scale.y, scale.z));
                bool finished = Finishes.On(p.Mesh);
                // halos need to know their scale; a pattern needs to know which way the thing was turned, to lie square on it
                var solidPivot = finished ? new Vector4(pos.x, pos.y, pos.z, p.Rotation.eulerAngles.y * Mathf.Deg2Rad) : pivot;
                for (int sub = 0; sub < p.Mesh.subMeshCount && sub < 2; sub++)
                {
                    int key = sector * 2 + sub;
                    if (!_buckets.TryGetValue(key, out Bucket bucket)) _buckets[key] = bucket = new Bucket();
                    Mesh single = Single(p.Mesh, sub);
                    if (detail == Plainer && sub == 0) single = Simpler(p.Mesh) ?? single;
                    int count = single.vertexCount;
                    if (count == 0) continue;
                    bucket.Parts.Add(new CombineInstance { mesh = single, subMeshIndex = 0, transform = matrix });
                    for (int i = 0; i < count; i++) bucket.Pivots.Add(sub == 0 ? solidPivot : pivot);
                    bucket.Finished |= finished;
                    bucket.Vertices += count;
                    bucket.Triangles += (int)(single.GetIndexCount(0) / 3);
                }
                g.Drawn++;

                // whatever stands on the ground and stays put gets a shadow there
                if (p.Grounded && !moving && g.Motion.y == 0f && Shadows.Wanted(p.Mesh.bounds, scale, p.Position.y, out Vector2 half))
                {
                    float floor = p.OnWater && !float.IsNaN(waterY) ? waterY : float.NegativeInfinity;
                    var yaw = Quaternion.Euler(0f, p.Rotation.eulerAngles.y, 0f);
                    Vector3 centre = pos + p.Rotation * Vector3.Scale(p.Mesh.bounds.center, scale);
                    _shadowScratch.Add(Shadows.Matrix(_world.Terrain, centre.x, centre.z, floor, yaw, half, 1f));
                }
            }

            foreach (KeyValuePair<int, Bucket> pair in _buckets)
            {
                Bucket bucket = pair.Value;
                if (bucket.Parts.Count == 0) continue;
                var mesh = new Mesh { name = g.Id + "_" + pair.Key };
                if (bucket.Vertices > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.CombineMeshes(bucket.Parts.ToArray(), true, true);
                if (mesh.vertexCount != bucket.Pivots.Count)
                {
                    // must not happen; if it ever does, say so loudly and draw it unanimated rather than not at all
                    Debug.LogError("ImagineVR: combined " + g.Id + " has " + mesh.vertexCount + " vertices, expected " + bucket.Pivots.Count);
                    bucket.Pivots.Clear();
                    Vector3[] verts = mesh.vertices;
                    foreach (Vector3 vert in verts) bucket.Pivots.Add(new Vector4(vert.x, vert.y, vert.z, 1f));
                }
                mesh.SetUVs(2, bucket.Pivots);
                Bounds bounds = mesh.bounds;
                bounds.Expand(pair.Key % 2 == 1 ? 4f : 2f);   // wind sway, and halos wider than their points
                mesh.bounds = moving || g.Motion.w != 0f ? new Bounds(Vector3.zero, Vector3.one * 2000f) : bounds;
                mesh.UploadMeshData(!Application.isEditor);   // the headset keeps no second copy; the editor does, for the tests to read
                g.Renderers.Add(Chunk(g, pair.Key % 2 == 0 ? "Solid" : "Glow", mesh, pair.Key % 2 == 0 ? (bucket.Finished ? _litPlusBaked : _litBaked) : _glowBaked));
                g.Triangles += bucket.Triangles;
            }
            if (_shadowScratch.Count > 0)
            {
                Mesh shadows = Shadows.Bake(_shadowScratch, null);
                g.Shadow = Chunk(g, "Shadows", shadows, Shadows.Material);
            }
        }

        public void Tick(float dt)
        {
            foreach (Group g in _order) Step(g, dt);
            for (int i = _dying.Count - 1; i >= 0; i--)
            {
                Group g = _dying[i];
                Step(g, dt);
                if (g.Appear <= 0.0001f)
                {
                    Discard(g);
                    if (g.Root != null) UnityEngine.Object.Destroy(g.Root);
                    _dying.RemoveAt(i);
                }
            }
        }

        static void Step(Group g, float dt)
        {
            g.Appear = Mathf.MoveTowards(g.Appear, g.AppearTarget, dt / g.AppearSeconds);
        }

        /// <summary>How many renderers, items and triangles are being drawn right now: for the session log.</summary>
        public void Census(out int renderers, out int items, out int triangles)
        {
            renderers = items = triangles = 0;
            foreach (Group g in _order) { renderers += g.Renderers.Count; items += g.Drawn; triangles += g.Triangles; }
        }

        public void Render()
        {
            Budget();
            // a change of ground re-settles everything; spread that over frames so it is never one long stall
            int budget = 600;   // items combined this frame; the first group always goes, however big
            foreach (Group g in _order)
            {
                if (g.Dirty && budget > 0) { budget -= Mathf.Max(g.Items.Count, 1); Rebuild(g); }
                Show(g);
            }
            foreach (Group g in _dying) Show(g);
        }

        static readonly int ShadowStrengthId = Shader.PropertyToID("_Strength");

        void Show(Group g)
        {
            if (g.Renderers.Count == 0 && g.Shadow == null) return;
            if (g.Appear == g.ShownAppear && g.Tint == g.ShownTint && g.Motion == g.ShownMotion) return;
            g.ShownAppear = g.Appear; g.ShownTint = g.Tint; g.ShownMotion = g.Motion;
            bool visible = g.Appear > 0.0001f;
            g.Props.SetFloat(AppearId, g.Appear);
            g.Props.SetColor(TintId, g.Tint);
            g.Props.SetVector(MotionId, g.Motion);
            g.Props.SetFloat(SwayId, g.Sway);
            foreach (MeshRenderer r in g.Renderers)
            {
                r.enabled = visible;
                r.SetPropertyBlock(g.Props);
            }
            if (g.Shadow != null)
            {
                // shadows arrive last, once the things casting them have finished growing
                float shade = Mathf.Clamp01(g.Appear * 3f - 2f);
                g.Shadow.enabled = shade > 0.001f;
                g.Props.SetFloat(ShadowStrengthId, shade);
                g.Shadow.SetPropertyBlock(g.Props);
            }
        }
    }
}
