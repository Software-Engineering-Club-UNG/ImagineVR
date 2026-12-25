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
        public enum ViewMode { Follow, Free, Tabletop }

        public const int DefaultWidth = 960, DefaultHeight = 540;
        const float FollowDistance = 4.2f, FollowHeight = 2.0f, FollowSmooth = 7f, ProbeRadius = 0.25f;
        const float MinTabletop = 3f, MaxTabletop = 180f;
        const float FastInterval = 1f / 30f, SlowInterval = 1f / 15f;
        const float SpikeThreshold = 0.045f, RecoverThreshold = 0.025f;

        Camera _cam;
        RenderTexture _target;
        World _world;
        Proxy _wearer;
        GameObject _proxyRoot;
        Material _proxyMat;
        ViewMode _mode = ViewMode.Follow;
        Vector3 _freePos = new Vector3(0f, 3.2f, -6f);
        float _freeYaw, _freePitch = 12f, _tabletopSpan = 16f;
        Vector3 _tabletopCenter = Vector3.zero;
        Vector3 _lastFocus = new Vector3(0f, 1.4f, 0f);
        bool _visible, _paused, _degraded;
        float _nextRender, _slowTime, _goodTime;

        public ViewMode Mode => _mode;
        public bool Visible => _visible;
        public bool Paused => _paused;
        public bool Degraded => _degraded;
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
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = Pal.Hex("#0B0D12");
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = 400f;
            _cam.fieldOfView = 62f;
            BuildProxy();
            ReturnToPlayer();
        }

        void BuildProxy()
        {
            if (_proxyRoot != null) return;
            _proxyRoot = new GameObject("Spectator wearer proxy");
            _proxyRoot.transform.SetParent(transform, false);
            Shader sh = Shader.Find("ImagineVR/Unlit");
            if (sh != null)
            {
                _proxyMat = new Material(sh) { color = Pal.Hex("#58B6FF") };
            }
            MakePart("Head", PrimitiveType.Sphere, new Vector3(0.22f, 0.24f, 0.24f));
            MakePart("LeftHand", PrimitiveType.Sphere, new Vector3(0.09f, 0.09f, 0.12f));
            MakePart("RightHand", PrimitiveType.Sphere, new Vector3(0.09f, 0.09f, 0.12f));
            _proxyRoot.SetActive(false);
        }

        void MakePart(string name, PrimitiveType kind, Vector3 scale)
        {
            GameObject part = GameObject.CreatePrimitive(kind);
            part.name = name;
            part.transform.SetParent(_proxyRoot.transform, false);
            part.transform.localScale = scale;
            Collider col = part.GetComponent<Collider>();
            if (col != null) DestroyImmediate(col);
            Renderer r = part.GetComponent<Renderer>();
            if (r != null && _proxyMat != null) r.sharedMaterial = _proxyMat;
        }

        public void SetMode(ViewMode mode)
        {
            _mode = mode;
            if (mode == ViewMode.Tabletop) FrameTabletop();
        }

        public void SetPaused(bool paused) => _paused = paused;

        public void SetVisible(bool visible)
        {
            if (_visible == visible) return;
            _visible = visible;
            if (!visible)
            {
                ReleaseTarget();
                if (_proxyRoot != null) _proxyRoot.SetActive(false);
                if (_cam != null) { _cam.targetTexture = null; _cam.enabled = false; }
                return;
            }
            EnsureTarget();
            _nextRender = 0f;
            if (_proxyRoot != null) _proxyRoot.SetActive(true);
            UpdateProxy();
            PositionImmediate();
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
            PositionImmediate();
        }

        /// <summary>Trackpad / pointer drag input for Free or Tabletop modes. Never touches gameplay state.</summary>
        public void Orbit(Vector2 deltaDegrees)
        {
            if (_paused || !_visible) return;
            _freeYaw += deltaDegrees.x;
            _freePitch = Mathf.Clamp(_freePitch - deltaDegrees.y, -80f, 80f);
        }

        public void Pan(Vector2 delta)
        {
            if (_paused || !_visible) return;
            if (_mode == ViewMode.Tabletop)
            {
                Vector3 right = Quaternion.Euler(0f, _freeYaw, 0f) * Vector3.right;
                Vector3 fwd = Quaternion.Euler(0f, _freeYaw, 0f) * Vector3.forward;
                float scale = Mathf.Max(0.01f, _tabletopSpan * 0.04f);
                _tabletopCenter += (right * delta.x + fwd * delta.y) * scale;
            }
            else
            {
                Vector3 move = transform.right * delta.x + transform.forward * delta.y;
                _freePos += move;
            }
        }

        public void Zoom(float delta)
        {
            if (_paused || !_visible) return;
            if (_mode == ViewMode.Tabletop)
                _tabletopSpan = Mathf.Clamp(_tabletopSpan * (1f - delta * 0.1f), MinTabletop, MaxTabletop);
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
            Bounds bounds = new Bounds(_lastFocus, Vector3.one * 8f);
            bool any = false;
            if (_world != null)
            {
                foreach (Renderer r in _world.GetComponentsInChildren<Renderer>())
                {
                    if (!r.enabled) continue;
                    if (!any) { bounds = r.bounds; any = true; }
                    else bounds.Encapsulate(r.bounds);
                }
            }
            _tabletopCenter = bounds.center;
            float maxDim = Mathf.Max(bounds.size.x, bounds.size.z, 1f);
            _tabletopSpan = Mathf.Clamp(maxDim * 1.15f, MinTabletop, MaxTabletop);
        }

        void UpdateProxy()
        {
            if (_proxyRoot == null || _wearer == null) return;
            bool show = _visible && _wearer.Known;
            _proxyRoot.SetActive(show);
            if (!show) return;
            Transform head = _proxyRoot.transform.Find("Head");
            Transform left = _proxyRoot.transform.Find("LeftHand");
            Transform right = _proxyRoot.transform.Find("RightHand");
            if (head != null && _wearer.Head != null)
                head.SetPositionAndRotation(_wearer.Head.position, _wearer.Head.rotation);
            if (left != null && _wearer.LeftHand != null)
            {
                left.gameObject.SetActive(_wearer.Is.Left.Tracked);
                left.SetPositionAndRotation(_wearer.LeftHand.position, _wearer.LeftHand.rotation);
            }
            if (right != null && _wearer.RightHand != null)
            {
                right.gameObject.SetActive(_wearer.Is.Right.Tracked);
                right.SetPositionAndRotation(_wearer.RightHand.position, _wearer.RightHand.rotation);
            }
        }

        void LateUpdate()
        {
            if (!_visible || _cam == null || _target == null) return;
            float dt = Time.unscaledDeltaTime;
            AdaptCadence(dt);
            UpdateProxy();
            if (!_paused)
            {
                if (_mode == ViewMode.Free) ReadFreeKeys(dt);
                StepPose(dt);
            }
            float now = Time.unscaledTime;
            if (now >= _nextRender)
            {
                _nextRender = now + (_degraded ? SlowInterval : FastInterval);
                _cam.Render();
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
            if (kb == null) return;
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
            if (kb.leftArrowKey.isPressed) _freeYaw -= turn;
            if (kb.rightArrowKey.isPressed) _freeYaw += turn;
            if (kb.upArrowKey.isPressed) _freePitch = Mathf.Clamp(_freePitch - turn, -80f, 80f);
            if (kb.downArrowKey.isPressed) _freePitch = Mathf.Clamp(_freePitch + turn, -80f, 80f);
        }

        void PositionImmediate() => StepPose(10f);

        void StepPose(float dt)
        {
            if (_mode == ViewMode.Follow)
            {
                if (_wearer != null && _wearer.Here && _wearer.Head != null)
                    _lastFocus = _wearer.Head.position;
                float yaw = _wearer != null && _wearer.Head != null ? _wearer.Head.eulerAngles.y : _freeYaw;
                Vector3 back = Quaternion.Euler(0f, yaw, 0f) * Vector3.back;
                Vector3 wanted = _lastFocus + back * FollowDistance + Vector3.up * FollowHeight;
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

        void OnDestroy()
        {
            ReleaseTarget();
            if (_proxyMat != null) Destroy(_proxyMat);
            if (_proxyRoot != null) Destroy(_proxyRoot);
        }
    }
}
