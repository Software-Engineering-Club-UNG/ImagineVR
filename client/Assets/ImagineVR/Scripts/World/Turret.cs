using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>One turret of an asset: what it turns on, what its guns tilt on, and where their shots leave. In the asset's own space.</summary>
    public sealed class TurretDef
    {
        public Vector3 Pivot;            // it yaws about the vertical through here
        public Vector3 Trunnion;         // its guns pitch about the level line through here
        public float Rest;               // which way the guns are modelled pointing: 0 is forwards, 180 a tail gun
        public float Rate = 45f;         // degrees a second: big ones are slow
        public readonly List<Vector3> Guns = new List<Vector3>();   // the middles of its barrels
        Vector3[] _muzzles;

        public Vector3 Forward => Quaternion.Euler(0f, Rest, 0f) * Vector3.forward;

        /// <summary>
        /// The front ends of its barrels at rest. A barrel is often several parts on one line (a tube,
        /// a sleeve, a muzzle brake): those are one gun. With no gun marked, the front of the turret.
        /// </summary>
        public Vector3[] Muzzles(AssetDef def)
        {
            if (_muzzles != null) return _muzzles;
            var found = new List<Vector3>();
            Vector3 forward = Forward;
            foreach (Vector3 gun in Guns)
            {
                bool same = false;
                foreach (Vector3 other in found) if (Vector3.Cross(gun - other, forward).magnitude < 0.12f) same = true;
                if (!same) found.Add(gun);
            }
            bool marked = found.Count > 0;
            if (!marked) found.Add(new Vector3(Pivot.x, Trunnion.y, Pivot.z));
            for (int i = 0; i < found.Count; i++)
            {
                float reach = 0f;
                foreach (PartDef part in def.Parts)
                {
                    if (part.Turret != this || marked && !part.Barrel || part.Mesh == null) continue;
                    foreach (Vector3 v in part.Mesh.vertices)
                    {
                        Vector3 off = v + part.Pivot - found[i];
                        if (Vector3.Cross(off, forward).magnitude < (marked ? 0.3f : 100f)) reach = Mathf.Max(reach, Vector3.Dot(off, forward));
                    }
                }
                found[i] += forward * reach;
            }
            return _muzzles = found.ToArray();
        }
    }

    /// <summary>
    /// Sorts the parts of a `make` into its turrets while it is being built. A part is on a turret when
    /// it says which (`"turret":"fore"`), has the role, or hangs from a part that is; the server has
    /// already worked that out for anything written loosely (imagine/turret.py). Everything still on a
    /// turret is one piece and its barrels are another, so a turret costs two draws however detailed.
    /// </summary>
    public sealed class TurretParts
    {
        public delegate void Draw(MeshBuilder mb, Dictionary<string, object> part, int side);

        sealed class Entry
        {
            public Dictionary<string, object> Main;
            public readonly List<Dictionary<string, object>> Still = new List<Dictionary<string, object>>(), Guns = new List<Dictionary<string, object>>(), Moving = new List<Dictionary<string, object>>();
        }

        readonly Dictionary<string, Entry> _turrets = new Dictionary<string, Entry>();
        readonly HashSet<Dictionary<string, object>> _owned = new HashSet<Dictionary<string, object>>();

        public bool Owns(Dictionary<string, object> part) => _owned.Contains(part);

        /// <summary>Null when nothing on it aims, which is nearly always.</summary>
        public static TurretParts Sort(MeshBuilder mb, List<Dictionary<string, object>> parts, Dictionary<string, Dictionary<string, object>> byId)
        {
            if (mb.Turret != null) return null;     // an armed thing used as a part of a turret turns as one piece with it
            TurretParts sorted = null;
            foreach (Dictionary<string, object> part in parts)
            {
                string role = Text(part, "role");
                if (role == "wheel" || role == "steer" || role == "seat" || role == "thruster") continue;
                string name = NameOf(part);
                Dictionary<string, object> at = part;
                for (int i = 0; i < 8 && name == null && at.TryGetValue("parent", out object p) && p is string parent && byId.TryGetValue(parent, out at); i++) name = NameOf(at);
                if (name == null) continue;
                sorted = sorted ?? new TurretParts();
                if (!sorted._turrets.TryGetValue(name, out Entry e)) sorted._turrets[name] = e = new Entry();
                sorted._owned.Add(part);
                bool moves = part.ContainsKey("anim") || role == "spinner" || role == "flap" || role == "door";
                (moves ? e.Moving : role == "gun" ? e.Guns : e.Still).Add(part);
                if (role == "turret" && (e.Main == null || Text(e.Main, "role") != "turret") || e.Main == null && role != "gun") e.Main = part;
            }
            return sorted;
        }

        static string Text(Dictionary<string, object> part, string key) => part.TryGetValue(key, out object v) && v is string s ? s : "";

        static string NameOf(Dictionary<string, object> part)
        {
            string name = Text(part, "turret");
            return name.Length > 0 && name != "none" ? name : Text(part, "role") == "turret" ? "main" : null;
        }

        public void Build(MeshBuilder mb, Draw draw)
        {
            foreach (Entry e in _turrets.Values)
            {
                Dictionary<string, object> main = e.Main ?? e.Guns[0];
                // a turret out to one side with a mirror is two turrets; a mirrored detail of a middle one is not
                bool apart = Measure(draw, main, 0, out Bounds one) && Measure(draw, main, 1, out _) && (one.min.x > 0.02f || one.max.x < -0.02f);
                if (apart) { Build(mb, draw, e, main, 0); Build(mb, draw, e, main, 1); }
                else Build(mb, draw, e, main, -1);
            }
        }

        static void Build(MeshBuilder mb, Draw draw, Entry e, Dictionary<string, object> main, int side)
        {
            Measure(draw, main, side, out Bounds body);
            Vector3 pivot = body.center, trunnion = body.center, forward = Vector3.forward;
            bool armed = false;
            Bounds guns = default;
            foreach (Dictionary<string, object> gun in e.Guns)
                if (Measure(draw, gun, side, out Bounds b)) { if (armed) guns.Encapsulate(b); else { guns = b; armed = true; } }
            if (Hinge(main, side, out Vector3 hinge)) pivot = hinge;
            if (armed)
            {
                // the way the barrels are longest is the way they point, and which end is which follows from the turret under them
                Vector3 size = guns.size, off = guns.center - pivot;
                if (size.x > size.z * 1.3f && Mathf.Abs(off.x) > size.x * 0.25f) forward = off.x > 0f ? Vector3.right : Vector3.left;
                else if (off.z < -size.z * 0.25f) forward = Vector3.back;
                trunnion = guns.center - forward * (Mathf.Abs(Vector3.Dot(size, forward)) * 0.5f);
                foreach (Dictionary<string, object> gun in e.Guns) if (Hinge(gun, side, out hinge)) { trunnion = hinge; break; }
            }
            Vector3 way = mb.Here(pivot + forward) - mb.Here(pivot);
            var def = new TurretDef
            {
                Pivot = mb.Here(pivot),
                Trunnion = mb.Here(trunnion),
                Rest = Mathf.Abs(way.x) + Mathf.Abs(way.z) > 0.0001f ? Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg : 0f,
                Rate = Mathf.Clamp(70f / (0.5f + Mathf.Max(body.extents.x, body.extents.z)), 25f, 150f),
            };
            foreach (Dictionary<string, object> gun in e.Guns)
                for (int s = Mathf.Max(side, 0); s < (side == 0 ? 1 : 2); s++)
                    if (Measure(draw, gun, s, out Bounds b))
                    {
                        // a row of barrels written as one repeated part is that many guns
                        Statement g = Statement.Wrap(gun);
                        int copies = Mathf.Clamp(g.Int("repeat", 1), 1, 16);
                        Vector3 step = g.Vec("step", Vector3.zero);
                        if (s == 1) step.x = -step.x;
                        for (int k = 0; k < copies; k++) def.Guns.Add(mb.Here(b.center + step * (k - (copies - 1) * 0.5f)));
                    }
            Piece(mb, draw, def, e.Still, side, false);
            Piece(mb, draw, def, e.Guns, side, true);
            // what moves on it by itself (a radar dish, a fan) stays a piece of its own
            mb.Turret = def;
            foreach (Dictionary<string, object> part in e.Moving) draw(mb, part, side);
            mb.Turret = null;
        }

        static void Piece(MeshBuilder mb, Draw draw, TurretDef def, List<Dictionary<string, object>> parts, int side, bool barrel)
        {
            mb.Turret = def;
            mb.OnBarrel = barrel;
            PartDef mine = null;
            foreach (Dictionary<string, object> part in parts)
            {
                // drawing another asset as a part may have closed this piece to make its own
                if (mine == null || mb.OpenPart != mine) { mb.BeginPart(barrel ? "barrel" : "turret", barrel ? def.Trunnion : def.Pivot); mine = mb.OpenPart; }
                draw(mb, part, side);
            }
            mb.EndPart();
            mb.OnBarrel = false;
            mb.Turret = null;
        }

        static bool Hinge(Dictionary<string, object> part, int side, out Vector3 at)
        {
            if (!Statement.Wrap(part).TryVec3("pivot", out at)) return false;
            if (side == 1) at.x = -at.x;
            return true;
        }

        /// <summary>Where a part stands once drawn. It is drawn to find out: every shape has its own idea of where its middle is.</summary>
        static bool Measure(Draw draw, Dictionary<string, object> part, int side, out Bounds bounds)
        {
            var probe = new MeshBuilder();
            draw(probe, part, side);
            bounds = default;
            if (probe.TriangleCount == 0) return false;
            Mesh mesh = probe.Build("probe");
            bounds = probe.SolidBounds;
            UnityEngine.Object.DestroyImmediate(mesh);
            if (probe.Body != null) UnityEngine.Object.DestroyImmediate(probe.Body);
            foreach (PartDef p in probe.Parts) UnityEngine.Object.DestroyImmediate(p.Mesh);
            return true;
        }
    }

    /// <summary>
    /// A turret on something standing in the world: two nested transforms, one that yaws and one that
    /// pitches, turned towards a point at the turret's own pace. Once aimed it holds its aim while the
    /// hull turns under it, as a stabilised gun does.
    /// </summary>
    public sealed class TurretRig
    {
        const float PitchRate = 35f;
        public readonly TurretDef Def;
        public readonly Transform Yaw, Pitch;
        readonly Transform _host;
        readonly Vector3 _forward, _across, _home;
        readonly Vector3[] _muzzles;     // from the trunnion
        readonly float _low, _high;
        float _yaw, _pitch, _hostYaw, _recoil;

        /// <summary>Pointing where it was asked to (or as near as it can tilt), near enough to shoot.</summary>
        public bool Settled { get; private set; }
        public int MuzzleCount => _muzzles.Length;
        public Vector3 Muzzle(int i) => Pitch.TransformPoint(_muzzles[i]);
        public Vector3 Direction => Pitch.TransformDirection(_forward).normalized;
        /// <summary>Degrees round from the front of what it stands on.</summary>
        public float Heading => _yaw;
        public float Elevation => _pitch;

        public TurretRig(Transform host, TurretDef def, AssetDef asset)
        {
            _host = host;
            Def = def;
            _forward = def.Forward;
            _across = Quaternion.Euler(0f, def.Rest, 0f) * Vector3.right;
            _yaw = def.Rest;
            _hostYaw = host.eulerAngles.y;
            Yaw = new GameObject("Turret").transform;
            Yaw.SetParent(host, false);
            Yaw.localPosition = def.Pivot;
            Pitch = new GameObject("Guns").transform;
            Pitch.SetParent(Yaw, false);
            _home = def.Trunnion - def.Pivot;
            Pitch.localPosition = _home;
            // a turret slung under something that flies looks down; any other looks up, and dips no further than the hull lets it
            bool under = asset.FliesRidden && def.Trunnion.y < asset.Bounds.center.y - asset.Bounds.extents.y * 0.2f;
            _low = under ? -80f : -10f;
            _high = under ? 15f : 65f;
            Vector3[] muzzles = def.Muzzles(asset);
            _muzzles = new Vector3[muzzles.Length];
            for (int i = 0; i < muzzles.Length; i++) _muzzles[i] = muzzles[i] - def.Trunnion;
        }

        public void Kick() { _recoil = 1f; }

        /// <summary>Points where the one it takes the place of did.</summary>
        public void AimAs(TurretRig was)
        {
            _yaw = was._yaw;
            _pitch = Mathf.Clamp(was._pitch, _low, _high);
        }

        /// <summary>
        /// Turns towards a point in the world, holding over for how far a shot of this speed falls on
        /// the way (0: it flies straight). With nothing to aim at it comes back to rest.
        /// </summary>
        public void Step(float dt, bool aiming, Vector3 point, float shotSpeed)
        {
            float hostYaw = _host.eulerAngles.y;
            if (aiming) _yaw -= Mathf.DeltaAngle(_hostYaw, hostYaw);
            _hostYaw = hostYaw;
            float yaw = Def.Rest, pitch = 0f;
            if (aiming)
            {
                Vector3 axis = _host.TransformPoint(new Vector3(Def.Pivot.x, Def.Trunnion.y, Def.Pivot.z)), muzzle = Muzzle(0);
                Vector3 to = point - axis, level = new Vector3(to.x, 0f, to.z);
                float away = level.magnitude, reach = new Vector2(muzzle.x - axis.x, muzzle.z - axis.z).magnitude;
                float angle = Mathf.Atan2(to.y, away);
                if (away > reach + 1f) angle = Elevate(away - reach, point.y - muzzle.y, shotSpeed);
                Vector3 wanted = away > 0.3f ? level / away * Mathf.Cos(angle) + Vector3.up * Mathf.Sin(angle) : Direction;
                Vector3 local = Quaternion.Inverse(_host.rotation) * wanted;     // the hull may be on a slope
                yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
                pitch = Mathf.Asin(Mathf.Clamp(local.y, -1f, 1f)) * Mathf.Rad2Deg;
            }
            pitch = Mathf.Clamp(pitch, _low, _high);
            _yaw = Mathf.Repeat(Mathf.MoveTowardsAngle(_yaw, yaw, Def.Rate * dt), 360f);
            _pitch = Mathf.MoveTowards(_pitch, pitch, PitchRate * dt);
            Settled = aiming && Mathf.Abs(Mathf.DeltaAngle(_yaw, yaw)) < 1.5f && Mathf.Abs(_pitch - pitch) < 1.5f;
            Yaw.localRotation = Quaternion.Euler(0f, _yaw - Def.Rest, 0f);
            Quaternion tilt = Quaternion.AngleAxis(-_pitch, _across);
            Pitch.localRotation = tilt;
            // the barrel jumps back into the turret and runs out again
            _recoil *= Mathf.Exp(-6f * dt);
            Pitch.localPosition = _home - tilt * _forward * (_recoil * Mathf.Min(0.4f, _muzzles[0].magnitude * 0.12f));
        }

        /// <summary>The angle, in radians, that lands a shot on something `x` metres off and `y` up. Out of range, the angle that goes furthest.</summary>
        public static float Elevate(float x, float y, float speed)
        {
            float g = -Physics.gravity.y;
            if (speed <= 0f || g < 0.01f) return Mathf.Atan2(y, x);
            float v2 = speed * speed, under = v2 * v2 - g * (g * x * x + 2f * y * v2);
            return under < 0f ? Mathf.PI * 0.25f : Mathf.Atan((v2 - Mathf.Sqrt(under)) / (g * x));
        }
    }

    /// <summary>
    /// Something with a turret that travels by itself and has the behaviour `shoot`: its turret follows
    /// the user, and it fires once it is on them, with a flash at the muzzle first so they can move.
    /// </summary>
    public sealed class Gunner : MonoBehaviour
    {
        World _world;
        Articulated _parts;
        AssetDef _def;
        float _damage = 8f, _sight = 60f, _readyAt, _shootAt = -1f;

        /// <summary>What a spawn or a `modify` says about something that travels. Does nothing to what has no turret.</summary>
        public static void Tell(World world, GameObject host, AssetDef def, Statement s)
        {
            Gunner g = host.GetComponent<Gunner>();
            if (g == null)
            {
                Articulated parts = host.GetComponent<Articulated>();
                if (s.Str("behavior") != "shoot" || parts == null || parts.Turrets.Length == 0) return;
                g = host.AddComponent<Gunner>();
                g._world = world;
                g._parts = parts;
                g._def = def;
                g._readyAt = Time.time + UnityEngine.Random.Range(1.5f, 3f);
            }
            if (s.Has("damage")) g._damage = Mathf.Clamp(s.Num("damage"), 0f, 1000f);
            if (s.Has("sight")) g._sight = Mathf.Clamp(s.Num("sight"), 1f, 200f);
            if (s.Has("behavior")) g.enabled = s.Str("behavior") == "shoot";
        }

        /// <summary>What it is was made again: with a turret still, it goes on shooting from that; without one it has nothing to shoot with.</summary>
        public void Refit(AssetDef def, Articulated parts)
        {
            _def = def;
            _parts = parts;
            _shootAt = -1f;
            if (parts == null || parts.Turrets.Length == 0) DestroyImmediate(this);
        }

        void OnDisable() { if (_parts != null) _parts.Aiming = false; _shootAt = -1f; }

        void Update()
        {
            if (_world == null || _world.Restoring) return;
            // a wreck shoots no one, nobody shoots at their own side, and there may be nobody to shoot at
            if (!_world.Player.Here || TryGetComponent(out Health health) && (health.Dead || health.Team.Length > 0 && health.Team == _world.Play.Team)) { _parts.Aiming = false; _shootAt = -1f; return; }
            Vector3 target = _world.Player.Eyes;
            _parts.Aiming = (target - transform.position).sqrMagnitude < _sight * _sight;
            _parts.AimAt = target;
            _parts.ShotSpeed = 0f;      // a shot at the user flies straight (PropSystem.Fire)
            if (!_parts.Aiming) { _shootAt = -1f; return; }
            TurretRig gun = _parts.Turrets[0];
            Color color = _def.ShotColored ? _def.ShotColor : new Color(1f, 0.3f, 0.2f);
            if (_shootAt < 0f)
            {
                if (Time.time < _readyAt || !gun.Settled) return;
                _shootAt = Time.time + 0.4f;
                Fx.Burst(gun.Muzzle(0), color, Color.white, 6, 0.6f, 0.05f, 0.4f, 0f, true);
            }
            else if (Time.time >= _shootAt)
            {
                _shootAt = -1f;
                _readyAt = Time.time + Mathf.Max(_def.HasMuzzle ? _def.FireEvery : 0f, UnityEngine.Random.Range(1.6f, 2.8f));
                Vector3 way = gun.Direction, from = gun.Muzzle(0) + way * 0.2f;
                // clear of its own body first, or every shot would be a hit on itself
                BoxCollider own = GetComponent<BoxCollider>();
                for (int i = 0; own != null && i < 20 && Inside(own, from, 0.2f); i++) from += way * 0.4f;
                _world.Props.Fire(from, (way + UnityEngine.Random.insideUnitSphere * 0.02f).normalized, color, null, null, _damage, true);
                if (_def.HasMuzzle) Sfx.Play(_def.ShotSound, from, 0.9f, UnityEngine.Random.Range(0.9f, 1.05f));
                gun.Kick();
            }
        }

        static bool Inside(BoxCollider box, Vector3 point, float margin)
        {
            Vector3 p = box.transform.InverseTransformPoint(point) - box.center, half = box.size * 0.5f + Vector3.one * margin;
            return Mathf.Abs(p.x) < half.x && Mathf.Abs(p.y) < half.y && Mathf.Abs(p.z) < half.z;
        }
    }
}
