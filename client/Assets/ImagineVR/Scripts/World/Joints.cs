using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// `joint`: one thing fixed to another, or to a point in the world. A weld, a hinge, a rope, a
    /// spring or a slider; swings, drawbridges, chains and catapults are what a statement makes of
    /// them. Ordinary PhysX joints between props. `a` is made loose if it was scenery; `to` is left
    /// as it is, and scenery there is a fixed point. A joint whose end is destroyed, or that snaps,
    /// loses its links but is remembered until it is removed or the place cleared, so `reset` can
    /// put it back. All ropes and springs are one mesh and one draw.
    /// </summary>
    public sealed partial class Joints
    {
        public const int MaxLinks = 64, MaxPieces = 24;
        const int Segments = 16, MaxSegments = MaxLinks * Segments, SegmentVerts = 8, SegmentIndices = 24;
        const float Wait = 20f;          // how long a joint waits for a thing that is not there yet

        sealed class Link
        {
            public Prop A, B;            // B is null for a fixed point in the world
            public bool Loose;           // B is a prop, so its going takes the link with it
            public bool Posted;          // the far end is on scenery, and goes if that does
            public Joint Joint;
            public string Kind;
            public Vector3 Anchor, Far;  // on A, and on B (or in the world)
            public Vector3 Axis;         // on A
            public float Length, Half, Motor, Low, High;
            public bool Back;            // the motor turns round at its limits
            public Color Color;
            public int Order;            // which of its joint's links it was made as
        }

        sealed class Entry
        {
            public string Id, A, To;
            public Statement Source;
            public bool Built;
            public int Made;
            public float GiveUp, Next;
            public readonly List<Link> Links = new List<Link>();
        }

        readonly World _world;
        readonly List<Entry> _entries = new List<Entry>();
        Vector3[] _verts, _normals;
        Color[] _colors;
        int[] _tris;
        Mesh _mesh;
        MeshRenderer _renderer;
        int _auto, _segments, _shown;
        float _drawn;

        public Joints(World world) { _world = world; }

        /// <summary>How many connections are holding.</summary>
        public int Count { get { int n = 0; foreach (Entry e in _entries) n += e.Links.Count; return n; } }

        /// <summary>How many connections the joint of this id is holding.</summary>
        public int Holding(string id) { Entry e = Find(id); return e != null ? e.Links.Count : 0; }

        Entry Find(string id)
        {
            foreach (Entry e in _entries) if (e.Id == id) return e;
            return null;
        }

        public void Apply(Statement s)
        {
            string id = s.Str("id");
            if (string.IsNullOrEmpty(id)) id = s.AutoId = _world.Name(s) ?? "joint_" + (++_auto);
            Cut(id);
            var entry = new Entry { Id = id, A = s.Str("a"), To = s.Str("to"), Source = s, GiveUp = Time.time + Wait };
            if (string.IsNullOrEmpty(entry.A)) return;
            _entries.Add(entry);
            Build(entry);
        }

        /// <summary>Takes the joint of this id away for good. False when there is none.</summary>
        public bool Cut(string id)
        {
            Entry e = Find(id);
            if (e == null) return false;
            Undo(e);
            _entries.Remove(e);
            return true;
        }

        /// <summary>A rule lets go of it (a latch): it holds nothing, as if snapped, until a `reset` makes it again. False when there is none.</summary>
        public bool LetGo(string id)
        {
            Entry e = Find(id);
            if (e == null) return false;
            Undo(e);
            e.Built = true;      // done with, not still waiting for its ends
            return true;
        }

        /// <summary>`remove`: a joint by its id, or every joint on the thing of that id.</summary>
        public void Remove(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (e.Id != id && !Mine(e.A, id) && !Mine(e.To, id)) continue;
                Undo(e);
                _entries.RemoveAt(i);
            }
        }

        public void Clear()
        {
            foreach (Entry e in _entries) Undo(e);
            _entries.Clear();
            Draw();
        }

        static bool Mine(string group, string id) => group != null && (group == id || group.StartsWith(id + ".", System.StringComparison.Ordinal));

        /// <summary>A `reset` of a joint stands its ends back where they began: adds them to what is reset.</summary>
        public void Ends(string id, List<string> ids)
        {
            Entry e = Find(id);
            if (e == null) return;
            if (!ids.Contains(e.A)) ids.Add(e.A);
            if (e.To != null && !ids.Contains(e.To)) ids.Add(e.To);
        }

        /// <summary>Things were remade by `reset`: their joints, snapped or not, are made again.</summary>
        public void Reset(string target, List<string> ids)
        {
            foreach (Entry e in _entries)
            {
                if (e.Id != target && !ids.Contains(e.A) && (e.To == null || !ids.Contains(e.To))) continue;
                Undo(e);
                e.Built = false;
                e.GiveUp = Time.time + Wait;
                Build(e);
            }
        }

        void Undo(Entry e)
        {
            for (int i = e.Links.Count - 1; i >= 0; i--) Drop(e, i);
        }

        void Drop(Entry e, int i)
        {
            Link link = e.Links[i];
            if (link.Joint != null) Object.Destroy(link.Joint);
            if (link.A != null) { link.A.Joined--; Wake(link.A); }
            if (link.B != null) { link.B.Joined--; Wake(link.B); }
            e.Links.RemoveAt(i);
        }

        static void Wake(Prop p)
        {
            if (p.Body != null && !p.Body.isKinematic) p.Body.WakeUp();
        }

        // ------------------------------------------------------------------ building

        List<Prop> Loose(string id)
        {
            var found = new List<Prop>();
            foreach (Prop p in _world.Props.All)
                if (p != null && p.GroupId != "shot" && Mine(p.GroupId, id) && found.Count < MaxPieces) found.Add(p);
            return found;
        }

        /// <summary>Scenery that is joined becomes a loose thing where it stands.</summary>
        List<Prop> Loosen(string id)
        {
            Group g = _world.Objects.Get(id);
            AssetDef def = g != null && g.Asset != null ? Library.FindAsset(g.Asset) : null;
            if (def == null || g.Items.Count == 0) return Loose(id);
            if (g.Source != null) def = Finishes.Dress(def, g.Source);
            for (int i = Mathf.Min(g.Items.Count, MaxPieces) - 1; i >= 0; i--)
            {
                Placement p = _world.Objects.Take(g, i);
                var at = new Vector3(p.Position.x, _world.SurfaceHeight(p.Position.x, p.Position.z) + p.Position.y, p.Position.z);
                _world.Props.SpawnLoose(g.Id, def, at, p.Rotation, p.Scale * g.Scale, g.Tint);
            }
            _world.Play.Dress(id);
            if (g.Source != null) _world.Pictures.Hang(_world, g.Source, null);    // a painting stays painted
            return Loose(id);
        }

        static Vector3 Centre(Prop p) => p.transform.TransformPoint(p.Def.Bounds.center);

        Vector3 Point(Statement s, string key)
        {
            s.TryVec3(key, out Vector3 local);
            Vector3 at = Statement.InWorld(s.Frame(), local);
            at.y += _world.SurfaceHeight(at.x, at.z);
            return at;
        }

        void Build(Entry e)
        {
            Statement s = e.Source;
            List<Prop> others = e.To != null && e.To != e.A ? Loose(e.To) : new List<Prop>();
            Group post = e.To != null && e.To != e.A && others.Count == 0 ? _world.Objects.Get(e.To) : null;
            if (post != null && post.Items.Count == 0) post = null;
            bool point = s.TryVec3("to", out _);
            // `to` names something that is not there (yet): wait for it, and do not loosen `a` to fall meanwhile
            if (!point && e.To != null && e.To != e.A && others.Count == 0 && post == null) return;
            List<Prop> pieces = Loose(e.A);
            if (pieces.Count == 0) pieces = Loosen(e.A);
            // a part joined to the whole it belongs to (a door to its car): no piece is on both ends
            if (Mine(e.A, e.To)) others.RemoveAll(p => Mine(p.GroupId, e.A));
            else if (Mine(e.To, e.A)) pieces.RemoveAll(p => Mine(p.GroupId, e.To));
            if (pieces.Count == 0) return;
            e.Built = true;
            e.Made = 0;
            Physics.SyncTransforms();

            bool given = point || others.Count > 0 || post != null || s.TryVec3("at", out _);
            Vector3 target = point ? Point(s, "to") : s.TryVec3("at", out _) ? Point(s, "at") : others.Count > 0 ? Centre(others[0])
                : post != null ? Post(post, Centre(pieces[0])) : Centre(pieces[0]);
            // several pieces are a chain: the nearest to the far end first, each joined to the one before
            if (pieces.Count > 1) pieces.Sort((x, y) => (Centre(x) - target).sqrMagnitude.CompareTo((Centre(y) - target).sqrMagnitude));
            for (int i = 0; i < pieces.Count && Count < MaxLinks; i++)
            {
                Prop a = pieces[i], b = null;
                if (i > 0) b = pieces[i - 1];
                else if (others.Count > 0)
                    foreach (Prop o in others) if (b == null || (Centre(o) - Centre(a)).sqrMagnitude < (Centre(b) - Centre(a)).sqrMagnitude) b = o;
                if (i == 0 && pieces.Count > 1 && !given) continue;      // a chain tied to nothing
                Connect(e, a, b, i == 0 ? post : null, i == 0 && point, i == 0);
            }
            SessionLog.Write("joint", "id", e.Id, "kind", s.Str("kind", "weld"), "a", e.A, "to", e.To, "links", e.Links.Count);
        }

        Vector3 Post(Group post, Vector3 near)
        {
            AssetDef def = post.Asset != null ? Library.FindAsset(post.Asset) : null;
            Vector3 best = near;
            float bestD = float.MaxValue;
            foreach (Placement p in post.Items)
            {
                var at = new Vector3(p.Position.x, _world.SurfaceHeight(p.Position.x, p.Position.z) + p.Position.y, p.Position.z);
                if (def != null) at += p.Rotation * Vector3.Scale(def.Bounds.center, p.Scale * post.Scale);
                if ((at - near).sqrMagnitude < bestD) { bestD = (at - near).sqrMagnitude; best = at; }
            }
            return best;
        }

        static void Free(Prop p)
        {
            p.Drop();
            p.Unpark();
            p.Thrown = false;
            p.Body.solverIterations = 16;
            p.Body.solverVelocityIterations = 4;
        }

        static Vector3 Axis(Statement s, string fallback)
        {
            if (s.TryVec3("axis", out Vector3 v) && v.sqrMagnitude > 0.0001f) return v.normalized;
            string name = s.Str("axis", fallback);
            return name == "y" ? Vector3.up : name == "z" ? Vector3.forward : Vector3.right;
        }

        void Connect(Entry e, Prop a, Prop b, Group post, bool point, bool first)
        {
            Statement s = e.Source;
            string kind = s.Str("kind", "weld");
            bool cord = kind == "rope" || kind == "spring";
            Free(a);
            if (b != null) Free(b);

            var link = new Link { A = a, B = b, Loose = b != null, Posted = post != null, Kind = kind };
            Vector3 near, far;
            if (cord)
            {
                bool said = s.Has("length");
                float length = Mathf.Clamp(s.Num("length", 2f), 0.05f, 200f);
                if (b != null) far = b.Shape.ClosestPoint(Centre(a));
                else if (point) far = Point(s, "to");
                else if (post != null) far = Post(post, Centre(a));
                else if (first && s.TryVec3("at", out _)) far = Point(s, "at");
                else far = Centre(a) + Vector3.up * (length + a.Def.Bounds.extents.y * a.transform.localScale.y);
                near = a.Shape.ClosestPoint(far);
                float apart = Vector3.Distance(near, far);
                if (!said) length = Mathf.Max(apart, 0.05f);
                else if (kind == "rope" && apart > length && !a.Held)
                {
                    // shorter than the gap: brought up to the end of the rope now, not yanked there
                    Vector3 shift = (far - near) * ((apart - length) / apart);
                    a.transform.position += shift;
                    a.Body.position = a.transform.position;
                    near += shift;
                    Physics.SyncTransforms();
                }
                link.Length = length;
            }
            else
            {
                if (first && s.TryVec3("at", out _)) near = Point(s, "at");
                else if (point) near = Point(s, "to");
                else if (b != null) near = kind == "hinge" ? (a.Shape.ClosestPoint(Centre(b)) + b.Shape.ClosestPoint(Centre(a))) * 0.5f : (Centre(a) + Centre(b)) * 0.5f;
                else if (post != null && kind == "hinge") near = a.Shape.ClosestPoint(Post(post, Centre(a)));
                else near = Centre(a);
                far = near;
            }

            GameObject go = a.gameObject;
            link.Anchor = a.transform.InverseTransformPoint(near);
            Vector3 axis = s.Frame().rotation * Axis(s, kind == "slider" ? "y" : "x");
            link.Axis = a.transform.InverseTransformDirection(axis).normalized;
            float motor = s.Num("motor");
            float mass = a.Body.mass;
            bool limited = s.TryRange("limits", out float low, out float high);
            link.Back = s.Flag("loop");

            switch (kind)
            {
                case "hinge":
                {
                    HingeJoint h = go.AddComponent<HingeJoint>();
                    h.axis = link.Axis;
                    if (limited)
                    {
                        link.Low = Mathf.Clamp(low, -177f, 0f);
                        link.High = Mathf.Clamp(high, 0f, 177f);
                        h.limits = new JointLimits { min = link.Low, max = link.High };
                        h.useLimits = true;
                    }
                    else link.Back = false;
                    if (motor != 0f)
                    {
                        link.Motor = Mathf.Clamp(motor, -1440f, 1440f);
                        h.motor = new JointMotor { targetVelocity = link.Motor, force = s.Num("force", mass * 100f) };
                        h.useMotor = true;
                    }
                    link.Joint = h;
                    break;
                }
                case "rope":
                {
                    ConfigurableJoint c = go.AddComponent<ConfigurableJoint>();
                    c.xMotion = c.yMotion = c.zMotion = ConfigurableJointMotion.Limited;
                    c.linearLimit = new SoftJointLimit { limit = link.Length };
                    link.Joint = c;
                    break;
                }
                case "spring":
                {
                    SpringJoint spring = go.AddComponent<SpringJoint>();
                    float stiff = mass * 40f * Mathf.Clamp(s.Num("stiffness", 1f), 0.1f, 20f);
                    spring.spring = stiff;
                    spring.damper = stiff * 0.05f;
                    spring.minDistance = spring.maxDistance = link.Length;
                    spring.tolerance = 0.01f;
                    link.Joint = spring;
                    break;
                }
                case "slider":
                {
                    if (!limited) { low = -1f; high = 1f; }
                    ConfigurableJoint c = go.AddComponent<ConfigurableJoint>();
                    c.axis = link.Axis;
                    c.secondaryAxis = Mathf.Abs(link.Axis.y) < 0.9f ? Vector3.up : Vector3.forward;
                    c.xMotion = ConfigurableJointMotion.Limited;
                    c.yMotion = c.zMotion = ConfigurableJointMotion.Locked;
                    c.angularXMotion = c.angularYMotion = c.angularZMotion = ConfigurableJointMotion.Locked;
                    link.Half = Mathf.Max((high - low) * 0.5f, 0.01f);
                    c.linearLimit = new SoftJointLimit { limit = link.Half };
                    far = near + axis * ((low + high) * 0.5f);      // the limit is the same both ways, about the middle
                    if (motor != 0f)
                    {
                        link.Motor = Mathf.Clamp(motor, -20f, 20f);
                        c.xDrive = new JointDrive { positionDamper = mass * 100f, maximumForce = s.Num("force", mass * 40f) };
                        c.targetVelocity = new Vector3(-link.Motor, 0f, 0f);    // PhysX counts a drive backwards
                    }
                    link.Joint = c;
                    break;
                }
                default: link.Joint = go.AddComponent<FixedJoint>(); break;
            }

            Joint joint = link.Joint;
            link.Far = b != null ? b.transform.InverseTransformPoint(far) : far;
            joint.autoConfigureConnectedAnchor = false;
            joint.connectedBody = b != null ? b.Body : null;
            joint.anchor = link.Anchor;
            joint.connectedAnchor = link.Far;
            joint.enablePreprocessing = false;
            joint.enableCollision = cord;
            if (s.Has("strength"))
            {
                float strength = Mathf.Max(s.Num("strength"), 1f);
                joint.breakForce = strength;
                if (!cord) joint.breakTorque = strength;
            }
            if (link.Motor != 0f) a.Body.sleepThreshold = 0f;
            if (post != null && !cord) Through(a, post);
            link.Color = s.TryColor("color", out Color color) ? color : kind == "spring" ? new Color(0.62f, 0.64f, 0.68f) : new Color(0.54f, 0.42f, 0.27f);
            a.Joined++;
            if (b != null) b.Joined++;
            a.Body.WakeUp();
            link.Order = e.Made++;
            e.Links.Add(link);
        }

        /// <summary>The frame a door hangs in, or a seesaw's stand, has boxes for a body: the joined thing is not pushed out of them.</summary>
        static void Through(Prop a, Group post)
        {
            foreach (GameObject extra in post.Extras)
                if (extra != null) foreach (Collider solid in extra.GetComponents<Collider>()) Physics.IgnoreCollision(a.Shape, solid);
        }

        /// <summary>Is anything tied to this thing, or about to be?</summary>
        public bool Ties(string id) => _entries.Exists(e => e.To == id || e.A == id);

        /// <summary>The body of what things hang from is not the one it was (see ObjectSystem.Refit): they pass through this one too.</summary>
        public void Refit(Group post)
        {
            foreach (Entry e in _entries)
                if (e.To == post.Id)
                    foreach (Link link in e.Links)
                        if (link.Posted && link.A != null && link.Kind != "rope" && link.Kind != "spring") Through(link.A, post);
        }

        // ------------------------------------------------------------------ every frame

        public void Tick()
        {
            if (_entries.Count == 0 && _shown == 0) return;
            for (int n = 0; n < _entries.Count; n++)
            {
                Entry e = _entries[n];
                if (!e.Built)
                {
                    if (Time.time < e.Next || Time.time > e.GiveUp) continue;
                    e.Next = Time.time + 0.25f;
                    Build(e);
                    continue;
                }
                for (int i = e.Links.Count - 1; i >= 0; i--)
                {
                    Link link = e.Links[i];
                    if (link.A == null || link.Loose && link.B == null) Drop(e, i);
                    else if (link.Posted && PostGone(e.To))
                    {
                        // made loose by another joint: tied to it anew. Removed or broken: let go.
                        if (Loose(e.To).Count == 0) Drop(e, i);
                        else { Undo(e); e.Built = false; e.GiveUp = Time.time + Wait; break; }
                    }
                    else if (link.Joint == null)
                    {
                        Vector3 at = (NearEnd(link) + FarEnd(link)) * 0.5f;
                        Drop(e, i);
                        Sfx.Play("thud", at, 0.8f, 1.5f);
                        SessionLog.Write("snap", "id", e.Id, "at", at);
                        _world.Rules.Fire("snap", new Rules.Subject { Asset = e.Source.Str("kind", "weld"), Group = e.Id, Position = at });
                        break;      // what the rule did may have changed the list; the rest next frame
                    }
                    else Work(link);
                }
            }
            Draw();
        }

        bool PostGone(string id)
        {
            Group g = _world.Objects.Get(id);
            return g == null || g.Items.Count == 0;
        }

        static Vector3 NearEnd(Link link) => link.A.transform.TransformPoint(link.Anchor);
        static Vector3 FarEnd(Link link) => link.B != null ? link.B.transform.TransformPoint(link.Far) : link.Far;

        void Work(Link link)
        {
            // a hand cannot drag a thing off what holds it: it slips out of the fingers
            Grabber hand = link.A.Holder != null ? link.A.Holder : link.B != null ? link.B.Holder : null;
            if (hand != null && link.Kind != "spring" && link.Kind != "slider"
                && Vector3.Distance(NearEnd(link), FarEnd(link)) > link.Length + 0.6f) hand.ForceRelease();
            if (!link.Back || link.Motor == 0f) return;
            if (link.Joint is HingeJoint h)
            {
                if (link.Motor > 0f ? h.angle < link.High - 2f : h.angle > link.Low + 2f) return;
                link.Motor = -link.Motor;
                JointMotor motor = h.motor;
                motor.targetVelocity = link.Motor;
                h.motor = motor;
            }
            else if (link.Joint is ConfigurableJoint c)
            {
                float along = Vector3.Dot(NearEnd(link) - FarEnd(link), link.A.transform.TransformDirection(link.Axis));
                if (along * Mathf.Sign(link.Motor) < link.Half - 0.05f) return;
                link.Motor = -link.Motor;
                c.targetVelocity = new Vector3(-link.Motor, 0f, 0f);
            }
        }

        // ------------------------------------------------------------------ ropes and springs

        void Draw()
        {
            int segments = 0;
            float moved = 0f;
            foreach (Entry e in _entries)
                foreach (Link link in e.Links)
                {
                    if (link.Kind != "rope" && link.Kind != "spring" || link.A == null || link.Loose && link.B == null) continue;
                    if (_mesh == null) Make();
                    // the mesh of a held thing is in the hand before its body is
                    Vector3 a = link.A.Visual.TransformPoint(link.Anchor), b = link.B != null ? link.B.Visual.TransformPoint(link.Far) : link.Far;
                    moved += a.x * 1.1f + a.y * 2.3f + a.z * 3.7f + b.x * 5.3f + b.y * 7.9f + b.z * 11.3f;
                    segments = Cord(segments, a, b, link);
                }
            if (_mesh == null || segments == _shown && Mathf.Abs(moved - _drawn) < 0.001f) return;
            _drawn = moved;
            _mesh.vertices = _verts;
            _mesh.normals = _normals;
            _mesh.colors = _colors;
            if (segments != _shown) _mesh.SetTriangles(_tris, 0, segments * SegmentIndices, 0, false);
            _shown = segments;
            _renderer.enabled = segments > 0;
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 5000f);
        }

        /// <summary>A rope sags by what it has to spare; a spring is a coil seen from the side.</summary>
        int Cord(int segments, Vector3 a, Vector3 b, Link link)
        {
            bool spring = link.Kind == "spring";
            Vector3 along = b - a;
            float apart = along.magnitude;
            float sag = spring || apart >= link.Length ? 0f : Mathf.Sqrt(link.Length * link.Length - apart * apart) * 0.5f;
            int steps = spring ? Segments : sag > 0.02f ? 10 : 1;
            Vector3 side = Vector3.Cross(along, Mathf.Abs(along.y) < 0.9f * apart ? Vector3.up : Vector3.right).normalized;
            Vector3 from = a;
            for (int i = 1; i <= steps && segments < MaxSegments; i++)
            {
                float t = i / (float)steps;
                Vector3 to = a + along * t;
                to.y -= sag * 4f * t * (1f - t);
                if (spring && i < steps) to += side * (i % 2 == 0 ? 0.06f : -0.06f);
                Segment(segments++, from, to, spring ? 0.008f : 0.015f, link.Color);
                from = to;
            }
            return segments;
        }

        void Segment(int n, Vector3 from, Vector3 to, float thick, Color color)
        {
            Vector3 along = (to - from).normalized;
            Vector3 u = Vector3.Cross(along, Mathf.Abs(along.y) < 0.9f ? Vector3.up : Vector3.right).normalized, v = Vector3.Cross(u, along);
            int first = n * SegmentVerts;
            for (int i = 0; i < 4; i++)
            {
                Vector3 out_ = i == 0 ? u : i == 1 ? v : i == 2 ? -u : -v;
                _verts[first + i] = from + out_ * thick;
                _verts[first + i + 4] = to + out_ * thick;
                _normals[first + i] = _normals[first + i + 4] = out_;
                _colors[first + i] = _colors[first + i + 4] = color;
            }
        }

        void Make()
        {
            _verts = new Vector3[MaxSegments * SegmentVerts];
            _normals = new Vector3[MaxSegments * SegmentVerts];
            _colors = new Color[MaxSegments * SegmentVerts];
            _tris = new int[MaxSegments * SegmentIndices];
            for (int s = 0, t = 0; s < MaxSegments; s++)
            {
                int first = s * SegmentVerts;
                for (int i = 0; i < 4; i++)
                {
                    int a = first + i, b = first + (i + 1) % 4;
                    _tris[t++] = a; _tris[t++] = b; _tris[t++] = b + 4;
                    _tris[t++] = a; _tris[t++] = b + 4; _tris[t++] = a + 4;
                }
            }
            var go = new GameObject("Cords");
            go.transform.SetParent(_world.transform, false);
            _mesh = _world.Own(new Mesh { name = "Cords" });
            _mesh.MarkDynamic();
            _mesh.vertices = _verts;
            _mesh.uv = _mesh.uv2 = new Vector2[_verts.Length];      // no glow, no sway
            go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = go.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = _world.Objects.LitMaterial;
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
        }
    }
}
