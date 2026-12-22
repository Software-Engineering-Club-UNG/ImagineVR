using UnityEngine;

namespace ImagineVR
{
    /// <summary>What the zones at one place do to whatever moves there.</summary>
    public struct Field
    {
        public float Slow, Boost;      // how much slower (0.05..1) and faster (1..5) things go
        public bool HasGravity;        // a zone sets the pull here, in place of the world's
        public float Gravity;          // 1 is Earth's, 0 none, below 0 upwards
        public bool Water;
        public float Surface;          // height of the top of the water
        public Vector3 Push;           // a current, a conveyor, wind: what carries the user and their ride

        public float Pace => Slow * Boost;
        public static Field None => new Field { Slow = 1f, Boost = 1f };
        /// <summary>The pull downwards here in m/s², given the pull outside any zone.</summary>
        public float Pull(float world) => HasGravity ? 9.81f * Gravity : world;
    }

    /// <summary>
    /// The zone effects that change how things move: `slow`, `boost`, `gravity`, `water`, and `push` on the user.
    ///
    /// Nothing is ever switched on in what is inside. Whatever moves (the user, a ride, a loose
    /// thing) asks each step what holds where it is, so leaving a zone, removing it or clearing the
    /// place undoes it with nothing to put back.
    ///
    /// Where zones overlap: the strongest slow and the strongest boost both count, multiplied; the
    /// smallest zone that says anything of gravity decides it (the newest of two the same size); and
    /// water is as deep as the highest surface.
    /// </summary>
    public sealed partial class Zones
    {
        int _acting, _defined;

        /// <summary>What holds for something standing from `low` up to `high`, any part of which may be inside.</summary>
        public Field At(Vector3 low, Vector3 high)
        {
            Field f = Field.None;
            if (_acting == 0) return f;
            Vector3 middle = (low + high) * 0.5f;
            float smallest = float.MaxValue;
            int newest = 0;
            foreach (Zone z in _zones.Values)
            {
                if (!z.Acts || !(Contains(z, z.Centre, low) || Contains(z, z.Centre, middle) || Contains(z, z.Centre, high))) continue;
                f.Slow = Mathf.Min(f.Slow, z.Slow);
                f.Boost = Mathf.Max(f.Boost, z.Boost);
                f.Push += z.PushDir;      // (loose things are pushed in Zones.Effects)
                if (!float.IsNaN(z.Gravity))
                {
                    float volume = z.Sphere ? 4.19f * z.Radius * z.Radius * z.Radius : z.Size.x * z.Size.y * z.Size.z;
                    if (volume < smallest || volume == smallest && z.Order > newest)
                    {
                        smallest = volume;
                        newest = z.Order;
                        f.HasGravity = true;
                        f.Gravity = z.Gravity;
                    }
                }
                if (z.Water)
                {
                    float top = Top(z, middle);
                    f.Surface = f.Water ? Mathf.Max(f.Surface, top) : top;
                    f.Water = true;
                }
            }
            return f;
        }

        /// <summary>Whether a zone could set something moving that lies here at rest.</summary>
        public bool Moves(Vector3 at)
        {
            if (_acting == 0) return false;
            Field f = At(at, at);
            return f.Water || f.HasGravity;
        }

        static float Top(Zone z, Vector3 p)
        {
            if (!z.Sphere) return z.Centre.y + z.Size.y * 0.5f;
            float x = p.x - z.Centre.x, y = p.z - z.Centre.z;
            return z.Centre.y + Mathf.Sqrt(Mathf.Max(0f, z.Radius * z.Radius - x * x - y * y));
        }

        /// <summary>One physics step of what the zones do to a loose thing. Called by the thing itself.</summary>
        public void Act(Prop p, float dt)
        {
            if (_acting == 0) return;
            Rigidbody body = p.Body;
            if (p.Shell == null) p.Shell = p.GetComponent<Collider>();
            if (p.Shell == null) return;
            Bounds b = p.Shell.bounds;
            Vector3 middle = b.center;
            Field f = At(new Vector3(middle.x, b.min.y, middle.z), middle);
            Vector3 v = body.linearVelocity;
            float world = -Physics.gravity.y, pull = f.Pull(world);
            // what flies by itself (a disc, a shot at the user) does not feel weight, and so does not float
            if (body.useGravity)
            {
                float up = world - pull;
                if (f.Water && pull > 0f) up += pull * Under(f, b) / Density(p);
                if (Mathf.Abs(up) > 0.001f) body.AddForce(Vector3.up * up, ForceMode.Acceleration);
            }
            float drag = f.Water ? 4f * Under(f, b) : 0f;
            if (f.Slow < 1f) drag += (1f / f.Slow - 1f) * 1.5f;
            if (drag > 0f && (v.sqrMagnitude > 0.0001f || body.angularVelocity.sqrMagnitude > 0.0001f))
            {
                body.AddForce(v * (Mathf.Exp(-drag * dt) - 1f), ForceMode.VelocityChange);
                if (f.Water) body.AddTorque(body.angularVelocity * (Mathf.Exp(-drag * 0.5f * dt) - 1f), ForceMode.VelocityChange);
            }
            if (f.Boost > 1f)
            {
                // hurried along the way it is already going, up to a speed it can still be followed at
                v.y = 0f;
                float speed = v.magnitude;
                if (speed > 0.3f && speed < 20f) body.AddForce(v * ((f.Boost - 1f) * 5f * dt / speed), ForceMode.VelocityChange);
            }
        }

        static float Under(in Field f, Bounds b) => Mathf.Clamp01((f.Surface - b.min.y) / Mathf.Max(b.size.y, 0.05f));

        /// <summary>How heavy it is for its size, water being 1: under that it floats, over it sinks. So `mass` decides.</summary>
        static float Density(Prop p)
        {
            Vector3 size = Vector3.Scale(p.Def.Bounds.size, p.transform.localScale);
            float litres = Mathf.Max(Mathf.Abs(size.x * size.y * size.z), 0.00001f) * (p.Def.Shape == ColliderShape.Box ? 600f : 520f);
            return Mathf.Clamp(p.Body.mass / litres, 0.3f, 4f);
        }

        /// <summary>A thing asleep where a zone has just come or gone does not know it: what it rested on may have been the zone.</summary>
        void WakeLoose()
        {
            foreach (Prop p in _world.Props.All)
            {
                if (p == null || p.Body == null) continue;
                p.Unpark();     // at rest far from the user, it is held still and would feel nothing
                if (!p.Body.isKinematic) p.Body.WakeUp();
            }
        }
    }
}
