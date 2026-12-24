using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A solid thing: it falls, rolls, can be pushed, grabbed, thrown, and may react when used or hit.
    /// The body (rigidbody + collider) and the visible mesh are separate objects, so that while a
    /// prop is held the mesh can track the hand exactly while the body sweeps through physics.
    /// </summary>
    public sealed class Prop : MonoBehaviour
    {
        public AssetDef Def;
        public string GroupId;
        public Rigidbody Body;
        public Collider Shell;      // its collider, once something has asked for it (see Fields.cs)
        public Transform Visual;
        public PropSystem System;
        public Color Tint = Color.white;
        public bool Given;          // made by `give`: stays with the user through `clear`
        public bool Floating;       // waiting in the air to be picked up
        public Grabber Holder;
        public float Length = 0.3f; // how far the business end is from the grip, for tools
        public float Born;
        public int Number { get; set; } = Rules.NextNumber();
        public float LetGoAt;       // when a hand last let go of it
        public bool Thrown;         // it left the hand at speed, and was not just put down
        public float RuledAt = -1f;     // when a rule last fired for it being hit, so one knock is one hit
        public float AwaySince = -1f;   // when it was first found waiting out of the user's reach; negative while in reach
        public float Damage = 1f;       // for a shot: what it takes from something with health
        public float Blast;             // for a shot: how far round it goes off where it lands, or 0
        public bool Hostile;            // a shot fired at the user, which hurts them when it reaches them
        public string Side = "";        // the team of the creature that fired this shot: it strikes only their enemies
        /// <summary>Come to rest on ground too far from the user to be solid: held still until it is again.</summary>
        public bool Parked { get; private set; }
        public Vector3 LookedAt;        // where it was, how fast it went, and when, as the zones last looked (Zones.cs)
        public float LookedSpeed, LookedTime = -1f;
        public int Joined;              // how many joints hold it (Joints.cs): it is then never parked, retired or sent back
        public float Still;             // seconds it has lain still out there

        Vector3 _floatAnchor;
        float _lastSound;
        MaterialPropertyBlock _props;
        Renderer _renderer;

        public bool Held => Holder != null;
        Collider _shape;
        public Collider Shape => _shape != null ? _shape : _shape = GetComponent<Collider>();

        public void SetTint(Color c)
        {
            Tint = c;
            if (_renderer == null) _renderer = Visual.GetComponent<Renderer>();
            if (_props == null) _props = new MaterialPropertyBlock();
            _props.SetColor("_Tint", c);
            _props.SetFloat("_Appear", 1f);
            _renderer.SetPropertyBlock(_props);
        }

        public void FloatAt(Vector3 position)
        {
            Floating = true;
            _floatAnchor = position;
            Body.isKinematic = true;
            transform.position = position;
        }

        public void Park()
        {
            if (Parked || Held || Floating || Joined > 0 || Body.isKinematic) return;
            Body.linearVelocity = Body.angularVelocity = Vector3.zero;
            Body.isKinematic = true;
            Parked = true;
        }

        public void Unpark()
        {
            Still = 0f;
            if (!Parked) return;
            Parked = false;
            if (!Held && !Floating) Body.isKinematic = false;
        }

        /// <summary>It lies, falls or floats in another world, and this only shows it. Where it is is for whoever says so.</summary>
        public void Follow(int flags)
        {
            enabled = false;
            Body.isKinematic = true;
            Body.interpolation = RigidbodyInterpolation.None;
            Given = (flags & HostedState.Given) != 0;
            Floating = (flags & HostedState.Floating) != 0;
            Parked = (flags & HostedState.Asleep) != 0;
        }

        public void Drop()
        {
            if (!Floating) return;
            Floating = false;
            Body.isKinematic = false;
        }

        void FixedUpdate()
        {
            if (Floating && !Held)
            {
                float t = Time.time - Born;
                Body.MovePosition(_floatAnchor + Vector3.up * (Mathf.Sin(t * 1.6f) * 0.03f));
                // a gun hangs level, grip down, as it will sit in the hand; other tools lean back a little
                Body.MoveRotation(Quaternion.Euler(0f, t * 25f, 0f) * Quaternion.Euler(Def != null && Def.HasMuzzle ? 90f : Def != null && Def.Tool ? -20f : 0f, 0f, 0f));
                Parked = false;
                return;
            }
            if (Held) Parked = false;
            if (Held || Body.isKinematic) return;
            System.Support(this, Time.fixedDeltaTime);
            Wind.Push(this);
            if (Def != null && Def.Behavior == "balloon")
            {
                // lighter than air: push up against gravity, with a little drift
                Body.AddForce(-Physics.gravity * 1.25f * Body.mass + new Vector3(Mathf.Sin(Time.time * 0.7f + Born), 0f, Mathf.Cos(Time.time * 0.5f + Born)) * 0.02f);
                if (transform.position.y > 35f) System.Pop(this);
            }
            else if (System != null && System.World.Play != null) System.World.Play.Zones.Act(this, Time.fixedDeltaTime);
        }

        void OnCollisionEnter(Collision collision)
        {
            if (System == null) return;
            float speed = collision.relativeVelocity.magnitude;
            if (speed < 0.5f || Time.time - _lastSound < 0.08f) return;
            _lastSound = Time.time;
            System.OnHit(this, collision, speed);
        }

        void OnCollisionStay(Collision collision)
        {
            if (System == null || Held || Body.isKinematic || Body.linearVelocity.sqrMagnitude < 0.1f || GroupId == "shot") return;
            System.World.Ambience.Sound.Rub(this, collision);
        }
    }

    /// <summary>Creates and looks after physics props and the things the user is given to hold.</summary>
    public sealed partial class PropSystem
    {
        public const int MaxPhysics = 64;
        const int MaxStrokes = 80;

        readonly World _world;
        readonly Transform _root;
        readonly List<Prop> _props = new List<Prop>();
        readonly List<GameObject> _strokes = new List<GameObject>();
        static readonly Dictionary<int, PhysicsMaterial> Materials = new Dictionary<int, PhysicsMaterial>();
        Material _stroke;
        float _gravity = 1f, _lastShotBurst = -1f;
        int _auto;

        /// <summary>The list itself, to be read only: walked as an interface it made garbage, every frame, several times over.</summary>
        public List<Prop> All => _props;
        public World World => _world;
        public float Gravity => _gravity;

        public PropSystem(World world)
        {
            _world = world;
            _root = new GameObject("Props").transform;
            _root.SetParent(world.transform, false);
            SetGravity(1f);
            Debris = new Debris(world);
            world.Terrain.ColliderMoved += OnGroundMoved;
            world.Terrain.Reshaped += OnGroundReshaped;
        }

        /// <summary>The pieces of whatever has been broken.</summary>
        public Debris Debris { get; }

        // ---- ground that is not solid
        //
        // Physics has ground only for some way round the user (see TerrainSystem.Covers). A ball
        // driven down a fairway goes further than that, and a town's worth of crates is left behind
        // when the user drives off. Those are held up here, by the shape of the ground itself.

        /// <summary>One physics step for a loose thing beyond the solid ground: it lands, bounces, rolls or slides, and comes to rest.</summary>
        public void Support(Prop p, float dt)
        {
            TerrainSystem terrain = _world.Terrain;
            Vector3 at = p.Body.position;
            if (terrain.Covers(at.x, at.z) || !terrain.HasGround || !float.IsNaN(_world.Structures.FloorAt(at))) return;
            Collider shape = p.Shape;
            if (shape == null) return;
            Vector3 v = p.Body.linearVelocity;
            float ground = terrain.SolidHeightAt(at.x, at.z), low = shape.bounds.min.y;
            if (low + v.y * dt > ground + 0.01f) { p.Still = 0f; return; }
            if (p.Blast > 0f) { Explode(p, new Vector3(at.x, ground, at.z)); return; }

            const float e = 1.25f;
            Vector3 up = new Vector3(terrain.SolidHeightAt(at.x - e, at.z) - terrain.SolidHeightAt(at.x + e, at.z), 2f * e,
                terrain.SolidHeightAt(at.x, at.z - e) - terrain.SolidHeightAt(at.x, at.z + e)).normalized;
            p.Body.position = at + Vector3.up * (ground - low);
            float into = Vector3.Dot(v, up);
            if (into < -0.5f)
            {
                HeldItemRuntime item = p.GetComponent<HeldItemRuntime>();
                if (item != null && item.Profile != null && item.Profile.Action == "payload" && item.Armed) { item.Detonate(); return; }
                if (Dashed(p, -into)) return;
            }
            if (into < 0f)
            {
                PhysicsMaterial material = shape.sharedMaterial;
                v -= up * (into * (1f + (into < -1f && material != null ? material.bounciness : 0f)));
            }
            Vector3 along = v - up * Vector3.Dot(v, up);
            if (p.Def.Shape == ColliderShape.Sphere) p.Body.angularVelocity = Vector3.Cross(up, along) / Mathf.Max(shape.bounds.extents.y, 0.02f);
            else
            {
                v += Vector3.MoveTowards(along, Vector3.zero, 5f * Mathf.Abs(_gravity) * dt) - along;
                p.Body.angularVelocity *= Mathf.Clamp01(1f - 4f * dt);
            }
            p.Body.linearVelocity = v;
            if (v.sqrMagnitude > 0.01f) p.Still = 0f;
            else if ((p.Still += dt) > 0.4f && _gravity > 0.05f && !_world.Play.Zones.Moves(at)) p.Park();
        }

        /// <summary>
        /// The solid ground went somewhere else, in this very frame. What it now reaches is loose
        /// again; what lay at rest on the part that is gone is held where it is before it can drop.
        /// </summary>
        void OnGroundMoved()
        {
            TerrainSystem terrain = _world.Terrain;
            foreach (Prop p in _props)
            {
                if (p == null || p.Held || p.Floating) continue;
                Vector3 at = p.transform.position;
                if (p.Parked)
                {
                    // also when the ground itself changed under it: it finds its own level again
                    if (!terrain.HasGround || terrain.Covers(at.x, at.z) || Mathf.Abs(p.Shape.bounds.min.y - terrain.SolidHeightAt(at.x, at.z)) > 0.08f) p.Unpark();
                    continue;
                }
                if (p.Body.isKinematic || !terrain.HasGround || terrain.Covers(at.x, at.z) || _gravity <= 0.05f || p.Body.linearVelocity.sqrMagnitude > 0.04f) continue;
                if (float.IsNaN(_world.Structures.FloorAt(at)) && Mathf.Abs(p.Shape.bounds.min.y - terrain.SolidHeightAt(at.x, at.z)) < 0.08f) p.Park();
            }
        }

        /// <summary>The ground was dug or raised here: what lay on it is loose again, and nothing is left under it.</summary>
        void OnGroundReshaped(Rect area)
        {
            TerrainSystem terrain = _world.Terrain;
            foreach (Prop p in _props)
            {
                if (p == null || p.Held || p.Floating || p.Body == null || p.Shape == null) continue;
                Vector3 at = p.Body.position;
                if (!area.Contains(new Vector2(at.x, at.z)) || !float.IsNaN(_world.Structures.FloorAt(at))) continue;
                p.Unpark();
                if (p.Body.isKinematic) continue;
                float under = terrain.SolidHeightAt(at.x, at.z) - p.Shape.bounds.min.y;
                if (under > 0.01f)
                {
                    p.Body.position = p.transform.position = at + Vector3.up * (under + 0.02f);
                    Vector3 v = p.Body.linearVelocity;
                    p.Body.linearVelocity = new Vector3(v.x, Mathf.Max(v.y, 0f), v.z);
                }
                p.Body.WakeUp();
            }
        }

        public static PhysicsMaterial Bouncy(float bounce)
        {
            int key = Mathf.RoundToInt(Mathf.Clamp(bounce, 0f, 1f) * 20f);
            if (!Materials.TryGetValue(key, out PhysicsMaterial m))
            {
                m = new PhysicsMaterial("Bounce" + key)
                {
                    bounciness = key / 20f, dynamicFriction = 0.5f, staticFriction = 0.55f,
                    bounceCombine = PhysicsMaterialCombine.Maximum, frictionCombine = PhysicsMaterialCombine.Average,
                };
                Materials[key] = m;
            }
            return m;
        }

        public void SetGravity(float g)
        {
            _gravity = Mathf.Clamp(g, -0.5f, 2f);
            Physics.gravity = new Vector3(0f, -9.81f * _gravity, 0f);
            foreach (Prop p in _props) if (p != null) { p.Unpark(); if (!p.Body.isKinematic) p.Body.WakeUp(); }
        }

        // ------------------------------------------------------------------ creation

        Prop Create(AssetDef def, string groupId, Vector3 position, Quaternion rotation, Vector3 scale, Color tint)
        {
            var go = new GameObject("Prop_" + def.Id);
            go.transform.SetParent(_root, false);
            go.transform.SetPositionAndRotation(position, rotation);
            go.transform.localScale = scale;

            var visual = new GameObject("Visual");
            visual.transform.SetParent(go.transform, false);
            Mesh mesh = def.Mesh;
            visual.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = visual.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.sharedMaterials = _world.Objects.MaterialsFor(mesh);

            Bounds b = def.Bounds;
            switch (def.Shape)
            {
                case ColliderShape.Sphere:
                    SphereCollider sc = go.AddComponent<SphereCollider>();
                    sc.center = b.center;
                    sc.radius = Mathf.Max(b.extents.x, b.extents.y, b.extents.z);
                    sc.sharedMaterial = Bouncy(def.Bounce);
                    break;
                case ColliderShape.Capsule:
                    CapsuleCollider cc = go.AddComponent<CapsuleCollider>();
                    cc.center = b.center;
                    cc.direction = 1;
                    cc.radius = Mathf.Max(b.extents.x, b.extents.z);
                    cc.height = b.size.y;
                    cc.sharedMaterial = Bouncy(def.Bounce);
                    break;
                default:
                    BoxCollider bc = go.AddComponent<BoxCollider>();
                    Box(bc, b);
                    bc.sharedMaterial = Bouncy(def.Bounce);
                    break;
            }

            if (_world.Vehicle != null) _world.Vehicle.PassThrough(go.GetComponent<Collider>());   // loose things never shove the user about

            Rigidbody body = go.AddComponent<Rigidbody>();
            body.mass = MassOf(def, scale);
            body.linearDamping = def.Drag;
            body.angularDamping = 0.4f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            // round things may turn as fast as they roll: held to the usual limit a golf ball skidded, and stopped, at a walking pace
            if (def.Shape == ColliderShape.Sphere) body.maxAngularVelocity = Mathf.Max(body.maxAngularVelocity, 30f / Mathf.Max(b.extents.y * scale.y, 0.01f));
            // Swept (ContinuousDynamic), a small thing is only stopped at the face of what it hits when it goes
            // further in one step than both are thick. Against anything deeper it was found inside, and pushed out
            // by the nearest side: a ball rolled at a post went down through the floor and out behind it.
            body.collisionDetectionMode = Small(b, scale) ? groupId == "shot" ? CollisionDetectionMode.ContinuousDynamic : CollisionDetectionMode.ContinuousSpeculative : CollisionDetectionMode.Discrete;

            if (groupId != "shot") Shadows.Cast(go.transform, b, mr);
            Prop prop = go.AddComponent<Prop>();
            prop.Def = def;
            prop.GroupId = groupId;
            prop.Body = body;
            prop.Visual = visual.transform;
            prop.System = this;
            prop.Born = Time.time;
            prop.Length = Mathf.Max(0.1f, b.max.y * scale.y);
            prop.SetTint(tint);
            if (def.Held != null) go.AddComponent<HeldItemRuntime>().Init(prop, def.Held);
            _props.Add(prop);
            Trim();
            return prop;
        }

        static void Box(BoxCollider box, Bounds b)
        {
            box.center = b.center;
            box.size = Vector3.Max(b.size, Vector3.one * 0.02f);
        }

        static bool Small(Bounds b, Vector3 scale) => b.extents.magnitude * scale.x < 0.25f;

        static float MassOf(AssetDef def, Vector3 scale) => Mathf.Clamp(def.Mass * Mathf.Pow(Mathf.Max(0.05f, scale.x * scale.y * scale.z), 0.7f), 0.02f, 400f);

        /// <summary>
        /// Something was made again (see ObjectSystem.Refit): every loose or held one of it is that now.
        /// It keeps its body and its collider, and with them its joints, what holds it and what it passes
        /// through. Returns how many there were.
        /// </summary>
        public int Refit(AssetDef was, AssetDef now)
        {
            int count = 0;
            foreach (Prop p in _props)
            {
                if (p == null || p.Def != was) continue;
                count++;
                Vector3 scale = p.transform.localScale;
                Mesh mesh = now.Mesh;
                Bounds b = now.Bounds;
                p.Def = now;
                p.Visual.GetComponent<MeshFilter>().sharedMesh = mesh;
                p.Visual.GetComponent<MeshRenderer>().sharedMaterials = _world.Objects.MaterialsFor(mesh);
                if (Mathf.Abs(p.Body.mass - MassOf(was, scale)) < p.Body.mass * 0.02f) p.Body.mass = MassOf(now, scale);      // one it was told stays
                p.Body.collisionDetectionMode = Small(b, scale) ? CollisionDetectionMode.ContinuousSpeculative : CollisionDetectionMode.Discrete;
                p.Length = Mathf.Max(0.1f, b.max.y * scale.y);
                float low = p.Shape.bounds.min.y;
                if (p.Shape is BoxCollider box) Box(box, b);      // what is made is never a ball or a capsule
                Physics.SyncTransforms();
                p.Unpark();
                // lying on something, it is not left inside it
                float under = low - p.Shape.bounds.min.y;
                if (under > 0f && !p.Held && !p.Floating && p.Joined == 0) p.Body.position = p.transform.position = p.transform.position + Vector3.up * under;
                if (!p.Body.isKinematic) p.Body.WakeUp();
                ThingSettings.Relook(_world, _world.Play.Source(p.GroupId), p.gameObject, b.size.y * scale.y);
            }
            return count;
        }

        /// <summary>Keeps the number of loose physics props under the limit by retiring the oldest.</summary>
        void Trim()
        {
            int loose = 0;
            foreach (Prop p in _props) if (p != null && !p.Given) loose++;
            // spent shots go first: a burst from a rifle must not eat the apples the user was given to throw
            for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < _props.Count && loose > MaxPhysics; i++)
            {
                Prop p = _props[i];
                if (p == null || p.Given || p.Held || p.Joined > 0 || (pass == 0 && p.GroupId != "shot")) continue;
                Object.Destroy(p.gameObject);
                _props.RemoveAt(i--);
                loose--;
            }
        }

        string NextId(string kind) => kind + "_p" + (++_auto);

        /// <summary>One loose thing, or a run of them when the statement says `repeat`: a row of pins, a stack of crates.</summary>
        /// <param name="rests">They are just where they are to lie, on something (see ObjectSystem.Rest).</param>
        public void SpawnPhysics(Statement s, AssetDef def, List<Pose> copies, Vector3 scale, bool rests = false)
        {
            string id = s.Str("id") ?? (s.AutoId = _world.Name(s) ?? NextId("spawn"));
            _world.Objects.Supersede(id);
            Color tint = s.TryColor("tint", out Color c) ? c : Color.white;
            foreach (Pose copy in copies)
            {
                var at = new Vector3(copy.position.x, _world.SurfaceHeight(copy.position.x, copy.position.z) + copy.position.y, copy.position.z);
                at.y = rests ? at.y + 0.002f : _world.Footing(at, at.y) + 0.05f;       // (put on a bridge, it is not put inside it)
                Create(def, id, at, copy.rotation, scale, tint);
            }
        }

        /// <summary>A physics prop made by a kit. It is removed with the kit.</summary>
        public Prop SpawnLoose(string groupId, AssetDef def, Vector3 position, Quaternion rotation, Vector3 scale, Color tint)
        {
            return Create(def, groupId, position, rotation, scale, tint);
        }

        /// <summary>Takes one prop out of the world, out of the hand first if it is in one.</summary>
        public void Destroy(Prop p)
        {
            if (p == null) return;
            if (p.Holder != null) p.Holder.ForceRelease();
            _props.Remove(p);
            Object.Destroy(p.gameObject);
        }

        public void RemoveQuietly(string id)
        {
            foreach (Prop p in Matching(id))
            {
                if (p.Given) continue;
                if (p.Holder != null) p.Holder.ForceRelease();
                _props.Remove(p);
                Object.Destroy(p.gameObject);
            }
        }

        /// <returns>How many there are.</returns>
        public int ScatterPhysics(Statement s, AssetDef def, int count)
        {
            string id = s.Str("id") ?? (s.AutoId = _world.Name(s) ?? NextId("scatter"));
            _world.Objects.Supersede(id);
            count = Mathf.Min(count, 30);
            int seed = s.Seed(id.GetHashCode());
            var rng = new System.Random(seed);
            float rMin = 1.2f, rMax = 4f;
            if (s.TryRange("radius", out float a, out float b)) { rMin = Mathf.Max(0.6f, a); rMax = Mathf.Max(b, rMin + 0.2f); }
            float sMin = 1f, sMax = 1f;
            if (s.TryRange("scale", out a, out b)) { sMin = a; sMax = b; }
            string area = s.Str("area", "front");
            float arcCenter = 0f, arcHalf = area == "around" || area == "ring" || area == "everywhere" ? 180f : 55f;
            if (area == "left") arcCenter = -90f; else if (area == "right") arcCenter = 90f; else if (area == "behind") arcCenter = 180f;
            Color tint = s.TryColor("tint", out Color c) ? c : Color.white;
            bool hasTint = s.Has("tint");
            Pose frame = s.Frame();
            float body = Mathf.Max(def.Bounds.extents.x, def.Bounds.extents.z);

            // Loose things asked for indoors land in a room: the one named, or the one the user is in.
            StructureSystem.Room room = null;
            Pose roomPose = Pose.identity;
            if (s.Has("room")) _world.Structures.TryRoom(s.Str("room"), out room, out roomPose);
            else { StructureSystem.Room here = _world.Structures.RoomAt(frame.position); if (here != null) _world.Structures.TryRoom(here.Id, out room, out roomPose); }
            if (room != null)
            {
                _world.Structures.TrackFurnishing(id);
                List<Pose> spots = _world.Objects.InRoom(room, roomPose, s, def, count, sMin, sMax, rng);
                foreach (Pose spot in spots)
                {
                    float scale = Mathf.Lerp(sMin, sMax, (float)rng.NextDouble());
                    float floor = _world.SurfaceHeight(spot.position.x, spot.position.z);
                    Create(def, id, new Vector3(spot.position.x, floor + spot.position.y + 0.05f, spot.position.z), spot.rotation, Vector3.one * scale, hasTint ? tint : Color.white);
                }
                return spots.Count;
            }

            // dropped in from a little way up, each on ground of its own: a pile of things that
            // started inside one another bursts apart when the physics wakes up
            var taken = new List<Vector3>();
            var fall = new ObjectSystem.Fall(s, _world.Again);
            // (nor where the user stands now; however it is turned)
            bool Shuts(Vector3 at, float scale)
            {
                bool shuts = ObjectSystem.Largest(def, Vector3.one * scale) >= ObjectSystem.Kicked
                    && _world.Objects.InUser(def, new Vector3(at.x, _world.SurfaceHeight(at.x, at.z), at.z), Quaternion.identity, Vector3.one * scale, body * scale * 0.42f);
                fall.Gave |= shuts;
                return shuts;
            }
            var aside = new List<Vector3>();        // what was offered another place (see ObjectSystem.Populate)
            int stand = 0;
            bool Apart(List<Vector3> from, Vector3 at, float claim)
            {
                foreach (Vector3 other in from)
                    if (new Vector2(other.x - at.x, other.y - at.z).magnitude < (other.z + claim) * 1.05f) return false;
                return true;
            }
            for (int i = 0; i < count; i++)
            {
                float scale = Mathf.Lerp(sMin, sMax, (float)rng.NextDouble());
                float claim = body * scale;
                Vector3 spot = Vector3.zero;
                bool found = false, known = fall.Next(out int needed, out int more);
                int offers = 0;
                void Try(int attempt, System.Random by)
                {
                    float angle = (arcCenter + ((float)by.NextDouble() * 2f - 1f) * arcHalf) * Mathf.Deg2Rad;
                    float radius = Mathf.Lerp(rMin, rMax + attempt * 0.15f, (float)by.NextDouble());
                    spot = Statement.InWorld(frame, new Vector3(Mathf.Sin(angle) * radius, 0f, Mathf.Cos(angle) * radius));
                    found = Apart(taken, spot, claim);
                }
                for (int attempt = 0; known ? attempt < needed : attempt < 16 && !found; attempt++) { offers++; Try(attempt, rng); }
                taken.Add(new Vector3(spot.x, spot.z, claim));
                if (known ? more > 0 : Shuts(spot, scale) || !Apart(aside, spot, claim))
                {
                    System.Random others = ObjectSystem.Fall.More(seed, i);
                    int most = known ? more : ObjectSystem.Spare;
                    bool shuts = true;
                    for (more = 0; more < most && shuts; more++)
                    {
                        Try(more, others);
                        shuts = known || !found || !Apart(aside, spot, claim) || Shuts(spot, scale);
                    }
                    aside.Add(new Vector3(spot.x, spot.z, claim));
                    if (shuts && !known) more = ObjectSystem.Fall.Shut;
                }
                fall.Add(offers, more);
                if (more < 0) { rng.NextDouble(); rng.NextDouble(); continue; }      // (what it would have drawn, for the sake of the next)
                stand++;
                float y = _world.SurfaceHeight(spot.x, spot.z) + 0.3f + (float)rng.NextDouble() * 0.3f;
                Create(def, id, new Vector3(spot.x, y, spot.z), Quaternion.Euler(0f, (float)rng.NextDouble() * 360f, 0f), Vector3.one * scale, hasTint ? tint : Color.white);
            }
            fall.Write();
            return stand;
        }

        /// <summary>Puts something within reach, floating, for the user to take.</summary>
        public void Give(Statement s)
        {
            string name = s.Str("asset", "cube");
            AssetDef def = Library.FindAsset(name);
            bool standIn = def == null;
            if (standIn) def = Library.Asset("cube");
            def = Finishes.Dress(def, s);
            string id = s.Str("id") ?? (s.AutoId = _world.Name(s) ?? NextId("give"));
            _world.Objects.Supersede(id);
            _world.Play.Outdate(id);

            // things that are not made to be held arrive as a hand-sized model
            float scale = 1f;
            if (!def.Holdable)
            {
                float biggest = Mathf.Max(def.Bounds.size.x, def.Bounds.size.y, def.Bounds.size.z);
                scale = Mathf.Min(1f, 0.32f / Mathf.Max(biggest, 0.01f));
            }

            Vector3 position = InReach();

            Color tint = s.TryColor("tint", out Color c) ? c : Color.white;
            Prop prop = Create(def, id, position, Quaternion.identity, Vector3.one * scale, tint);
            prop.Given = true;
            prop.FloatAt(position);
            Sfx.Play("sparkle", position, 0.5f);
            Fx.Burst(position, new Color(1f, 0.9f, 0.6f), Color.white, 16, 0.8f, 0.03f, 0.7f, 0f, true);
            if (standIn && _world.Font != null) AddLabel(prop, name.Replace('_', ' '));
            _world.Placed(s, name, def, standIn, position, null);
            _world.OnGiven(prop);
        }

        /// <summary>How far from the user's head something waiting to be taken still counts as within reach.</summary>
        public const float Reach = 1.5f;
        /// <summary>How far the user walks from something waiting for them before it comes along.</summary>
        const float LeftBehind = 4f;

        /// <summary>A free spot in the air in front of the user, at the height of a hand: where things wait to be taken.</summary>
        Vector3 InReach()
        {
            Vector3 forward = _world.Player.Look;
            forward.y = 0f;
            forward = forward.sqrMagnitude > 0.01f ? forward.normalized : Vector3.forward;
            Vector3 origin = _world.Player.Eyes;
            int waiting = 0;
            foreach (Prop p in _props) if (p != null && p.Floating && !p.Held && (p.transform.position - origin).magnitude < Reach) waiting++;
            // At the hip and off to one side, where a hand finds it and the eyes need not: hung at
            // chest height straight ahead, a thing the user had put down was "getting in my face".
            Vector3 side = Vector3.Cross(Vector3.up, forward) * ((waiting / 2 + 1) * 0.3f * (waiting % 2 == 0 ? 1f : -1f));
            Vector3 position = origin + forward * 0.45f + side + Vector3.down * 0.45f;
            position.y = Mathf.Max(position.y, 0.6f);
            return position;
        }

        /// <summary>True for something the user was given that is waiting in the air close enough to take.</summary>
        public bool WithinReach(Prop p)
        {
            return p != null && p.Floating && !p.Held && _world.Player.Here && (p.transform.position - _world.Player.Eyes).magnitude < Reach;
        }

        /// <summary>Hung in the air within reach, to be taken: what was in a hand when the world was saved.</summary>
        public void Offer(Prop p)
        {
            p.FloatAt(InReach());
            p.transform.position = p.Body.position;
        }

        void AddLabel(Prop prop, string text)
        {
            var go = new GameObject("Label");
            go.transform.SetParent(prop.transform, false);
            go.transform.localPosition = new Vector3(0f, 0.9f, 0f);
            TextMeshPro tmp = go.AddComponent<TextMeshPro>();
            tmp.font = _world.Font;
            tmp.text = text;
            tmp.fontSize = 0.8f;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(1f, 0.85f, 0.6f);
            tmp.rectTransform.sizeDelta = new Vector2(2f, 0.3f);
            go.AddComponent<ReadableLabel>();
        }

        // ------------------------------------------------------------------ changes

        List<Prop> Matching(string id)
        {
            var result = new List<Prop>();
            if (string.IsNullOrEmpty(id)) return result;
            string prefix = id + ".";
            foreach (Prop p in _props)
            {
                if (p != null && (p.GroupId == id || p.GroupId.StartsWith(prefix, System.StringComparison.Ordinal))) result.Add(p);
            }
            return result;
        }

        /// <summary>A loose or held thing made bigger or smaller, its weight and reach with it, and not sunk into what it stands on.</summary>
        public void Resize(Prop p, Vector3 by)
        {
            Vector3 was = p.transform.localScale, to = Vector3.Scale(was, by);
            float biggest = Mathf.Max(to.x, to.y, to.z);
            if (biggest > 60f) to *= 60f / biggest;
            else if (biggest < 0.02f) return;
            p.transform.localScale = to;
            float volume = to.x * to.y * to.z / Mathf.Max(was.x * was.y * was.z, 0.000001f);
            p.Body.mass = Mathf.Clamp(p.Body.mass * Mathf.Pow(volume, 0.7f), 0.02f, 400f);
            p.Length = Mathf.Max(0.1f, p.Def.Bounds.max.y * to.y);
            float lift = -p.Def.Bounds.min.y * (to.y - was.y);
            p.Unpark();
            if (lift > 0f && !p.Held && !p.Floating) p.Body.position = p.transform.position = p.transform.position + Vector3.up * lift;
        }

        public void Remove(string id) => Remove(id, Matching(id));

        /// <summary>Makes way for what is to have this id now (see ObjectSystem.Supersede, which is what to call).</summary>
        internal void Supersede(string id) => Remove(id, _props.FindAll(p => p != null && p.GroupId == id));

        void Remove(string id, List<Prop> gone)
        {
            _world.Objects.Forget(id);
            Debris.Sweep(id);
            foreach (Prop p in gone)
            {
                if (p.Holder != null) p.Holder.ForceRelease();
                Fx.Burst(p.transform.position, p.Tint, Color.white, 10, 0.8f, 0.03f, 0.5f, 0f, true);
                _props.Remove(p);
                Object.Destroy(p.gameObject);
            }
        }

        /// <summary>The user was moved (brought back to the middle): what is waiting in the air for them comes along.</summary>
        public void Carry(Vector3 from, Vector3 to, Quaternion turn)
        {
            foreach (Prop p in _props)
                if (p != null && p.Floating && !p.Held) p.FloatAt(to + turn * (p.transform.position - from));
        }

        /// <summary>Removes every prop there is, loose, given or in a hand, and every stroke of paint.</summary>
        public void ClearAll()
        {
            foreach (Prop p in _props)
            {
                if (p == null) continue;
                if (p.Holder != null) p.Holder.ForceRelease();
                Object.Destroy(p.gameObject);
            }
            _props.Clear();
            ClearLoose();
        }

        /// <summary>Removes loose physics props. Things the user was given stay.</summary>
        public void ClearLoose()
        {
            Debris.Clear();
            for (int i = _props.Count - 1; i >= 0; i--)
            {
                Prop p = _props[i];
                if (p == null) { _props.RemoveAt(i); continue; }
                if (p.Given || p.Held) continue;
                Object.Destroy(p.gameObject);
                _props.RemoveAt(i);
            }
            foreach (GameObject stroke in _strokes) if (stroke != null) Object.Destroy(stroke);
            _strokes.Clear();
        }

        public void Tick(float dt)
        {
            Debris.Tick(dt);
            // how far out and how far down is out of the world: wide ground and deep ground are still in it
            _world.Terrain.Span(out float deepest, out _);
            float rim = Mathf.Max(250f, World.Radius * 1.5f), bottom = Mathf.Min(-30f, deepest - 20f);
            for (int i = _props.Count - 1; i >= 0; i--)
            {
                Prop p = _props[i];
                if (p == null) { _props.RemoveAt(i); continue; }
                Vector3 pos = p.transform.position;
                // Something waiting to be taken waits where the user can take it. They may have been put
                // somewhere else since it was hung in the air: set down from a ride, shrunk from a giant
                // (in the 20:45 session the blaster was left floating overhead), or walked well away.
                if (p.Given && p.Floating && !p.Held && _world.Player.Here)
                {
                    bool away = (pos - _world.Player.Eyes).magnitude > LeftBehind;
                    if (!away) p.AwaySince = -1f;
                    else if (p.AwaySince < 0f) p.AwaySince = Time.time;
                    else if (Time.time - p.AwaySince > 2f)
                    {
                        Vector3 near = InReach();
                        p.FloatAt(near);
                        p.AwaySince = -1f;
                        SessionLog.Write("recover", "asset", p.Def.Id, "id", p.GroupId, "from", pos, "to", near, "why", "waiting out of reach, brought back");
                    }
                }
                // A tool that was THROWN comes back once it has landed, to be thrown again. One that was
                // put down stays down, where a point and a squeeze of the grip picks it up: coming
                // back to hang in front of someone who had just dropped it on purpose annoyed everyone.
                float since = Time.time - p.LetGoAt;
                if (p.Given && p.Def.Tool && p.Thrown && !p.Held && !p.Floating && p.Joined == 0 && _world.Player.Here
                    && (p.GetComponent<HeldItemRuntime>() == null || !p.GetComponent<HeldItemRuntime>().Busy)
                    && ((since > 1.2f && p.Body.linearVelocity.sqrMagnitude < 0.05f) || since > 4f))
                {
                    p.Thrown = false;
                    Vector3 back = InReach();
                    p.Body.linearVelocity = Vector3.zero;
                    p.Body.angularVelocity = Vector3.zero;
                    p.FloatAt(back);
                    Sfx.Play("sparkle", back, 0.4f);
                    SessionLog.Write("recover", "asset", p.Def.Id, "id", p.GroupId, "from", pos, "to", back, "why", "dropped tool came back to reach");
                    _world.OnGiven(p);
                    continue;
                }
                // Nothing loose is lost under the ground. The ground's collider is made a moment after the
                // ground is (and a fast throw can pass through it): whatever is found below the surface
                // is stood back on it. With no ground at all, things fall away as they should.
                if (!p.Held && !p.Floating && !p.Body.isKinematic && (_world.Terrain.HasGround || !float.IsNaN(_world.Structures.FloorAt(pos))))
                {
                    float ground = _world.SurfaceHeight(pos.x, pos.z);
                    if (pos.y < ground - 0.5f)
                    {
                        p.Body.position = p.transform.position = new Vector3(pos.x, ground + 0.05f - p.Def.Bounds.min.y * p.transform.localScale.y, pos.z);
                        p.Body.linearVelocity = new Vector3(p.Body.linearVelocity.x * 0.5f, 0f, p.Body.linearVelocity.z * 0.5f);
                        continue;
                    }
                }
                if (pos.y < bottom || pos.sqrMagnitude > rim * rim)
                {
                    if (p.Given)
                    {
                        // fell out of the world: bring it back to the user
                        Vector3 back = _world.Player.Eyes + _world.Player.Look * 0.5f + Vector3.down * 0.3f;
                        p.Body.linearVelocity = Vector3.zero;
                        p.Body.angularVelocity = Vector3.zero;
                        p.FloatAt(back);
                        SessionLog.Write("recover", "asset", p.Def.Id, "id", p.GroupId, "from", pos, "to", back,
                            "why", "given item left world bounds");
                    }
                    else
                    {
                        _props.RemoveAt(i);
                        Object.Destroy(p.gameObject);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ reactions

        public void OnHit(Prop prop, Collision collision, float speed)
        {
            // struck by a shot or by something thrown hard: that is a hit, and rules may have something to say
            Prop source = collision.collider.GetComponentInParent<Prop>();
            if (prop.GroupId == "shot" && prop.Blast > 0f)
            {
                if (source == null || source.GroupId != "shot") 
                {
                    // what it struck takes the hit itself, by its own account of the collision: the blast is for the rest
                    Component struck = source != null ? source : (Component)collision.collider.GetComponentInParent<Creature>();
                    if (struck == null) struck = collision.collider.GetComponentInParent<Hittable>();
                    Explode(prop, collision.contactCount > 0 ? collision.GetContact(0).point : prop.transform.position, struck != null ? struck.gameObject : null);
                }
                return;
            }
            if (prop.Parked && speed > 0.7f && source != null && !source.Parked)
            {
                // held still a long way off, and knocked: it goes the way it was hit, as if it had been loose all along
                prop.Unpark();
                float share = source.Body.mass / Mathf.Max(source.Body.mass + prop.Body.mass, 0.01f);
                prop.Body.linearVelocity = (prop.transform.position - source.transform.position).normalized * (speed * share);
            }
            // the third version: struck with something swung (a club, a bat, a cue), and touching what a rule names
            if (prop.GroupId != "shot" && source != null && source.Held && speed > 0.6f && Time.time - prop.RuledAt > 0.25f)
            {
                prop.RuledAt = Time.time;
                Striker.Strike(prop, source, collision);
                _world.Rules.Fire("strike", Rules.Of(prop));
            }
            if (prop.GroupId != "shot")
            {
                Hittable other = collision.collider.GetComponentInParent<Hittable>();
                Creature living = collision.collider.GetComponentInParent<Creature>();
                string with = source != null ? source.GroupId + "|" + source.Def.Id : other != null ? other.Group + "|" + other.Asset : living != null ? living.GroupId + "|" + living.Def.Id : null;
                if (with != null && speed > 0.3f) _world.Rules.Fire("collide", Rules.Of(prop), null, with);
            }
            if (prop.GroupId != "shot" && source != null && (source.GroupId == "shot" || speed > 2.5f) && Time.time - prop.RuledAt > 0.25f)
            {
                prop.RuledAt = Time.time;
                Rules.Subject struck = Rules.Of(prop);
                struck.Amount = source.GroupId == "shot" ? source.Damage : Health.Impact(prop.gameObject, speed);
                bool taken = _world.Rules.Fire("hit", struck);
                if (source.GroupId == "shot")
                {
                    HeldItemRuntime payload = source.GetComponent<HeldItemRuntime>();
                    if (!taken && payload != null && payload.Armed) payload.Detonate();
                    else Object.Destroy(source.gameObject);
                }
                if (taken) return;
            }
            else if (source == null && Dashed(prop, speed)) return;
            React(prop, collision.contactCount > 0 ? collision.GetContact(0).point : prop.transform.position, speed, collision);
        }

        /// <summary>What a thing does of itself when knocked: pops, rings, thuds.</summary>
        void React(Prop prop, Vector3 point, float speed, Collision collision = null)
        {
            float volume = Mathf.Clamp01(speed / 8f);
            switch (prop.Def.Behavior)
            {
                case "balloon":
                    if (speed > 2.2f) { Pop(prop); return; }
                    Sfx.Play("tap", point, volume * 0.4f, 1.6f);
                    break;
                case "bell":
                    Sfx.Play("bell", point, Mathf.Clamp01(0.3f + volume), prop.Def.Pitch);
                    break;
                case "drum":
                    Sfx.Play("drum", point, Mathf.Clamp01(0.4f + volume), prop.Def.Pitch);
                    break;
                case "chime":
                    Sfx.Play("chime", point, Mathf.Clamp01(0.3f + volume), prop.Def.Pitch);
                    break;
                default:
                    if (collision != null) { _world.Ambience.Sound.Hit(prop, collision, point, speed); break; }
                    bool light = prop.Body.mass < 0.6f;     // shot, with nothing that touched it
                    Sfx.Play(light ? "tap" : "thud", point, volume * 0.8f, Mathf.Clamp(1.4f - prop.Body.mass * 0.1f, 0.6f, 1.6f) * prop.Def.Pitch);
                    break;
            }
        }

        /// <summary>A shell goes off where it lands: half its damage to everything near but what it struck (`hit`), which has had it all, and loose things thrown clear.</summary>
        void Explode(Prop shell, Vector3 at, GameObject hit = null)
        {
            float radius = shell.Blast;
            shell.Blast = 0f;       // once, however many things it touched
            Blast(at, radius, shell.Damage, shell, hit);
            Object.Destroy(shell.gameObject);
        }

        void Blast(Vector3 at, float radius, float damage, Prop shell, GameObject hit = null)
        {
            Rules.Burst("fire", at);
            Fx.Burst(at, new Color(0.4f, 0.4f, 0.45f, 0.7f), new Color(0.7f, 0.7f, 0.7f, 0.3f), 24, 1.5f, 0.5f, 3f, -0.05f, false);
            Sfx.Play("boom", at, 1f);
            foreach (Prop p in _props)
            {
                if (p == null || p == shell || p.Held || p.Body == null || p.GroupId == "shot" || (p.transform.position - at).sqrMagnitude > radius * radius) continue;
                p.Unpark();
                if (!p.Body.isKinematic) p.Body.AddExplosionForce(8f, at, radius, 0.4f, ForceMode.VelocityChange);
            }
            Health.Area(_world, at, radius, damage * 0.5f, hit);
            _world.Terrain.Crater(at, radius);
        }

        /// <summary>A vase dropped on the floor, a crate thrown at a wall: a hit, for what breaks when it lands this hard. (Not for one just set down by its own spawn.)</summary>
        bool Dashed(Prop prop, float speed)
        {
            if (prop.GroupId == "shot" || prop.Held || !Health.Shatters(prop.gameObject, speed)) return false;
            if (prop.LetGoAt <= prop.Born && Time.time - prop.Born < 1.5f || Time.time - prop.RuledAt < 0.25f) return false;
            prop.RuledAt = Time.time;
            Rules.Subject dashed = Rules.Of(prop);
            dashed.Amount = Health.Impact(prop.gameObject, speed);
            return _world.Rules.Fire("hit", dashed);
        }

        public void Pop(Prop prop)
        {
            Vector3 p = prop.transform.position + prop.transform.up * 0.2f;
            Fx.Burst(p, prop.Tint == Color.white ? Pal.Red : prop.Tint, Color.white, 26, 3.5f, 0.05f, 0.7f, 0.6f, false);
            Sfx.Play("pop", p, 1f, 0.9f + Random.value * 0.3f);
            if (prop.Holder != null) prop.Holder.ForceRelease();
            _props.Remove(prop);
            Object.Destroy(prop.gameObject);
        }

        // ------------------------------------------------------------------ tools

        static readonly Color[] PaintColors =
        {
            new Color(1f, 0.35f, 0.3f), new Color(1f, 0.62f, 0.2f), new Color(1f, 0.88f, 0.3f), new Color(0.4f, 0.85f, 0.45f),
            new Color(0.3f, 0.8f, 0.95f), new Color(0.35f, 0.5f, 1f), new Color(0.7f, 0.45f, 1f), new Color(1f, 0.5f, 0.8f), Color.white,
        };

        public static Color PaintColor(int index) => PaintColors[((index % PaintColors.Length) + PaintColors.Length) % PaintColors.Length];

        Material StrokeMaterial()
        {
            if (_stroke == null)
            {
                _stroke = new Material(Shader.Find("ImagineVR/Unlit")) { name = "Stroke" };
                _stroke.SetColor("_Color", Color.white);
            }
            return _stroke;
        }

        /// <summary>Starts a ribbon of paint that follows `tip` until EndStroke is called.</summary>
        public TrailRenderer BeginStroke(Transform tip, Color color, float width)
        {
            StrokeMaterial();
            var go = new GameObject("Stroke");
            go.transform.SetParent(tip, false);
            TrailRenderer trail = go.AddComponent<TrailRenderer>();
            trail.sharedMaterial = _stroke;
            trail.time = 100000f;
            trail.minVertexDistance = 0.008f;
            trail.widthMultiplier = width;
            trail.numCapVertices = 3;
            trail.numCornerVertices = 2;
            trail.alignment = LineAlignment.View;
            Color linear = QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
            trail.startColor = trail.endColor = linear;
            trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            trail.emitting = true;
            _strokes.Add(go);
            while (_strokes.Count > MaxStrokes)
            {
                if (_strokes[0] != null) Object.Destroy(_strokes[0]);
                _strokes.RemoveAt(0);
            }
            return trail;
        }

        public void EndStroke(TrailRenderer trail)
        {
            if (trail == null) return;
            trail.transform.SetParent(_root, true);
            trail.emitting = false;
        }

        /// <summary>What the gun being fired is made of, which its own shots do not strike. Used over and over.</summary>
        static readonly List<Collider> Own = new List<Collider>();
        /// <summary>How often a gun has been gone through for that, for the tests that keep it down.</summary>
        public static int Looks;

        /// <summary>
        /// Glowing balls fired from a toy gun. They bounce and knock things over; each gun fires them its own way.
        /// A shot starts with its middle on the muzzle and passes through the gun it came from (`from`):
        /// a made gun's muzzle is the very end of its barrel, so every shot began inside the gun's
        /// own body, counted as a hit on it and was gone before it had moved.
        /// `carried` is how fast the gun was itself going that way: a jet flies faster than its guns shoot.
        /// </summary>
        public void Fire(Vector3 position, Vector3 direction, Color color, AssetDef gun = null, Prop from = null, float damage = -1f, bool hostile = false, Creature by = null, float carried = 0f)
        {
            // a gun may throw anything: fish, arrows, a cow. Whatever it is, it is still a shot, and what it strikes is hit.
            AssetDef thrown = gun != null && gun.ShotAsset.Length > 0 ? Library.FindAsset(gun.ShotAsset) : null;
            AssetDef def = thrown ?? Library.Asset("energy_ball") ?? Library.Asset("sphere");
            int pellets = gun != null ? Mathf.Max(1, gun.Pellets) : 1;
            float speed = (gun != null ? gun.ShotSpeed : 20f) + carried, size = gun != null ? gun.ShotSize : 1f, life = gun != null ? gun.ShotLife : 6f;
            direction = direction.normalized;
            Own.Clear();
            bool looked = from == null;
            for (int i = 0; i < pellets; i++)
            {
                Vector3 aim = direction;
                if (gun != null && gun.Spread > 0f) aim = Quaternion.Euler(Random.Range(-gun.Spread, gun.Spread), Random.Range(-gun.Spread, gun.Spread), 0f) * aim;
                float blow = damage >= 0f ? damage : gun != null ? Mathf.Max(gun.Damage, 0.1f) : 1f;
                // a gun with an effect of its own (a catalog item's) needs a shot to carry it
                if (gun != null && gun.Hitscan && !hostile && by == null && (gun.Held == null || gun.Held.Effect.Length == 0))
                {
                    Hitscan(position, aim, color, gun, from, blow);
                    continue;
                }
                Quaternion facing = thrown != null ? Quaternion.LookRotation(aim) : Quaternion.identity;
                Color tint = thrown != null && (gun == null || !gun.ShotColored) ? Color.white : color;
                Prop shot = Create(def, "shot", position + aim * (0.02f * i) - facing * def.Bounds.center * size, facing, Vector3.one * size, tint);
                if (!looked)
                {
                    // once to a volley, and again for the next: what is on a gun may change between them
                    looked = true;
                    Looks++;
                    from.GetComponentsInChildren(Own);
                }
                foreach (Collider c in Own) Physics.IgnoreCollision(shot.Shape, c);
                bool level = hostile || by != null;
                if (by != null)
                {
                    // one side of a battle shooting at another: over in a few seconds, or a long one would be all shots
                    shot.Side = by.Side;
                    Physics.IgnoreCollision(shot.Shape, by.GetComponent<Collider>());
                    life = 3f;
                }
                shot.Body.useGravity = !level;      // a shot at the user flies straight, so it can be seen coming and dodged
                shot.Body.linearVelocity = aim * (level ? 14f : speed);
                shot.Damage = blow;
                shot.Hostile = hostile;
                shot.Blast = gun != null ? gun.Blast : 0f;
                if (gun != null && gun.Held != null && gun.Held.Effect.Length > 0)
                {
                    var payload = shot.gameObject.Ensure<HeldItemRuntime>();
                    payload.Init(shot, new HeldProfile("payload", color, gun.Held.Effect) { Radius = 2.5f });
                    payload.Released(true, aim * speed, null);
                }
                Object.Destroy(shot.gameObject, life);
            }
            Own.Clear();
            Sfx.Play(gun != null ? gun.ShotSound : "zap", position, 0.75f, 0.92f + Random.value * 0.2f);
            Color flash = color; flash.a = 1f;
            if (gun != null && gun.ShotBurst.Length > 0)
            {
                // not with every round of a fast gun: a burst is dozens of particles
                if (Time.time - _lastShotBurst < 0.12f) return;
                _lastShotBurst = Time.time;
                Rules.Burst(gun.ShotBurst, position + direction * 0.15f, gun.ShotColored ? flash : (Color?)null);
            }
            else Fx.Burst(position, flash, Color.white, pellets > 1 ? 14 : 6, pellets > 1 ? 3.5f : 2.2f, 0.035f, 0.09f, 0f, true);
        }
    }
}
