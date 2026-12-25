using UnityEngine;
using UnityEngine.InputSystem;

namespace ImagineVR
{
    /// <summary>
    /// Dedicated read-only spectator camera rendering the Mac's local HostWorld (#287 #315).
    /// Zero colliders, rigidbodies, triggers, audio listeners, MainCamera/Player tags or simulation writes.
    /// Allocates its RenderTexture lazily and releases it immediately when hidden, minimized or revoked.
    /// </summary>
    public sealed class SpectatorCamera : MonoBehaviour
    {
        public enum ViewMode { Follow, Free, Tabletop, Eyes, Rover }

        public const int DefaultWidth = 960, DefaultHeight = 540;
        const float FollowDistance = 4.2f, FollowHeight = 2.0f, FollowSmooth = 7f, FollowTurn = 1.5f, ProbeRadius = 0.25f;
        const float Nearest = 0.35f, Furthest = 4f;     // how much of that distance somebody can choose
        const float EyesSmooth = 13f, EyesFov = 76f, WorldFov = 62f;
        const float MinTabletop = 3f, MaxTabletop = 180f;
        const float FastInterval = 1f / 30f, SlowInterval = 1f / 15f;
        const float SpikeThreshold = 0.045f, RecoverThreshold = 0.025f;

        Camera _cam;
        RenderTexture _target;
        World _world;
        Proxy _wearer;
        SpectatorFigure _figure;
        ViewMode _mode = ViewMode.Eyes;
        bool _eyesReady;
        ViewMode _before = ViewMode.Eyes;       // where it looked from until it got behind the rover
        Vector3 _carAt;
        float _carYaw;
        bool _carHeld;
        uint _eyesCut;
        int _eyesRide;
        float _eyesYaw, _eyesPitch;
        Vector3 _freePos = new Vector3(0f, 3.2f, -6f);
        float _freeYaw, _freePitch = 12f, _tabletopSpan = 16f;
        Vector3 _tabletopCenter = Vector3.zero;
        Vector3 _lastFocus = new Vector3(0f, 1.4f, 0f);
        bool _visible, _paused, _degraded;
        float _followYaw, _followScale = 1f;
        float _nextRender, _slowTime, _goodTime;

        public ViewMode Mode => _mode;
        /// <summary>The toy car that is driven from here, or null (#289); and that the keys which fly this camera drive that just now.</summary>
        public System.Func<RoverCar> Car;
        public bool KeysTaken;
        public bool Visible => _visible;
        public bool Paused => _paused;
        public bool Degraded => _degraded;
        public bool Tracking => _wearer != null && _wearer.Here;
        public string ModeName => _mode switch
        {
            ViewMode.Eyes => "Through their eyes",
            ViewMode.Free => "Free flight",
            ViewMode.Rover => "Behind the rover",
            _ => _mode.ToString()
        };
        public RenderTexture Texture => _visible ? _target : null;
        public Camera Camera => _cam;

        public static SpectatorCamera Of(Transform parent, World world, Proxy wearer)
        {
            var go = new GameObject("Spectator camera");
            go.transform.SetParent(parent, false);
            var it = go.AddComponent<SpectatorCamera>();
            it.Init(world, wearer);
            return it;
        }

        void Init(World world, Proxy wearer)
        {
            _world = world;
            _wearer = wearer;
            // Strictly non-interactive camera: untagged, no AudioListener, no Collider/Rigidbody.
            _cam = gameObject.AddComponent<Camera>();
            _cam.enabled = false;
            // The world as the headset draws it, sky and all, and nothing of the app's own screens, which stand in the same space.
            _cam.clearFlags = CameraClearFlags.Skybox;
            _cam.backgroundColor = Color.black;
            _cam.cullingMask = ~(1 << HostLook.Layer);
            _cam.farClipPlane = 3000f;
            _cam.allowHDR = false;
            Lens();
            _figure = new SpectatorFigure(transform);
            ReturnToPlayer();
        }

        public void SetMode(ViewMode mode)
        {
            if (mode == ViewMode.Rover && Car?.Invoke() == null) return;
            bool changesEyes = mode != _mode && (mode is ViewMode.Eyes or ViewMode.Rover || _mode is ViewMode.Eyes or ViewMode.Rover);
            if (mode == ViewMode.Rover && _mode != mode) (_before, _carYaw, _carHeld) = (_mode, Car().Looks.transform.eulerAngles.y, false);
            _mode = mode;
            Lens();
            if (mode == ViewMode.Tabletop) FrameTabletop();
            if (changesEyes)
            {
                _eyesReady = false;
                if (Tracking) _lastFocus = _wearer.Head.position;
                PositionImmediate();
                PlaceFigure(0f);
            }
        }

