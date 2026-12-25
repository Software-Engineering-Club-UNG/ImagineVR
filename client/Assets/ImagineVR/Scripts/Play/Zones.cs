using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The shape of a zone, about wherever its centre is: a ball, or a box turned some way round. Every loose and living
    /// thing is held against every zone, many times a second, so what that takes is worked out when the zone is made.
    /// </summary>
    public readonly struct ZoneForm
    {
        readonly bool _sphere;
        readonly float _round, _cos, _sin;      // its radius squared; and the turn that brings the world square with it
        readonly Vector3 _half;

        public ZoneForm(bool sphere, float radius, Vector3 size, float yaw)
        {
            _sphere = sphere;
            _round = radius >= 0f ? radius * radius : -1f;
            _half = size * 0.5f;
            Quaternion back = Quaternion.Euler(0f, -yaw, 0f);
            _cos = 1f - back.y * (back.y * 2f);
            _sin = back.w * (back.y * 2f);
        }

        Vector3 Square(Vector3 v) => new Vector3(_cos * v.x + _sin * v.z, v.y, _cos * v.z - _sin * v.x);

        public bool Contains(Vector3 centre, Vector3 p)
        {
            Vector3 d = p - centre;
            if (_sphere) return d.sqrMagnitude <= _round;
            if (Mathf.Abs(d.y) > _half.y) return false;
            d = Square(d);
            return Mathf.Abs(d.x) <= _half.x && Mathf.Abs(d.z) <= _half.z;
        }

        /// <summary>Is any of the way from here, so far and in that direction, inside it?</summary>
        public bool Crossed(Vector3 centre, Vector3 start, Vector3 way)
        {
            Vector3 from = start - centre;
            if (_sphere) return (from + way * Mathf.Clamp01(-Vector3.Dot(from, way) / Mathf.Max(way.sqrMagnitude, 1e-12f))).sqrMagnitude <= _round;
            from = Square(from);
            Vector3 along = Square(way);
            float first = 0f, last = 1f;        // the part of the way that is between each pair of its sides
            for (int k = 0; k < 3; k++)
            {
                if (Mathf.Abs(along[k]) < 1e-5f)
                {
                    if (Mathf.Abs(from[k]) > _half[k]) return false;
                    continue;
                }
                float a = (-_half[k] - from[k]) / along[k], b = (_half[k] - from[k]) / along[k];
                first = Mathf.Max(first, Mathf.Min(a, b));
                last = Mathf.Min(last, Mathf.Max(a, b));
            }
            return first <= last;
        }
    }

    /// <summary>
    /// `zone`: a place that notices what goes into it. A cup on a green, the pit behind the pins, a
    /// finish line, the mouth of a goal, a ring in the sky, lava. Unseen unless `show` marks it.
    /// What crosses its edge raises `enter` and `exit` for the rules; an `effect` works on what stays.
    /// The effects on movement (slow, boost, gravity, water) are in Fields.cs.
    /// </summary>
    public sealed partial class Zones
    {
        sealed class Zone
        {
            public string Id, On, Show;
            public bool Sphere;
            public Vector3 At, Offset, Size;
            public float Radius, Yaw, Above;      // Above: how far its centre is over the ground
            public ZoneForm Form;         // of its size and the way it is turned, worked out once
            public Color Color;
            public float Damage, Heal, Push, Kill;
            public Vector3 PushDir;
            public readonly HashSet<int> Inside = new HashSet<int>();
            public bool PlayerInside;
            public float NextHealth, Pushed;      // when it next hurts or heals, and when it last pushed: neither waits on the other
            public GameObject Marker;
            public Transform Anchor;      // what an `on` zone is fixed to, once found
            public bool Placed;           // it has a place: false for as long as what it is fixed to is not there
            public Vector3 Centre;        // where it was found to be this frame

            // how it changes movement (see Fields.cs)
            public float Slow = 1f, Boost = 1f, Gravity = float.NaN;
            public bool Water;
            public int Order;
            public bool Acts => Slow < 1f || Boost > 1f || Water || Push > 0f || !float.IsNaN(Gravity);
        }

        readonly World _world;
        readonly PlaySystem _play;
        readonly Dictionary<string, Zone> _zones = new Dictionary<string, Zone>();
        readonly HashSet<int> _seen = new HashSet<int>();
        // used over and over: every third frame must not make new lists
        readonly List<Prop> _loose = new List<Prop>();
        readonly List<Creature> _living = new List<Creature>();
        System.Predicate<int> _unseen;

        public int Count => _zones.Count;

        public Zones(World world, PlaySystem play) { _world = world; _play = play; }

        public void Define(Statement s)
        {
            string id = s.Str("id");
            if (string.IsNullOrEmpty(id)) return;
            Remove(id);
            var z = new Zone
            {
                Id = id, On = s.Str("on"), Show = s.Str("show", "none"), Sphere = s.Str("shape", "box") == "sphere",
                Size = s.Vec("size", Vector3.one), Radius = s.Num("radius", 1.5f), Color = s.TryColor("color", out Color c) ? c : new Color(1f, 0.85f, 0.3f),
                Offset = s.Vec("offset", Vector3.zero), NextHealth = Time.time, Pushed = Time.time,
            };
            if (!s.Has("size") && !s.Has("shape")) z.Sphere = true;
            Pose frame = s.Frame();
            z.Yaw = frame.rotation.eulerAngles.y + s.Num("rot_y", 0f);
            if (z.On == null)
            {
                z.At = Statement.InWorld(frame, s.Vec("at", new Vector3(0f, 0f, 4f)));
                z.Above = z.At.y;
                z.At.y += _world.SurfaceHeight(z.At.x, z.At.z);
            }
            Dictionary<string, object> effect = s.Obj("effect");
            if (effect != null)
            {
                Statement e = Statement.Wrap(effect);
                z.Damage = e.Num("damage", 0f);
                z.Heal = e.Num("heal", 0f);
                z.Kill = e.Flag("kill") ? 1f : 0f;
                z.Slow = Mathf.Clamp(e.Num("slow", 1f), 0.05f, 1f);
                z.Boost = Mathf.Clamp(e.Num("boost", 1f), 1f, 5f);
                z.Gravity = e.Has("gravity") ? Mathf.Clamp(e.Num("gravity"), -1f, 3f) : float.NaN;
                z.Water = e.Flag("water");
                if (e.TryVec3("push", out Vector3 push)) { z.PushDir = frame.rotation * push; z.Push = 1f; }
            }
            z.Form = new ZoneForm(z.Sphere, z.Radius, z.Size, z.Yaw);
            _zones[id] = z;
            z.Order = ++_defined;
            z.Centre = CentreOf(z);
            if (z.Acts) { _acting++; WakeLoose(); }
            if (z.Show != "none") { z.Marker = Marker(z); Mark(z); }
            SessionLog.Write("zone", "id", id, "on", z.On, "at", z.At, "sphere", z.Sphere, "radius", z.Radius, "size", z.Size);
        }

        public void Remove(string id)
        {
            if (!_zones.TryGetValue(id, out Zone z)) return;
            Unmark(z);
            _zones.Remove(id);
            if (z.Acts) { _acting--; WakeLoose(); }
        }

        static void Unmark(Zone z)
        {
            if (z.Marker == null) return;
            if (z.Marker.TryGetComponent(out MeshFilter shown) && shown.sharedMesh != null) Object.Destroy(shown.sharedMesh);
            Object.Destroy(z.Marker);
        }

        /// <summary>The marks of all of them go, and the shapes of those marks.</summary>
        public void Dispose() { foreach (Zone z in _zones.Values) Unmark(z); }

        public void Clear()
        {
            Dispose();
            _zones.Clear();
            if (_acting > 0) WakeLoose();
            _acting = 0;
        }

        /// <summary>
        /// There is new ground: a zone written while it was still being made (as all of a loaded place is) was
        /// put at the height of the old, and a gate on a hill had its zone under the hill. Digging moves none.
        /// </summary>
        public void Resettle()
        {
            foreach (Zone z in _zones.Values) if (z.On == null) z.At.y = z.Above + _world.SurfaceHeight(z.At.x, z.At.z);
        }

        /// <summary>Where a zone is while what it is fixed to is not to be found: nowhere, and nothing is inside it.</summary>
        static readonly Vector3 Nowhere = new Vector3(0f, -9999f, 0f);

        Vector3 CentreOf(Zone z)
        {
            z.Placed = true;
            if (z.On == null) return z.At;
            if (z.Anchor == null || Time.frameCount % 30 == 0)
            {
                Rules.Subject s = _world.Rules.NearestThing(z.On, out bool found);
                if (found) z.Anchor = s.Object != null ? s.Object.transform : null;      // (knocked down, it is not found, but is still there)
                else if (z.Anchor == null) { z.Placed = false; return Nowhere; }
                if (z.Anchor == null) return s.Position + z.Offset;
            }
            return z.Anchor.position + z.Anchor.rotation * z.Offset;
        }

        /// <summary>Where a zone is. False for one that is not there, or is fixed to something that is not.</summary>
        public bool Centre(string id, out Vector3 at)
        {
            at = default;
            if (id == null || !_zones.TryGetValue(id, out Zone z)) return false;
            at = CentreOf(z);
            return z.Placed;
        }

        /// <summary>The space that a zone takes up, as a box that is not turned. False as for `Centre`.</summary>
        public bool Extent(string id, out Bounds at)
        {
            at = default;
            if (!Centre(id, out Vector3 middle)) return false;
            Zone z = _zones[id];
            Vector3 size = Vector3.one * (z.Radius * 2f);
            if (!z.Sphere)
            {
                float cos = Mathf.Abs(Mathf.Cos(z.Yaw * Mathf.Deg2Rad)), sin = Mathf.Abs(Mathf.Sin(z.Yaw * Mathf.Deg2Rad));
                size = new Vector3(z.Size.x * cos + z.Size.z * sin, z.Size.y, z.Size.x * sin + z.Size.z * cos);
            }
            at = new Bounds(middle, size);
            return true;
        }

        static void Mark(Zone z)
        {
            z.Marker.transform.position = z.Centre;
            if (z.Marker.activeSelf != z.Placed) z.Marker.SetActive(z.Placed);
        }

        static bool Contains(Zone z, Vector3 centre, Vector3 p) => z.Placed && z.Form.Contains(centre, p);

        /// <summary>
        /// Has it gone through since the zones last looked? They look every third frame, and a ball that drops
        /// through a net is in it for less than that. What was put somewhere else did not go there: it is
        /// further off than its speed takes it.
        /// </summary>
        static bool Passed(Zone z, Vector3 centre, Prop p)
        {
            if (!z.Placed || p.Body == null || p.Body.isKinematic) return false;
            float since = Time.time - p.LookedTime;
            if (p.LookedTime < 0f || since <= 0f || since > 0.2f) return false;
            Vector3 now = p.transform.position, way = now - p.LookedAt;
            float gone = way.magnitude;
            if (gone < 0.02f || gone > Mathf.Max(p.LookedSpeed, p.Body.linearVelocity.magnitude) * since * 1.5f + 0.1f) return false;
            return z.Form.Crossed(centre, p.LookedAt, way);
        }

        /// <summary>For `inside(zone, thing)`.</summary>
        public bool Inside(string zone, string who)
        {
            if (zone == null || !_zones.TryGetValue(zone, out Zone z)) return false;
            if (string.IsNullOrEmpty(who) || who == "player") return _play.AskOfPlayer() && z.PlayerInside;
            Vector3 centre = CentreOf(z);
            foreach (Prop p in _world.Props.All) if (p != null && Rules.Names(who, Rules.Of(p)) && Contains(z, centre, p.transform.position)) return true;
            foreach (Creature c in Creature.All) if (c != null && c.Up && Rules.Names(who, Rules.Of(c)) && Contains(z, centre, c.transform.position + Vector3.up * c.Height * 0.5f)) return true;
            return false;
        }

        public void Tick(float dt, int frame)
        {
            if (_zones.Count == 0) return;
            bool effects = false;
            _now.Clear();
            _now.AddRange(_zones.Values);      // a copy: a rule may make or remove a zone
            foreach (Zone z in _now)
            {
                if (!Stands(z)) continue;
                if (z.On == "player" && !_world.Player.Here) continue;      // it is wherever they are, with all that is in it
                bool stood = z.Centre != Nowhere;
                Vector3 centre = z.Centre = CentreOf(z);
                if (z.Acts && stood != z.Placed) WakeLoose();      // what it is fixed to has just turned up, or gone
                if (z.Marker != null) Mark(z);
                if (_world.Player.Here) LookForUser(z, centre);
                if (frame % 3 != 0) continue;
                _seen.Clear();
                _loose.Clear();
                _loose.AddRange(_world.Props.All);      // a copy: a rule may add to or take from the world
                foreach (Prop p in _loose)
                {
                    if (p == null || p.GroupId == "shot") continue;
                    int id = p.gameObject.GetInstanceID();
                    // one that has gone right through is in it until the next look, which finds it has left
                    Check(z, centre, id, Contains(z, centre, p.transform.position) || !z.Inside.Contains(id) && Passed(z, centre, p), Rules.Of(p));
                }
                _living.Clear();
                _living.AddRange(Creature.All);
                foreach (Creature c in _living)
                {
                    if (c == null || !c.Up) continue;
                    Check(z, centre, c.gameObject.GetInstanceID(), Contains(z, centre, c.transform.position + Vector3.up * (c.Height * 0.5f)), Rules.Of(c));
                }
                z.Inside.RemoveWhere(_unseen ?? (_unseen = id => !_seen.Contains(id)));      // what was destroyed inside has left
                if (Hurts(z) || Blows(z)) effects = true;
            }
            if (frame % 3 == 0)
                foreach (Prop p in _world.Props.All)
                {
                    if (p == null || p.Body == null) continue;
                    p.LookedAt = p.transform.position;
                    p.LookedSpeed = p.Body.linearVelocity.magnitude;
                    p.LookedTime = Time.time;
                }
            if (effects && !_world.Restoring) Effects(dt);
        }

        /// <summary>Silently records who already stands inside each zone after a restore or load, so the first tick does not re-fire `enter` (#319).</summary>
        internal void Seed()
        {
            foreach (Zone z in _zones.Values)
            {
                z.Inside.Clear();
                z.PlayerInside = false;
                if (!Stands(z)) continue;
                if (z.On == "player" && !_world.Player.Here) continue;
                Vector3 centre = z.Centre = CentreOf(z);
                if (_world.Player.Here)
                {
                    Vector3 user = _world.Player.Eyes;
                    bool riding = _world.Vehicle != null && _world.Vehicle.Riding;
                    z.PlayerInside = Contains(z, centre, user) || riding && Contains(z, centre, _world.Vehicle.transform.position);
                }
                foreach (Prop p in _world.Props.All)
                    if (p != null && p.GroupId != "shot" && Contains(z, centre, p.transform.position))
                        z.Inside.Add(p.gameObject.GetInstanceID());
                foreach (Creature c in Creature.All)
                    if (c != null && c.Up && Contains(z, centre, c.transform.position + Vector3.up * (c.Height * 0.5f)))
                        z.Inside.Add(c.gameObject.GetInstanceID());
            }
        }

        /// <summary>The user: their head on foot; what they ride carries them in. While they are not here they stay in what they were in.</summary>
        void LookForUser(Zone z, Vector3 centre)
        {
            Vector3 user = _world.Player.Eyes;
            bool riding = _world.Vehicle != null && _world.Vehicle.Riding, userIn = Contains(z, centre, user) || riding && Contains(z, centre, _world.Vehicle.transform.position);
            if (userIn == z.PlayerInside) return;
            z.PlayerInside = userIn;
            _world.Rules.Changed();
            if (_world.Player.JustBack) return;
            _world.Rules.Fire(userIn ? "enter" : "exit", _world.Rules.OfPlayer(), z.Id);
            if (riding) _world.Rules.Fire(userIn ? "enter" : "exit", new Rules.Subject { Asset = _world.Vehicle.Asset, Group = _world.Vehicle.Asset, Position = user }, z.Id);
            _world.Rules.Changed();
        }

        void Check(Zone z, Vector3 centre, int id, bool inside, in Rules.Subject subject)
        {
            _seen.Add(id);
            bool was = z.Inside.Contains(id);
            if (inside == was) return;
            if (inside) z.Inside.Add(id); else z.Inside.Remove(id);
            _world.Rules.Fire(inside ? "enter" : "exit", subject, z.Id);
            _world.Rules.Changed();
        }

        readonly List<Zone> _now = new List<Zone>();

        bool Stands(Zone z) => _zones.TryGetValue(z.Id, out Zone there) && there == z;

        /// <summary>Would it hurt the user to be there?</summary>
        public bool Harms(Vector3 at)
        {
            foreach (Zone z in _zones.Values) if ((z.Damage > 0f || z.Kill > 0f) && Contains(z, z.Centre, at)) return true;
            return false;
        }

        // `damage` and `heal` are so much a second, given once a second. A push is so much faster every
        // second, given in steps too small to see.
        static bool Hurts(Zone z) => Time.time >= z.NextHealth && (z.Damage > 0f || z.Heal > 0f || z.Kill > 0f);
        static bool Blows(Zone z) => z.Push > 0f && Time.time - z.Pushed > 0.099f;

        void Effects(float dt)
        {
            _now.Clear();
            _now.AddRange(_zones.Values);
            foreach (Zone z in _now)
            {
                if (!Stands(z)) continue;
                bool hurts = Hurts(z);
                if (Blows(z))
                {
                    // by how long it has been, so that it blows as hard at any frame rate
                    Vector3 push = z.PushDir * Mathf.Min(Time.time - z.Pushed, 0.25f);
                    z.Pushed = Time.time;
                    foreach (Prop p in _world.Props.All)
                    {
                        if (p == null || p.Body == null || p.Held || p.Body.isKinematic || !z.Inside.Contains(p.gameObject.GetInstanceID())) continue;
                        p.Body.AddForce(push, ForceMode.VelocityChange);
                    }
                }
                if (!hurts) continue;
                // a second on from when it was due, not from now: checks that come a little late do not add up
                z.NextHealth = Mathf.Max(z.NextHealth + 1f, Time.time + 0.5f);
                Vector3 centre = CentreOf(z);
                if (z.PlayerInside)
                {
                    if (z.Kill > 0f) _play.HurtPlayer(100000f, centre);
                    else if (z.Damage > 0f) _play.HurtPlayer(z.Damage, centre);
                    if (z.Heal > 0f) _play.HurtPlayer(-z.Heal, centre, true);
                }
                if (z.Damage > 0f || z.Kill > 0f)
                    foreach (Creature c in new List<Creature>(Creature.All))
                    {
                        if (c == null || !z.Inside.Contains(c.gameObject.GetInstanceID())) continue;
                        Rules.Subject s = Rules.Of(c);
                        s.Amount = z.Kill > 0f ? 100000f : z.Damage;
                        Health.Strike(_world, s);
                    }
            }
        }

        GameObject Marker(Zone z)
        {
            var mb = new MeshBuilder();
            float r = z.Sphere ? z.Radius : Mathf.Max(z.Size.x, z.Size.z) * 0.5f;
            Color c = z.Color;
            switch (z.Show)
            {
                case "beam":
                    // a column of light seen from far off: where to go
                    mb.Col(c).Emit(1.6f).Cyl(new Vector3(0f, -1f, 0f), r * 0.9f, r * 0.9f, 0.08f, 24);
                    mb.Col(Color.Lerp(c, Color.white, 0.35f)).Emit(2f).Cyl(new Vector3(0f, -1f, 0f), 0.12f, 0.12f, 60f, 6);
                    mb.Glow(new Vector3(0f, 1.5f, 0f), r * 1.4f, c);
                    break;
                case "flag":
                    mb.Col(new Color(0.9f, 0.9f, 0.9f)).Cyl(new Vector3(0f, -0.2f, 0f), 0.025f, 0.025f, 2.6f, 6);
                    mb.Col(c).Emit(0.8f).Push(new Vector3(0f, 2.05f, 0f)).TriTwoSided(Vector3.zero, new Vector3(0.6f, 0.15f, 0f), new Vector3(0f, 0.3f, 0f)).Pop();
                    break;
                case "glow":
                    mb.Col(c).Emit(2f).Disc(new Vector3(0f, 0.01f, 0f), Mathf.Max(r, 0.15f), 24, true);
                    mb.Glow(new Vector3(0f, 0.15f, 0f), Mathf.Max(r * 2f, 0.4f), c);
                    break;
                case "box":
                    Vector3 h = z.Sphere ? Vector3.one * z.Radius : z.Size * 0.5f;
                    foreach (Vector3 corner in new[] { new Vector3(-h.x, 0f, -h.z), new Vector3(h.x, 0f, -h.z), new Vector3(-h.x, 0f, h.z), new Vector3(h.x, 0f, h.z) })
                        mb.Col(c).Emit(1.5f).Cyl(corner + Vector3.down * h.y, 0.03f, 0.03f, h.y * 2f, 5);
                    break;
                default: // ring
                    mb.Col(c).Emit(1.5f).Push(Vector3.zero, new Vector3(z.Sphere ? 0f : 0f, 0f, 0f)).Torus(Vector3.zero, Mathf.Max(r, 0.2f), Mathf.Clamp(r * 0.04f, 0.02f, 0.25f), 32, 6).Pop();
                    break;
            }
            var go = new GameObject("Zone_" + z.Id);
            go.transform.SetParent(_world.transform, false);
            go.transform.rotation = Quaternion.Euler(0f, z.Yaw, 0f);
            Mesh mesh = mb.Build("Zone_" + z.Id);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = mesh.subMeshCount > 1 ? new[] { _world.Objects.LitMaterial, _world.Objects.GlowMaterial } : new[] { _world.Objects.LitMaterial };
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var props = new MaterialPropertyBlock();
            props.SetColor("_Tint", Color.white);
            props.SetFloat("_Appear", 1f);
            mr.SetPropertyBlock(props);
            return go;
        }
    }
}
