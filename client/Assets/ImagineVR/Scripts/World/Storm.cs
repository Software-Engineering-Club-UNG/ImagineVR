using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Lightning and thunder. A flash is one soft swell of light, never a flicker and never more
    /// often than every few seconds, for eyes that cannot take strobing and for comfort in a
    /// headset. The thunder follows by distance. A strike raises the event `lightning` about what
    /// it hit: a tall thing, one that was named, or bare ground far off.
    /// </summary>
    public sealed class Storm
    {
        public const float MinGap = 4f;
        const float Rise = 0.15f, Fall = 0.8f, BoltFor = 0.2f, SoundSpeed = 343f;
        const int Points = 12;

        struct Thunder { public float At, Volume, Pitch; public Vector3 From; public bool Due; }

        readonly World _world;
        readonly Thunder[] _thunder = new Thunder[4];
        readonly Vector3[] _path = new Vector3[Points];
        LineRenderer _bolt;
        float _rate, _next, _last = -100f, _peak;
        bool _waiting, _named;
        Rules.Subject _subject;

        /// <summary>0: no storm. 1: a strike every few seconds.</summary>
        public float Rate => _rate;
        /// <summary>How brightly the sky is lit by a strike right now, 0..1.</summary>
        public float Flash { get; private set; }
        public int Strikes { get; private set; }

        public Storm(World world) { _world = world; }

        public void Set(float rate)
        {
            rate = Mathf.Clamp01(rate);
            if (rate > 0f && _rate <= 0f) _next = Time.time + Random.Range(2f, 4f);
            _rate = rate;
        }

        public void Stop()
        {
            _rate = 0f;
            _waiting = false;
            for (int i = 0; i < _thunder.Length; i++) _thunder[i].Due = false;
        }

        /// <summary>A strike on something, or (with nothing) wherever the storm pleases. Too soon after the last, it waits its turn.</summary>
        public void Strike(Rules.Subject? on)
        {
            if (Time.time - _last < MinGap)
            {
                if (_waiting && _named && on == null) return;
                _waiting = true;
                _named = on != null;
                _subject = on ?? default;
                return;
            }
            Hit(on);
        }

        public void Tick(float dt)
        {
            float now = Time.time;
            if (_waiting && now - _last >= MinGap)
            {
                _waiting = false;
                Hit(_named ? _subject : (Rules.Subject?)null);
            }
            else if (_rate > 0f && now >= _next) Strike(null);

            float since = now - _last;
            float shape = since < Rise ? since / Rise : Mathf.Clamp01(1f - (since - Rise) / Fall);
            Flash = _peak * shape * shape * (3f - 2f * shape);
            if (_bolt != null && _bolt.enabled && since > BoltFor) _bolt.enabled = false;

            for (int i = 0; i < _thunder.Length; i++)
            {
                if (!_thunder[i].Due || now < _thunder[i].At) continue;
                _thunder[i].Due = false;
                Sfx.Play("thunder", _thunder[i].From, _thunder[i].Volume, _thunder[i].Pitch);
            }
        }

        void Hit(Rules.Subject? on)
        {
            _last = Time.time;
            _next = _last + Mathf.Max(MinGap, Mathf.Lerp(30f, 7f, _rate) * Random.Range(0.7f, 1.3f));
            Strikes++;
            Vector3 head = _world.Head != null ? _world.Head.position : Vector3.zero;
            Rules.Subject subject;
            Vector3 top;
            if (on != null) { subject = on.Value; top = TopOf(subject); }
            else if (Random.value > 0.5f || !Tallest(head, out subject, out top))
            {
                float angle = Random.Range(0f, Mathf.PI * 2f), far = Random.Range(60f, 600f);
                top = head + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * far;
                top.y = _world.Terrain.HeightAt(top.x, top.z);
                subject = new Rules.Subject { Position = top };
            }
            Vector3 to = top - head;
            float distance = to.magnitude;
            bool indoors = _world.Structures.Active && _world.Structures.Contains(head);
            _peak = Mathf.Lerp(0.6f, 0.25f, distance / 500f) * (indoors ? 0.3f : 1f);

            for (int i = 0; i < _thunder.Length; i++)
            {
                if (_thunder[i].Due) continue;
                _thunder[i] = new Thunder
                {
                    Due = true, At = _last + Mathf.Min(distance / SoundSpeed, 5f),
                    // sounds fade out within forty metres: far thunder is played near, and quieter and lower
                    From = head + Vector3.ClampMagnitude(to, 10f),
                    Volume = Mathf.Lerp(1f, 0.4f, distance / 500f) * (indoors ? 0.6f : 1f),
                    Pitch = Mathf.Lerp(1.1f, 0.7f, distance / 500f),
                };
                break;
            }
            // a strike within the fog and the far plane is seen; beyond it, only the sky lights
            if (distance < 250f) Draw(top);
            if (distance < 80f) Rules.Burst("sparks", top);
            SessionLog.Write("lightning", "asset", subject.Asset, "group", subject.Group, "at", top, "metres_from_user", (int)distance);
            _world.Rules.Fire("lightning", subject);
        }

        void Draw(Vector3 foot)
        {
            if (_bolt == null)
            {
                var go = new GameObject("Lightning");
                go.transform.SetParent(_world.transform, false);
                _bolt = go.AddComponent<LineRenderer>();
                _bolt.useWorldSpace = true;
                _bolt.sharedMaterial = new Material(Shader.Find("ImagineVR/Unlit")) { name = "Lightning" };
                _bolt.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _bolt.receiveShadows = false;
                _bolt.startColor = _bolt.endColor = new Color(0.85f, 0.88f, 1f);
                _bolt.positionCount = Points;
            }
            for (int i = 0; i < Points; i++)
            {
                float t = i / (Points - 1f);
                float wander = 4f * Mathf.Sin(t * Mathf.PI);
                _path[i] = foot + new Vector3(Random.Range(-wander, wander), t * 60f, Random.Range(-wander, wander));
            }
            _bolt.SetPositions(_path);
            _bolt.startWidth = 0.12f;
            _bolt.endWidth = 0.4f;
            _bolt.enabled = true;
        }

        Vector3 TopOf(in Rules.Subject s)
        {
            if (s.Creature != null) return s.Creature.transform.position + Vector3.up * s.Creature.Height;
            if (s.Object != null)
            {
                Collider c = s.Object.GetComponentInChildren<Collider>();
                return c != null ? new Vector3(c.bounds.center.x, c.bounds.max.y, c.bounds.center.z) : s.Object.transform.position;
            }
            Group g = s.Group != null ? _world.Objects.Get(s.Group) : null;
            if (g == null) return s.Position;
            Vector3 best = s.Position;
            float nearest = float.MaxValue;
            foreach (Placement p in g.Items)
            {
                float d = new Vector2(p.Position.x - s.Position.x, p.Position.z - s.Position.z).sqrMagnitude;
                if (d >= nearest) continue;
                nearest = d;
                best = TopOf(p);
            }
            return best;
        }

        Vector3 TopOf(in Placement p)
        {
            float ground = p.Grounded ? _world.Terrain.HeightAt(p.Position.x, p.Position.z) : 0f;
            float height = p.Mesh != null ? p.Mesh.bounds.max.y * p.Scale.y : 0f;
            return new Vector3(p.Position.x, ground + p.Position.y + height, p.Position.z);
        }

        /// <summary>The thing that stands highest over its surroundings, not right by the user: what a storm picks on.</summary>
        bool Tallest(Vector3 head, out Rules.Subject subject, out Vector3 top)
        {
            subject = default;
            top = default;
            float best = 3f;    // nothing lower than this draws lightning
            foreach (Group g in _world.Objects.Groups)
            {
                if (g.Removing || g.Id.StartsWith(World.Cover, System.StringComparison.Ordinal)) continue;
                foreach (Placement p in g.Items)
                {
                    // standing on the ground: not a bird, a cloud or a planet
                    if (!p.Grounded || p.Position.y > 1f || p.Mesh == null) continue;
                    float height = p.Mesh.bounds.max.y * p.Scale.y;
                    if (height <= best) continue;
                    Vector3 at = TopOf(p);
                    float away = new Vector2(at.x - head.x, at.z - head.z).magnitude;
                    if (away < 12f || away > 150f) continue;
                    best = height;
                    top = at;
                    subject = new Rules.Subject { Asset = g.Asset, Group = g.Id, Position = at };
                }
            }
            return subject.Group != null;
        }
    }
}