        void Lens()
        {
            _cam.fieldOfView = _mode == ViewMode.Eyes ? EyesFov : WorldFov;
            _cam.nearClipPlane = _mode == ViewMode.Eyes ? 0.04f : _mode == ViewMode.Rover ? 0.03f : 0.1f;
        }

        public void SetPaused(bool paused) => _paused = paused;

        public void SetVisible(bool visible)
        {
            if (_visible == visible) return;
            _visible = visible;
            if (!visible)
            {
                ReleaseTarget();
                _figure.Hide();
                if (_cam != null) { _cam.targetTexture = null; _cam.enabled = false; }
                return;
            }
            EnsureTarget();
            _nextRender = 0f;
            _eyesReady = false;
            PositionImmediate();
            PlaceFigure(0f);
        }

        public void ReturnToPlayer()
        {
            if (_wearer != null && _wearer.Known)
            {
                _lastFocus = _wearer.Head != null ? _wearer.Head.position : _wearer.Feet + Vector3.up * 1.4f;
                float yaw = _wearer.Head != null ? _wearer.Head.eulerAngles.y : _wearer.transform.eulerAngles.y;
                Vector3 back = Quaternion.Euler(0f, yaw, 0f) * Vector3.back;
                _freePos = _lastFocus + back * FollowDistance + Vector3.up * FollowHeight;
                _freeYaw = yaw;
                _freePitch = 14f;
            }
            else
            {
                _lastFocus = new Vector3(0f, 1.4f, 0f);
                _freePos = new Vector3(0f, 3.2f, -6f);
                _freeYaw = 0f;
                _freePitch = 14f;
            }
            FrameTabletop();
            _eyesReady = false;
            PositionImmediate();
        }

        /// <summary>Trackpad / pointer drag input for Free or Tabletop modes. Never touches gameplay state.</summary>
        public void Orbit(Vector2 deltaDegrees)
        {
            if (_paused || !_visible || _mode is ViewMode.Eyes or ViewMode.Follow or ViewMode.Rover) return;
            _freeYaw += deltaDegrees.x;
            _freePitch = Mathf.Clamp(_freePitch - deltaDegrees.y, -80f, 80f);
        }

        public void Pan(Vector2 delta)
        {
            if (_paused || !_visible || _mode is ViewMode.Eyes or ViewMode.Follow or ViewMode.Rover) return;
            if (_mode == ViewMode.Tabletop)
            {
                Vector3 right = Quaternion.Euler(0f, _freeYaw, 0f) * Vector3.right;
                Vector3 fwd = Quaternion.Euler(0f, _freeYaw, 0f) * Vector3.forward;
                float scale = Mathf.Max(0.01f, _tabletopSpan * 0.04f);
                _tabletopCenter += (right * delta.x + fwd * delta.y) * scale;
            }
            else
            {
                _freePos += transform.right * delta.x + transform.up * delta.y;
            }
        }

        public void Zoom(float delta)
        {
            if (_paused || !_visible || _mode is ViewMode.Eyes or ViewMode.Rover) return;
            if (_mode == ViewMode.Tabletop)
                _tabletopSpan = Mathf.Clamp(_tabletopSpan * (1f - delta * 0.1f), MinTabletop, MaxTabletop);
            else if (_mode == ViewMode.Follow)
                _followScale = Mathf.Clamp(_followScale * (1f - delta * 0.1f), Nearest, Furthest);
            else
                _freePos += transform.forward * (delta * 0.6f);
        }

        void EnsureTarget()
        {
            if (_target != null) return;
            _target = new RenderTexture(DefaultWidth, DefaultHeight, 16, RenderTextureFormat.ARGB32)
            {
                name = "SpectatorTarget",
                hideFlags = HideFlags.HideAndDontSave
            };
            _target.Create();
            if (_cam != null) _cam.targetTexture = _target;
        }

        void ReleaseTarget()
        {
            if (_target == null) return;
            if (_cam != null) _cam.targetTexture = null;
            _target.Release();
            Destroy(_target);
            _target = null;
        }

        void FrameTabletop()
        {
            // what was built, and whoever plays in it: the ground and what grows on it by itself go on for hundreds of metres, and say nothing of where to look
            var bounds = new Bounds(_lastFocus, Vector3.one * 8f);
            if (_world != null)
            {
                foreach (Group g in _world.Objects.Groups)
                {
                    if (g.Id != null && g.Id.StartsWith(World.Cover)) continue;
                    foreach (MeshRenderer r in g.Renderers) if (r != null && r.enabled) bounds.Encapsulate(r.bounds);
                }
                foreach (Prop p in _world.Props.All) if (p != null) bounds.Encapsulate(p.transform.position);
            }
            _tabletopCenter = bounds.center;
            float maxDim = Mathf.Max(bounds.size.x, bounds.size.z, 1f);
            _tabletopSpan = Mathf.Clamp(maxDim * 1.15f, MinTabletop, MaxTabletop);
        }

