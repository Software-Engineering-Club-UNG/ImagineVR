using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What a vehicle's guns have left: with `ammo`, so many shots and then a `reload`; with
    /// `recoil`, each one rocks the hull. One volley from every barrel is one shot.
    /// </summary>
    public sealed class Magazine
    {
        int _fired;
        float _readyAt, _shotAt = -10f;

        public bool Take(AssetDef def, Vector3 at)
        {
            if (Time.time < _readyAt) return false;
            _shotAt = Time.time;
            if (def.Magazine > 0 && ++_fired >= def.Magazine)
            {
                _fired = 0;
                _readyAt = Time.time + def.ReloadSeconds;
                Sfx.Play("reload", at, 0.7f);
            }
            return true;
        }

        public Quaternion Rock(AssetDef def) => Quaternion.Euler(-4f * def.Recoil * Mathf.Exp(-6f * (Time.time - _shotAt)), 0f, 0f);
    }

    /// <summary>
    /// The user's side of a turret on what they ride: reads where they are aiming, tells the turret,
    /// and shows with a small ring where a shot fired now would land. The ring follows the barrel and
    /// not the hand, so a slow turret is seen catching up: amber while it turns, green once it is there.
    ///
    /// Aiming takes no control away from driving (see Vehicle.ReadDrive): the right hand points while
    /// its thumb and fingers drive. When that hand is busy, on the wheel or holding something, or hangs
    /// down at rest, the turret follows the eyes. On the desktop it follows the mouse look.
    /// </summary>
    public sealed class Gunnery
    {
        const float Far = 350f;
        static readonly int TintId = Shader.PropertyToID("_Tint"), AppearId = Shader.PropertyToID("_Appear");
        static readonly RaycastHit[] Hits = new RaycastHit[48];
        static readonly Color Ready = new Color(0.45f, 1f, 0.55f), Turning = new Color(1f, 0.7f, 0.2f);
        static Mesh _ring;

        readonly Rig _rig;
        readonly World _world;
        readonly AssetDef _def;
        readonly Articulated _parts;
        readonly GameObject _reticle;
        readonly MeshRenderer _reticleLook;
        readonly MaterialPropertyBlock _look = new MaterialPropertyBlock();
        readonly float _drag;
        Vector3 _aim;            // within the rig, so what carries the user carries their aim
        bool _aimed, _green;
        float _kick;
        Vector2 _kickWay;

        /// <summary>For what is being ridden, or null when nothing on it aims or it has nothing to fire.</summary>
        public static Gunnery For(Rig rig, World world, AssetDef def, Articulated parts)
        {
            return parts != null && parts.Turrets.Length > 0 && def.HasMuzzle ? new Gunnery(rig, world, def, parts) : null;
        }

        Gunnery(Rig rig, World world, AssetDef def, Articulated parts)
        {
            _rig = rig; _world = world; _def = def; _parts = parts;
            AssetDef shot = def.ShotAsset.Length > 0 ? Library.FindAsset(def.ShotAsset) : null;
            shot = shot ?? Library.Asset("energy_ball");
            _drag = shot != null ? shot.Drag : 0f;
            if (_ring == null)
            {
                var mb = new MeshBuilder();
                mb.Push(Vector3.zero, new Vector3(90f, 0f, 0f)).Emit(1f).Col(Color.white).Torus(Vector3.zero, 0.5f, 0.045f, 20, 4).Pop();
                mb.Emit(1f).Sphere(Vector3.zero, 0.07f, 0);
                _ring = mb.Build("Reticle");
            }
            _reticle = new GameObject("Reticle");
            _reticle.transform.SetParent(world.transform, false);
            _reticle.AddComponent<MeshFilter>().sharedMesh = _ring;
            _reticleLook = _reticle.AddComponent<MeshRenderer>();
            _reticleLook.sharedMaterial = world.Objects.LitMaterial;
            _reticleLook.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _reticleLook.receiveShadows = false;
            _look.SetFloat(AppearId, 1f);
            Paint(false);
        }

        public void Dispose() { if (_reticle != null) Object.Destroy(_reticle); }

        /// <summary>How far a shot has rocked the hull, in degrees of pitch and roll. Shown on the vehicle only; the rider stays level.</summary>
        public Quaternion Rock => Quaternion.Euler(_kickWay.x * _kick, 0f, _kickWay.y * _kick);

        public void Aim(float dt, bool flying)
        {
            Transform rig = _rig.transform, head = _rig.Head;
            Look(flying, out Vector3 from, out Vector3 way);
            Vector3 wanted = rig.InverseTransformPoint(from + way * Reach(from, way, Far, 150f, out _));
            // a hand is never quite still, and a long barrel shows it
            _aim = _aimed ? Vector3.Lerp(_aim, wanted, 1f - Mathf.Exp(-14f * dt)) : wanted;
            _aimed = true;
            _parts.Aiming = true;
            _parts.AimAt = rig.TransformPoint(_aim);
            _parts.ShotSpeed = _def.ShotSpeed;
            _kick *= Mathf.Exp(-5f * dt);

            TurretRig gun = _parts.Turrets[0];
            Vector3 lands = Landing(gun.Muzzle(0), gun.Direction);
            Vector3 toEye = head.position - lands;
            float away = toEye.magnitude;
            if (away < 0.01f) return;
            // Face the eye at a steady apparent size. At a shallow angle the bottom of the ring
            // can still sink into the ground or water even when its centre is clear.
            Vector3 centre = lands + toEye / away * Mathf.Min(away * 0.03f, 1.5f);
            Quaternion facing = Quaternion.LookRotation(-toEye);
            float size = Mathf.Clamp(away * 0.03f, 0.05f, 8f);
            Vector3 foot = centre - facing * Vector3.up * (_ring.bounds.extents.y * size);
            centre.y += Mathf.Max(0f, Ground(foot) + 0.01f - foot.y);
            _reticle.transform.SetPositionAndRotation(centre, facing);
            _reticle.transform.localScale = Vector3.one * size;
            if (gun.Settled != _green) Paint(gun.Settled);
        }

        void Paint(bool ready)
        {
            _green = ready;
            _look.SetColor(TintId, ready ? Ready : Turning);
            _reticleLook.SetPropertyBlock(_look);
        }

        void Look(bool flying, out Vector3 from, out Vector3 way)
        {
            from = _rig.Head.position;
            way = _rig.Head.forward;
            if (!_rig.XrActive || _rig.RightHand == null) return;
            if (_rig.RightGrabber != null && _rig.RightGrabber.Held != null || _rig.Grip(true) > 0.55f) return;
            Vector3 points = _rig.RightHand.rotation * _rig.AimOffset(true) * Vector3.forward;
            if (points.y < -0.75f && !flying) return;
            from = _rig.RightHand.position;
            way = points;
        }

        /// <summary>How far along a line the first thing is: something solid, the ground or the water. `open` when there is nothing there at all.</summary>
        float Reach(Vector3 from, Vector3 way, float most, float open, out bool hit)
        {
            float best = most;
            hit = false;
            int n = Physics.RaycastNonAlloc(from, way, Hits, most, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                if (Hits[i].distance >= best) continue;
                Collider c = Hits[i].collider;
                if (c is CharacterController || c.GetComponentInParent<Rig>() != null || c.transform.IsChildOf(_parts.transform)) continue;     // the user's own hands, and what they sit in
                Prop prop = c.GetComponentInParent<Prop>();
                if (prop != null && (prop.GroupId == "shot" || prop.Held)) continue;
                best = Hits[i].distance;
                hit = true;
            }
            // the ground has a collider only near the middle of the world: beyond it, ask its height
            float last = 0f, above = from.y - Ground(from);
            for (float d = 1.5f; above > 0f && last < best; d = d * 1.25f + 0.5f)
            {
                float at = Mathf.Min(d, best);
                Vector3 p = from + way * at;
                float now = p.y - Ground(p);
                if (now <= 0f) { best = Mathf.Lerp(last, at, above / (above - now)); hit = true; break; }
                last = at;
                above = now;
            }
            return hit ? best : open;
        }

        float Ground(Vector3 p)
        {
            float h = _world.Terrain.HeightAt(p.x, p.z), water = _world.Terrain.WaterY;
            return float.IsNaN(water) ? h : Mathf.Max(h, water);
        }

        /// <summary>Follows the arc a shot fired now would take, to the first thing in its way.</summary>
        Vector3 Landing(Vector3 at, Vector3 way)
        {
            const int Steps = 14;
            Vector3 velocity = way * _def.ShotSpeed;
            float dt = Mathf.Min(_def.ShotLife, Far / Mathf.Max(_def.ShotSpeed, 1f)) / Steps;
            for (int i = 0; i < Steps; i++)
            {
                Vector3 step = velocity * dt + Physics.gravity * (0.5f * dt * dt);
                float length = step.magnitude;
                if (length < 0.001f) break;
                float reach = Reach(at, step / length, length, length, out bool hit);
                at += step / length * reach;
                if (hit) break;
                velocity = (velocity + Physics.gravity * dt) * Mathf.Exp(-_drag * dt);
            }
            return at;
        }

        /// <summary>A shot from every barrel of every turret, the way each is pointing.</summary>
        public void Fire(Color color)
        {
            bool heavy = _def.FireEvery >= 0.5f;
            foreach (TurretRig gun in _parts.Turrets)
            {
                Vector3 way = gun.Direction;
                for (int i = 0; i < gun.MuzzleCount; i++)
                {
                    Vector3 at = gun.Muzzle(i);
                    _world.Props.Fire(at + way * 0.1f, way, color, _def, null);
                    // a cannon's flash is bigger than a rifle's; a fast gun keeps the small one it has
                    if (heavy) Fx.Burst(at + way * 0.2f, color, Color.white, 14, 5f * _def.ShotSize, 0.08f * _def.ShotSize, 0.16f, 0f, true);
                }
                gun.Kick();
            }
            float power = Mathf.Clamp01(Mathf.Max(_def.Recoil, _def.FireEvery * _def.ShotSize / 3.5f));
            float heading = _parts.Turrets[0].Heading * Mathf.Deg2Rad;
            _kick = 3f * power;
            _kickWay = new Vector2(-Mathf.Cos(heading), Mathf.Sin(heading));    // rocked back, away from where the gun points
            _rig.Haptic(true, 0.5f + 0.5f * power, 0.05f + 0.1f * power);
            if (heavy) _rig.Haptic(false, 0.3f + 0.5f * power, 0.08f);
        }
    }
}
