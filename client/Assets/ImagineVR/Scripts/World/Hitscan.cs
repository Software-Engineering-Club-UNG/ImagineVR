using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// `fires.hitscan`: a shot with no flight. It lands at once on the first thing along the aim,
    /// leaving a streak for a moment, and does there what a shot that flew there would have done.
    /// </summary>
    public sealed partial class PropSystem
    {
        const float LongestShot = 200f;
        const int Streaks = 16;
        static readonly RaycastHit[] Along = new RaycastHit[64];
        readonly Tracer[] _tracers = new Tracer[Streaks];
        int _tracer;

        void Hitscan(Vector3 from, Vector3 aim, Color color, AssetDef gun, Prop held, float damage)
        {
            float speed = gun.ShotSpeed, reach = Mathf.Min(speed * gun.ShotLife, LongestShot);
            int n = Physics.RaycastNonAlloc(from, aim, Along, reach, ~0, QueryTriggerInteraction.Ignore);
            int best = -1;
            for (int i = 0; i < n; i++)
            {
                if (best >= 0 && Along[i].distance >= Along[best].distance) continue;
                Collider c = Along[i].collider;
                if (c.GetComponentInParent<Rig>() != null) continue;      // the user, and what they ride
                Prop p = c.GetComponentInParent<Prop>();
                if (p != null && (p == held || p.GroupId == "shot")) continue;
                best = i;
            }
            Vector3 end = from + aim * (best >= 0 ? Along[best].distance : reach);
            Streak(from, end, color);
            if (best < 0) return;

            Collider struck = Along[best].collider;
            Prop prop = struck.GetComponentInParent<Prop>();
            Creature creature = struck.GetComponentInParent<Creature>();
            Hittable scenery = struck.GetComponentInParent<Hittable>();
            GameObject target = prop != null ? prop.gameObject : creature != null ? creature.gameObject : scenery != null ? scenery.gameObject : null;
            if (prop != null) Shoot(prop, end, aim * speed, gun, damage);
            else if (creature != null)
            {
                if (creature.Up)
                {
                    Rules.Subject hit = Rules.Of(creature);
                    hit.Amount = damage;
                    if (!_world.Rules.Fire("hit", hit) && creature != null) creature.Knock(aim);
                }
            }
            else if (scenery != null) scenery.Shot(damage);
            if (gun.Blast > 0f) Blast(end, gun.Blast, damage, null, target);
            else Fx.Burst(end, color, Color.white, 6, 1.6f, 0.025f, 0.2f, 0.4f, true);
        }

        /// <summary>As OnHit does for a shot that flew into it.</summary>
        void Shoot(Prop prop, Vector3 point, Vector3 velocity, AssetDef gun, float damage)
        {
            prop.Unpark();
            AssetDef ball = (gun.ShotAsset.Length > 0 ? Library.FindAsset(gun.ShotAsset) : null) ?? Library.Asset("energy_ball") ?? Library.Asset("sphere");
            if (!prop.Held && !prop.Floating && !prop.Body.isKinematic)
            {
                float mass = Mathf.Clamp(ball.Mass * Mathf.Pow(Mathf.Max(0.05f, gun.ShotSize * gun.ShotSize * gun.ShotSize), 0.7f), 0.02f, 400f);
                prop.Body.AddForceAtPosition(velocity * mass, point, ForceMode.Impulse);
            }
            _world.Rules.Fire("collide", Rules.Of(prop), null, "shot|" + ball.Id);
            if (prop == null) return;
            if (Time.time - prop.RuledAt > 0.25f)
            {
                prop.RuledAt = Time.time;
                Rules.Subject struck = Rules.Of(prop);
                struck.Amount = damage;
                if (_world.Rules.Fire("hit", struck)) return;
            }
            if (prop != null) React(prop, point, velocity.magnitude);
        }

        void Streak(Vector3 from, Vector3 to, Color color)
        {
            Tracer t = _tracers[_tracer];
            if (t == null) t = _tracers[_tracer] = Tracer.Create(_root, StrokeMaterial());
            _tracer = (_tracer + 1) % Streaks;
            t.Show(from, to, QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color);
        }
    }

    /// <summary>The streak a hitscan shot leaves, gone in a few frames. A handful are used over and over.</summary>
    public sealed class Tracer : MonoBehaviour
    {
        const float Seconds = 0.07f;
        LineRenderer _line;
        float _until;

        public bool Showing => _line.enabled;
        public Vector3 End => _line.GetPosition(1);

        public static Tracer Create(Transform parent, Material material)
        {
            var go = new GameObject("Tracer");
            go.transform.SetParent(parent, false);
            var line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = material;
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.startWidth = 0.008f;
            line.endWidth = 0.022f;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            var tracer = go.AddComponent<Tracer>();
            tracer._line = line;
            return tracer;
        }

        public void Show(Vector3 from, Vector3 to, Color color)
        {
            _line.SetPosition(0, from);
            _line.SetPosition(1, to);
            _line.startColor = _line.endColor = color;
            _line.enabled = enabled = true;
            _until = Time.time + Seconds;
        }

        void Update()
        {
            if (Time.time < _until) return;
            _line.enabled = enabled = false;
        }
    }
}