        void PlaceFigure(float dt)
        {
            if (_visible && Tracking) _figure.Place(_wearer, _mode, transform.position, dt);
            else _figure.Hide();
        }

        void LateUpdate()
        {
            if (!_visible || _cam == null || _target == null) return;
            float dt = Time.unscaledDeltaTime;
            AdaptCadence(dt);
            if (!Tracking) _eyesReady = false;
            if (_mode == ViewMode.Rover && Car?.Invoke() == null) SetMode(_before);      // it has gone, and this view with it
            if (!_paused)
            {
                if (_mode == ViewMode.Free) ReadFreeKeys(dt);
                StepPose(dt);
            }
            PlaceFigure(dt);
            float now = Time.unscaledTime;
            if (now >= _nextRender)
            {
                _nextRender = now + (_degraded ? SlowInterval : FastInterval);
                _figure.Draw(_cam);
            }
        }

        void AdaptCadence(float dt)
        {
            // Hysteresis prevents rapid toggling between 30 Hz and 15 Hz (#315).
            if (dt > SpikeThreshold)
            {
                _slowTime += dt;
                _goodTime = 0f;
                if (_slowTime > 0.75f) _degraded = true;
            }
            else if (dt < RecoverThreshold)
            {
                _goodTime += dt;
                _slowTime = 0f;
                if (_goodTime > 2.0f) _degraded = false;
            }
        }

        void ReadFreeKeys(float dt)
        {
            Keyboard kb = Keyboard.current;
            if (kb == null || KeysTaken) return;
            float speed = (kb.leftShiftKey.isPressed ? 12f : 5f) * dt;
            Vector3 move = Vector3.zero;
            if (kb.wKey.isPressed) move += transform.forward;
            if (kb.sKey.isPressed) move -= transform.forward;
            if (kb.dKey.isPressed) move += transform.right;
            if (kb.aKey.isPressed) move -= transform.right;
            if (kb.eKey.isPressed) move += Vector3.up;
            if (kb.qKey.isPressed) move -= Vector3.up;
            _freePos += move * speed;
            float turn = 75f * dt;
            // (not the arrows: they go from one button of the screens to the next)
            if (kb.jKey.isPressed) _freeYaw -= turn;
            if (kb.lKey.isPressed) _freeYaw += turn;
            if (kb.iKey.isPressed) _freePitch = Mathf.Clamp(_freePitch - turn, -80f, 80f);
            if (kb.kKey.isPressed) _freePitch = Mathf.Clamp(_freePitch + turn, -80f, 80f);
        }

        void PositionImmediate() => StepPose(10f);

