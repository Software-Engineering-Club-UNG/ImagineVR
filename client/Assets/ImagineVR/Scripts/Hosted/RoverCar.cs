using System;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The toy car in the Mac's world, which owns it (#289): where it stands, how it drives, falls and is carried. It goes in the world's own steps and only looks at what is
    /// there: it has no body, so it pushes nothing and nothing pushes it, and the world goes the same with it and without it.
    /// </summary>
    public sealed class RoverCar
    {
        /// <summary>Metres a second, forwards and back.</summary>
        public const float Fast = 1.2f, Slow = 0.7f;
        /// <summary>In metres: what it climbs and what it hops down; how near the wearer it is set down, and how far from them it goes; how far it may fall and drive on.</summary>
        public const float Up = 0.1f, Down = 0.2f, Away = 1.5f, Furthest = 40f, Fall = 6f;
        /// <summary>The smallest circle that it turns in has that radius; how steep it still stands, in degrees; and how near the wearer's middle it comes.</summary>
        const float Bend = 0.38f, Steep = 36f, Legs = 0.3f;
        const float Wide = RoverLooks.Track, Long = RoverLooks.Base, Middle = 0.06f, Round = 0.05f;
        /// <summary>Honks within so many seconds, and how many of them.</summary>
        const float Breath = 5f;
        const int Most = 2, Whiskers = 9;
        static readonly RaycastHit[] Hits = new RaycastHit[24];
        static readonly Collider[] Near = new Collider[24];
        static readonly float[] Ways = { 0f, 35f, -35f, 70f, -70f, 105f, -105f };

        readonly World _world;
        readonly Proxy _wearer;
        readonly RoverGround _ground;
        readonly float[] _honked = { float.NegativeInfinity, float.NegativeInfinity };
        Vector3 _wasAt, _velocity, _spin, _safe, _hold;
        Quaternion _wasTurn, _holdTurn;
        float _yaw, _speed, _steer, _age, _safeAt, _safeYaw, _top, _falling, _waves = -1f, _backs, _best, _bestAt, _detour, _bumped = -9f;
        bool _bounced, _whiskers;
        int _looked, _bumps;
        Vector3? _to;
        Grabber _hand;
        Rover.Doing _does;

        public readonly Rover.Call Is;
        public readonly RoverLooks Looks;
        /// <summary>The middle of its wheels where they stand, and how it stands.</summary>
        public Vector3 At { get; private set; }
        public Quaternion Turn { get; private set; }
        public float Speed => _speed;
        public bool Held => _hand != null;
        public bool Flies { get; private set; }
        /// <summary>What the keys say: forwards and back, and to the right, from -1 to 1.</summary>
        public float Gas, Steer;
        /// <summary>Where it goes by itself, if it does; and that it could not get there.</summary>
        public Vector3? Goal => _to;
        public bool Lost { get; private set; }
        /// <summary>Something stops it just now that is not the wearer's hand.</summary>
        public bool Stopped => _age - _bumped < 0.6f;
        public int Horns => _does.Horns;
        public int Puffs => _does.Puffs;
        /// <summary>There is nowhere left for it to stand.</summary>
        public event Action Gone;

        public RoverCar(World world, Proxy wearer, Rover.Call call)
        {
            (_world, _wearer, Is) = (world, wearer, call);
            _yaw = call.Yaw;
            _ground = new RoverGround(world);
            _ground.Look(call.At);
            Stands(call.At, _yaw, out Vector3 at, out Quaternion turn);
            Put(at, turn);
            (_safe, _safeYaw) = (At, _yaw);
            Looks = RoverLooks.Of(world, call.Seed, world.transform);
            Looks.Where = Shown;
        }

        public void Release()
        {
            LetGo();
            _ground.Dispose();
            if (Looks != null) UnityEngine.Object.Destroy(Looks.gameObject);
        }

        void Put(Vector3 at, Quaternion turn) { (At, Turn) = (at, turn); (_wasAt, _wasTurn) = (at, turn); }

        // ------------------------------------------------------------------ what whoever is at the Mac does

        /// <summary>To there, by itself. Any key takes the wheel again.</summary>
        public void Drives(Vector3 to)
        {
            _to = to;
            Lost = _whiskers = false;
            (_best, _bestAt, _bumps, _backs, _detour) = (float.MaxValue, _age, 0, 0f, 0f);
        }

        public void Stays() { _to = null; (Gas, Steer) = (0f, 0f); }

        public void Waves() => _waves = _age + 2.4f;

        /// <summary>Twice in five seconds at most: somebody has it at their ear. False: not yet again.</summary>
        public bool Honks()
        {
            float now = Time.unscaledTime;
            if (now - _honked[0] < Breath) return false;
            (_honked[0], _honked[1]) = (_honked[1], now);
            _does.Horns = _does.Horns + 1 & 15;
            return true;
        }

        // ------------------------------------------------------------------ whoever wears the headset

        public bool HeldBy(bool right) => _hand != null && _hand.Right == right;

        /// <summary>One more act with it is taken, which the headset counts as well.</summary>
        internal void Counts() => _does.Acts = _does.Acts + 1 & 15;

        /// <summary>By the same measure as any other thing (Authority.Take), but reckoned: there is nothing of it that a ray would strike.</summary>
        internal string Takes(Grabber hand, string how, float allowance)
        {
            if (Held || hand.Held != null) return "held";
            Vector3 from = hand.transform.position;
            switch (how)
            {
                case "touch":
                    if ((Closest(from) - from).magnitude > 0.16f + allowance) return "too_far";
                    break;
                case "point":
                    Vector3 way = hand.transform.forward, on = Closest(from), along = from;
                    for (int i = 0; i < 4; i++)
                    {
                        along = from + way * Mathf.Clamp(Vector3.Dot(on - from, way), 0f, 9f + allowance);
                        on = Closest(along);
                    }
                    if ((on - along).magnitude > 0.14f + allowance) return "too_far";
                    Vector3 there = on - from;
                    float far = there.magnitude - allowance;
                    Physics.SyncTransforms();
                    if (far > 0f && Physics.Raycast(from, there.normalized, out RaycastHit hit, far, ~0, QueryTriggerInteraction.Ignore) && hit.collider.GetComponentInParent<Prop>() == null) return "too_far";
                    break;
                default:
                    return "no_such";
            }
            // it sits in the palm by its middle, as Grabber.Fit has it on the headset
            _hand = hand;
            _holdTurn = Quaternion.Inverse(hand.transform.rotation) * Turn;
            _hold = RoverSeen.Offset(_holdTurn);
            Flies = false;
            _speed = _steer = 0f;
            _to = null;
            Lost = false;
            return "done";
        }

        Vector3 Closest(Vector3 to) => At + Turn * Rover.Reach.ClosestPoint(Quaternion.Inverse(Turn) * (to - At));

        /// <summary>The hand is open: it drops, or flies.</summary>
        internal void LetGo(Vector3 speed = default, Vector3 spin = default)
        {
            if (_hand == null) return;
            Carried();
            _hand = null;
            Launch(speed, spin);
        }

        void Launch(Vector3 speed, Vector3 spin)
        {
            (_velocity, _spin, Flies, _bounced, _falling, _top) = (speed, spin, true, false, 0f, At.y);
        }

        void Carried()
        {
            Transform hand = _hand.transform;
            Turn = hand.rotation * _holdTurn;
            At = hand.TransformPoint(_hold);
        }

        // ------------------------------------------------------------------ the steps

        /// <summary>One step of the world.</summary>
        public void Step(float dt)
        {
            _age += dt;
            (_wasAt, _wasTurn) = (At, Turn);
            _ground.Look(At);
            if (_hand != null)
            {
                // the world may have put something else into that hand, or lost sight of it
                if (_hand.Held != null || !_wearer.Tracks(_hand.Right)) LetGo();
                else { Carried(); return; }
            }
            if (Flies) Falls(dt); else Rolls(dt);
        }

        void Rolls(float dt)
        {
            float gas = Mathf.Clamp(Gas, -1f, 1f), steer = Mathf.Clamp(Steer, -1f, 1f);
            if (gas != 0f || steer != 0f) { _to = null; Lost = false; }
            else if (_to.HasValue) Pilot(dt, out gas, out steer);
            float want = gas > 0f ? gas * Fast : gas * Slow;
            _speed = Mathf.MoveTowards(_speed, want, (want == 0f ? 2.4f : want * _speed < 0f ? 5f : 2.8f) * dt);
            _steer = Mathf.MoveTowards(_steer, steer, 5.5f * dt);
            float yaw = _yaw + _steer * _speed / Bend * Mathf.Rad2Deg * dt;
            Vector3 way = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward, next = At + way * (_speed * dt);
            if (_speed != 0f && !Free(next, yaw, Mathf.Sign(_speed)))
            {
                if (_age - _bumped > 0.6f) _bumps++;
                _bumped = _age;
                _speed = 0f;
                if (_to.HasValue) _backs = 0.45f;
                next = At;
                yaw = _yaw;
            }
            _yaw = yaw;
            if (!Stands(next, yaw, out Vector3 at, out Quaternion turn) || at.y < next.y - 0.035f)
            {
                At = next;
                Launch(way * _speed, Vector3.zero);
                return;
            }
            at.y = at.y > next.y ? Mathf.MoveTowards(next.y, at.y, 1.6f * dt) : at.y;
            At = at;
            Turn = Quaternion.Slerp(Turn, turn, 1f - Mathf.Exp(-dt * 16f));
            if (_age - _safeAt < 0.3f || !Lasting(at, yaw)) return;
            (_safeAt, _safe, _safeYaw) = (_age, at, yaw);
        }

        void Falls(float dt)
        {
            _falling += dt;
            _velocity += Physics.gravity * dt;
            Vector3 up = Turn * Vector3.up, middle = At + up * Middle, step = _velocity * dt;
            Quaternion turn = Quaternion.AngleAxis(_spin.magnitude * Mathf.Rad2Deg * dt, _spin.sqrMagnitude > 0f ? _spin : Vector3.up) * Turn;
            float far = step.magnitude;
            Vector3 normal = Vector3.up;
            float free = far;
            bool strikes = far > 0f && Sweeps(middle, step / far, far, out free, out normal);
            Vector3 to = middle + (strikes ? step / far * free : step);
            float ground = Reckoned(to, 0.05f);
            if (!strikes && to.y - Round < ground) (strikes, normal, to.y) = (true, Vector3.up, ground + Round);
            Turn = turn;
            At = to - Turn * Vector3.up * Middle;
            if (!strikes)
            {
                if (_falling > 3f || _top - At.y > 60f) Returns();
                return;
            }
            float into = -Vector3.Dot(_velocity, normal);
            if (normal.y < 0.6f)
            {
                // off a wall, and down along it
                if (into > 0f) _velocity += normal * (into * 1.3f);
                _velocity = new Vector3(_velocity.x * 0.7f, _velocity.y, _velocity.z * 0.7f);
                _spin *= 0.6f;
                if (_falling > 3f) Returns();
                return;
            }
            if (into > 1.5f && !_bounced)
            {
                _bounced = true;
                _velocity = new Vector3(_velocity.x * 0.6f, into * 0.3f, _velocity.z * 0.6f);
                _spin *= 0.4f;
                return;
            }
            Lands(to - Vector3.up * Round);
        }

        /// <summary>On its wheels, whichever way it came down; or where it stood last, if nothing can stand there.</summary>
        void Lands(Vector3 on)
        {
            Vector3 along = Turn * Vector3.forward;
            along.y = 0f;
            float yaw = along.sqrMagnitude > 0.02f ? Mathf.Atan2(along.x, along.z) * Mathf.Rad2Deg : _yaw;
            Flies = false;
            if (_top - on.y <= Fall)
                for (int k = 0; k < 9; k++)
                {
                    // (it may lie half over an edge: a little further on it stands)
                    Vector3 aside = k == 0 ? Vector3.zero : Quaternion.Euler(0f, k * 45f, 0f) * Vector3.forward * 0.09f;
                    if (!Good(on + aside, yaw, out Vector3 at, out _)) continue;
                    _yaw = yaw;
                    _speed = Mathf.Clamp(Vector3.Dot(_velocity, Quaternion.Euler(0f, yaw, 0f) * Vector3.forward), -Slow, Fast);
                    _steer = 0f;
                    At = at;
                    return;
                }
            Returns();
        }

        /// <summary>With a puff, to where it stood last and still can; or to clear ground near the wearer.</summary>
        void Returns()
        {
            Flies = false;
            (_speed, _steer, _velocity) = (0f, 0f, Vector3.zero);
            _to = null;
            bool found = Good(_safe, _safeYaw, out Vector3 at, out Quaternion turn);
            for (int k = 0; !found && k < 36; k++)
            {
                _safeYaw = k * 50f;
                Vector3 spot = _wearer.Feet + Quaternion.Euler(0f, _safeYaw, 0f) * Vector3.forward * (Away + 0.2f + k * 0.08f);
                found = Good(spot, _safeYaw, out at, out turn);
            }
            if (!found) { Gone?.Invoke(); return; }
            _yaw = _safeYaw;
            _safe = at;
            Put(at, turn);
            _does.Puffs = _does.Puffs + 1 & 7;
        }

        // ------------------------------------------------------------------ by itself

        /// <summary>Straight there, round what stands in the way, and backwards out of where it can't turn.</summary>
        void Pilot(float dt, out float gas, out float steer)
        {
            (gas, steer) = (0f, 0f);
            Vector3 way = _to.Value - At;
            way.y = 0f;
            float far = way.magnitude;
            if (far < 0.1f) { _to = null; return; }
            if (far < _best - 0.05f) (_best, _bestAt) = (far, _age);
            if (_age - _bestAt > 5f || _bumps > 4) { _to = null; Lost = true; return; }
            if (_backs > 0f)
            {
                _backs -= dt;
                (gas, steer) = (-0.8f, _detour >= 0f ? -1f : 1f);
                return;
            }
            float to = Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg;
            if (_looked++ % Whiskers == 0)
            {
                float best = float.NaN;
                foreach (float aside in Ways)
                {
                    float turned = _detour < 0f ? -aside : aside;       // (the side that it is on already comes first)
                    if (!Clear(to + turned, Mathf.Min(far, 0.55f))) continue;
                    best = turned;
                    break;
                }
                _whiskers = !float.IsNaN(best);
                if (_whiskers) _detour = best;
            }
            if (!_whiskers) return;     // nothing for it but to wait, until it gives up
            float off = Mathf.DeltaAngle(_yaw, to + _detour);
            if (Mathf.Abs(off) > 65f && far < Bend * 2.4f || Mathf.Abs(off) > 130f)
            {
                (gas, steer) = (-0.85f, -Mathf.Sign(off));
                return;
            }
            steer = Mathf.Clamp(off / 24f, -1f, 1f);
            gas = Mathf.Clamp(far / 0.55f, 0.3f, 1f) * (1f - 0.35f * Mathf.Abs(steer));
        }

        bool Clear(float yaw, float far)
        {
            Vector3 way = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward, at = At;
            for (float s = 0.16f; s < far; s += 0.13f)
            {
                Vector3 next = At + way * s;
                next.y = at.y;
                if (!Free(next, yaw, 1f) || !Stands(next, yaw, out Vector3 on, out _)) return false;
                at = on;
            }
            return true;
        }

        // ------------------------------------------------------------------ what is there

        /// <summary>Whether it may go there. It may always get out of where it should not be.</summary>
        bool Free(Vector3 at, float yaw, float ahead)
        {
            Vector3 feet = _wearer.Feet;
            if (Nearer(at, feet, Legs) || Further(at, Vector3.zero, World.Radius - 1f) || Further(at, feet, Furthest)) return false;
            Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
            // the wheels that go first have to have something under them, and not too far under them
            for (int side = -1; side <= 1; side += 2)
            {
                float ground = Ground(at + turn * new Vector3(side * Wide, 0f, ahead * Long));
                if (float.IsNaN(ground) || Deep(at, ground)) return false;
            }
            return !Strikes(at, turn) || Strikes(At, Quaternion.Euler(0f, _yaw, 0f));
        }

        bool Nearer(Vector3 at, Vector3 to, float than) => Flat(at - to) < than && Flat(at - to) < Flat(At - to);
        bool Further(Vector3 at, Vector3 from, float than) => Flat(at - from) > than && Flat(at - from) > Flat(At - from);
        static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

        bool Deep(Vector3 at, float ground)
        {
            float water = _world.Terrain.WaterY;
            return !float.IsNaN(water) && water > ground + 0.05f && at.y < water + 0.05f;
        }

        /// <summary>Whether something is in its way that it can't climb.</summary>
        bool Strikes(Vector3 at, Quaternion turn)
        {
            Vector3 middle = at + Vector3.up * (Up + 0.07f), half = new Vector3(0.085f, 0.06f, 0.125f);
            if (_ground.There.OverlapBox(middle, half, Near, turn, ~0, QueryTriggerInteraction.Ignore) > 0) return true;
            int n = Physics.OverlapBoxNonAlloc(middle, half, Near, turn, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++) if (Counts(Near[i], false)) return true;
            return false;
        }

        /// <summary>The wearer's hands are for picking it up, and it drives on nothing that is alive, carried or on its way.</summary>
        bool Counts(Collider c, bool under)
        {
            if (c.transform.IsChildOf(_wearer.transform) || RoverGround.Knows(c)) return false;
            if (!under) return true;
            Rigidbody body = c.attachedRigidbody;
            if (body == null) return true;
            if (c.GetComponentInParent<Creature>() != null) return false;
            Prop prop = c.GetComponentInParent<Prop>();
            return prop == null || !prop.Held && (body.isKinematic || body.linearVelocity.sqrMagnitude < 0.09f);
        }

        /// <summary>How high it would stand with a wheel there: what it can climb or hop down to. NaN: nothing is there.</summary>
        float Ground(Vector3 at) => Ground(at, false);

        float Ground(Vector3 at, bool lasting)
        {
            float best = float.NaN, sure = Reckoned(at, Up);
            if (sure <= at.y + Up && sure >= at.y - Down) best = sure;
            int n = _ground.There.Raycast(at + Vector3.up * Up, Vector3.down, Hits, Up + Down, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++) if (Hits[i].normal.y >= 0.5f && Hits[i].distance > 0f && (float.IsNaN(best) || Hits[i].point.y > best)) best = Hits[i].point.y;
            n = Physics.RaycastNonAlloc(at + Vector3.up * Up, Vector3.down, Hits, Up + Down, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                RaycastHit hit = Hits[i];
                if (hit.normal.y < 0.5f || hit.distance <= 0f || !(float.IsNaN(best) || hit.point.y > best) || !Counts(hit.collider, true)) continue;
                if (lasting && hit.collider.attachedRigidbody != null) continue;
                best = hit.point.y;
            }
            return best;
        }

        /// <summary>The ground, a floor or a deck, as the world reckons it: far from the wearer there is nothing that a ray would strike.</summary>
        float Reckoned(Vector3 at, float step) => _world.Footing(at, _world.SurfaceHeight(at.x, at.z), step);

        /// <summary>How it stands there, on at least three wheels.</summary>
        bool Stands(Vector3 at, float yaw, out Vector3 on, out Quaternion turn)
        {
            Quaternion level = Quaternion.Euler(0f, yaw, 0f);
            Vector3 right = level * new Vector3(Wide, 0f, 0f), ahead = level * new Vector3(0f, 0f, Long);
            float fl = Ground(at + ahead - right), fr = Ground(at + ahead + right), bl = Ground(at - ahead - right), br = Ground(at - ahead + right);
            (on, turn) = (at, level);
            int none = (float.IsNaN(fl) ? 1 : 0) + (float.IsNaN(fr) ? 1 : 0) + (float.IsNaN(bl) ? 1 : 0) + (float.IsNaN(br) ? 1 : 0);
            if (none > 1) return false;
            if (float.IsNaN(fl)) fl = fr + bl - br;
            if (float.IsNaN(fr)) fr = fl + br - bl;
            if (float.IsNaN(bl)) bl = fl + br - fr;
            if (float.IsNaN(br)) br = fr + bl - fl;
            on.y = (fl + fr + bl + br) * 0.25f;
            Vector3 nose = ahead * 2f + Vector3.up * ((fl + fr - bl - br) * 0.5f), side = right * 2f + Vector3.up * ((fr + br - fl - bl) * 0.5f);
            turn = Quaternion.LookRotation(nose, Vector3.Cross(nose, side));
            return true;
        }

        /// <summary>It can stand there and drive on: not steep, not deep, not in anything, and not outside.</summary>
        bool Good(Vector3 at, float yaw, out Vector3 on, out Quaternion turn) =>
            Stands(at, yaw, out on, out turn) && Vector3.Angle(turn * Vector3.up, Vector3.up) < Steep && !Deep(on, on.y) && Flat(on) < World.Radius - 0.5f && !Strikes(on, Quaternion.Euler(0f, yaw, 0f));

        /// <summary>And what is under it stays where it is.</summary>
        bool Lasting(Vector3 at, float yaw)
        {
            Quaternion level = Quaternion.Euler(0f, yaw, 0f);
            for (int k = 0; k < 4; k++) if (float.IsNaN(Ground(at + level * new Vector3((k & 1) == 0 ? -Wide : Wide, 0f, k < 2 ? Long : -Long), true))) return false;
            return Vector3.Angle(Turn * Vector3.up, Vector3.up) < Steep;
        }

        bool Sweeps(Vector3 from, Vector3 way, float far, out float free, out Vector3 normal)
        {
            (free, normal) = (far, Vector3.up);
            bool strikes = false;
            if (_ground.There.SphereCast(from, Round, way, out RaycastHit first, far, ~0, QueryTriggerInteraction.Ignore) && first.distance > 0f) (strikes, free, normal) = (true, first.distance, first.normal);
            int n = Physics.SphereCastNonAlloc(from, Round, way, Hits, far, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                RaycastHit hit = Hits[i];
                // (what it begins in says nothing of where, and it falls out of that)
                if (hit.distance <= 0f || hit.distance > free || !Counts(hit.collider, true)) continue;
                (strikes, free, normal) = (true, hit.distance, hit.normal);
            }
            return strikes;
        }

        // ------------------------------------------------------------------ what the headset and the picture are told

        public Rover.Doing Does
        {
            get
            {
                Rover.Doing does = _does;
                does.Hand = _hand == null ? 0 : _hand.Right ? 2 : 1;
                does.Waves = _age < _waves;
                does.Revs = Held && Gas != 0f;
                does.Flies = Flies;
                return does;
            }
        }

        public HostedMotion.Thing Moves() => new HostedMotion.Thing
        {
            I = Rover.Number, At = At, Turn = Turn, Speed = Held ? Vector3.zero : Flies ? _velocity : Turn * Vector3.forward * _speed, Does = Does.Bits
        };

        /// <summary>Between two steps, as things with a body are drawn.</summary>
        Pose Shown()
        {
            Looks.Is = Does;
            Looks.Held = Held;
            if (Held) return new Pose(_hand.transform.TransformPoint(_hold), _hand.transform.rotation * _holdTurn);
            float f = Time.fixedDeltaTime > 0f ? Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime) : 1f;
            return new Pose(Vector3.Lerp(_wasAt, At, f), Quaternion.Slerp(_wasTurn, Turn, f));
        }
    }
}
