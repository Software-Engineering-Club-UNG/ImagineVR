using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A fixed number of places to play from. When all are busy a new sound takes the place of the
    /// one with the least left to say, if it is louder than that; and only so many may start at
    /// once, so a falling tower is a clatter and not a hundred sounds. Nothing is allocated to play.
    /// </summary>
    public sealed class Voices
    {
        readonly AudioSource[] _sources;
        readonly float[] _ends, _lengths, _loud;
        readonly float _perSecond, _burst;
        float _tokens, _last;

        public int Size => _sources.Length;

        public Voices(Transform parent, string name, int size, float perSecond, float burst, float range)
        {
            _sources = new AudioSource[size];
            _ends = new float[size];
            _lengths = new float[size];
            _loud = new float[size];
            _perSecond = perSecond;
            _tokens = _burst = burst;
            for (int i = 0; i < size; i++) _sources[i] = Source(parent, name + i, range);
        }

        public static AudioSource Source(Transform parent, string name, float range)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            AudioSource src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = 1f;
            src.maxDistance = range;
            src.dopplerLevel = 0f;
            return src;
        }

        public int Busy(float now)
        {
            int n = 0;
            for (int i = 0; i < _ends.Length; i++) if (_ends[i] > now) n++;
            return n;
        }

        public bool Play(AudioClip clip, Vector3 at, float volume, float pitch, float now)
        {
            if (clip == null) return false;
            _tokens = Mathf.Min(_burst, _tokens + Mathf.Max(0f, now - _last) * _perSecond);
            _last = now;
            if (_tokens < 1f) return false;
            int best = -1;
            float least = volume;
            for (int i = 0; i < _sources.Length; i++)
            {
                if (_ends[i] <= now) { best = i; break; }
                float left = _loud[i] * (_ends[i] - now) / _lengths[i];
                if (left < least) { least = left; best = i; }
            }
            if (best < 0) return false;
            _tokens -= 1f;
            AudioSource src = _sources[best];
            src.transform.position = at;
            src.clip = clip;
            src.volume = Mathf.Clamp01(volume);
            src.pitch = Mathf.Clamp(pitch, 0.4f, 2.5f);
            _lengths[best] = Mathf.Max(clip.length / src.pitch, 0.01f);
            _ends[best] = now + _lengths[best];
            _loud[best] = volume;
            src.Play();
            return true;
        }
    }

    /// <summary>
    /// The world heard as what it is made of: knocks, scrapes, rolls, footsteps, and the sound of
    /// the place around them (see Acoustics). The clips are made once, on a worker thread.
    /// </summary>
    public sealed class Soundscape
    {
        static AudioClip[] _clips;          // made once however many worlds there are
        static System.Threading.Tasks.Task<float[][]> _job;
        static float[][] _data;
        static int _made;

        public const int ImpactVoices = 8, StepVoices = 4, Walkers = 3;
        const float Hearing = 12f;          // how near a creature's feet must be to be heard

        struct Rubbed
        {
            public Prop Prop;
            public float Seen, Speed, Mass;
            public AudioSource Source;
        }

        struct Walker
        {
            public Creature Creature;
            public float Seen, Distance;
            public int Beat;
        }

        readonly World _world;
        readonly Voices _impacts, _steps;
        readonly Rubbed[] _rubs = new Rubbed[2];
        readonly Walker[] _walkers = new Walker[Walkers];
        readonly long[] _pairs = new long[8];
        readonly float[] _pairAt = new float[8];
        int _pairNext;

        public Acoustics Acoustics { get; }
        public static bool Ready => _clips != null && _made >= Clatter.Count;
        public Voices Impacts => _impacts;

        public Soundscape(World world)
        {
            _world = world;
            var root = new GameObject("Soundscape").transform;
            root.SetParent(world.transform, false);
            _impacts = new Voices(root, "Impact", ImpactVoices, 25f, 4f, 40f);
            _steps = new Voices(root, "Step", StepVoices, 12f, 3f, 20f);
            for (int i = 0; i < _rubs.Length; i++)
            {
                AudioSource src = Voices.Source(root, "Rub" + i, 30f);
                src.loop = true;
                src.volume = 0f;
                _rubs[i].Source = src;
            }
            Acoustics = new Acoustics(world, root);
            if (_clips == null) _job = System.Threading.Tasks.Task.Run(Clatter.RenderAll);
            if (_clips == null) _clips = new AudioClip[Clatter.Count];
        }

        /// <summary>Turns rendered samples into clips, a few a frame.</summary>
        static void Prepare(int most)
        {
            if (_made >= Clatter.Count) return;
            if (_data == null)
            {
                if (_job == null || !_job.IsCompleted) return;
                if (_job.IsFaulted) { Debug.LogError("ImagineVR: sound synthesis failed: " + _job.Exception); _job = null; return; }
                _data = _job.Result;
                _job = null;
            }
            for (; most > 0 && _made < Clatter.Count; most--, _made++)
            {
                float[] samples = _data[_made];
                var clip = AudioClip.Create("Clatter" + _made, samples.Length, 1, Clatter.Rate, false);
                clip.SetData(samples, 0);
                _clips[_made] = clip;
                _data[_made] = null;
            }
        }

        /// <summary>Everything made at once, waiting for it: for tests.</summary>
        public static void PrepareNow()
        {
            _job?.Wait();
            Prepare(Clatter.Count);
        }

        public static AudioClip Clip(int index) => _clips != null ? _clips[index] : null;

        public void Tick(float dt)
        {
            Prepare(2);
            float now = Time.time;
            for (int i = 0; i < _rubs.Length; i++)
            {
                AudioSource src = _rubs[i].Source;
                Prop p = _rubs[i].Prop;
                bool on = p != null && !p.Held && now - _rubs[i].Seen < 0.1f;
                float target = on ? Mathf.Clamp01((_rubs[i].Speed - 0.3f) / 4f) * Weight(_rubs[i].Mass) * 0.6f : 0f;
                src.volume = Mathf.MoveTowards(src.volume, target, dt * 4f);
                if (on)
                {
                    src.transform.position = p.transform.position;
                    src.pitch = Mathf.Clamp((0.75f + _rubs[i].Speed * 0.08f) * Tone(_rubs[i].Mass), 0.5f, 1.8f);
                    if (!src.isPlaying && src.clip != null) src.Play();
                }
                else if (src.volume <= 0.001f)
                {
                    if (src.isPlaying) src.Stop();
                    _rubs[i].Prop = null;
                }
            }
            Acoustics.Tick(dt);
        }

        // ---- knocks

        static float Weight(float mass) => Mathf.Clamp(Mathf.Pow(Mathf.Max(mass, 0.01f), 0.2f), 0.5f, 1.3f);
        static float Tone(float mass) => Mathf.Clamp(Mathf.Pow(Mathf.Max(mass, 0.01f), -0.12f), 0.6f, 1.5f);

        public void Hit(Prop prop, Collision collision, Vector3 at, float speed)
        {
            Collider other = collision.collider;
            Prop source = other.GetComponentInParent<Prop>();
            // two loose things both report the one knock between them
            if (source != null && Heard(prop, source, Time.time)) return;
            float mass = source != null && !source.Body.isKinematic ? Mathf.Min(prop.Body.mass, source.Body.mass) : prop.Body.mass;
            Knock(StuffSense.Of(prop), StuffSense.Of(_world, other, at), at, speed, mass, prop.Def.Pitch);
        }

        bool Heard(Prop a, Prop b, float now)
        {
            int x = a.GetInstanceID(), y = b.GetInstanceID();
            long key = ((long)Mathf.Min(x, y) << 32) ^ (uint)Mathf.Max(x, y);
            for (int i = 0; i < _pairs.Length; i++) if (_pairs[i] == key && now - _pairAt[i] < 0.08f) return true;
            _pairs[_pairNext] = key;
            _pairAt[_pairNext] = now;
            _pairNext = (_pairNext + 1) % _pairs.Length;
            return false;
        }

        public bool Knock(Stuff a, Stuff b, Vector3 at, float speed, float mass, float pitch = 1f)
        {
            float hard = Mathf.Pow(Mathf.Clamp01((speed - 0.4f) / 7f), 0.7f);
            float volume = (0.12f + 0.88f * hard) * Weight(mass);
            AudioClip clip = Clip(Clatter.Pair(a, b));
            if (clip == null)
            {
                // not made yet: the plain tap and thud, as before
                Sfx.Play(mass < 0.6f ? "tap" : "thud", at, volume * 0.8f, Tone(mass) * pitch);
                return false;
            }
            return _impacts.Play(clip, at, Mathf.Min(volume, 1f), Tone(mass) * pitch * Random.Range(0.93f, 1.07f), Time.time);
        }

        // ---- scrapes and rolls

        /// <summary>A loose thing touching something and going along it. Called every physics step while it does.</summary>
        public void Rub(Prop prop, Collision collision)
        {
            if (collision.contactCount == 0 || !Ready) return;
            ContactPoint contact = collision.GetContact(0);
            float speed = Vector3.ProjectOnPlane(collision.relativeVelocity, contact.normal).magnitude;
            bool round = prop.Def.Shape != ColliderShape.Box && prop.Body.angularVelocity.sqrMagnitude > 1f;
            if (speed < 0.35f) return;
            float now = Time.time;
            int slot = -1;
            for (int i = 0; i < _rubs.Length; i++)
                if (_rubs[i].Prop == prop) { _rubs[i].Seen = now; _rubs[i].Speed = speed; return; }
            for (int i = 0; i < _rubs.Length; i++)
                if (_rubs[i].Prop == null || now - _rubs[i].Seen > 0.1f || _rubs[i].Speed < speed * 0.6f) { slot = i; break; }
            if (slot < 0) return;
            Stuff s = StuffSense.Rubbing(StuffSense.Of(prop), StuffSense.Of(_world, collision.collider, contact.point));
            _rubs[slot].Prop = prop;
            _rubs[slot].Seen = now;
            _rubs[slot].Speed = speed;
            _rubs[slot].Mass = prop.Body.mass;
            _rubs[slot].Source.clip = Clip((round ? Clatter.RollAt : Clatter.ScrapeAt) + (int)s);
        }

        // ---- feet

        /// <summary>What is under a pair of feet standing at this height.</summary>
        public Tread Ground(Vector3 feet)
        {
            float water = _world.Terrain.WaterY;
            if (!float.IsNaN(water) && water > feet.y + 0.02f) return Tread.Water;
            Field field = _world.Play.Zones.At(feet + Vector3.up * 0.02f, feet + Vector3.up * 0.02f);
            if (field.Water && field.Surface > feet.y + 0.02f) return Tread.Water;
            if (Physics.Raycast(feet + Vector3.up * 0.3f, Vector3.down, out RaycastHit hit, 0.6f, ~0, QueryTriggerInteraction.Ignore))
            {
                SurfaceTag tag = hit.collider.GetComponentInParent<SurfaceTag>();
                if (tag != null) return StuffSense.TreadOf(tag.Name);
                if (_world.Structures.Owns(hit.collider)) return StuffSense.TreadOn(StuffSense.OfTheme(_world.Structures.Theme));
                // standing on a thing (a crate, a bridge, a stage), not on the ground itself
                if (!(hit.collider is MeshCollider) && !(hit.collider is CharacterController))
                    return StuffSense.TreadOn(StuffSense.Of(_world, hit.collider, hit.point));
            }
            if (!float.IsNaN(_world.Structures.FloorAt(feet))) return StuffSense.TreadOn(StuffSense.OfTheme(_world.Structures.Theme));
            return StuffSense.TreadOf(_world.Terrain.MaterialAt(feet.x, feet.z));
        }

        public void UserStep(Vector3 feet, float size)
        {
            Step(Ground(feet), feet, 0.45f, Mathf.Clamp(Mathf.Pow(Mathf.Max(size, 0.05f), -0.3f), 0.5f, 1.8f));
        }

        void Step(Tread tread, Vector3 at, float volume, float pitch)
        {
            AudioClip clip = Clip(Clatter.TreadAt + (int)tread);
            if (clip == null) { Sfx.Play("step", at, volume * 0.6f, pitch); return; }
            _steps.Play(clip, at, volume, pitch * Random.Range(0.9f, 1.1f), Time.time);
        }

        /// <summary>A walking creature, told each frame where it is in its stride. Only the nearest few are heard.</summary>
        public void CreatureStep(Creature c, float phase, float pace)
        {
            if (pace < 0.5f || c.Def.Airborne || _world.Head == null) return;
            Vector3 at = c.transform.position;
            float d = (at - _world.Head.position).sqrMagnitude, now = Time.time;
            if (d > Hearing * Hearing) return;
            int beat = Mathf.FloorToInt(phase / Mathf.PI), slot = -1, far = -1;
            float furthest = d;
            for (int i = 0; i < _walkers.Length; i++)
            {
                if (_walkers[i].Creature == c) { slot = i; break; }
                if (_walkers[i].Creature == null || now - _walkers[i].Seen > 0.5f) { far = i; furthest = float.MaxValue; }
                else if (_walkers[i].Distance > furthest) { far = i; furthest = _walkers[i].Distance; }
            }
            if (slot < 0)
            {
                if (far < 0) return;
                slot = far;
                _walkers[slot].Creature = c;
                _walkers[slot].Beat = beat;
            }
            _walkers[slot].Seen = now;
            _walkers[slot].Distance = d;
            if (_walkers[slot].Beat == beat) return;
            _walkers[slot].Beat = beat;
            Step(Ground(at), at, Mathf.Clamp(0.15f + c.Height * 0.15f, 0.15f, 0.7f), Mathf.Clamp(1.4f / Mathf.Sqrt(Mathf.Max(c.Height, 0.2f)), 0.55f, 1.9f));
        }
    }
}