        void StepPose(float dt)
        {
            if (_mode == ViewMode.Eyes)
            {
                StepEyes(dt);
            }
            else if (_mode == ViewMode.Rover)
            {
                StepRover(dt);
            }
            else if (_mode == ViewMode.Follow)
            {
                if (_wearer != null && _wearer.Here && _wearer.Head != null)
                    _lastFocus = _wearer.Head.position;
                float yaw = _wearer != null && _wearer.Head != null ? _wearer.Head.eulerAngles.y : _freeYaw;
                // whoever wears it looks about all the time, and a picture that swung round with each look could not be watched
                _followYaw = Mathf.LerpAngle(_followYaw, yaw, Mathf.Clamp01(dt * FollowTurn));
                Vector3 back = Quaternion.Euler(0f, _followYaw, 0f) * Vector3.back;
                Vector3 wanted = _lastFocus + (back * FollowDistance + Vector3.up * FollowHeight) * _followScale;
                Vector3 dir = wanted - _lastFocus;
                float dist = dir.magnitude;
                if (dist > 0.05f && Physics.SphereCast(_lastFocus, ProbeRadius, dir / dist, out RaycastHit hit, dist, ~0, QueryTriggerInteraction.Ignore))
                    wanted = _lastFocus + (dir / dist) * Mathf.Max(0.4f, hit.distance - 0.15f);
                float t = Mathf.Clamp01(dt * FollowSmooth);
                transform.position = Vector3.Lerp(transform.position, wanted, t);
                Vector3 lookDir = _lastFocus - transform.position;
                if (lookDir.sqrMagnitude > 0.01f)
                    transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(lookDir.normalized, Vector3.up), t);
            }
            else if (_mode == ViewMode.Free)
            {
                transform.position = _freePos;
                transform.rotation = Quaternion.Euler(_freePitch, _freeYaw, 0f);
            }
            else
            {
                float height = _tabletopSpan * 0.85f;
                Vector3 back = Quaternion.Euler(0f, _freeYaw, 0f) * Vector3.back;
                Vector3 pos = _tabletopCenter + back * (_tabletopSpan * 0.55f) + Vector3.up * height;
                float t = Mathf.Clamp01(dt * FollowSmooth);
                transform.position = Vector3.Lerp(transform.position, pos, t);
                transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation((_tabletopCenter - pos).normalized, Vector3.up), t);
            }
        }

        /// <summary>
        /// Low behind the car, a little slower round a bend than it is. In a hand it goes up and down and round faster than anybody could watch: then this stays where
        /// it is and looks at it, and comes after only when it is carried off.
        /// </summary>
        void StepRover(float dt)
        {
            RoverCar car = Car?.Invoke();
            if (car == null) return;
            Transform at = car.Looks.transform;
            bool leaps = dt >= 1f || (at.position - _carAt).sqrMagnitude > 4f && !car.Held;
            _carAt = leaps ? at.position : Vector3.Lerp(_carAt, at.position, 1f - Mathf.Exp(-dt * (car.Held ? 5f : 16f)));
            Vector3 wanted, sees;
            if (car.Held)
            {
                Vector3 off = transform.position - _carAt;
                float up = Mathf.Clamp(off.y, -0.35f, 0.7f);
                off.y = 0f;
                if (off.sqrMagnitude < 0.0001f) off = Quaternion.Euler(0f, _carYaw, 0f) * Vector3.back;
                wanted = _carAt + off.normalized * Mathf.Clamp(off.magnitude, 1f, 1.7f) + Vector3.up * up;
                (sees, _carHeld) = (_carAt, true);
            }
            else
            {
                if (!car.Flies) _carYaw = leaps ? at.eulerAngles.y : Mathf.LerpAngle(_carYaw, at.eulerAngles.y, 1f - Mathf.Exp(-dt * (_carHeld ? 1.5f : 4.5f)));
                if (Mathf.Abs(Mathf.DeltaAngle(_carYaw, at.eulerAngles.y)) < 10f) _carHeld = false;
                Vector3 ahead = Quaternion.Euler(0f, _carYaw, 0f) * Vector3.forward;
                wanted = _carAt - ahead * 0.6f + Vector3.up * 0.3f;
                sees = _carAt + ahead * 0.3f + Vector3.up * 0.09f;
            }
            Vector3 from = _carAt + Vector3.up * 0.14f, way = wanted - from;
            float far = way.magnitude;
            if (!car.Held && Physics.SphereCast(from, 0.04f, way / far, out RaycastHit hit, far, ~0, QueryTriggerInteraction.Ignore)) wanted = from + way / far * Mathf.Max(0.12f, hit.distance - 0.02f);
            float ground = _world.SurfaceHeight(wanted.x, wanted.z) + 0.07f;
            if (wanted.y < ground) wanted.y = ground;
            float soft = leaps ? 1f : 1f - Mathf.Exp(-dt * (car.Held ? 2.5f : _carHeld ? 3f : 12f));
            transform.position = Vector3.Lerp(transform.position, wanted, soft);
            Vector3 look = sees - transform.position;
            if (look.sqrMagnitude > 0.0001f) transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(look, Vector3.up), leaps ? 1f : 1f - Mathf.Exp(-dt * (car.Held ? 5f : 12f)));
        }

        void StepEyes(float dt)
        {
            if (!Tracking) { _eyesReady = false; return; }

            Transform head = _wearer.Head;
            Vector3 forward = head.forward;
            bool cut = !_eyesReady || _eyesCut != _wearer.PoseCut || _eyesRide != _wearer.Ride;
            _eyesReady = true;
            (_eyesCut, _eyesRide) = (_wearer.PoseCut, _wearer.Ride);

            // Filter heading and pitch independently to keep a level horizon. Straight up or down
            // has no heading, so keep the last one as the wearer looks through the vertical.
            float yaw = forward.x * forward.x + forward.z * forward.z > 0.0001f
                ? Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg
                : cut ? _wearer.transform.eulerAngles.y : _eyesYaw;
            float pitch = Mathf.Asin(Mathf.Clamp(-forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            float blend = cut ? 1f : 1f - Mathf.Exp(-dt * EyesSmooth);
            _eyesYaw = Mathf.LerpAngle(_eyesYaw, yaw, blend);
            _eyesPitch = Mathf.Lerp(_eyesPitch, pitch, blend);
            transform.SetPositionAndRotation(Vector3.Lerp(transform.position, head.position, blend),
                Quaternion.Euler(_eyesPitch, _eyesYaw, 0f));
        }

        void OnDestroy()
        {
            ReleaseTarget();
            _figure?.Release();
        }
    }
}
