using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What makes a living thing seem alive: keeping company with its own kind (see Flocking), looking
    /// up when the user comes close, running from a bang, coming to see something festive, sitting
    /// down, and the small movements of its body. Only creatures with ordinary behaviours (`wander`,
    /// `flee`, `still`) react; one that attacks, shoots, guards, follows, patrols, fights for a team
    /// or has risen from the ground is left to what it was told to do.
    /// </summary>
    public sealed partial class Creature
    {
        // ---- what there is to hear, told by Sfx as it plays

        struct Noise { public Vector3 At; public float Range, When; }
        static readonly Noise[] Bangs = new Noise[4];
        static int _bangs, _treats;
        static Noise _treat;

        /// <summary>A sound was made somewhere: a bang scatters those near it, something festive draws them.</summary>
        public static void Heard(string name, Vector3 at)
        {
            float range;
            switch (name)
            {
                case "boom": range = 24f; break;
                case "gunshot": range = 16f; break;
                case "zap": case "laser": case "crash": case "screech": range = 10f; break;
                case "confetti": case "fanfare": case "applause": case "bell": case "magic": case "whistle":
                    _treat = new Noise { At = at, Range = 16f, When = Time.time };
                    _treats++;
                    return;
                default: return;
            }
            Bangs[_bangs++ % Bangs.Length] = new Noise { At = at, Range = range, When = Time.time };
        }

        // ---- the state of mind

        static readonly Flocking.Mate[] Mates = new Flocking.Mate[Flocking.Most];
        static readonly int FlexId = Shader.PropertyToID("_Flex");

        float _thinkAt, _scaredUntil, _hopFrom = -10f, _gatherUntil, _lookUntil, _moodUntil;
        int _heardBangs, _heardTreats, _mateCount;
        bool _userNear;
        Vector3 _scaredFrom, _gatherAt;
        Vector3 _drift;                 // how it is moving, for its fellows to fall in with
        Vector3 _social;                // what its fellows ask of it
        Vector3 _herdAt;                // the middle of where it and its fellows belong

        enum Mood { Stand, Sit, Graze }
        Mood _mood;
        float _sit, _graze, _lean, _yaw, _beat, _tempo = 1f, _wing, _wave;

        bool Flies => _def.Airborne;
        bool Swims => _def.Airborne && _def.Category == "sea";
        /// <summary>Animals keep company, and so do the small living things of the air and water. People go their own way.</summary>
        bool Social => _def.Category == "animals" || _def.Airborne && (_def.Category == "sky" || _def.Category == "sea" || _def.Category == "spooky");
        bool Ordinary => !_rises && Side.Length == 0 && (_role == "wander" || _role == "flee" || _role == "still");

        /// <summary>Once, when it is made: its own pace of life, and which parts of it can flex.</summary>
        void Quicken(Bounds b)
        {
            _tempo = Random.Range(0.85f, 1.18f);
            _beat = Random.value * 6.2831f;
            _thinkAt = Time.time + Random.Range(0f, 0.3f);
            _stride *= Random.Range(0.9f, 1.12f);
            Wings(b);
        }

        void Wings(Bounds b)
        {
            _wing = _wave = 0f;
            float wide = b.extents.x, long_ = b.extents.z;
            // wings: something small in the air that is wider than it is long (an airliner is neither)
            if (_def.Airborne && _def.Category != "space" && _def.Category != "vehicles" && wide > long_ * 1.3f && (wide < 1f || _def.Category == "animals"))
                _wing = 0.45f / Mathf.Max(wide, 0.05f);
            // a tail to swing: long things that swim, and long low animals with no legs to walk on
            else if (long_ > wide * 1.3f && (Swims || _def.Category == "animals" && _legs <= 0f && !_def.Airborne))
                _wave = 3f / Mathf.Max(long_ * 2f, 0.1f);
        }

        /// <summary>A fresh start: nothing on its mind, and nothing heard before now matters.</summary>
        void Settle()
        {
            _heardBangs = _bangs;
            _heardTreats = _treats;
            _scaredUntil = _gatherUntil = _lookUntil = 0f;
            _drift = _social = Vector3.zero;
            _mateCount = 0;
            _herdAt = _centre;
            _mood = Mood.Stand;
            _sit = _graze = _lean = 0f;
            _userNear = false;
            _yaw = transform.eulerAngles.y;
        }

        /// <summary>Something frightened it: it runs from there for a while, with a start.</summary>
        void Scare(Vector3 from, float seconds)
        {
            if (Time.time >= _scaredUntil + 0.5f) _hopFrom = Time.time;      // one start, not one each time it is renewed
            _scaredFrom = from;
            _scaredUntil = Mathf.Max(_scaredUntil, Time.time + seconds);
            _gatherUntil = _lookUntil = 0f;
            _mood = Mood.Stand;
        }

        /// <summary>Looks about it a few times a second, each creature in its own time.</summary>
        void Think(Vector3 p, Vector3 user)
        {
            _thinkAt = Time.time + Random.Range(0.2f, 0.3f);
            user.y = 0f;
            if (!Ordinary)
            {
                _scaredUntil = _gatherUntil = _lookUntil = 0f;
                _heardBangs = _bangs; _heardTreats = _treats;
                _mateCount = 0; _social = Vector3.zero;
                return;
            }

            for (int i = Mathf.Max(_heardBangs, _bangs - Bangs.Length); i < _bangs; i++)
            {
                Noise n = Bangs[i % Bangs.Length];
                Vector3 to = n.At - p; to.y = 0f;
                if (Time.time - n.When < 1f && to.magnitude < n.Range) Scare(n.At, Random.Range(2.5f, 4.5f));
            }
            _heardBangs = _bangs;
            if (_heardTreats != _treats)
            {
                _heardTreats = _treats;
                Vector3 to = _treat.At - p; to.y = 0f;
                if (!Flies && !_still && Time.time >= _scaredUntil && Time.time - _treat.When < 1f && to.magnitude < _treat.Range)
                {
                    _gatherAt = new Vector3(_treat.At.x, 0f, _treat.At.z);
                    _gatherUntil = Time.time + Random.Range(5f, 9f);
                    _mood = Mood.Stand;
                }
            }

            // looks up when the user comes close (a timid one from further off), and now and then after
            if (_world.Player.Here)
            {
                float d = (user - p).magnitude;
                bool near = d < (_mode == Mode.Flee ? 12f : 5f) + _radius;
                if (near && (!_userNear || Random.value < 0.04f)) _lookUntil = Time.time + Random.Range(2f, 5f);
                if (!near) _lookUntil = 0f;
                _userNear = near;
            }

            Company(p, user);
        }

        /// <summary>Its own kind nearby: where they are, which way they go, and whether they have taken fright.</summary>
        void Company(Vector3 p, Vector3 user)
        {
            _mateCount = 0;
            _social = Vector3.zero;
            _herdAt = _centre;
            if (!Social && !Flies) return;
            var rules = new Flocking
            {
                Range = Flies ? 14f + _radius * 4f : 10f + _radius * 4f,
                Spacing = Flies ? _radius * 2f + 1f : _radius * 2f + 0.5f,
                Comfort = Flies ? _radius * 2f + 1.5f : _radius * 3f + 2f,
                Separate = _speed * (Flies ? 1.6f : 1.2f),
                Align = Flies ? 0.6f : 0.25f,
                Cohere = _speed * (Flies ? 0.35f : 0.3f),
            };
            int n = 0, kin = 1;
            Vector3 homes = _centre;
            if (Social) for (int i = 0; i < All.Count; i++)
            {
                Creature other = All[i];
                if (other == null || other == this || other._def != _def || !other.Up || !other.Ordinary) continue;
                Vector3 to = other.transform.position - p; to.y = 0f;
                if (to.sqrMagnitude > rules.Range * rules.Range) continue;
                n = Flocking.Keep(Mates, n, to, other._drift);
                homes += other._centre;
                kin++;
                // fright is catching: it runs for as long as the other will, and no longer, so it dies away
                if (other._scaredUntil > _scaredUntil && other._scaredUntil > Time.time + 0.2f)
                {
                    if (Time.time >= _scaredUntil) _hopFrom = Time.time + Random.Range(0f, 0.15f);
                    _scaredUntil = other._scaredUntil;
                    _scaredFrom = other._scaredFrom;
                    _gatherUntil = 0f;
                    _mood = Mood.Stand;
                }
            }
            _mateCount = n;
            _herdAt = homes / kin;
            _social = rules.Pull(_drift, Mates, n);
            // nothing low crowds the user
            if (!Flies || _lift < 2.5f)
            {
                Vector3 away = p - user;
                float room = World.SafeRadius + _radius + 0.5f, d = away.magnitude;
                if (d < room && d > 0.01f) _social += away / d * (_speed * (1f - d / room) * 2f);
            }
        }

        /// <summary>
        /// Where an ordinary creature would rather go than on its own stroll: away from a fright, to
        /// see something, or with its fellows. False when it has nothing of the sort on its mind.
        /// </summary>
        bool Live(Vector3 p, Vector3 user, float dt, ref Vector3 heading, ref float pace)
        {
            if (!Ordinary || _still) return false;
            if (Time.time < _scaredUntil)
            {
                Vector3 away = p - _scaredFrom; away.y = 0f;
                away = away.sqrMagnitude > 0.01f ? away.normalized : transform.forward;
                Vector3 run = away * (_speed * 2.4f) + _social * 0.5f;
                _goal = p;
                _pause = 0.5f;
                Go(run, _speed * 6f, dt, ref heading, ref pace);
                return true;
            }
            if (Flies) { Soar(p, dt, ref heading, ref pace); return true; }
            if (Time.time < _gatherUntil)
            {
                // stands in a ring round it, facing in
                Vector3 from = p - _gatherAt; from.y = 0f;
                Vector3 spot = _gatherAt + (from.sqrMagnitude > 0.01f ? from.normalized : transform.right) * (1.8f + _radius * 2f);
                Vector3 mine = spot - new Vector3(user.x, 0f, user.z);
                float room = World.SafeRadius + _radius;
                if (mine.magnitude < room) spot += (mine.sqrMagnitude > 0.01f ? mine.normalized : Vector3.forward) * (room - mine.magnitude);
                Vector3 to = spot - p;
                _goal = p;
                _pause = 0.5f;
                if (to.magnitude > 0.5f) Go(to.normalized * _speed + _social * 0.3f, _speed * 3f, dt, ref heading, ref pace);
                else { _drift = Vector3.zero; heading = _gatherAt - p; }
                return true;
            }
            if (_mateCount == 0) return false;

            // a herd: each strolls as ever, about ground they share, bent by where the others are
            Vector3 stroll = Vector3.zero;
            float step = 0f;
            Roam(p, user, _herdAt, 7f, dt, ref stroll, ref step);
            Vector3 want = (step > 0f ? stroll.normalized * step : Vector3.zero) + _social;
            float fast = want.magnitude, least = _speed * (_drift.sqrMagnitude > 0.001f ? 0.15f : 0.3f);
            if (fast < least || _sit > 0.1f && fast < _speed * 0.6f) { _drift = Vector3.zero; return true; }
            if (fast > _speed) want *= _speed / fast;
            _mood = Mood.Stand;
            Go(want, _speed * 2f, dt, ref heading, ref pace);
            return true;
        }

        /// <summary>Birds and fish never stand still: they drift with their fellows and turn back before they stray.</summary>
        void Soar(Vector3 p, float dt, ref Vector3 heading, ref float pace)
        {
            float cruise = _speed * (Swims ? 1.2f : 1.8f) * _tempo;
            Vector3 v = _drift.sqrMagnitude > 0.01f ? _drift : transform.forward * cruise;
            float turn = (Mathf.PerlinNoise(_phase, Time.time * 0.15f) - 0.5f) * 90f;
            Vector3 want = Quaternion.Euler(0f, turn, 0f) * v + _social;
            Vector3 back = _herdAt - p; back.y = 0f;
            float stray = back.magnitude - 9f;
            if (stray > 0f) want += back.normalized * (cruise * Mathf.Min(stray * 0.25f, 2f));
            float fast = want.magnitude;
            want = fast > 0.01f ? want / fast * Mathf.Clamp(fast, cruise * 0.7f, cruise * 1.4f) : transform.forward * cruise;
            Go(want, cruise * 1.5f, dt, ref heading, ref pace);
        }

        /// <summary>Turns its movement towards what it wants, no faster than it can.</summary>
        void Go(Vector3 want, float urgency, float dt, ref Vector3 heading, ref float pace)
        {
            want.y = 0f;
            _drift = Vector3.MoveTowards(_drift, want, urgency * dt);
            pace = _drift.magnitude;
            if (pace > 0.001f) heading = _drift;
        }

        /// <summary>Stand a while, then pick somewhere new near `centre`.</summary>
        void Roam(Vector3 p, Vector3 user, Vector3 centre, float reach, float dt, ref Vector3 heading, ref float pace)
        {
            Vector3 toGoal = _goal - p;
            if (toGoal.magnitude < 0.3f)
            {
                _pause -= dt;
                if (_pause > 0f) return;
                Vector2 r = Random.insideUnitCircle * reach;
                Vector3 next = centre + new Vector3(r.x, 0f, r.y);
                Vector3 fromUser = next - new Vector3(user.x, 0f, user.z);
                if (fromUser.magnitude > World.SafeRadius + _radius && next.magnitude < World.Radius - 6f) _goal = next;
                _pause = Random.Range(1f, 5f);
            }
            else
            {
                heading = toGoal;
                pace = _speed * 0.7f;
            }
        }

        /// <summary>With nowhere to go: it looks at the user if they are close, and now and then sits or grazes.</summary>
        void Idle(bool met, Vector3 toUser, ref Vector3 heading)
        {
            if (!Ordinary || Flies) { _mood = Mood.Stand; return; }
            if (Time.time < _scaredUntil || Time.time < _gatherUntil) return;
            if (Time.time >= _moodUntil)
            {
                float roll = Random.value;
                bool animal = _def.Category == "animals";
                _mood = _legs <= 0f ? Mood.Stand : roll < 0.18f ? Mood.Sit : roll < (animal ? 0.55f : 0.18f) ? Mood.Graze : Mood.Stand;
                float held = Random.Range(3f, 8f);
                _moodUntil = Time.time + held;
                if (_mood != Mood.Stand) _pause = Mathf.Max(_pause, held);      // stays put for it
            }
            if (met && Time.time < _lookUntil)
            {
                heading = toUser;
                if (_mood == Mood.Graze) _mood = Mood.Stand;
            }
        }

        /// <summary>
        /// The body itself, over the walk: a rise on each step, breathing, a lean into turns, a nod to
        /// graze, wings and tails. Everyone has their own tempo, so a crowd never moves as one.
        /// </summary>
        void Animate(float pace, float dt)
        {
            float speeding = Mathf.Clamp01(pace / Mathf.Max(_speed, 0.1f));
            _pace = Mathf.MoveTowards(_pace, pace > 0f ? 1f : 0f, dt * 4f);
            // legs step in time with the ground covered, so feet do not slide
            if (_stride > 0f) _gait += dt * Mathf.PI * pace / (2f * _stride * _size);
            else _gait += dt * _speed * 5f * _tempo;
            _sit = Mathf.MoveTowards(_sit, pace <= 0f && _mood == Mood.Sit ? 1f : 0f, dt * (pace > 0f ? 4f : 1.5f));
            _graze = Mathf.MoveTowards(_graze, pace <= 0f && _mood == Mood.Graze ? 1f : 0f, dt * 2f);

            float yaw = transform.eulerAngles.y;
            float turning = dt > 0f ? Mathf.DeltaAngle(_yaw, yaw) / dt : 0f;
            _yaw = yaw;
            float bank = Flies ? 0.25f : 0.07f, most = Flies ? 30f : 9f;
            _lean = Mathf.Lerp(_lean, Mathf.Clamp(-turning * bank * speeding, -most, most), 1f - Mathf.Exp(-dt * 6f));

            float step = _gait + _phase, moving = Mathf.Lerp(0.25f, 1f, _pace);
            float since = Time.time - _hopFrom;
            float hop = since > 0f && since < 0.35f ? Mathf.Sin(since / 0.35f * Mathf.PI) * 0.16f * _size : 0f;
            float bob = Flies ? Mathf.Sin(_t * 1.7f * _tempo + _phase) * 0.12f * _size : Mathf.Abs(Mathf.Cos(step)) * 0.035f * _pace * _size;
            float rock = Flies ? 0f : Mathf.Sin(step) * (_rises ? 5f : 2.5f) * moving;
            float nod = _graze * (9f + 3f * Mathf.Sin(_t * 4f * _tempo + _phase));
            _visual.localPosition = Vector3.up * (bob + hop);
            _visual.localRotation = Quaternion.Euler((_rises ? 8f : 2f) + Mathf.Sin(_t * 1.3f * _tempo + _phase) * 3f * moving + nod, 0f, rock + _lean);
            bool breathes = _def.Category == "people" || _def.Category == "animals";
            float breath = breathes ? Mathf.Sin(_t * 2.2f * _tempo + _phase) * 0.014f * (1f - _pace * 0.7f) : 0f;
            _visual.localScale = new Vector3(_size * (1f - breath * 0.4f), _size * (1f + breath), _size);

            // wings beat faster when small and when hurrying, with a glide now and then
            if (_wing > 0f) _beat += dt * _tempo * (7f + 4f * speeding) / Mathf.Sqrt(Mathf.Max(_size * _def.Bounds.size.x, 0.25f));
            else if (_wave > 0f) _beat += dt * _tempo * (2.5f + pace * 3f);
            Stride(step, _pace * (pace > _speed * 1.5f ? 1.5f : 1f));
            _world.Ambience.Sound.CreatureStep(this, step, _pace);
        }

        /// <summary>The bending the shader does: wing beat, tail wave, and legs folded to sit. See the Lit shader.</summary>
        Vector4 Flex()
        {
            float glide = _wing > 0f && Time.time >= _scaredUntil ? Mathf.Clamp01(Mathf.PerlinNoise(_phase, Time.time * 0.5f) * 3f - 0.6f) : 1f;
            return new Vector4(_beat, _wing * glide, _wave, _sit * (_fourLegs > 0f ? 0.65f : 0.35f));
        }
    }
}
