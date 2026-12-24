using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A route through the world: points joined by straight lines, each point's y a height above the
    /// ground. One laid along a road has the road's own heights instead, whatever they are at the time.
    /// </summary>
    public sealed class Route
    {
        readonly List<Vector3> _points;
        readonly List<float> _at = new List<float>();   // distance along the route at each point
        readonly Ribbon _road;              // what it is laid along, or null
        readonly List<float> _along;        // how far along that each point is
        public readonly bool Loop;
        /// <summary>Laid along a road: its heights are heights in the world, not above the ground.</summary>
        public bool Laid => _road != null;
        public float Length { get; private set; }

        /// <summary>`back`: a loop goes from its last point to its first; without, it is at once at its first again.</summary>
        public Route(List<Vector3> points, bool loop, Ribbon road = null, List<float> along = null, bool back = true)
        {
            _points = new List<Vector3>(points);
            Loop = loop;
            _road = road;
            _along = road != null ? new List<float>(along) : null;
            if (loop && back && _points.Count > 2) { _points.Add(_points[0]); _along?.Add(_along[0]); }
            float d = 0f;
            for (int i = 0; i < _points.Count; i++)
            {
                if (i > 0) d += Vector3.Distance(Flat(_points[i - 1]), Flat(_points[i])) + 0.001f;
                _at.Add(d);
            }
            Length = Mathf.Max(d, 0.01f);
        }

        static Vector3 Flat(Vector3 p) => new Vector3(p.x, 0f, p.z);

        /// <summary>How many points have been looked at to find where things are, for the tests that keep that down.</summary>
        public static int Looks;

        /// <summary>The point it is on its way to after so far: the first that is no nearer than that, or the last.</summary>
        int Leg(float distance)
        {
            int low = 1, high = _points.Count - 1;
            while (low < high)
            {
                int middle = (low + high) >> 1;
                Looks++;
                if (_at[middle] < distance) low = middle + 1; else high = middle;
            }
            return low;
        }

        /// <summary>Where the route is after `distance` metres, and which way it is heading there.</summary>
        public Vector3 At(float distance, out Vector3 heading)
        {
            distance = Loop ? Mathf.Repeat(distance, Length) : Mathf.Clamp(distance, 0f, Length);
            int i = Leg(distance);
            Vector3 a = _points[i - 1], b = _points[i];
            if (_road != null) { a.y = _road.Top(_along[i - 1]); b.y = _road.Top(_along[i]); }
            heading = b - a;
            return Vector3.Lerp(a, b, Mathf.InverseLerp(_at[i - 1], _at[i], distance));
        }
    }

    /// <summary>
    /// Something that travels a route by itself: traffic on a street, a rival on a race track,
    /// a ship crossing the bay, a UFO coming in to land.
    /// </summary>
    public sealed class Mover : MonoBehaviour
    {
        /// <summary>Which of its statement's row this is, counted from nought: the same one however far along it is, and whichever others are left.</summary>
        public int Member;
        /// <summary>Which one it is of all there are (Rules.NextNumber).</summary>
        public int Number { get; set; } = Rules.NextNumber();

        World _world;
        Route _route;
        float _speed, _distance, _now, _roll, _lastYaw;
        bool _flies;
        Vector3 _half, _middle;     // its size and middle as it stands
        Articulated _parts;
        AssetDef _def;
        public AssetDef Def => _def;
        public Color Tint { get; private set; } = Color.white;
        ShadowCaster _shadow;
        static readonly Collider[] Ahead = new Collider[12];

        /// <summary>How fast it goes when nothing is in its way, in metres a second.</summary>
        public float Speed { get => _speed; set => _speed = Mathf.Clamp(value, 0f, 80f); }

        public static GameObject Create(World world, AssetDef def, Route route, float speed, float start, Vector3 scale, Color tint, string groupId = null)
        {
            var go = new GameObject("Mover_" + def.Id);
            go.transform.SetParent(world.transform, false);
            go.transform.localScale = scale;
            Mover m = go.AddComponent<Mover>();
            m._shadow = Shadows.Cast(go.transform, def.Bounds);
            m.Fit(def, tint);
            m._world = world;
            m._route = route;
            m._speed = m._now = speed;
            m._flies = def.FliesRidden;
            m._distance = Mathf.Clamp01(start) * route.Length;
            m.Place(1f, 0f);
            return go;
        }

        void Fit(AssetDef def, Color tint)
        {
            _def = def;
            Tint = tint;
            // wheels roll, propellers spin, rotors turn: whatever moves on it moves
            _parts = Articulated.Attach(gameObject, def, tint);
            Bounds b = def.Bounds;
            _half = Vector3.Scale(b.extents, transform.localScale);
            _middle = Vector3.Scale(b.center, transform.localScale);
            _shadow.Half = new Vector2(b.extents.x, b.extents.z);
        }

        public void SetTint(Color tint) { if (tint != Tint) Fit(_def, tint); }

        /// <summary>What it is was made again (see ObjectSystem.Refit): it goes on along its route as that. False when it is something else.</summary>
        public bool Refit(AssetDef was, AssetDef now)
        {
            if (_def != was) return false;
            var props = new MaterialPropertyBlock();
            GetComponent<MeshRenderer>().GetPropertyBlock(props);
            Fit(now, props.GetColor("_Tint"));
            if (TryGetComponent(out BoxCollider box))
            {
                box.center = now.Bounds.center;
                box.size = Vector3.Max(now.Bounds.size, Vector3.one * 0.1f);
            }
            if (TryGetComponent(out Gunner gunner)) gunner.Refit(now, _parts);
            return true;
        }

        void Update()
        {
            float dt = Time.deltaTime;
            // traffic stops for what is in front of it: the car ahead, the user, a pedestrian. Flyers do not.
            float want = _speed;
            if (!_flies && _speed > 0.5f && Time.frameCount % 4 == (GetInstanceID() & 3)) _blocked = Blocked();
            if (_blocked) want = 0f;
            _now = Mathf.MoveTowards(_now, want, (want < _now ? Braking : 3f) * dt);
            _distance += _now * dt;
            Place(1f - Mathf.Exp(-dt * 6f), dt);
        }
        bool _blocked;

        /// <summary>It travels in another world, and this only shows it, going at that pace. Where it is is for whoever says so.</summary>
        public void Follow(float pace)
        {
            enabled = false;
            if (_parts == null) return;
            _parts.Speed = pace;
            _parts.Throttle = Mathf.Clamp01(0.3f + pace / 30f);
        }

        float _stands = float.NaN;      // the height of the ground, or the deck, it is on

        bool Blocked()
        {
            Vector3 forward = transform.forward;
            Vector3 probe = transform.position + forward * (4f + _now * 0.4f) + Vector3.up;
            int n = Physics.OverlapSphereNonAlloc(probe, 2f, Ahead, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = Ahead[i];
                if (c.transform.IsChildOf(transform) || Apart(c.transform.position)) continue;
                if (c.GetComponentInParent<Mover>() != null || c.GetComponentInParent<Creature>() != null || c.GetComponentInParent<Rig>() != null || c is CharacterController) return true;
            }
            // the user on foot, or what they ride, standing in the road
            return UserAhead(forward);
        }

        /// <summary>The user on foot, or all of what they ride, in this one's way and too near to leave stopping any later.</summary>
        bool UserAhead(Vector3 forward)
        {
            Vehicle ride = _world.Vehicle;
            bool rides = ride != null && ride.Riding && ride.Def != null;
            if (!rides && !_world.Player.Here) return false;        // (what they rode stands there without them)
            Vector3 at = _world.Player.Eyes, right = transform.right;
            float along = 0.4f, across = 0.4f, closing = _now;
            if (rides)
            {
                Bounds b = ride.Def.Bounds;
                Transform body = ride.Body;
                at = body.TransformPoint(b.center);
                Vector3 half = Vector3.Scale(b.extents, body.lossyScale);
                along = Mathf.Abs(Vector3.Dot(body.forward, forward)) * half.z + Mathf.Abs(Vector3.Dot(body.right, forward)) * half.x;
                across = Mathf.Abs(Vector3.Dot(body.forward, right)) * half.z + Mathf.Abs(Vector3.Dot(body.right, right)) * half.x;
                closing -= ride.Speed * Vector3.Dot(ride.transform.forward, forward);     // going the same way, it need only keep behind
            }
            if (Apart(at)) return false;
            Vector3 to = at - transform.TransformPoint(new Vector3(_middle.x / transform.localScale.x, 0f, _middle.z / transform.localScale.z));
            if (Mathf.Abs(to.y) > 5f || Mathf.Abs(Vector3.Dot(to, right)) > across + _half.x + 0.3f) return false;
            float gap = Vector3.Dot(to, forward) - along - _half.z;
            closing = Mathf.Max(0f, closing);
            // (already well inside one another: it drives on out, rather than stay there)
            return gap > -1.5f && gap < 2f + closing * 0.15f + closing * closing / (2f * Braking);
        }

        /// <summary>On a bridge over this one, or under the one it is on.</summary>
        bool Apart(Vector3 other) => _world.Roads != null && _world.Roads.HasDecks && _world.Roads.Between(other, transform.position);

        const float Braking = 8f;

        void Place(float turn, float dt)
        {
            Vector3 p = _route.At(_distance, out Vector3 heading);
            if (!_route.Laid)
            {
                float ground = _world.Terrain.HeightAt(p.x, p.z);
                if (!_flies && !float.IsNaN(_stands)) ground = _world.Footing(new Vector3(p.x, _stands, p.z), ground, World.Step + _now * dt);
                _stands = ground;
                p.y += ground;
            }
            transform.position = p;
            if (heading.sqrMagnitude > 0.0001f && (_route.Loop || _distance < _route.Length))
            {
                Quaternion look = Quaternion.LookRotation(_flies || _route.Laid ? heading : new Vector3(heading.x, 0f, heading.z));
                float yaw = look.eulerAngles.y;
                float rate = dt > 0f ? Mathf.DeltaAngle(_lastYaw, yaw) / dt : 0f;
                _lastYaw = yaw;
                // what flies banks into its turns; what drives leans out of them a little
                float roll = _flies ? Mathf.Clamp(-rate * 0.6f, -50f, 50f) : Mathf.Clamp(rate * 0.03f, -3f, 3f);
                _roll = Mathf.Lerp(_roll, roll, 1f - Mathf.Exp(-dt * 3f));
                transform.rotation = Quaternion.Slerp(transform.rotation, look * Quaternion.Euler(0f, 0f, _roll), turn);
                if (_parts != null) { _parts.Steer = Mathf.Clamp(rate / 40f, -1f, 1f); }
            }
            if (_parts != null) { _parts.Speed = _now; _parts.Throttle = Mathf.Clamp01(0.3f + _now / 30f); }
        }
    }
}
