using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Climbing, and the ways of moving on foot that are not walking: swimming, floating, being flung.
    ///
    /// While the user hangs by a hand only their head and shoulders are solid. Their legs pass
    /// through what they climb, which is what lets them get over a ledge at all. So letting go has
    /// work to do: they fall or are flung if there is room for them to stand where they are, get up
    /// onto the ledge if they are over one, and otherwise go back to the last place there was room.
    /// </summary>
    public sealed partial class Vehicle
    {
        /// <summary>What the hands have hold of.</summary>
        public Climber Climber { get; private set; }
        internal float Size => _size;

        bool _climbing, _rising;            // hanging by a hand; getting up onto something
        Vector3 _climbSpeed, _room, _onto;  // how fast they last moved; feet, where there was room to stand; where the rig is going
        Vector3 _drift;                     // momentum over the ground: from a fling, or a stroke through water
        Vector3 _current;                   // over the ground: what a zone's `push` is carrying them at
        float _carried;                     // how fast they are moved by something other than their own stick or hands
        bool _footed, _afloat, _surfacing;
        float _pace = 1f, _hoist, _hoistSpeed;
        bool _stroking;
        Vector3 _strokeL, _strokeR;
        static readonly RaycastHit[] Under = new RaycastHit[16];

        /// <summary>No momentum, no hold, no zone's hand on them: they have been put somewhere, or got in or off something.</summary>
        void Halt()
        {
            Climber?.Drop();
            _climbing = _rising = _footed = _afloat = _surfacing = _stroking = false;
            _drift = _climbSpeed = _current = Vector3.zero;
            falling = _carried = _hoist = _hoistSpeed = 0f;
            _pace = 1f;
        }

        /// <summary>What the zones do to the user as they stand, or to what they ride.</summary>
        Field FieldAt(float low)
        {
            Vector3 head = _rig.Head.position;
            return _world.Play != null ? _world.Play.Zones.At(new Vector3(head.x, low + 0.05f, head.z), head) : Field.None;
        }

        /// <summary>A current, a conveyor, wind: they are brought up to its speed over a moment, and let down from it the same way. Up and down is gravity's business.</summary>
        Vector3 Carry(in Field field, float dt)
        {
            Vector3 to = new Vector3(field.Push.x, 0f, field.Push.z);
            return _current = Vector3.MoveTowards(_current, Vector3.ClampMagnitude(to, 8f), 8f * dt);
        }

        // ------------------------------------------------------------------ hanging by a hand

        /// <summary>One frame of climbing. False when there is none and the user walks as usual.</summary>
        bool Climb(float dt, bool turned, Vector2 input)
        {
            Transform rig = _rig.transform;
            _carried = 0f;
            if (!Climber.Active)
            {
                if (_climbing) Release(input);
                if (!_rising) return false;
                Vector3 step = Rise(rig.position, _onto, 3.2f * _size * dt);
                _carried = 3f;
                rig.position = step;
                falling = 0f;
                if ((step - _onto).sqrMagnitude < 1e-6f) _rising = false;
                return true;
            }
            if (!_climbing)
            {
                _climbing = true;
                _climbSpeed = _drift = _current = Vector3.zero;
                // caught again while still getting up over an edge: the room there is, is on top of it
                Vector3 feet = Feet();
                _room = _rising && !HasRoom(feet) ? feet + _onto - rig.position : feet;
                grappleUntil = 0f;
            }
            _rising = _afloat = _footed = false;
            falling = 0f;
            if (turned) Climber.Rehold();
            Toward();       // kept for when they let go, when there is no hold left to ask

            Vector3 start = rig.position;
            Vector3 pull = Climber.Pull(out Vector3 carried);
            _room += carried;       // on something that travels, the way back travels too
            bool slides = false;
            if (!_rig.XrActive && input != Vector2.zero)
            {
                // the keyboard's way: up, down and along the surface, and over the top when there is a top
                Vector3 along = (Vector3.up * input.y + Vector3.Cross(Vector3.up, MovementForward()) * input.x) * (1.6f * _size * dt);
                slides = Climber.CanSlide(along, input.y > 0f ? 0.45f * _size : 0f);
                if (slides) pull += along;
                if (input.y > 0f && Onto(Toward(), true)) { Climber.Drop(); _climbing = false; return true; }
            }
            if (dt > 0f) pull = Vector3.ClampMagnitude(pull, 12f * _size * dt);     // a glitch in tracking is not a leap

            Vector3 head = rig.InverseTransformPoint(_rig.Head.position);
            float r = 0.18f * _size;
            walker.height = 0.5f * _size;
            walker.radius = r;
            walker.center = new Vector3(head.x, head.y - 0.15f * _size, head.z);
            walker.stepOffset = 0f;
            walker.enabled = true;
            Physics.SyncTransforms();
            walker.Move(pull);

            Vector3 at = _rig.Head.position;
            float ground = _world.SurfaceHeight(at.x, at.z);
            if (rig.position.y < ground) rig.position += Vector3.up * (ground - rig.position.y);
            if (slides) Climber.Slide(rig.position - start - carried);
            if (dt > 0f)
            {
                _climbSpeed = Vector3.Lerp(_climbSpeed, (rig.position - start) / dt, 0.4f);
                _carried = carried.magnitude / dt;
            }
            if (HasRoom(Feet())) _room = Feet();

            // pulled further from the hold than an arm gives (a wall in the way, the ground): the hand slips
            if (_rig.XrActive && Vector3.Distance(Climber.Point, Climber.LeadHand) > 0.5f * _size)
            {
                bool right = Climber.LeadRight;
                _rig.Haptic(right, 0.6f, 0.08f);
                Climber.LetGo(right);
            }
            return true;
        }

        /// <summary>The last hand has let go.</summary>
        void Release(Vector2 input)
        {
            _climbing = false;
            Vector3 v = _climbSpeed;
            Vector3 toward = Toward();
            // over the top: they were still going up or in when they let go, and there is something there to stand on
            bool reaching = _rig.XrActive ? v.y > 0.4f || Vector3.Dot(v, toward) > 0.3f : input.y > 0f;
            Vector3 feet = Feet();
            if (Onto(toward, reaching)) return;
            if (HasRoom(feet))
            {
                // dropped, or flung
                if (v.magnitude < 1f * _size) return;
                falling = Mathf.Clamp(v.y * 1.15f, -3f, 6f);
                _drift = Vector3.ClampMagnitude(new Vector3(v.x, 0f, v.z) * 1.15f, 6f);
                _jumpUntil = Time.time + 0.1f;
                Sfx.Play("whoosh", _rig.transform.position, Mathf.Clamp01(v.magnitude / 8f) * 0.5f, 1.3f);
                return;
            }
            for (int i = 1; i <= 4; i++)
                if (HasRoom(feet - toward * (0.25f * i * _size))) { RiseTo(feet - toward * (0.25f * i * _size)); return; }
            // no way out by hand: back to where there was room, behind a blink
            _comfort.Flash();
            _rig.transform.position += _room - feet;
            Physics.SyncTransforms();
        }

        Vector3 Feet() { Vector3 h = _rig.Head.position; return new Vector3(h.x, _rig.transform.position.y, h.z); }

        /// <summary>Which way the surface being climbed is, across the ground.</summary>
        Vector3 Toward()
        {
            if (Climber.Active)
            {
                _toward = Climber.Point - _rig.Head.position;
                _toward.y = 0f;
            }
            return _toward.sqrMagnitude > 0.0004f ? _toward.normalized : MovementForward();
        }
        Vector3 _toward;

        /// <summary>Gets the user up onto what is under their head, or (`reaching`) just beyond the edge they are at. False when there is nothing to get onto.</summary>
        bool Onto(Vector3 toward, bool reaching)
        {
            Vector3 head = _rig.Head.position;
            float feet = _rig.transform.position.y, tall = Mathf.Max(head.y - feet, 0.3f * _size);
            for (int i = 0; i <= (reaching ? 3 : 0); i++)
            {
                Vector3 over = head + toward * (0.3f * i * _size);
                if (i > 0 && Meets(head, toward, 0.3f * i * _size, 0.1f * _size, out _)) return false;
                if (!Meets(over, Vector3.down, tall, 0.1f * _size, out float top) || top < feet + 0.2f * _size) continue;
                var stand = new Vector3(over.x, top + 0.02f, over.z);
                float rise = stand.y - feet;
                if (Meets(head, Vector3.up, rise, 0.12f * _size, out _) || !HasRoom(stand)) continue;
                RiseTo(stand);
                return true;
            }
            return false;
        }

        void RiseTo(Vector3 feet)
        {
            _onto = _rig.transform.position + feet - Feet();
            _rising = true;
            falling = 0f;
            _drift = Vector3.zero;
        }

        /// <summary>Up first, then across: never through the edge they are getting over.</summary>
        static Vector3 Rise(Vector3 from, Vector3 to, float step)
        {
            float y = Mathf.MoveTowards(from.y, to.y, step);
            float left = step - Mathf.Abs(y - from.y);
            Vector3 flat = Vector3.MoveTowards(new Vector3(from.x, 0f, from.z), new Vector3(to.x, 0f, to.z), left);
            return new Vector3(flat.x, y, flat.z);
        }

        /// <summary>Whether something firm is in the way, and the height at which it was met.</summary>
        static bool Meets(Vector3 from, Vector3 way, float reach, float radius, out float height)
        {
            height = float.MinValue;
            bool any = false;
            int n = Physics.SphereCastNonAlloc(from, radius, way, Under, reach, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                if (Under[i].distance <= 0f || !Climber.Firm(Under[i].collider)) continue;
                any = true;
                height = Mathf.Max(height, Under[i].point.y);
            }
            return any;
        }

        /// <summary>Whether the user, as tall as they are now, can stand with their feet here.</summary>
        bool HasRoom(Vector3 feet)
        {
            if (feet.y < _world.SurfaceHeight(feet.x, feet.z) - 0.05f) return false;
            float tall = Mathf.Max(_rig.Head.position.y - _rig.transform.position.y, 0.3f * _size);
            float r = Mathf.Min(0.25f * Mathf.Clamp(_size, 0.25f, 6f), tall * 0.45f);
            int n = Physics.OverlapCapsuleNonAlloc(feet + Vector3.up * (r + 0.04f), feet + Vector3.up * Mathf.Max(tall - r, r + 0.05f), r, Touching, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++) if (Climber.Firm(Touching[i])) return false;
            return true;
        }

        // ------------------------------------------------------------------ water and weightlessness

        /// <summary>
        /// Up and down in water, or where nothing weighs anything. Water bears the user up until their
        /// eyes are just clear of it; looking up or down as they push the stick takes them that way.
        /// </summary>
        void Swim(in Field field, float pull, float tall, float deep, Vector2 input, float dt)
        {
            float look = _rig.Head.forward.y;
            float want = Mathf.Abs(look) > 0.25f ? input.y * look * WalkSpeed * 0.7f * _pace : 0f;
            float lift = field.Water ? Mathf.Max(pull, 0f) * (Mathf.Min((field.Surface - _rig.transform.position.y) / (0.85f * tall), 1.25f) - 1f) : 0f;
            falling = Mathf.Lerp(falling + lift * dt, want, 1f - Mathf.Exp(-(field.Water ? 3.5f * deep : 1.2f) * dt));
            falling = Mathf.Clamp(falling, -20f, 6f);
            Stroke(field, dt);
        }

        /// <summary>A closed, empty hand drawn through the water pulls the user the other way: a breaststroke works.</summary>
        void Stroke(in Field field, float dt)
        {
            if (!_rig.XrActive || !field.Water || dt <= 0f) { _stroking = false; return; }
            Vector3 left = _rig.LeftHand.localPosition, right = _rig.RightHand.localPosition;
            if (_stroking)
            {
                Vector3 push = Vector3.zero;
                if (Pulls(false, field.Surface)) push -= _rig.LeftHand.parent.TransformVector(left - _strokeL);
                if (Pulls(true, field.Surface)) push -= _rig.RightHand.parent.TransformVector(right - _strokeR);
                push = Vector3.ClampMagnitude(push, 5f * _size * dt) * 1.8f;
                falling = Mathf.Clamp(falling + push.y, -4f, 4f);
                push.y = 0f;
                _drift = Vector3.ClampMagnitude(_drift + push, 3.5f * Mathf.Clamp(_size, 0.25f, 6f));
            }
            _stroking = true;
            _strokeL = left;
            _strokeR = right;
        }

        bool Pulls(bool right, float surface)
        {
            Grabber g = right ? _rig.RightGrabber : _rig.LeftGrabber;
            return _rig.Grip(right) > 0.55f && (g == null || g.Held == null) && (right ? _rig.RightHand : _rig.LeftHand).position.y < surface;
        }

        /// <summary>Speed upwards where the pull is upwards. Falling back in at the top is damped, so they come to rest there and do not bounce for ever.</summary>
        static float Lifted(float speed, float pull, float most, float dt)
        {
            if (speed < 0f) speed *= Mathf.Exp(-4f * dt);
            return Mathf.Min(speed - pull * dt, most);
        }

        // ------------------------------------------------------------------ what is ridden

        /// <summary>
        /// Zones and a ride: slow and boost scale how fast it covers the ground, water slows and bears
        /// up whatever does not fly, and gravity below nothing lifts it until it is out of the zone.
        /// </summary>
        Field RideField(float dt)
        {
            Field field = FieldAt(_rig.transform.position.y - _seat);
            bool flies = _model != null ? _model.Flies : _def.FliesRidden, boat = _def.OnWater || _model != null && _model.Kind == "boat";
            float wet = !field.Water || boat ? 1f : flies ? 0.75f : 0.5f;
            _pace = Mathf.MoveTowards(_pace, field.Pace * wet, 4f * dt);
            return field;
        }

        /// <summary>How far a zone holds the ride above the ground it would stand on (`ground`).</summary>
        float Hoist(in Field field, float ground, float dt)
        {
            bool flies = _model != null ? _model.Flies : _def.FliesRidden;
            if (_route != null) { _hoist = _hoistSpeed = 0f; return 0f; }
            if (field.Water && !flies)
            {
                float draught = _def.OnWater ? 0f : _def.Bounds.size.y * 0.4f;
                _hoist = Mathf.MoveTowards(_hoist, Mathf.Max(0f, field.Surface - draught - ground), 3f * dt);
                _hoistSpeed = 0f;
                return _hoist;
            }
            if (_hoist <= 0f && (!field.HasGravity || field.Gravity >= 0f)) { _hoist = _hoistSpeed = 0f; return 0f; }
            float pull = field.Pull(Mathf.Max(3f, Mathf.Abs(Physics.gravity.y)));
            _hoistSpeed = pull < 0f ? Lifted(_hoistSpeed, pull, 5f, dt) : Mathf.Max(_hoistSpeed - pull * dt, -12f);
            _hoist = Mathf.Max(0f, _hoist + _hoistSpeed * dt);
            if (_hoist <= 0f) _hoistSpeed = 0f;
            return _hoist;
        }
    }
}
