using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>What a surface is made of, for how things slide and roll on it.</summary>
    public sealed class SurfaceTag : MonoBehaviour { public string Name; }

    /// <summary>Something that lights what is round it after dark: a lamp, a campfire, a beacon. Published to the shaders by Lights.</summary>
    public sealed class LightSource : MonoBehaviour
    {
        public static readonly List<LightSource> All = new List<LightSource>();
        public Color Color = new Color(1f, 0.85f, 0.63f);
        public float Range = 8f, Intensity = 1f;
        public Vector3 Offset = Vector3.up;
        bool? _flickers;
        /// <summary>A flame by its name. Read once: asking an object its name makes a new string each time.</summary>
        public bool Flickers => _flickers ?? (_flickers = name.Contains("fire") || name.Contains("torch")).Value;
        void OnEnable() { All.Add(this); }
        void OnDisable() { All.Remove(this); }
    }

    /// <summary>Lays what a spawn or scatter of the third version says onto the things it made.</summary>
    public static class ThingSettings
    {
        static bool Mine(string group, string id) => group == id || (group != null && group.StartsWith(id + ".", System.StringComparison.Ordinal));

        public static void Apply(World world, Statement s, string id, bool hittable)
        {
            bool solid = s.Flag("solid");
            bool wantsHealth = s.Has("health") || BreakKind(s) != null;
            string team = s.Str("team");
            string surface = s.Str("surface");

            // ---- loose things
            foreach (Prop p in world.Props.All)
            {
                if (p == null || !Mine(p.GroupId, id)) continue;
                if (p.Body != null && s.Has("mass")) p.Body.mass = Mathf.Clamp(s.Num("mass"), 0.01f, 5000f);
                if (s.Has("bounce") || s.Has("friction") || surface != null)
                {
                    foreach (Collider c in p.GetComponentsInChildren<Collider>()) Feel(c, s, surface, p.Def.Bounce);
                }
                if (surface != null) (p.gameObject.Ensure<SurfaceTag>()).Name = surface;
                if (wantsHealth) Health.Give(p.gameObject, s.Num("health", 1f), team).Breaks = BreakKind(s);
                Look(world, s, p.gameObject, p.Def.Bounds.size.y * p.transform.localScale.y);
            }

            // ---- living things
            foreach (Creature c in Creature.All)
            {
                if (c == null || !Mine(c.GroupId, id) || !HostedState.Of(world, c)) continue;
                if (wantsHealth) Health.Give(c.gameObject, s.Num("health", 1f), team).Breaks = BreakKind(s);
                else if (team != null && !c.TryGetComponent(out Health _)) Health.Give(c.gameObject, 1f, team).Hp = 1f;
                c.Configure(s);
                if (s.Has("says")) Chatter.Tell(world, c, s);
                Look(world, s, c.gameObject, c.Height);
            }

            // ---- standing things: scenery, and things that travel a path
            Group g = world.Objects.Get(id);
            if (g == null) return;
            AssetDef def = g.Asset != null ? Library.FindAsset(g.Asset) : null;
            foreach (GameObject extra in g.Extras)
            {
                if (extra == null || extra.GetComponent<Mover>() == null || def == null) continue;
                // traffic, rivals, a goalie, targets on a track: they can be hit, and things bounce off them
                Bounds b = def.Bounds;
                BoxCollider box = extra.Ensure<BoxCollider>();
                box.center = b.center;
                box.size = Vector3.Max(b.size, Vector3.one * 0.1f);
                Rigidbody body = extra.Ensure<Rigidbody>();
                body.isKinematic = true;
                body.interpolation = RigidbodyInterpolation.Interpolate;
                Hittable h = extra.Ensure<Hittable>();
                h.Group = g.Id;
                h.Asset = g.Asset;
                Gunner.Tell(world, extra, def, s);
                if (s.Has("speed")) extra.GetComponent<Mover>().Speed = Mathf.Clamp(s.Num("speed"), 0.1f, 40f);
                if (surface != null) extra.Ensure<SurfaceTag>().Name = surface;
                if (surface != null || s.Has("bounce") || s.Has("friction")) Feel(box, s, surface, 0.2f);
                if (wantsHealth) Health.Give(extra, s.Num("health", 1f), team).Breaks = BreakKind(s);
                Look(world, s, extra, b.size.y, b, Vector3.one);
            }
            Climbable.Apply(world, s, g, def);
            if (g.Items.Count == 0) return;
            Turning(world, g, def);
            if (solid || wantsHealth || hittable || surface != null || s.Has("bounce") || s.Has("friction")) Hittables(world, g);
            foreach (GameObject extra in g.Extras)
            {
                if (extra == null || extra.name != "Solid") continue;
                if (surface != null) (extra.Ensure<SurfaceTag>()).Name = surface;
                if (surface != null || s.Has("bounce") || s.Has("friction"))
                    foreach (Collider c in extra.GetComponents<Collider>()) Feel(c, s, surface, 0.2f);
                if (wantsHealth) Health.Give(extra, s.Num("health", 1f), team).Breaks = BreakKind(s);
            }
            if (def != null && (s.Has("label") || s.Has("sign") || s.Has("light")))
                foreach (Placement p in g.Items)
                {
                    GameObject holder = g.Extras.Find(e => e != null && e.name == "Look_" + g.Id && Footing.For(e, p));
                    if (holder == null) g.Extras.Add(holder = world.Objects.Stand("Look_" + g.Id, p.Position, p.Rotation, p.OnWater));
                    Look(world, s, holder, def.Bounds.size.y * p.Scale.y, def.Bounds, p.Scale);
                    if (g.Items.Count > 12) break;      // a label on every tree of a forest helps nobody
                }
        }

        /// <summary>Pieces that turn on their own (a windmill's sails) are drawn apart from the combined scenery, turning.</summary>
        public static void Turning(World world, Group g, AssetDef def)
        {
            if (def == null || !def.Animated || g.Items.Count > 24 || g.Extras.Exists(e => e != null && e.name.StartsWith("Turning_", System.StringComparison.Ordinal))) return;
            foreach (Placement p in g.Items)
            {
                GameObject spinner = world.Objects.Stand("Turning_" + g.Id, p.Position, p.Rotation, p.OnWater);
                spinner.transform.localScale = p.Scale;
                Articulated.Attach(spinner, def, g.Tint, false);
                g.Extras.Add(spinner);
            }
        }

        /// <summary>What it breaks as: glass, wood, stone, metal, crate, or `any` for a plain `true`. Null for what does not break.</summary>
        static string BreakKind(Statement s) => s.Flag("breaks") ? "any" : s.Str("breaks") == "false" ? null : s.Str("breaks");

        static readonly Dictionary<long, PhysicsMaterial> Materials = new Dictionary<long, PhysicsMaterial>();

        static PhysicsMaterial Material(float bounce, float friction)
        {
            long key = Mathf.RoundToInt(bounce * 20f) * 1000L + Mathf.RoundToInt(friction * 50f);
            if (Materials.TryGetValue(key, out PhysicsMaterial m) && m != null) return m;
            m = new PhysicsMaterial("Surface")
            {
                bounciness = Mathf.Clamp01(bounce), dynamicFriction = Mathf.Clamp(friction, 0f, 2f), staticFriction = Mathf.Clamp(friction * 1.1f, 0f, 2f),
                bounceCombine = PhysicsMaterialCombine.Maximum,
                // the slipperier of two surfaces wins: a puck on ice slides however rough the puck
                frictionCombine = friction < 0.1f ? PhysicsMaterialCombine.Minimum : PhysicsMaterialCombine.Average,
            };
            return Materials[key] = m;
        }

        /// <summary>Every placement of a group given a body that knows which thing it is. Not for a forest: a hundred colliders cost too much.</summary>
        public static void Hittables(World world, Group g)
        {
            if (g.Items.Count > 60) return;
            AssetDef def = g.Asset != null ? Library.FindAsset(g.Asset) : null;
            if (def == null) return;
            foreach (Placement p in g.Items)
            {
                bool has = false;
                foreach (GameObject extra in g.Extras)
                    if (extra != null && extra.name == "Solid" && Footing.For(extra, p)) { has = true; break; }
                if (!has) world.Objects.Solidify(g, def, p.Position, p.Rotation, p.Scale * g.Scale);
            }
            foreach (GameObject extra in g.Extras)
            {
                if (extra == null || extra.name != "Solid") continue;
                Hittable h = extra.Ensure<Hittable>();
                h.Group = g.Id;
                h.Asset = g.Asset;
            }
        }

        /// <summary>What is written on a thing, and its light, put where they go on the shape it has now. `s` is what the thing was made by, or null.</summary>
        public static void Relook(World world, Statement s, GameObject host, float height, Bounds? bounds = null, Vector3? scale = null)
        {
            var words = Statement.Make("modify");
            if (s != null) foreach (string key in new[] { "label", "sign" }) if (s.Has(key)) words.Fields[key] = s.Fields[key];
            Look(world, words, host, height, bounds, scale);
            if (host.TryGetComponent(out LightSource light)) light.Offset = Over(height);
        }

        static Vector3 Over(float height) => Vector3.up * Mathf.Max(height * 0.8f, 0.3f);

        /// <summary>What a statement may give anything for a look, and a `modify` may take off it again.</summary>
        public static readonly string[] Decorations = { "label", "sign", "light" };

        /// <summary>Takes off a thing what a `modify` clears of its look: at once, as it may be given another in this same frame.</summary>
        public static void Undress(GameObject host, Statement s)
        {
            foreach (string key in Decorations)
            {
                if (!s.Clears(key)) continue;
                Object had = key == "light" ? (Object)host.GetComponent<LightSource>() : host.transform.Find(key == "label" ? "Label" : "Sign")?.gameObject;
                if (had != null) Object.DestroyImmediate(had);
            }
        }

        /// <summary>A label over it, a sign on its front, a light: the look a statement may give anything.</summary>
        static void Look(World world, Statement s, GameObject host, float height, Bounds? bounds = null, Vector3? scale = null)
        {
            if (world.Font != null && s.Has("label"))
            {
                GameObject label = Text(world, host.transform, "Label", s.Str("label"), 1.6f, new Color(1f, 0.9f, 0.65f));
                label.transform.localPosition = Vector3.up * (height / Mathf.Max(host.transform.lossyScale.y, 0.01f) + 0.35f);
                label.Ensure<ReadableLabel>();
            }
            if (world.Font != null && s.Has("sign"))
            {
                // written on its front, across most of its width, a third of the way down from its top
                Bounds b = bounds ?? new Bounds(Vector3.up * height * 0.5f, new Vector3(1f, height, 1f));
                Vector3 k = scale ?? Vector3.one;
                GameObject sign = Text(world, host.transform, "Sign", s.Str("sign"), Mathf.Clamp(b.size.x * k.x * 0.9f, 0.4f, 6f), new Color(1f, 0.95f, 0.85f));
                sign.transform.localPosition = new Vector3(b.center.x * k.x, Mathf.Max(b.max.y * k.y * 0.7f, 0.3f), b.max.z * k.z + 0.03f);
                sign.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);   // TMP reads towards -Z
                var tmp = sign.GetComponent<TextMeshPro>();
                tmp.rectTransform.sizeDelta = new Vector2(Mathf.Max(b.size.x * k.x, 0.6f), 0.6f);
                tmp.enableAutoSizing = true;
                tmp.fontSizeMin = 0.3f;
                tmp.fontSizeMax = 6f;
            }
            Dictionary<string, object> lightObj = s.Obj("light");
            if (lightObj != null || s.Has("light"))
            {
                LightSource l = host.Ensure<LightSource>();
                Statement light = lightObj != null ? Statement.Wrap(lightObj) : s;
                l.Color = light.TryColor(lightObj != null ? "color" : "light", out Color c) ? c : new Color(1f, 0.85f, 0.63f);
                l.Range = lightObj != null ? light.Num("range", 8f) : 8f;
                l.Intensity = lightObj != null ? light.Num("intensity", 1f) : 1f;
                l.Offset = Over(height);
            }
        }

        /// <summary>Bounce and grip: what is said, over what the body already has.</summary>
        static void Feel(Collider c, Statement s, string surface, float bounce)
        {
            PhysicsMaterial now = c.sharedMaterial;
            float friction = now != null ? now.dynamicFriction : 0.5f;
            if (now != null) bounce = now.bounciness;
            c.sharedMaterial = Material(s.Num("bounce", bounce), s.Has("friction") ? s.Num("friction") : Surfaces.Friction(surface, friction));
        }

        static GameObject Text(World world, Transform parent, string name, string text, float size, Color color)
        {
            Transform old = parent.Find(name);
            GameObject go = old != null ? old.gameObject : new GameObject(name);
            go.transform.SetParent(parent, false);
            var tmp = go.Ensure<TextMeshPro>();
            tmp.font = world.Font;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = color;
            tmp.rectTransform.sizeDelta = new Vector2(4f, 0.6f);
            return go;
        }
    }

    /// <summary>
    /// How far a ball rolls depends on what it rolls on: a long way on a lane or a putting green,
    /// nowhere in a bunker. Loose round things take their drag from the surface under them.
    /// </summary>
    public static class Surfaces
    {
        static readonly Dictionary<string, float> Drag = new Dictionary<string, float>
        {
            ["ice"] = 0.03f, ["glass"] = 0.05f, ["wood"] = 0.08f, ["metal"] = 0.1f, ["felt"] = 0.45f, ["green"] = 0.35f, ["rubber"] = 0.6f,
            ["carpet"] = 0.9f, ["fairway"] = 0.8f, ["stone"] = 0.3f, ["grass"] = 1.6f, ["dry_grass"] = 1.8f, ["sand"] = 4f, ["mud"] = 3f,
            ["asphalt"] = 0.25f, ["concrete"] = 0.25f, ["marble"] = 0.15f, ["snow"] = 1.5f, ["gravel"] = 1.2f, ["cobble"] = 0.5f,
            ["forest_floor"] = 2f, ["dirt"] = 1f, ["swamp"] = 3f,
        };
        static readonly Dictionary<string, float> Grip = new Dictionary<string, float>
        {
            ["ice"] = 0.02f, ["glass"] = 0.1f, ["wood"] = 0.25f, ["metal"] = 0.2f, ["felt"] = 0.35f, ["rubber"] = 0.9f, ["carpet"] = 0.7f,
            ["grass"] = 0.6f, ["sand"] = 0.8f, ["mud"] = 0.7f, ["stone"] = 0.5f,
        };

        public static float Friction(string surface, float fallback) => surface != null && Grip.TryGetValue(surface, out float f) ? f : fallback;

        static readonly RaycastHit[] Below = new RaycastHit[8];

        /// <summary>The first thing straight down that is not `self`: looked for from over a golf ball, that is the ball.</summary>
        static bool Under(Vector3 from, float reach, Transform self, out RaycastHit hit)
        {
            hit = default;
            int n = Physics.RaycastNonAlloc(from, Vector3.down, Below, reach, ~0, QueryTriggerInteraction.Ignore);
            bool found = false;
            for (int i = 0; i < n; i++)
            {
                if (self != null && Below[i].transform.IsChildOf(self) || found && Below[i].distance >= hit.distance) continue;
                hit = Below[i];
                found = true;
            }
            return found;
        }

        /// <summary>The name of what is under a point: a tagged surface, a painted region of ground, or the ground's own material.</summary>
        public static string At(World world, Vector3 point, float reach = 0.6f, Transform self = null)
        {
            if (Under(point + Vector3.up * 0.05f, reach, self, out RaycastHit hit))
            {
                SurfaceTag tag = hit.collider.GetComponentInParent<SurfaceTag>();
                if (tag != null) return tag.Name;
            }
            return world.MaterialAt(point, reach);
        }

        /// <summary>Resting or rolling on something: the ground, or a collider just under it.</summary>
        static bool Touching(World world, Prop p)
        {
            if (p.Shape == null) return false;
            Bounds b = p.Shape.bounds;
            float below = b.extents.y * 1.25f + 0.05f;      // a little over, for slopes
            if (b.center.y - world.Terrain.SolidHeightAt(b.center.x, b.center.z) <= below) return true;
            return Physics.Raycast(b.center, Vector3.down, below, ~0, QueryTriggerInteraction.Ignore);
        }

        public static void Tick(World world, int frame)
        {
            if (frame % 4 != 0) return;
            foreach (Prop p in world.Props.All)
            {
                if (p == null || p.Body == null || p.Held || p.Floating || p.Body.isKinematic || p.GroupId == "shot") continue;
                if (p.Def.Shape != ColliderShape.Sphere && p.GetComponent<SurfaceTag>() == null) continue;
                if (p.Body.linearVelocity.sqrMagnitude < 0.0004f) continue;
                // in the air (thrown, hanging, swinging) nothing drags it but the air
                if (!Touching(world, p)) { p.Body.linearDamping = p.Def.Drag; p.Body.angularDamping = 0.4f; continue; }
                float r = p.Def.Bounds.extents.magnitude * p.transform.localScale.x;
                string name = At(world, p.transform.position, r + 0.2f, p.transform);
                if (name != null && Drag.TryGetValue(name, out float d)) { p.Body.linearDamping = d; p.Body.angularDamping = Mathf.Max(0.05f, d * 0.5f); }
                else p.Body.linearDamping = p.Def.Drag;
            }
        }
    }

    /// <summary>`fx`: something that keeps going. Smoke from a chimney, fire in a brazier, fireflies over a pond, a fountain, a portal.</summary>
    public sealed class Emitter : MonoBehaviour
    {
        public string Kind;
        public float Size = 1f, Rate = 0.6f, Until = -1f;
        public Color? Tint;
        public Transform Follow;
        public Vector3 Offset;
        /// <summary>The world it is in, which it goes with; and the name it has there, if it has one.</summary>
        internal World World;
        internal string Id;
        /// <summary>The thing it is on, when that is scenery with no body to go along with.</summary>
        internal string On;
        ParticleSystem _ps;
        float _due;

        public void Begin()
        {
            bool additive = Kind == "fire" || Kind == "sparks" || Kind == "magic" || Kind == "fireflies" || Kind == "embers" || Kind == "portal";
            _ps = Fx.Stream("Fx_" + Kind, transform, 400);
            _ps.GetComponent<ParticleSystemRenderer>().sharedMaterial = Fx.Material(additive);
            ParticleSystem.MainModule main = _ps.main;
            main.gravityModifier = Kind == "fountain" || Kind == "sparks" || Kind == "waterfall" || Kind == "drips" ? 1f : Kind == "leaves" || Kind == "snowfall" ? 0.05f : -0.02f;
        }

        void Update()
        {
            if (Until > 0f && Time.time > Until) { Destroy(gameObject); return; }
            if (Follow != null) transform.position = Follow.position + Follow.rotation * Offset;
            else if (Follow == null && Offset != Vector3.zero) { Destroy(gameObject); return; }   // what it was on is gone
            if (_ps == null) return;
            float every = Mathf.Lerp(0.2f, 0.015f, Mathf.Clamp01(Rate));
            _due -= Time.deltaTime;
            int guard = 0;
            while (_due <= 0f && guard++ < 6) { _due += every; Puff(); }
        }

        void OnDestroy() { Emitters.Ended(this); }

        void Puff()
        {
            float s = Size;
            Vector3 at = transform.position, v = Vector3.zero;
            Color c = Color.white;
            float size = 0.2f * s, life = 1.5f;
            switch (Kind)
            {
                case "fire": at += Random.insideUnitSphere * 0.25f * s; v = Vector3.up * Random.Range(0.8f, 1.6f) * s; c = Color.Lerp(new Color(1f, 0.45f, 0.1f), new Color(1f, 0.85f, 0.3f), Random.value); size = Random.Range(0.25f, 0.5f) * s; life = 0.7f; break;
                case "smoke": at += Random.insideUnitSphere * 0.3f * s; v = Vector3.up * Random.Range(0.4f, 0.9f) * s + Random.insideUnitSphere * 0.15f; c = new Color(0.35f, 0.35f, 0.37f, 0.5f); size = Random.Range(0.6f, 1.2f) * s; life = 4f; break;
                case "steam": v = Vector3.up * Random.Range(0.5f, 1f) * s; c = new Color(1f, 1f, 1f, 0.35f); size = Random.Range(0.3f, 0.7f) * s; life = 2.5f; break;
                case "sparks": v = (Vector3.up + Random.insideUnitSphere) * 3f * s; c = new Color(1f, 0.8f, 0.4f); size = 0.04f * s; life = 0.8f; break;
                case "fountain": v = Vector3.up * 5f * s + Random.insideUnitSphere * 0.6f; c = new Color(0.7f, 0.9f, 1f, 0.7f); size = 0.08f * s; life = 1.6f; break;
                case "waterfall": at += Vector3.right * Random.Range(-1f, 1f) * s; v = Vector3.down * 0.5f; c = new Color(0.85f, 0.95f, 1f, 0.6f); size = 0.35f * s; life = 2.5f; break;
                case "fireflies": at += Random.insideUnitSphere * 4f * s; v = Random.insideUnitSphere * 0.2f; c = new Color(0.9f, 1f, 0.4f); size = 0.05f; life = 3f; break;
                case "embers": at += Random.insideUnitSphere * 0.4f * s; v = Vector3.up * Random.Range(0.6f, 1.4f) + Random.insideUnitSphere * 0.3f; c = new Color(1f, 0.5f, 0.15f); size = 0.03f; life = 2.5f; break;
                case "leaves": at += Random.insideUnitSphere * 5f * s + Vector3.up * 4f; v = new Vector3(Random.Range(-0.4f, 0.4f), -0.4f, Random.Range(-0.4f, 0.4f)); c = Color.Lerp(new Color(0.8f, 0.4f, 0.1f), new Color(0.9f, 0.7f, 0.2f), Random.value); size = 0.12f; life = 6f; break;
                case "snowfall": at += new Vector3(Random.Range(-6f, 6f), 6f, Random.Range(-6f, 6f)) * s; v = Vector3.down * 0.6f; c = Color.white; size = 0.06f; life = 9f; break;
                case "bubbles": at += Random.insideUnitSphere * 0.3f * s; v = Vector3.up * 0.6f; c = new Color(0.8f, 0.95f, 1f, 0.45f); size = Random.Range(0.05f, 0.15f) * s; life = 3f; break;
                case "portal": { float a = Random.value * Mathf.PI * 2f; at += new Vector3(Mathf.Cos(a), Mathf.Sin(a) + 1.2f, 0f) * s; v = -new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f) * 0.6f * s; c = Color.Lerp(new Color(0.5f, 0.3f, 1f), new Color(0.3f, 0.9f, 1f), Random.value); size = 0.08f * s; life = 1.2f; break; }
                case "magic": at += Random.insideUnitSphere * 0.6f * s; v = Vector3.up * 0.4f + Random.insideUnitSphere * 0.4f; c = Color.Lerp(new Color(1f, 0.85f, 0.4f), new Color(0.8f, 0.5f, 1f), Random.value); size = 0.05f * s; life = 1.5f; break;
                case "dust": at += Random.insideUnitSphere * 2f * s; v = Random.insideUnitSphere * 0.2f; c = new Color(0.8f, 0.72f, 0.6f, 0.3f); size = 0.4f * s; life = 4f; break;
                case "drips": at += new Vector3(Random.Range(-0.5f, 0.5f), 0f, Random.Range(-0.5f, 0.5f)) * s; v = Vector3.zero; c = new Color(0.6f, 0.8f, 1f, 0.8f); size = 0.03f; life = 1.5f; break;
            }
            if (Tint.HasValue) c = new Color(Tint.Value.r, Tint.Value.g, Tint.Value.b, c.a);
            _ps.Emit(new ParticleSystem.EmitParams { position = at, velocity = v, startColor = c, startSize = size, startLifetime = life }, 1);
        }
    }

    public static class Emitters
    {
        static readonly Dictionary<string, Emitter> ById = new Dictionary<string, Emitter>();
        static readonly List<Emitter> Passing = new List<Emitter>();     // the ones that end by themselves, and have no name

        /// <summary>How many there are that have not been ended.</summary>
        public static int Count => ById.Count + Passing.Count;

        /// <summary>The `fx` statement: one that keeps going until it is removed or the place is cleared.</summary>
        public static void Apply(World world, Statement s)
        {
            string id = s.Str("id", "fx");
            Remove(id);
            var go = new GameObject("Fx_" + id);
            go.transform.SetParent(world.transform, false);
            Emitter e = go.AddComponent<Emitter>();
            e.Kind = s.Str("kind", "smoke");
            e.Size = Mathf.Clamp(s.Num("size", 1f), 0.1f, 40f);
            e.Rate = Mathf.Clamp01(s.Num("rate", 0.6f));
            if (s.TryColor("color", out Color c)) e.Tint = c;
            if (s.Has("on"))
            {
                Rules.Subject on = world.Rules.Nearest(s.Str("on"), out bool found);
                if (found && on.Object != null) { e.Follow = on.Object.transform; e.Offset = s.Vec("offset", Vector3.up * 0.5f); }
                else { go.transform.position = found ? on.Position : Vector3.zero; e.On = found ? on.Group : null; }
            }
            else
            {
                Vector3 at = Statement.InWorld(s.Frame(), s.Vec("at", new Vector3(0f, 0f, 4f)));
                at.y += world.SurfaceHeight(at.x, at.z);
                go.transform.position = at;
            }
            e.World = world;
            e.Id = id;
            e.Begin();
            ById[id] = e;
        }

        /// <summary>A burst that goes on for a while: smoke from a wreck, a fire left burning.</summary>
        public static void Timed(World world, string kind, Vector3 at, float seconds, float size, Color? color)
        {
            var go = new GameObject("Fx_" + kind);
            go.transform.SetParent(world.transform, false);      // when the world goes, so does it
            go.transform.position = at;
            Emitter e = go.AddComponent<Emitter>();
            e.Kind = kind;
            e.Size = Mathf.Clamp(size, 0.1f, 40f);
            e.Tint = color;
            e.Until = Time.time + Mathf.Clamp(seconds, 0.5f, 120f);
            e.World = world;
            e.Begin();
            Passing.Add(e);
        }

        /// <summary>A thing was moved, and what is on it goes along.</summary>
        internal static void Carry(string on, Vector3 by)
        {
            foreach (Emitter e in ById.Values) if (e != null && e.On == on && e.Follow == null) e.transform.position += by;
        }

        /// <summary>One is no longer there, however it went. (There may be another by its name already.)</summary>
        internal static void Ended(Emitter e)
        {
            if (e.Id == null) Passing.Remove(e);
            else if (ById.TryGetValue(e.Id, out Emitter now) && ReferenceEquals(now, e)) ById.Remove(e.Id);
        }

        public static void Remove(string id)
        {
            if (ById.TryGetValue(id, out Emitter e)) { if (e != null) Object.Destroy(e.gameObject); ById.Remove(id); }
        }

        /// <summary>Everything that goes on in this world, with a name or without. What is begun after this, even at once, is let be.</summary>
        public static void Clear(World world)
        {
            var going = new List<Emitter>(Passing);
            going.AddRange(ById.Values);
            foreach (Emitter e in going)
            {
                if (e != null && e.World != world) continue;
                Ended(e);
                if (e != null) Object.Destroy(e.gameObject);
            }
        }
    }
}
