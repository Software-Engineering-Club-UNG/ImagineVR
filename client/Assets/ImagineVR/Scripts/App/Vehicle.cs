using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ImagineVR
{
    /// <summary>
    /// Moves the user through the world they built: on foot, or in or on a car, a horse, a dragon.
    /// Walking and manual riding share head-relative left-stick movement and right-stick
    /// 45-degree snap turns (desktop: WASD and mouse look). Flying rides cruise above ground.
    /// Whenever the
    /// user is being moved the edge of their view darkens a little (see <see cref="Comfort"/>).
    /// </summary>
    public sealed partial class Vehicle : MonoBehaviour
    {
        const float Cruise = 12f;   // metres above the ground, for things that fly, when nothing stands taller
        float _cruise = Cruise, _skylineAt;
        const float WalkSpeed = 3f;

        Rig _rig;
        World _world;
        Terminal _terminal;
        GameObject _visual;
        AssetDef _def;
        float _speed, _top, _seat, _height, _altitude, _size = 1f, _travelled;
        Route _route;
        float _railHeight, _lastYaw;

        // what makes a ride feel like one: it leans, bobs, kicks up dust and can be heard
        static readonly int GaitId = Shader.PropertyToID("_Gait");
        Comfort _comfort;
        AudioSource _engine, _rush;
        ParticleSystem _dust;
        MeshRenderer _body;
        MaterialPropertyBlock _bodyProps;
        Vector3 _visualHome;
        float _roll, _tilt, _turnRate, _lastSpeed, _stepped, _gait, _beat, _dustDue, _legs, _fourLegs;
        bool _snapArmed = true;
        Color _tint = Color.white;
        float _offSince = -1f, _bumpedAt = -10f, _crashedAt = -10f, _rumbleDue;
        CharacterController walker;
        float falling;
        Vector3 rideVelocity;
        Vector3 grappleTarget;
        float grappleUntil;

        // ---- the third version: things that drive and fly as what they are (see Drive.cs)
        DriveModel _model;
        Articulated _parts;
        Gunnery _guns;          // what it has on a turret, aimed by the user (see Gunnery.cs)
        Transform _wheel;
        PartDef _wheelPart;
        float _wheelHeld = -999f, _wheelStart, _wheelSteer, _gaugeAt, _gunAt;
        double _firedAt = double.NegativeInfinity;      // by the clock of a headset
        Magazine _magazine = new Magazine();
        bool _canJump, _canFly;
        float _walkScale = 1f, _jumpUntil;

        /// <summary>Where the headlights of what is ridden are, and which way they point. False when it has none.</summary>
        public bool Lamps(out Vector3 at, out Vector3 ahead)
        {
            at = ahead = Vector3.zero;
            if (_visual == null || _def == null) return false;
            Vector3 sum = Vector3.zero;
            int n = 0;
            foreach (var mark in _def.Marks) if (mark.Key == "lamp") { sum += mark.Value; n++; }
            if (n == 0 && (_model == null || _model.Kind != "car" && _model.Kind != "bike" && _model.Kind != "tank")) return false;
            Bounds b = _def.Bounds;
            Vector3 local = n > 0 ? sum / n : new Vector3(b.center.x, b.min.y + b.size.y * 0.4f, b.max.z);
            at = _visual.transform.TransformPoint(local) + _visual.transform.forward * 0.3f;
            ahead = (_visual.transform.forward - _visual.transform.up * 0.12f).normalized;
            return true;
        }

        /// <summary>The drive model in use, or null for the old way of riding (`simple`, rails).</summary>
        public DriveModel Model => _model;

        /// <summary>Changes that invalidate a queued builder pose: a move by the world or a ride change.</summary>
        internal uint PlacementRevision { get; private set; }

        /// <summary>`player`: jumping, flying, walking speed.</summary>
        public void Abilities(Statement s)
        {
            if (s.Has("jump")) _canJump = s.Flag("jump");
            if (s.Has("fly")) _canFly = s.Flag("fly");
            if (s.Has("climb")) Climber.Anything = s.Flag("climb");
            if (s.Has("speed")) _walkScale = Mathf.Clamp(s.Num("speed"), 0.3f, 4f);
        }

        /// <summary>A new place: what the last one let them do is over.</summary>
        public void ForgetAbilities()
        {
            _canJump = _canFly = Climber.Anything = false;
            _walkScale = 1f;
        }

        /// <summary>`modify id:"ride"`.</summary>
        public void Tune(Statement s)
        {
            if (!Riding) return;
            if (s.TryColor("tint", out Color tint))
            {
                _tint = tint;
                ObjectSystem.Paint(_visual.transform, tint);
                _bodyProps?.SetColor("_Tint", tint);
            }
            if (s.Has("drive") && _def != null) { _model = NewModel(s.Str("drive"), _def, 1f); }
            if (_model != null) _model.Tune(s);
            else if (s.Has("speed")) _top = (_def.FliesRidden ? 16f : _def.Category == "vehicles" ? 11f : 7f) * Mathf.Clamp(s.Num("speed"), 0.2f, 3f);
        }

        static DriveModel NewModel(string kind, AssetDef def, float speed)
        {
            if (string.IsNullOrEmpty(kind) || kind == "auto") kind = DriveModel.KindFor(def);
            return kind == "simple" || kind == "rail" ? null : new DriveModel(kind, def, speed);
        }

        /// <summary>Pull across the ground through the walking capsule, never through solid walls.</summary>
        public void PullTo(Vector3 feet)
        {
            Dismount(); grappleTarget = feet; grappleUntil = Time.time + 3;
        }

        /// <summary>Movement input from code: x strafes, y moves forward/back. For demos and checks.</summary>
        public Vector2 Autopilot;

        public bool Riding => _visual != null;
        /// <summary>It follows its route, and no control has a say in it.</summary>
        public bool OnRails => _route != null;
        /// <summary>The body of the ride as drawn, or null on foot.</summary>
        public Transform Body => _visual != null ? _visual.transform : null;
        /// <summary>Where the body stands under the rider when it is not leaning or bobbing.</summary>
        public Vector3 BodyRest => _visualHome;
        public AssetDef Def => _def;
        public string Asset => _def != null ? _def.Id : null;
        public float Speed => _speed;
        internal Color Tint => _tint;
        internal int HostedNumber { get; private set; }
        internal bool CanGetOff => Riding && Mathf.Max(_altitude, _model?.Altitude ?? 0f) < 2f;
        internal Pose RideFrame => new Pose(transform.TransformPoint(_visualHome), transform.rotation);
        internal Vector3 RideSpeed => rideVelocity;
        /// <summary>The user got in or on something. True when it flies.</summary>
        public event System.Action<bool> Mounted;

        /// <summary>
        /// Where their feet are: under their head, on what holds them up. In a ride, or in the air, it is what
        /// they would stand on if they were let down from there.
        /// </summary>
        public Vector3 Foothold
        {
            get
            {
                Vector3 head = _rig.Head.position;
                float at = _rig.transform.position.y;
                float y = Riding ? Landing(new Vector3(head.x, _footing, head.z)) : _footed || at <= Underfoot() + 0.08f ? at : Landing(new Vector3(head.x, at, head.z));
                return new Vector3(head.x, y, head.z);
            }
        }

        /// <summary>The room the user takes up where they stand: from their feet to over their head, and as far as `wide` round that. False while they ride: what they are in does that for them.</summary>
        public bool Standing(out Vector3 feet, out float tall, out float wide)
        {
            Vector3 head = _rig.Head.position;
            feet = new Vector3(head.x, _rig.transform.position.y, head.z);
            tall = Mathf.Max(head.y - feet.y, 0.3f * _size) + 0.1f * _size;
            wide = 0.3f * Mathf.Clamp(_size, 0.25f, 6f);
            return !Riding;
        }

        /// <summary>For a save: where the user stands (their head over the rig's floor), which way the rig faces, and what they are in.</summary>
        public Dictionary<string, object> Whereabouts()
        {
            Vector3 head = _rig.Head.position;
            var all = new Dictionary<string, object>
            {
                ["at"] = new List<object> { (double)head.x, (double)_rig.transform.position.y, (double)head.z },
                ["yaw"] = (double)_rig.transform.eulerAngles.y,
            };
            if (Riding && _def != null)
            {
                all["ride"] = _def.Id;
                all["tint"] = "#" + ColorUtility.ToHtmlStringRGB(_tint);
                all["alt"] = (double)_altitude;
            }
            return all;
        }

        /// <summary>Back where a save left them, on foot or in what they were in.</summary>
        public void Resume(Statement s)
        {
            if (!s.TryVec3("at", out Vector3 at)) return;
            float yaw = s.Num("yaw");
            AssetDef def = s.Has("ride") ? Library.FindAsset(s.Str("ride")) : null;
            if (def == null) PlaceAt(at, yaw);
            else
            {
                if (!Riding || _def == null || _def.Id != def.Id) Board(def, s.TryColor("tint", out Color tint) ? tint : Color.white, at, yaw);
                else if (_route == null)
                {
                    Transform rig = _rig.transform;
                    Vector3 old = rig.position;
                    float turn = Mathf.DeltaAngle(rig.eulerAngles.y, yaw);
                    rig.RotateAround(_rig.Head.position, Vector3.up, turn);
                    Vector3 head = _rig.Head.position;
                    rig.position += new Vector3(at.x - head.x, at.y - rig.position.y, at.z - head.z);
                    _terminal?.Carry(rig.position - old, turn, at);
                    _world.Props.Carry(old, rig.position, Quaternion.Euler(0f, turn, 0f));
                }
                _altitude = s.Num("alt");
                _height = at.y;
                _footing = at.y - _seat - _altitude;
                _speed = 0f;
                _lastYaw = _rig.transform.eulerAngles.y;
                Physics.SyncTransforms();
            }
        }

        public void Init(Rig rig, World world, Terminal terminal)
        {
            Init(rig, world, terminal, false);
        }

        internal void Init(Rig rig, World world, Terminal terminal, bool hosted)
        {
            _rig = rig;
            Climber = new Climber(rig, this);
            walker = rig.gameObject.AddComponent<CharacterController>();
            walker.radius = 0.3f; walker.height = 1.6f; walker.center = Vector3.up * 0.8f;
            walker.skinWidth = 0.03f; walker.stepOffset = 0.15f; walker.slopeLimit = 50; walker.enabled = false;
            walker.minMoveDistance = 0f;   // a slow push of the stick at a high frame rate is still a step
            foreach (Collider own in rig.GetComponentsInChildren<Collider>(true)) PassThrough(own);
            _world = world;
            _terminal = terminal;
            if (!rig.Remote)
            {
                _comfort = Comfort.Create(rig.Head);
                _engine = Sfx.Loop("engine", rig.transform, 0f);
                _rush = Sfx.Loop("rush", rig.Head, 0f);
                _dust = Fx.Stream("Dust", hosted ? rig.transform : world.transform, 120);
            }
        }

        internal void Follows(World world)
        {
            _world = world;
            HoldWalking();
        }

        internal void HoldWalking()
        {
            walker.enabled = false;
            Halt();
            _comfort.Fade(0f);
            _comfort.Set(0f, Time.unscaledDeltaTime);
        }

        internal void WalkHere() => Walk();

        internal void ShowsRide(float speed, float yawRate, float dt)
        {
            walker.enabled = false;
            float pace = Mathf.Clamp01(speed / 11f);
            _comfort.Set(_rig.XrActive ? 0.3f * pace + 0.4f * Mathf.Clamp01(yawRate / 60f) : 0f, dt);
        }

        internal void PutHere()
        {
            HoldWalking();
            _comfort.Flash();
        }

        public void Apply(Statement s)
        {
            string name = s.Str("asset", "none");
            AssetDef def = name == "none" ? null : Library.FindAsset(name);
            if (def == null)
            {
                if (name != "none") _world.Outcomes.Skipped(s, "there is nothing like it to ride");
                Dismount(true);
                return;
            }
            _world.Placed(s, name, def, false, _rig.transform.position, null);
            // a ride written just after a road starts on it, facing along it
            if (!s.Has("path") && _world.Roads != null && _world.Roads.TakeStart(out Vector3 roadStart, out float roadYaw)) PlaceAt(roadStart, roadYaw);
            // a seat asked for is this ride's alone: the definition is the library's, and every later ride of it reads the same one
            Vector3? seat = s.TryVec3("seat", out Vector3 asked) ? asked : (Vector3?)null;
            Mount(def, s.TryColor("tint", out Color tint) ? tint : Color.white, Mathf.Clamp(s.Num("speed", 1f), 0.2f, 4f), s.Str("drive"), seat);
            // on rails: a roller coaster, a guided tour, a boat ride. The route does the steering.
            _route = s.TryPath("path", out System.Collections.Generic.List<Vector3> points) ? _world.RouteThrough(points, s.Flag("loop", true)) : null;
            if (_route != null) _model = null;
            if (_model != null && s.Has("grip")) _model.Tune(Statement.Make("modify", "grip", (double)s.Num("grip")));
            if (_model != null && s.Has("altitude")) _model.StartAloft(s.Num("altitude"));
            _travelled = 0f;
        }

        /// <summary>How big the user is. 1 is life size; 0.1 makes a kitchen a canyon, 10 makes a city a model.</summary>
        public void Resize(float scale)
        {
            _size = Mathf.Clamp(scale, 0.05f, 20f);
            if (_rig.Remote) return;
            _rig.transform.GetChild(0).localScale = Vector3.one * _size;
            _rig.Cam.nearClipPlane = Mathf.Clamp(0.05f * _size, 0.004f, 0.5f);
            // their eyes have just moved a long way up or down: the terminal comes to where they now are
            // (made a giant in the 20:45 session, the user found it somewhere below their knees)
            if (_terminal != null) _terminal.Recenter(false);
        }

        void Mount(AssetDef def, Color tint, float speed, string drive = null, Vector3? seatOverride = null, int hostedNumber = 0)
        {
            PlacementRevision++;
            walker.enabled = false;
            Dismount();
            if (_rig.Remote) HostedNumber = hostedNumber > 0 ? hostedNumber : Rules.NextNumber();
            _def = def;
            _tint = tint;
            _magazine = new Magazine();
            _firedAt = double.NegativeInfinity;
            _offSince = -1f;
            _seatAsked = seatOverride;
            // measured from where their eyes really are: the desktop camera is at 1.6 m, but someone
            // sitting down in a headset is half a metre lower and used to end up inside the animal
            _eyes = Mathf.Clamp(_rig.Head.localPosition.y, 0.7f, 2f);
            _top = (def.FliesRidden ? 16f : def.Category == "vehicles" ? 11f : 7f) * speed;
            _speed = 0f;
            _model = NewModel(drive, def, speed);
            _visual = new GameObject("Vehicle_" + def.Id);
            _visual.transform.SetParent(_rig.transform, false);
            Surround();
            _roll = _tilt = _turnRate = _gait = 0f;
            Sfx.Play("whoosh", _rig.transform.position, 0.6f);
            Mounted?.Invoke(def.FliesRidden);
            if (_terminal != null) _terminal.Recenter(false);
        }

        /// <summary>The user gets into or onto something standing in the world, where it stands, facing the way it faces.</summary>
        public void Board(AssetDef def, Color tint, Vector3 at, float yaw, int hostedNumber = 0)
        {
            PlaceAt(at, yaw);
            Mount(def, tint, 1f, hostedNumber: hostedNumber);
            _route = null;
            SessionLog.Write("board", "asset", def.Id, "at", at);
        }

        /// <summary>
        /// Back on foot, standing wherever the ride stopped. With `park` the ride is left standing
        /// there too, and the user steps out beside it: it can be got back into by hand.
        /// </summary>
        public void Dismount(bool park = false)
        {
            if (Riding) PlacementRevision++;
            if (park && _visual != null && _def != null && _world != null && _world.Objects != null)
            {
                Transform rig = _rig.transform;
                _world.Objects.Park(_def, rig.position, rig.eulerAngles.y, _tint, _onDeck ? _footing - _world.SurfaceHeight(rig.position.x, rig.position.z) : 0f, HostedNumber);
                float aside = Mathf.Clamp(_def.Bounds.extents.x, 0.4f, 4f) + 0.7f;
                Vector3 old = rig.position;
                if (_onDeck && !DeckBy(-aside) && DeckBy(aside)) aside = -aside;     // not over the side of a bridge
                rig.position -= rig.right * aside;
                // (sitting low, their feet are down inside it)
                if (_onDeck && DeckBy(0f)) rig.position += Vector3.up * Mathf.Max(0f, _footing - rig.position.y);
                _terminal?.Carry(rig.position - old, 0f, rig.position);
                Sfx.Play("release", rig.position, 0.5f, 0.7f);
                SessionLog.Write("park", "asset", _def.Id, "at", old);
            }
            if (_visual != null) Destroy(_visual);
            _visual = null;
            if (HostedNumber != 0 && _rig is Proxy remote) remote.ExitedRide();
            HostedNumber = 0;
            _body = null;
            _def = null;
            _route = null;
            _model = null;
            _parts = null;
            _guns?.Dispose();
            _guns = null;
            _wheel = null;
            if (_world != null && _world.Play != null) _world.Play.Gauge = "";
            _speed = 0f;
            Halt();
            rideVelocity = Vector3.zero;
            _altitude = _railHeight = 0;
            grappleUntil = 0;
        }

        /// <summary>
        /// Back to the middle of the world, where new places are built, and facing along it:
        /// places are laid out in front of +Z, so the user is turned to look that way from wherever
        /// in their room they are standing and whichever way they had turned. Whatever is being
        /// ridden comes too, and so does the terminal.
        /// </summary>
        public void Home()
        {
            PlacementRevision++;
            if (walker != null) walker.enabled = false;
            if (!Riding) Halt();
            Transform rig = _rig.transform, head = _rig.Head;
            Vector3 was = rig.position;
            float wasYaw = rig.eulerAngles.y;

            // where the head is, and which way it looks, within the rig
            Vector3 offset = Quaternion.Inverse(rig.rotation) * (head.position - rig.position);
            Vector3 look = Quaternion.Inverse(rig.rotation) * head.forward;
            look.y = 0f;
            float lookYaw = Riding || look.sqrMagnitude < 0.01f ? 0f : Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
            if (Riding) offset = Vector3.zero;   // a ride faces the way it drives, with its seat in the middle

            Quaternion turned = Quaternion.Euler(0f, -lookYaw, 0f);
            Vector3 stand = -(turned * offset);
            // out of the sky, when they had been flying: not a long fall into the next place
            if (!Riding && _world != null) _height = Mathf.Min(_height, _world.SurfaceHeight(stand.x, stand.z));
            rig.SetPositionAndRotation(new Vector3(stand.x, _height, stand.z), turned);
            float turn = Mathf.DeltaAngle(wasYaw, -lookYaw);
            if (_terminal != null) _terminal.Carry(rig.position - was, turn, rig.position);
            _world.Props.Carry(was, rig.position, Quaternion.Euler(0f, turn, 0f));
            _lastYaw = rig.eulerAngles.y;
            _speed = 0f;
            rideVelocity = Vector3.zero;
            SessionLog.Write("home", "moved", (rig.position - was).magnitude, "turned", turn);
            grappleUntil = 0;
        }

        static readonly Collider[] Touching = new Collider[24];

        /// <summary>
        /// The part of a step that solid scenery allows: all of it, a slide along a wall, or nothing.
        /// Only still, solid things count (walls, things made solid); creatures, props and the ground do not.
        /// </summary>
        Vector3 Blocked(Vector3 rigPosition, Vector3 step)
        {
            if (step.sqrMagnitude < 1e-8f || _altitude + _hoist > 3f) return step;
            float radius = Riding ? Mathf.Clamp(_def.Bounds.extents.x, 0.5f, 1.4f) : 0.3f;
            Vector3 body = Riding ? rigPosition : new Vector3(_rig.Head.position.x, rigPosition.y, _rig.Head.position.z);
            if (Riding && TooLow(rigPosition, step)) return Vector3.zero;
            body.y = Below(body, _world.Terrain.HeightAt(body.x, body.z)) + radius + 0.45f;
            if (!Hit(body, radius, step, out Vector3 normal)) return step;
            normal.y = 0f;
            if (normal.sqrMagnitude < 1e-6f) return Vector3.zero;
            Vector3 slide = step - normal.normalized * Vector3.Dot(step, normal.normalized);
            return slide.sqrMagnitude > 1e-8f && !Hit(body, radius, slide, out _) ? slide : Vector3.zero;
        }

        /// <summary>
        /// Would this step push the body into something solid? A body that is already inside one (the
        /// world was built around it) may always move out, never further in.
        /// </summary>
        static bool Hit(Vector3 from, float radius, Vector3 step, out Vector3 normal)
        {
            normal = Vector3.zero;
            Vector3 to = from + step;
            int n = Physics.OverlapSphereNonAlloc(to, radius, Touching, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = Touching[i];
                if (c.attachedRigidbody != null || c is MeshCollider) continue;
                Vector3 nearNow = c.ClosestPoint(from), nearThen = c.ClosestPoint(to);
                float now = Vector3.Distance(from, nearNow), then = Vector3.Distance(to, nearThen);
                if (now < radius && then >= now - 1e-4f) continue;   // inside already, and not going deeper
                normal = then > 1e-4f ? (to - nearThen) / then : -step.normalized;
                return true;
            }
            return false;
        }

        void Update()
        {
            if (_rig == null) return;
            if (!Riding) { Walk(); return; }
            Drive(Time.deltaTime);
        }

        internal void Drive(float dt)
        {
            if (dt <= 0f) return;
            Transform rig = _rig.transform;
            Vector3 p = rig.position;
            Vector3 before = p;
            Vector3 centre = p;      // what a turn pivots on
            Vector3 turned = p;      // where the rig is once it has turned, before it travels
            float turn = 0f;
            bool xr = _rig.XrActive, snapped = false;
            Field field = RideField(dt);

            if (_route != null)
            {
                _snapArmed = Mathf.Abs(_rig.TurnStick.x) < 0.35f;
                rideVelocity = Vector3.zero;
                _speed = Mathf.MoveTowards(_speed, _top * 0.7f, 5f * dt);
                _travelled += _speed * _pace * dt;
                Vector3 at = _route.At(_travelled, out Vector3 heading);
                heading.y = 0f;
                if (heading.sqrMagnitude > 0.0001f) rig.rotation = Quaternion.Slerp(rig.rotation, Quaternion.LookRotation(heading), 1f - Mathf.Exp(-dt * 4f));
                turn = Mathf.DeltaAngle(0f, rig.eulerAngles.y - _lastYaw);
                p = new Vector3(at.x, p.y, at.z);
                _railHeight = at.y;
                if (!_route.Loop && _travelled >= _route.Length)
                {
                    if (_route.Laid) _railHeight = 0f;     // (that was a height in the world: it is on the road now, not over it)
                    _route = null;   // end of the line: the controls come back
                }
            }
            else if (_model != null)
            {
                // a car, a plane, a helicopter: the drive model says how far to turn and go
                centre = new Vector3(p.x, p.y, p.z);
                DriveInput input = ReadDrive(xr);
                Vector3 fwd = rig.forward;
                float grip = 1f, slope = 0f;
                if (!_model.Flies)
                {
                    string surface = Surfaces.At(_world, p + Vector3.up * 0.5f - Vector3.up * _seat, 1.5f);
                    grip = GripOf(surface);
                    float ahead = Below(p + fwd * 1.5f), behind = Below(p - fwd * 1.5f);
                    slope = Mathf.Clamp((ahead - behind) / 3f, -1f, 1f);
                    if (_world.Weather.IsActive) grip *= 0.9f;      // wet or snowy air: a little less grip
                }
                _model.Step(dt, input, fwd, grip, slope, out float yawStep, out Vector3 travel);
                travel *= _pace;
                if (_model.Flies) yawStep += TurnBack(p, fwd, dt);
                if (yawStep != 0f)
                {
                    rig.RotateAround(centre, Vector3.up, yawStep);
                    p = rig.position;
                    turn = yawStep;
                }
                turned = p;
                Vector3 step = _model.Altitude > 3f ? travel : Blocked(p, travel);
                if (step == Vector3.zero && travel.sqrMagnitude > 1e-6f)
                {
                    if (Mathf.Abs(_model.Speed) > 4f && Time.time - _crashedAt > 0.5f) Crash(p + rig.forward * _def.Bounds.extents.z);
                    _model.Collide();
                }
                if (_model.LastLanding == DriveModel.Landing.Hard) { Crash(p); _model.LastLanding = DriveModel.Landing.None; }
                else if (_model.LastLanding == DriveModel.Landing.Soft) { Sfx.Play("thud", p, 0.5f, 0.7f); _model.LastLanding = DriveModel.Landing.None; }
                p += step;
                _speed = Mathf.Abs(_model.Speed) * _pace;
                Bump(p, _model.Speed >= 0f ? rig.forward : -rig.forward);
                FireMounted(input, xr);

                if (xr && _rig.StickClicked && _model.Altitude < 2f) { Dismount(true); return; }      // not out of a plane in the sky
                var kbd = Keyboard.current;
                bool leaving = !xr && kbd != null && !ImagineApp.Typing && Controls.GetOff.Down && _speed < 2f;
                if (!leaving) _offSince = -1f;
                else if (_offSince < 0f) _offSince = Time.time;
                else if (Time.time - _offSince > 0.5f) { Dismount(true); return; }
                float rim = World.Radius - 8f;
                Vector2 level = new Vector2(p.x, p.z);
                if (level.magnitude > rim) { level = level.normalized * rim; p.x = level.x; p.z = level.y; if (!_model.Flies || _model.Altitude < 1f) _model.Collide(); }
                if (_parts != null) { _parts.Speed = _model.Speed; _parts.Steer = _model.SteerAngle / 35f; _parts.Throttle = Mathf.Max(input.Throttle, _model.ThrottleLever); }
                Gauge();
            }
            else
            {
                centre = new Vector3(_rig.Head.position.x, p.y, _rig.Head.position.z);
                turn = TurnInput();
                snapped = turn != 0;
                if (snapped)
                {
                    rig.RotateAround(centre, Vector3.up, turn);
                    p = rig.position;
                    rideVelocity = Quaternion.Euler(0, turn, 0) * rideVelocity;
                }
                turned = p;
                Vector3 wanted = WalkDirection(MovementForward(), MovementInput()) * _top;
                float acceleration = wanted.magnitude > rideVelocity.magnitude ? 6f : 10f;
                rideVelocity = Vector3.MoveTowards(rideVelocity, wanted, acceleration * dt);
                Vector3 forward = rideVelocity.sqrMagnitude > 0.01f ? rideVelocity.normalized : rig.forward;
                Vector3 step = Blocked(p, rideVelocity * (_pace * dt));
                if (step == Vector3.zero && rideVelocity.sqrMagnitude > 0.01f)
                {
                    if (rideVelocity.magnitude > 4f && Time.time - _crashedAt > 0.5f) Crash(p + forward * _def.Bounds.extents.z);
                    rideVelocity *= rideVelocity.magnitude > 4f ? -0.25f : 0.5f;
                }
                else if (dt > 0) rideVelocity = step / (_pace * dt);
                p += step;
                _speed = rideVelocity.magnitude;
                Bump(p, forward);
                if (rideVelocity.magnitude > 0.001f) rideVelocity *= _speed / rideVelocity.magnitude;

                // Backward is movement, not dismounting. Click the right stick, or hold Q on desktop.
                if (xr && _rig.StickClicked) { Dismount(true); return; }
                var kb = Keyboard.current;
                bool off = !xr && kb != null && !ImagineApp.Typing && Controls.GetOff.Down;
                if (!off) _offSince = -1f;
                else if (_offSince < 0f) _offSince = Time.time;
                else if (Time.time - _offSince > 0.5f) { Dismount(true); return; }
                float edge = World.Radius - 8f;
                Vector2 flat = new Vector2(p.x, p.z);
                if (flat.magnitude > edge) { flat = flat.normalized * edge; p.x = flat.x; p.z = flat.y; }
                _speed = dt > 0 ? new Vector2(p.x - turned.x, p.z - turned.z).magnitude / dt : 0;
            }

            // a current or a wind takes the ride along too, but not through walls, nor off its rails
            if (_route == null && Carry(field, dt) != Vector3.zero)
            {
                p += Blocked(p, _current * dt);
                Vector2 inside = Vector2.ClampMagnitude(new Vector2(p.x, p.z), World.Radius - 8f);
                p.x = inside.x;
                p.z = inside.y;
            }

            // stand (or sit) on whatever ground is here; away from the middle that is not y = 0
            bool moved = Riding || _world.Terrain.Sculpted || new Vector2(p.x, p.z).sqrMagnitude > 0.01f;
            float target = 0f;
            if (moved)
            {
                target = _world.Terrain.HeightAt(p.x, p.z);
                float water = _world.Terrain.WaterY;
                if (!float.IsNaN(water)) target = Mathf.Max(target, water);
            }
            // Flying is over things. Twelve metres clears a wood, but asked to "fly over New York" in the
            // 20:45 session it put the user in the street between the towers, looking up at them. So the
            // cruising height rises with what stands there, checked now and then: above the rooftops, with
            // the tallest towers still reaching up past the user, and not so high the streets are lost in haze.
            if (Time.time >= _skylineAt) { _skylineAt = Time.time + 1.5f; _cruise = Mathf.Clamp(_world.Objects.Skyline() * 0.6f + 8f, Cruise, 60f); }
            target = Stand(p, target, new Vector2(p.x - turned.x, p.z - turned.z).magnitude);
            if (_model != null && _route == null) _altitude = _model.Altitude;
            else _altitude = Mathf.MoveTowards(_altitude, Riding && _def.FliesRidden ? _cruise : 0f, Mathf.Max(4f, _cruise / 8f) * dt);
            if (_route == null) _railHeight = Mathf.MoveTowards(_railHeight, 0f, 6f * dt);
            _carried = Mathf.Abs(_hoistSpeed) + _current.magnitude;
            target += Hoist(field, target, dt) + _altitude + _railHeight + (Riding ? _seat : 0f);
            _lastYaw = rig.eulerAngles.y;
            _height = Mathf.Lerp(_height, target, 1f - Mathf.Exp(-dt * 8f));
            p.y = _height;
            rig.position = p;
            if (_guns != null)
            {
                _guns.Aim(dt, _model != null && _model.Flies);
                if (_model == null) FireMounted(default, xr);     // carried along a route, the gun is still theirs
            }

            if (_terminal != null && (p != before || turn != 0f)) _terminal.Carry(p - turned, turn, centre + (p - turned));

            if (dt > 0f) Liven(dt, snapped ? 0f : turn / dt, xr);
        }

        static readonly Collider[] Struck = new Collider[32];

        /// <summary>
        /// Whatever is ridden shoves what is loose or alive out of its way: bins and cones fly, a
        /// stack of crates bursts, a zombie goes down, and a rule for being hit fires as it would for
        /// a shot. Solid scenery is not moved: that is a crash (see <see cref="Crash"/>).
        /// </summary>
        void Bump(Vector3 at, Vector3 heading)
        {
            float speed = Mathf.Abs(_speed);
            if (speed < 1.5f || _altitude > 3f) return;
            Bounds b = _def.Bounds;
            float radius = Mathf.Clamp(b.extents.x, 0.5f, 1.6f) + 0.25f;
            Vector3 nose = at + heading * Mathf.Min(b.extents.z, 3f) * 0.6f;
            nose.y = _rig.transform.position.y - _seat + Mathf.Min(radius, Mathf.Max(b.extents.y, 0.3f));
            int n = Physics.OverlapSphereNonAlloc(nose, radius, Struck, ~0, QueryTriggerInteraction.Ignore);
            bool hit = false;
            for (int i = 0; i < n; i++)
            {
                Prop prop = Struck[i].GetComponentInParent<Prop>();
                if (prop != null)
                {
                    if (prop.Held || prop.Floating || prop.Body == null || prop.Body.isKinematic || Time.time - prop.RuledAt < 0.3f) continue;
                    prop.RuledAt = Time.time;
                    Vector3 away = prop.transform.position - at;
                    away.y = 0f;
                    Vector3 thrown = (heading * 0.7f + away.normalized * 0.3f).normalized;
                    prop.Body.linearVelocity = thrown * (speed * 1.15f) + Vector3.up * (1.5f + speed * 0.2f);
                    prop.Body.angularVelocity = Random.insideUnitSphere * Mathf.Min(speed, 12f);
                    _world.Rules.Fire("hit", Rules.Of(prop));
                    hit = true;
                    continue;
                }
                Creature creature = Struck[i].GetComponentInParent<Creature>();
                if (creature != null && creature.Up) { creature.Struck(heading); hit = true; }
            }
            if (!hit || Time.time - _bumpedAt < 0.12f) return;
            _bumpedAt = Time.time;
            Sfx.Play("thud", nose, Mathf.Clamp01(0.35f + speed / 12f), Random.Range(0.8f, 1.1f));
            _rig.Haptic(true, 0.7f, 0.07f);
            _rig.Haptic(false, 0.7f, 0.07f);
            _speed *= 0.94f;
        }

        bool _turningBack;
        const float TurnBackRate = 25f;

        /// <summary>
        /// The world has an edge. What flies towards it is brought round in good time, a gentle turn
        /// the way it was already heading, rather than stopped dead in the sky (where a plane then falls).
        /// </summary>
        float TurnBack(Vector3 p, Vector3 forward, float dt)
        {
            var from = new Vector2(p.x, p.z);
            var way = new Vector2(forward.x, forward.z).normalized;
            float speed = _model.Speed * _pace, away = from.magnitude;
            if (speed < 5f || _model.Altitude < 1f || away < 1f) { _turningBack = false; return 0f; }
            Vector2 outward = from / away;
            float towards = Vector2.Dot(way, outward);
            // how much nearer the edge it gets while it turns until it flies along it
            float room = speed / (TurnBackRate * Mathf.Deg2Rad) * (1f - Mathf.Sqrt(Mathf.Max(0f, 1f - towards * towards)));
            if (towards > 0f && World.Radius - 8f - away < room * 1.2f + 10f) _turningBack = true;
            if (towards < -0.5f) _turningBack = false;
            if (!_turningBack) return 0f;
            return (Vector2.SignedAngle(outward, way) > 0f ? -1f : 1f) * TurnBackRate * dt;
        }

        /// <summary>Ran into something that does not give: heard, felt in both hands, and seen.</summary>
        void Crash(Vector3 at)
        {
            _crashedAt = Time.time;
            at.y = _rig.transform.position.y - _seat + 0.5f;
            Sfx.Play("thud", at, 1f, 0.55f);
            Health.Smash(_world, at, 1.8f, 12f);      // what breaks gives way
            Fx.Burst(at, new Color(1f, 0.85f, 0.5f), new Color(0.6f, 0.6f, 0.6f), 18, 3.5f, 0.05f, 0.5f, 0.6f, false);
            _rig.Haptic(true, 1f, 0.18f);
            _rig.Haptic(false, 1f, 0.18f);
            SessionLog.Write("crash", "asset", _def.Id, "speed", Mathf.Abs(_speed));
        }

        /// <summary>
        /// The walking capsule is for walls, floors and doors. The user's own hands are inside it most
        /// of the time, and whatever they hold or throw starts there: left to collide, a rifle carried
        /// across the chest threw the user 80 metres in a second. Those all pass through it.
        /// </summary>
        public void PassThrough(Collider other)
        {
            if (walker != null && other != null && other != walker) Physics.IgnoreCollision(walker, other);
        }

        public static float Snap(float horizontal, ref bool armed)
        {
            if (Mathf.Abs(horizontal) < 0.35f) armed = true;
            if (!armed || Mathf.Abs(horizontal) <= 0.7f) return 0;
            armed = false; return Mathf.Sign(horizontal) * 45;
        }

        public static Vector3 WalkDirection(Vector3 forward, Vector2 input)
        {
            forward.y = 0;
            if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
            forward.Normalize(); input = Vector2.ClampMagnitude(input, 1);
            return forward * input.y + Vector3.Cross(Vector3.up, forward) * input.x;
        }

        public void PlaceAt(Vector3 feet, float yaw)
        {
            PlacementRevision++;
            grappleUntil = 0;
            if (walker != null) walker.enabled = false;
            Dismount();
            if (_rig.Remote)
            {
                _world.Send(feet, yaw);
                _height = _footing = _rig.transform.position.y;
                _lastYaw = _rig.transform.eulerAngles.y;
                return;
            }
            _comfort.Flash();
            Transform rig = _rig.transform;
            Vector3 old = rig.position;
            float turn = Mathf.DeltaAngle(rig.eulerAngles.y, yaw);
            rig.RotateAround(_rig.Head.position, Vector3.up, turn);
            Vector3 head = _rig.Head.position;
            rig.position += new Vector3(feet.x - head.x, feet.y - rig.position.y, feet.z - head.z);
            _height = _footing = rig.position.y; falling = 0; _speed = 0;
            _terminal?.Carry(rig.position - old, turn, feet);
            _world.Props.Carry(old, rig.position, Quaternion.Euler(0, turn, 0));
            Physics.SyncTransforms();
        }

        Vector2 MovementInput()
        {
            Vector2 input = _rig.XrActive ? _rig.MoveStick : Vector2.zero;
            if (!_rig.XrActive && Keyboard.current != null && !ImagineApp.Typing)
            {
                var kb = Keyboard.current;
                input.x = (kb.dKey.isPressed || kb.rightArrowKey.isPressed ? 1 : 0) - (kb.aKey.isPressed || kb.leftArrowKey.isPressed ? 1 : 0);
                input.y = (kb.wKey.isPressed || kb.upArrowKey.isPressed ? 1 : 0) - (kb.sKey.isPressed || kb.downArrowKey.isPressed ? 1 : 0);
            }
            input = Vector2.ClampMagnitude(input + Autopilot, 1);
            return input.magnitude < 0.15f ? Vector2.zero : input;
        }

        Vector3 MovementForward()
        {
            Vector3 forward = _rig.Head.forward; forward.y = 0;
            return forward.sqrMagnitude < 0.01f ? _rig.transform.forward : forward.normalized;
        }

        float TurnInput() => _rig.XrActive ? Snap(_rig.TurnStick.x, ref _snapArmed) : 0;

        void Walk()
        {
            Transform rig = _rig.transform;
            float dt = Time.deltaTime;
            Vector3 before = rig.position;
            Vector3 pivot = new Vector3(_rig.Head.position.x, rig.position.y, _rig.Head.position.z);
            float turn = TurnInput();
            walker.enabled = false;
            if (turn != 0) rig.RotateAround(pivot, Vector3.up, turn);
            Vector3 turned = rig.position;
            Vector2 input = _world.IsDark ? Vector2.zero : MovementInput();
            Vector3 forward = MovementForward();
            if (Climb(dt, turn != 0, input)) { Settle(before, turned, pivot, turn, dt); return; }
            Field field = FieldAt(rig.position.y);
            _pace = Mathf.MoveTowards(_pace, field.Pace, 4f * dt);
            float tall = Mathf.Max(_rig.Head.position.y - rig.position.y, 0.3f * _size);
            float deep = field.Water ? Mathf.Clamp01((field.Surface - rig.position.y) / (0.85f * tall)) : 0f;
            bool weightless = !field.Water && field.HasGravity && Mathf.Abs(field.Gravity) < 0.15f, wasAfloat = _afloat;
            _afloat = deep > 0.55f || weightless;
            if (_afloat && !wasAfloat && field.Water) Sfx.Play("splash", _rig.Head.position + Vector3.down, Mathf.Clamp01(0.25f + Mathf.Abs(falling) / 10f));
            Vector3 movement = WalkDirection(forward, input) * WalkSpeed * _walkScale * _pace * Mathf.Lerp(1f, 0.6f, deep) * Mathf.Clamp(_size, 0.25f, 6) * dt;
            movement += (_drift + Carry(field, dt)) * dt;
            // `player.jump`: the right stick clicked (desktop: J); `player.fly`: the right hand points, the trigger carries them
            var keys = Keyboard.current;
            bool jump = _canJump && (_rig.XrActive ? _rig.StickClicked : keys != null && !ImagineApp.Typing && keys.jKey.wasPressedThisFrame);
            if (jump && (_footed || rig.position.y <= Underfoot() + 0.1f)) { falling = 5.2f; _jumpUntil = Time.time + 0.2f; Sfx.Play("whoosh", rig.position, 0.3f, 1.4f); }
            bool flyingNow = _canFly && (_rig.XrActive ? _rig.Trigger(true) > 0.5f && (_rig.RightGrabber == null || _rig.RightGrabber.Held == null) : keys != null && !ImagineApp.Typing && keys.leftShiftKey.isPressed);
            if (flyingNow)
            {
                Vector3 aim = _rig.XrActive ? _rig.RightHand.forward : _rig.Head.forward;
                movement += aim * 7f * dt;
                falling = Mathf.Max(falling, aim.y * 7f);
                _jumpUntil = Time.time + 0.1f;
            }
            if (Time.time < grappleUntil)
            {
                Vector3 delta = grappleTarget - new Vector3(_rig.Head.position.x, rig.position.y, _rig.Head.position.z);
                delta.y = 0;
                if (delta.magnitude < 0.15f || input.sqrMagnitude > 0) grappleUntil = 0;
                else movement = Vector3.ClampMagnitude(delta, 8 * dt);
            }
            Vector3 localHead = rig.InverseTransformPoint(_rig.Head.position);
            walker.height = Mathf.Clamp(localHead.y, 0.6f, 3f * Mathf.Max(1, _size));
            walker.radius = Mathf.Min(0.3f * Mathf.Clamp(_size, 0.25f, 6), walker.height / 2 - 0.02f);
            walker.center = new Vector3(localHead.x, walker.height / 2 + 0.01f, localHead.z);
            walker.stepOffset = Mathf.Min(KerbAhead(movement) ? World.Step : 0.15f, walker.height / 3);
            walker.enabled = true;
            if (_world.Terrain.Unsettled) _world.Terrain.PassThrough(walker);
            float ground = Underfoot();
            // Water with nothing said of it is walked on. In a zone of `water` it is not: they swim down through
            // it, and coming out of the zone's side below the surface they rise to it, and are not thrown up to it.
            float water = _world.Terrain.WaterY;
            if (float.IsNaN(water)) _surfacing = false;
            else
            {
                if (field.Water) _surfacing = rig.position.y < water - 0.05f;
                else if (rig.position.y >= water - 0.05f) _surfacing = false;
                if (field.Water) water = float.NaN;
                else if (_surfacing) water = Mathf.Min(water, rig.position.y + 3f * dt);
            }
            if (!float.IsNaN(water)) ground = Mathf.Max(ground, water);
            float pull = field.Pull(Mathf.Abs(Physics.gravity.y)) - field.Push.y;      // an updraught bears them up
            bool down = _footed || rig.position.y <= ground + 0.08f;
            if (_afloat && Time.time >= _jumpUntil || field.Water && !down) Swim(field, pull, tall, deep, input, dt);
            else if (Time.time < _jumpUntil) falling -= (field.HasGravity ? pull : 9.81f) * dt;
            else if (pull < 0f) falling = Lifted(falling, pull, 6f, dt);
            else falling = down ? -0.5f : Mathf.Max(falling - pull * dt, -20);
            if (rig.position.y < ground - 0.05f) movement.y = ground - rig.position.y;
            else movement.y = falling * dt;
            Physics.SyncTransforms();
            CollisionFlags touched = walker.Move(movement);
            _footed = (touched & CollisionFlags.Below) != 0;
            if ((touched & CollisionFlags.Above) != 0) falling = Mathf.Min(falling, 0f);
            if (_drift != Vector3.zero)
                _drift = (touched & CollisionFlags.Sides) != 0 ? Vector3.zero
                    : down && !_afloat ? Vector3.MoveTowards(_drift, Vector3.zero, 12f * dt) : _drift * Mathf.Exp(-(field.Water ? 2f : 0.3f) * dt);
            // moved by something other than their own stick: a fall, a fling, a lift
            _carried = (_drift + _current).magnitude + (falling < -3f || pull < 0f ? Mathf.Abs(falling) : 0f);
            // Terrain is also an analytic surface when no terrain collider has finished generating.
            ground = Underfoot();
            if (!float.IsNaN(water)) ground = Mathf.Max(ground, water);
            if (rig.position.y < ground) { rig.position += Vector3.up * (ground - rig.position.y); falling = 0; }
            // ground being lowered under them takes them down with it: the old collider would hold them, then drop them
            else if (down && _world.Terrain.Unsettled && !_afloat && falling <= 0f && before.y - ground < 0.3f)
            { rig.position += Vector3.up * (ground - rig.position.y); falling = 0; }
            Settle(before, turned, pivot, turn, dt);
        }

        /// <summary>However they moved on foot: kept inside the world, the terminal brought along, and what tells them they moved.</summary>
        void Settle(Vector3 before, Vector3 turned, Vector3 pivot, float turn, float dt)
        {
            Transform rig = _rig.transform;
            Vector3 headNow = _rig.Head.position;
            Vector2 edge = new Vector2(headNow.x, headNow.z);
            if (edge.magnitude > World.Radius - 8) { Vector2 safe = edge.normalized * (World.Radius - 8); rig.position += new Vector3(safe.x - headNow.x, 0, safe.y - headNow.z); }
            _height = _footing = rig.position.y;
            _onDeck = false;
            // hauled along by their own hands is not being moved: no steps, no wind, no narrowed view
            _speed = dt > 0 && !_climbing ? new Vector2(rig.position.x - turned.x, rig.position.z - turned.z).magnitude / dt : 0;
            if (_terminal != null && (rig.position != before || turn != 0)) _terminal.Carry(rig.position - turned, turn, pivot + rig.position - turned);
            _comfort.Fade(_world.Structures.HeadBlocked(_rig.Head.position) ? 1 : 0);
            if (dt > 0) Liven(dt, 0, _rig.XrActive);
        }

        /// <summary>Everything that tells the user they are moving, other than the world going past.</summary>
        void Liven(float dt, float turnRate, bool xr)
        {
            Transform rig = _rig.transform;
            float speed = Mathf.Abs(_speed);
            float top = Riding ? _top : WalkSpeed * Mathf.Clamp(_size, 0.25f, 6f);
            float pace = Mathf.Clamp01(speed / Mathf.Max(top, 0.1f));
            float accel = (_speed - _lastSpeed) / dt;
            _lastSpeed = _speed;
            _turnRate = Mathf.Lerp(_turnRate, turnRate, 1f - Mathf.Exp(-dt * 8f));
            bool rails = Riding && _route != null;
            bool flying = Riding && _def.FliesRidden;
            bool machine = Riding && _def.Category == "vehicles";
            bool grounded = _altitude < 0.5f && _railHeight < 0.5f && _hoist < 0.5f && (Riding || !_afloat) && (_world.Terrain.HasGround || _world.Structures.Contains(_rig.Head.position));

            // comfort: the faster the user is carried or turned, the narrower their view
            float narrow = 0f;
            if (xr)
            {
                float turning = Mathf.Clamp01(Mathf.Abs(_turnRate) / 60f);
                if (rails) narrow = 0.35f + 0.3f * pace;
                else if (Riding) narrow = 0.3f * pace + 0.4f * turning;
                else narrow = 0.5f * pace + 0.45f * turning;
            }
            if (xr) narrow = Mathf.Max(narrow, 0.5f * Mathf.Clamp01(_carried / 6f));
            _comfort?.Set(narrow, dt);

            // the air going past, once there is enough speed to hear it
            Play(_rush, Mathf.Clamp01((speed - 3.5f) / 12f) * 0.45f, 0.8f + 0.5f * pace, dt);
            // an engine climbs through its gears: the pitch rises within each one and drops at the change
            float rev = pace;
            if (_model != null && !_model.Flies && machine) { float gears = 5f, g = Mathf.Abs(_model.Speed) / Mathf.Max(_model.Top / gears, 0.5f); rev = Mathf.Clamp01(0.25f + 0.75f * (g - Mathf.Floor(g))) * 0.7f + pace * 0.3f; }
            Play(_engine, machine ? 0.14f + 0.2f * pace : 0f, 0.75f + 1.05f * rev, dt);
            if (_model != null && Mathf.Abs(_model.Side) > 3f && Time.time > _skidAt) { _skidAt = Time.time + 0.35f; Sfx.Play("screech", rig.position, Mathf.Clamp01(Mathf.Abs(_model.Side) / 10f), Random.Range(0.9f, 1.1f)); }

            if (!Riding)
            {
                // footsteps
                if (grounded && speed > 0.3f)
                {
                    _stepped += speed * dt;
                    if (_stepped > 0.8f * Mathf.Clamp(_size, 0.4f, 3f))
                    {
                        _stepped = 0f;
                        Vector3 head = _rig.Head.position;
                        _world.Ambience.Sound.UserStep(new Vector3(head.x, rig.position.y, head.z), _size);
                    }
                }
                return;
            }

            // The ride leans and pitches around the user, who stays level: a car rolls out of a bend
            // and squats when it pulls away, an animal leans in, and anything that flies banks.
            float roll = flying ? Mathf.Clamp(-_turnRate * 0.35f, -22f, 22f)
                : machine ? Mathf.Clamp(_turnRate * 0.06f * pace, -3.5f, 3.5f)
                : Mathf.Clamp(-_turnRate * 0.1f * pace, -8f, 8f);
            float tilt = machine && !flying ? Mathf.Clamp(-accel * 0.35f, -2.5f, 3f) : 0f;
            _roll = Mathf.Lerp(_roll, roll, 1f - Mathf.Exp(-dt * 5f));
            _tilt = Mathf.Lerp(_tilt, tilt, 1f - Mathf.Exp(-dt * 5f));

            float bob = 0f;
            if (flying)
            {
                // wings beat (or a balloon drifts): a slow heave, with the sound of each beat
                float every = machine ? 4f : 0.95f;
                _beat += dt / every;
                if (_beat >= 1f)
                {
                    _beat -= 1f;
                    if (!machine) Sfx.Play("flap", rig.position, 0.5f, Random.Range(0.9f, 1.1f));
                }
                bob = -Mathf.Cos(_beat * 2f * Mathf.PI) * (machine ? 0.08f : 0.16f);
            }
            else if (machine)
            {
                bob = Mathf.Sin(Time.time * 31f) * 0.004f * (0.4f + pace);
            }
            else if (!rails)
            {
                // an animal: its legs step, its back rises and falls, and its feet can be heard
                float stride = Mathf.Max(_legs * 0.3f, 0.05f);
                _gait += dt * Mathf.Min(Mathf.PI * speed / (2f * stride), 13f);
                bob = Mathf.Abs(Mathf.Cos(_gait)) * 0.06f * pace;
                if (_legs > 0f && _body != null)
                {
                    _bodyProps.SetVector(GaitId, new Vector4(_gait, stride * Mathf.Clamp01(speed / 1.5f), _legs, _fourLegs));
                    _body.SetPropertyBlock(_bodyProps);
                }
                if (grounded && speed > 0.3f)
                {
                    _stepped += dt * Mathf.Min(Mathf.PI * speed / (2f * stride), 13f);
                    if (_stepped > Mathf.PI * 0.5f)
                    {
                        _stepped = 0f;
                        Sfx.Play("hoof", rig.position, 0.3f + 0.3f * pace, Random.Range(0.85f, 1.2f));
                    }
                }
            }
            // a machine under way is felt in the hand that steers it
            _rumbleDue -= dt;
            if (machine && grounded && speed > 1f && _rumbleDue <= 0f)
            {
                _rumbleDue = 0.11f;
                _rig.Haptic(true, 0.04f + 0.1f * pace, 0.03f);
            }
            _visual.transform.localPosition = _visualHome + Vector3.up * bob;
            if (_model != null && _route == null) _visual.transform.localRotation = Quaternion.Euler(_model.VisualPitch + _tilt * 0.3f, 0f, _model.VisualRoll);
            else _visual.transform.localRotation = Quaternion.Euler(_tilt, 0f, _roll);
            if (_guns != null) _visual.transform.localRotation *= _guns.Rock;
            else if (_def.Recoil > 0f) _visual.transform.localRotation *= _magazine.Rock(_def);

            // dust from the ground, or spray from the water, behind anything moving along it
            _dustDue -= dt;
            if (_dust != null && grounded && !rails && !flying && speed > 2.5f && _dustDue <= 0f)
            {
                _dustDue = 0.06f;
                Bounds b = _def.Bounds;
                float wide = Mathf.Clamp(b.extents.x, 0.4f, 1.6f);
                float ground = Below(rig.position, _world.Terrain.HeightAt(rig.position.x, rig.position.z)), water = _world.Terrain.WaterY;
                bool afloat = !float.IsNaN(water) && water > ground;
                Vector3 back = rig.position - rig.forward * (b.extents.z * 0.8f) + rig.right * Random.Range(-wide, wide) * 0.8f;
                back.y = (afloat ? water : ground) + 0.15f;
                var puff = new ParticleSystem.EmitParams
                {
                    position = back,
                    velocity = -rig.forward * (speed * 0.08f) + Vector3.up * Random.Range(0.3f, 0.9f) + Random.insideUnitSphere * 0.4f,
                    startSize = Random.Range(0.5f, 1.1f) * wide,
                    startLifetime = Random.Range(0.8f, 1.4f),
                    startColor = afloat ? new Color(0.9f, 0.96f, 1f, 0.4f) : new Color(0.72f, 0.66f, 0.56f, 0.22f + 0.12f * pace),
                };
                _dust.Emit(puff, 1);
            }
        }

        float _skidAt;

        static float GripOf(string surface)
        {
            switch (surface)
            {
                case "ice": return 0.15f;
                case "snow": return 0.35f;
                case "sand": case "mud": case "swamp": return 0.5f;
                case "grass": case "dry_grass": case "fairway": case "green": case "forest_floor": return 0.6f;
                case "dirt": case "gravel": return 0.7f;
                case "glass": case "metal": return 0.5f;
                default: return 1f;
            }
        }

        /// <summary>The controls, as the drive model wants them. Hands on the steering wheel steer, if there is one and they are on it.</summary>
        DriveInput ReadDrive(bool xr)
        {
            var input = new DriveInput();
            if (xr)
            {
                Vector2 left = _rig.MoveStick, right = _rig.TurnStick;
                bool rightFree = _rig.RightGrabber == null || _rig.RightGrabber.Held == null, leftFree = _rig.LeftGrabber == null || _rig.LeftGrabber.Held == null;
                input.Throttle = rightFree ? _rig.Trigger(true) : 0f;
                input.Brake = leftFree ? _rig.Trigger(false) : 0f;
                input.Steer = Dead(left.x);
                input.Pitch = Dead(right.y);
                input.Roll = Dead(right.x);
                input.Lift = Dead(right.y);
                input.Yaw = Dead(right.x);
                input.ThrottleAxis = Dead(left.y);
                input.Move = new Vector2(Dead(left.x), Dead(left.y));
            }
            var kb = Keyboard.current;
            if (!xr && kb != null && !ImagineApp.Typing)
            {
                float ws = (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f);
                float ad = (kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f);
                float ud = (kb.upArrowKey.isPressed ? 1f : 0f) - (kb.downArrowKey.isPressed ? 1f : 0f);
                float lr = (kb.rightArrowKey.isPressed ? 1f : 0f) - (kb.leftArrowKey.isPressed ? 1f : 0f);
                bool flying = _model != null && (_model.Kind == "plane" || _model.Kind == "glider");
                bool hovering = _model != null && (_model.Kind == "heli" || _model.Kind == "hover" || _model.Kind == "space");
                if (flying) { input.Pitch = -ws; input.Roll = ad; input.ThrottleAxis = ud; input.Steer = lr; }
                else if (hovering) { input.Move = new Vector2(ad, ws); input.Lift = ud; input.Yaw = lr; }
                else { input.Throttle = Mathf.Max(0f, ws); input.Brake = Mathf.Max(0f, -ws); input.Steer = ad; input.Handbrake = kb.leftShiftKey.isPressed; }
            }
            if (Autopilot != Vector2.zero) { input.Throttle = Mathf.Max(0f, Autopilot.y); input.Brake = Mathf.Max(0f, -Autopilot.y); input.Steer = Autopilot.x; input.Move = Autopilot; }
            float hands = WheelHands();
            if (!float.IsNaN(hands)) input.Steer = hands;
            return input;
        }

        static float Dead(float v) => Mathf.Abs(v) < 0.12f ? 0f : v;

        /// <summary>
        /// Gripping the steering wheel with either hand and turning it steers: the angle the hands have
        /// gone round the wheel's axis since they took hold, as a fraction of a third of a turn.
        /// NaN when no hand is on the wheel.
        /// </summary>
        float WheelHands()
        {
            if (_wheel == null || !_rig.XrActive) return float.NaN;
            Vector3 axis = _wheel.parent != null ? _wheel.parent.TransformDirection(_wheelPart.Axis) : Vector3.up;
            float sum = 0f;
            int held = 0;
            foreach (bool right in new[] { false, true })
            {
                Transform hand = right ? _rig.RightHand : _rig.LeftHand;
                Grabber grabber = right ? _rig.RightGrabber : _rig.LeftGrabber;
                if (hand == null || _rig.Grip(right) < 0.55f || (grabber != null && grabber.Held != null)) continue;
                Vector3 off = hand.position - _wheel.position;
                if (off.magnitude > 0.35f) continue;
                Vector3 flat = Vector3.ProjectOnPlane(off, axis);
                Vector3 up = Vector3.ProjectOnPlane(_rig.transform.up, axis);
                if (flat.sqrMagnitude < 0.0004f || up.sqrMagnitude < 0.0004f) continue;
                sum += Vector3.SignedAngle(up, flat, axis);
                held++;
            }
            if (held == 0) { _wheelHeld = -999f; return float.NaN; }
            float angle = sum / held;
            if (_wheelHeld < -900f) { _wheelHeld = angle; _wheelStart = angle; _wheelSteer = _model != null ? _model.SteerAngle / 35f : 0f; }
            return Mathf.Clamp(_wheelSteer - Mathf.DeltaAngle(_wheelStart, angle) / 120f, -1f, 1f);
        }

        static readonly System.Collections.Generic.List<Vector3> FixedGuns = new System.Collections.Generic.List<Vector3>();

        /// <summary>A vehicle that `fires` shoots from its guns, those on a turret the way it points and the rest along the nose: B on anything that drives, the right trigger on anything that flies.</summary>
        void FireMounted(in DriveInput input, bool xr)
        {
            if (Guns == null) return;
            var kb = Keyboard.current;
            bool pressed = xr ? (Guns == "trigger" ? _rig.Trigger(true) > 0.6f : _rig.AltPressed)
                              : kb != null && !ImagineApp.Typing && (kb.fKey.isPressed || (Mouse.current != null && Mouse.current.leftButton.isPressed));
            if (pressed && Time.time - _gunAt >= FireEvery && Volley()) _gunAt = Time.time;
        }

        float FireEvery => Mathf.Max(_def.FireEvery, 0.05f);

        /// <summary>What fires the guns of what is ridden, for whoever wears a headset: `b`, one press at a time, on anything that drives, `trigger` on anything that flies. Null: there is nothing to fire.</summary>
        internal string Guns => _def == null || !_def.HasMuzzle || _model == null && _guns == null ? null : _model != null && _model.Flies ? "trigger" : "b";

        /// <summary>
        /// B was pressed in a headset at that moment of its clock, in seconds: presses that reach the Mac together are as far apart as they were made. One that comes
        /// before the gun can fire again does nothing, as here. False: there is nothing that B fires.
        /// </summary>
        internal bool FireFromHeadset(double at)
        {
            if (Guns != "b") return false;
            if (System.Math.Abs(at - _firedAt) >= FireEvery && Volley()) _firedAt = at;
            return true;
        }

        /// <summary>A shot from each of its guns, unless there is none left in them.</summary>
        bool Volley()
        {
            Transform v = _visual.transform;
            if (!_magazine.Take(_def, v.position)) return false;
            Color shot = _def.ShotColored ? _def.ShotColor : Pal.Neon;
            var guns = FixedGuns;
            guns.Clear();
            foreach (var mark in _def.Marks) if (mark.Key == "gun") guns.Add(mark.Value);
            if (guns.Count == 0 && _guns == null) guns.Add(new Vector3(0f, _def.Bounds.center.y, _def.Bounds.max.z + 0.3f));
            Vector3 aim = v.forward;
            foreach (Vector3 g in guns) _world.Props.Fire(v.TransformPoint(g) + aim * 0.4f, aim, shot, _def, null, carried: _model != null ? Mathf.Max(_model.Speed, 0f) * _pace : 0f);
            if (_guns != null) _guns.Fire(shot);
            else _rig.Haptic(true, 0.6f + 0.4f * _def.Recoil, 0.05f + 0.1f * _def.Recoil);
            return true;
        }

        /// <summary>The dashboard: speed and gear on the ground; airspeed, height and throttle in the air.</summary>
        void Gauge()
        {
            if (Time.time < _gaugeAt || _world.Play == null) return;
            _gaugeAt = Time.time + 0.2f;
            int kmh = Mathf.RoundToInt(Mathf.Abs(_model.Speed) * _pace * 3.6f);
            _world.Play.Gauge = _model.Flies
                ? kmh + " km/h   alt " + Mathf.RoundToInt(_model.Altitude) + " m" + (_model.Kind == "plane" ? "   thr " + Mathf.RoundToInt(_model.ThrottleLever * 100f) + "%" : "")
                : kmh + " km/h   " + _model.Gear;
        }

        /// <summary>Fades a looping sound towards a volume; silent loops are paused rather than left running.</summary>
        static void Play(AudioSource source, float volume, float pitch, float dt)
        {
            if (source == null || source.clip == null) return;
            source.volume = Mathf.MoveTowards(source.volume, volume, dt * 0.8f);
            source.pitch = pitch;
            bool audible = source.volume > 0.004f;
            if (audible && !source.isPlaying) source.Play();
            else if (!audible && source.isPlaying) source.Pause();
        }
    }
}
