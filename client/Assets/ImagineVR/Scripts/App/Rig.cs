using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR;

namespace ImagineVR
{
    /// <summary>
    /// The user: a head (camera) and two hands. In the headset they follow tracking. With no
    /// headset (the editor, or a desktop build) the mouse looks around and the keyboard stands in
    /// for the controllers, so everything can be tried without putting the headset on.
    ///
    /// What each is bound to, and so what it is called in all that the user reads, is said in Controls.
    ///
    /// Controls:            headset                     desktop
    ///   talk               hold A (right)              hold Space
    ///   take / hold        hold grip                   hold E (right), Q (left)
    ///   drop / throw       release grip                release E / Q
    ///   climb              grip a hold and pull        hold E at it, then W A S D
    ///   use held thing     trigger                     left mouse button (right hand), Z (left)
    ///   next colour / demo B (right)                   B
    ///   recentre terminal  X (left)                    R
    ///   reset everything   hold X for two seconds      hold R (or F12 at once)
    ///   stop building      menu (left)                 Esc
    ///   undo last change   hold menu                   hold Esc (or U at once)
    ///   what this does     click left thumbstick       H
    ///   take back what     point an empty hand at it   its number, 1 to 9
    ///     still waits      in the terminal + trigger
    ///   tuck terminal away Y (left)                    C
    ///   read back in it    right thumbstick up / down  Page Up / Page Down (End or C: the latest)
    ///   walk / strafe      left thumbstick             W A S D
    ///   turn 45 degrees    right thumbstick
    ///   open nearby door   point + free-hand trigger   F (look at door)
    ///   ride what drives   triggers go and brake,      W S, and A D steer
    ///                      left thumbstick steers      (how each kind goes: Vehicle.ReadDrive, Hints.Riding)
    ///   ride anything else left thumbstick, right      W A S D
    ///                      turns 45 degrees
    ///   get off a ride     click right thumbstick      hold Q
    ///   look                                           hold right mouse button
    ///
    /// Somebody who wears a headset elsewhere is another one of these, which hears none of that (Proxy.cs).
    /// </summary>
    [DefaultExecutionOrder(-50)]      // the hands are where the user's are before anything asks: climbing pulls by them
    public class Rig : MonoBehaviour
    {
        public Transform Head { get; protected set; }
        public Camera Cam { get; private set; }
        public Transform LeftHand { get; protected set; }
        public Transform RightHand { get; protected set; }
        public Grabber LeftGrabber { get; protected set; }
        public Grabber RightGrabber { get; protected set; }
        public bool XrActive { get; protected set; }

        /// <summary>
        /// Roughly where the A button is on the right controller, in the hand's own space, for the
        /// hint that points at it. An estimate from the shape of a Touch controller: nudge it on the headset.
        /// </summary>
        public static readonly Vector3 AButton = new Vector3(0.012f, 0.022f, 0.03f);

        /// <summary>Whatever hangs in front of the world, which an empty hand points at first: given the hand and whether its trigger was just pulled, true when it took that for itself.</summary>
        public System.Func<Grabber, bool, bool> Pointing;
        internal HostedPlay Elsewhere;

        /// <summary>Something was taken into a hand (true for the right one), or let go of.</summary>
        public event System.Action<Prop, bool> Grabbed, Released;
        internal void OnGrabbed(Prop prop, bool right) { Grabbed?.Invoke(prop, right); }
        internal void OnReleased(Prop prop, bool right) { Released?.Invoke(prop, right); }

        InputAction _talk, _alt, _menu, _fold, _halt, _help, _undo, _redo, _earlier, _later, _latest, _gripL, _gripR, _triggerL, _triggerR, _stickL, _stickR, _stickClick;
        readonly List<InputAction> _heard = new List<InputAction>();      // all of them
        InputAction _known;      // what of the head's pose the headset knows
        bool _everKnown;
        InputAction _posL, _rotL, _posR, _rotR, _aimL, _aimR, _look, _lookHold;
        TrackedPoseDriver _headDriver;
        float _yaw, _pitch;
        bool _floorSet;
        GameObject _handVisualL, _handVisualR;

        // On the desktop, keys typed into the prompt box must not also act as controller buttons.
        internal virtual bool Remote => false;
        internal virtual bool Blocked => !XrActive && ImagineApp.Typing;

        public bool TalkHeld => !Blocked && _talk.IsPressed();
        public bool TalkPressed => !Blocked && _talk.WasPressedThisFrame();
        public bool TalkReleased => _talk.WasReleasedThisFrame();
        /// <summary>B, for whatever it does where they are. While menu is held it is to redo, and does nothing else.</summary>
        public virtual bool AltPressed => !Blocked && !HaltHeld && _alt.WasPressedThisFrame();
        public bool MenuPressed => !Blocked && _menu.WasPressedThisFrame();
        public bool MenuHeld => !Blocked && _menu.IsPressed();
        public bool FoldPressed => !Blocked && _fold.WasPressedThisFrame();
        /// <summary>The menu button of the left controller, which the headset leaves to the app (see Halt).</summary>
        public bool HaltPressed => !Blocked && _halt.WasPressedThisFrame();
        public bool HaltHeld => !Blocked && _halt.IsPressed();
        public bool UndoPressed => !Blocked && _undo.WasPressedThisFrame();
        /// <summary>A key at a desktop.</summary>
        public bool RedoPressed => !Blocked && _redo.WasPressedThisFrame();
        /// <summary>And in a headset B, while menu is held (see Halt).</summary>
        public bool RedoHeld => HaltHeld && _alt.WasPressedThisFrame();
        /// <summary>Asks what each hand holds (see HeldHelp), or with both empty tries the microphone (VoiceTrial). A button that does nothing else, so that asking uses, stops and undoes nothing.</summary>
        public bool HelpPressed => !Blocked && _help.WasPressedThisFrame();
        public bool LatestPressed => !Blocked && _latest.WasPressedThisFrame();
        /// <summary>Which way to turn the pages of the terminal: 1 to earlier lines, -1 to later ones. A stick pushed aside turns the user, and no page.</summary>
        public int Paging
        {
            get
            {
                if (Blocked) return 0;
                if (_earlier.IsPressed() || _later.IsPressed()) return _earlier.IsPressed() ? 1 : -1;
                Vector2 s = Stick;
                return Mathf.Abs(s.y) > 0.7f && Mathf.Abs(s.y) > 1.5f * Mathf.Abs(s.x) ? s.y > 0f ? 1 : -1 : 0;
            }
        }
        public Vector2 Stick => _stickR.ReadValue<Vector2>();
        public virtual Vector2 MoveStick => Blocked ? Vector2.zero : _stickL.ReadValue<Vector2>();
        public virtual Vector2 TurnStick => Blocked ? Vector2.zero : _stickR.ReadValue<Vector2>();
        public virtual bool StickClicked => !Blocked && _stickClick.WasPressedThisFrame();

        public virtual float Grip(bool right) => Blocked ? 0f : (right ? _gripR : _gripL).ReadValue<float>();
        public virtual float Trigger(bool right) => Blocked ? 0f : (right ? _triggerR : _triggerL).ReadValue<float>();
        /// <summary>The grip itself, even while its key is only a letter being typed: what the hands go by then (see Grabber.Rests).</summary>
        internal virtual float Squeeze(bool right) => (right ? _gripR : _gripL).ReadValue<float>();

        /// <summary>Is the head where the user's is? Not while the headset has lost track of it.</summary>
        public bool Tracked { get; protected set; } = true;

        /// <summary>Does the headset say that it knows where the head is? From one that has never said so it is no news that it does not.</summary>
        public bool Knows()
        {
            bool known = (_known.ReadValue<int>() & (int)InputTrackingState.Position) != 0;
            _everKnown |= known;
            return known || !_everKnown;
        }

        public void Build()
        {
            var offset = new GameObject("Offset");
            offset.transform.SetParent(transform, false);

            var headGo = new GameObject("Head");
            headGo.tag = "MainCamera";
            headGo.transform.SetParent(offset.transform, false);
            headGo.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            Head = headGo.transform;
            Cam = headGo.AddComponent<Camera>();
            Cam.nearClipPlane = 0.05f;
            Cam.farClipPlane = 3000f;
            Cam.clearFlags = CameraClearFlags.Skybox;
            Cam.backgroundColor = Color.black;
            Cam.allowHDR = false;
            Cam.fieldOfView = 75f;
            headGo.AddComponent<AudioListener>();

            _headDriver = headGo.AddComponent<TrackedPoseDriver>();
            InputAction headPos = Heard(new InputAction("HeadPosition", InputActionType.Value, "<XRHMD>/centerEyePosition", expectedControlType: "Vector3"));
            InputAction headRot = Heard(new InputAction("HeadRotation", InputActionType.Value, "<XRHMD>/centerEyeRotation", expectedControlType: "Quaternion"));
            _headDriver.positionInput = new InputActionProperty(headPos);
            _headDriver.rotationInput = new InputActionProperty(headRot);
            _headDriver.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;
            _headDriver.updateType = TrackedPoseDriver.UpdateType.UpdateAndBeforeRender;
            _known = Heard(new InputAction("HeadKnown", InputActionType.Value, "<XRHMD>/trackingState", expectedControlType: "Integer"));
            _headDriver.enabled = false;   // switched on once a headset is actually running

            Hands(offset.transform);

            _talk = Button("Talk", Controls.Talk);
            _alt = Button("Alt", Controls.Alt);
            _menu = Button("Menu", Controls.Menu);
            _fold = Button("Fold", Controls.Fold);
            _halt = Button("Halt", Controls.Halt);
            _undo = Button("Undo", Controls.Undo);
            _redo = Button("Redo", Controls.Redo);
            _help = Button("Help", Controls.Help);
            _earlier = Button("Earlier", Controls.Earlier);
            _later = Button("Later", Controls.Later);
            _latest = Button("Latest", Controls.Latest);
            _gripR = Axis("GripR", Controls.GripR);
            _gripL = Axis("GripL", Controls.GripL);
            _triggerR = Axis("TriggerR", Controls.TriggerR);
            _triggerL = Axis("TriggerL", Controls.TriggerL);
            _stickR = Heard(new InputAction("StickR", InputActionType.Value, Controls.StickR.Headset, expectedControlType: "Vector2"));
            _stickL = Heard(new InputAction("StickL", InputActionType.Value, Controls.StickL.Headset, expectedControlType: "Vector2"));
            _stickClick = Button("StickClick", Controls.StickClick);
            _posL = Pose("PosL", "<XRController>{LeftHand}/devicePosition", "Vector3");
            _rotL = Pose("RotL", "<XRController>{LeftHand}/deviceRotation", "Quaternion");
            _posR = Pose("PosR", "<XRController>{RightHand}/devicePosition", "Vector3");
            _rotR = Pose("RotR", "<XRController>{RightHand}/deviceRotation", "Quaternion");
            _aimL = Pose("AimL", "<XRController>{LeftHand}/pointerRotation", "Quaternion");
            _aimR = Pose("AimR", "<XRController>{RightHand}/pointerRotation", "Quaternion");
            _look = Heard(new InputAction("Look", InputActionType.Value, "<Mouse>/delta", expectedControlType: "Vector2"));
            _lookHold = Button("LookHold", Controls.LookHold);

            Application.onBeforeRender += UpdateHandPoses;
        }

        /// <summary>Two hands that can take things.</summary>
        protected void Hands(Transform parent)
        {
            LeftHand = MakeHand(parent, "LeftHand", false, out _handVisualL);
            RightHand = MakeHand(parent, "RightHand", true, out _handVisualR);
            LeftGrabber = LeftHand.gameObject.AddComponent<Grabber>();
            LeftGrabber.Init(this, false);
            RightGrabber = RightHand.gameObject.AddComponent<Grabber>();
            RightGrabber.Init(this, true);
        }

        protected virtual void OnDestroy()
        {
            Application.onBeforeRender -= UpdateHandPoses;
            // nobody else does it, and until it is done the input system goes on listening for a player who has gone
            foreach (InputAction action in _heard) action.Dispose();
            _heard.Clear();
        }

        InputAction Heard(InputAction action)
        {
            action.Enable();
            _heard.Add(action);
            return action;
        }

        InputAction Button(string name, Control control) => Bound(new InputAction(name, InputActionType.Button), control);
        InputAction Axis(string name, Control control) => Bound(new InputAction(name, InputActionType.Value, expectedControlType: "Axis"), control);

        InputAction Bound(InputAction action, Control control)
        {
            if (control.Headset != null) action.AddBinding(control.Headset);
            if (control.Desktop != null) action.AddBinding(control.Desktop);
            return Heard(action);
        }

        InputAction Pose(string name, string binding, string type) => Heard(new InputAction(name, InputActionType.Value, binding, expectedControlType: type));

        Transform MakeHand(Transform parent, string name, bool right, out GameObject visual)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(right ? 0.22f : -0.22f, 1.25f, 0.4f);

            // a small solid sphere so hands can push things around
            var body = go.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            var col = go.AddComponent<SphereCollider>();
            col.radius = 0.05f;
            col.sharedMaterial = PropSystem.Bouncy(0.1f);

            visual = null;
            if (Remote) return go.transform;    // the Mac draws the wearer's hands in Live view
            visual = new GameObject("Visual");
            visual.transform.SetParent(go.transform, false);
            visual.AddComponent<MeshFilter>().sharedMesh = HandShape(right).Build("Hand");
            var mr = visual.AddComponent<MeshRenderer>();
            mr.sharedMaterial = new Material(Shader.Find("ImagineVR/Lit")) { name = "Hand" };
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go.transform;
        }

        /// <summary>A hand as the wearer sees their own. The Mac draws the same for whoever looks through their eyes.</summary>
        public static MeshBuilder HandShape(bool right)
        {
            var mb = new MeshBuilder();
            Color shell = Pal.Hex("#2A2D34"), accent = right ? Pal.Hex("#FF8A4C") : Pal.Hex("#6CB6FF");
            mb.Col(shell).Capsule(new Vector3(0f, -0.035f, -0.06f), 0.022f, 0.1f, 8);
            mb.Push(new Vector3(0f, 0f, 0.012f), new Vector3(90f, 0f, 0f));
            mb.Col(accent).Emit(1f).Torus(Vector3.zero, 0.042f, 0.006f, 14, 5);
            mb.Pop();
            mb.Emit(1f).Sphere(new Vector3(0f, 0f, 0.012f), 0.008f, 0);
            return mb;
        }

        public void ShowHand(bool right, bool show)
        {
            GameObject v = right ? _handVisualR : _handVisualL;
            if (v != null && v.activeSelf != show) v.SetActive(show);
        }

        protected virtual void Update()
        {
            bool xr = XRSettings.isDeviceActive;
            if (xr != XrActive)
            {
                XrActive = xr;
                _headDriver.enabled = xr;
                _everKnown = false;
                _floorSet = false;
            }
            if (XrActive)
            {
                if (!_floorSet) _floorSet = TrySetFloorOrigin();
            }
            else
            {
                DesktopLook();
            }
            Tracked = !XrActive || Knows();
            UpdateHandPoses();
            if (Mathf.Abs(Stick.x) > 0.5f || MoveStick.magnitude > 0.5f) ActedAt = Time.time;     // (up and down reads the terminal)

            // every press goes in the session log, so a test can be replayed from it
            if (TalkPressed) SessionLog.Write("press", "button", "talk");
            if (AltPressed) SessionLog.Write("press", "button", "alt");
            if (MenuPressed) SessionLog.Write("press", "button", "menu");
            if (FoldPressed) SessionLog.Write("press", "button", "fold");
            if (StickClicked) SessionLog.Write("press", "button", "stick");
            if (HaltPressed) SessionLog.Write("press", "button", "halt");
            if (UndoPressed) SessionLog.Write("press", "button", "undo");
            if (RedoPressed) SessionLog.Write("press", "button", "redo");
        }

        static readonly List<XRInputSubsystem> Subsystems = new List<XRInputSubsystem>();

        static bool TrySetFloorOrigin()
        {
            SubsystemManager.GetSubsystems(Subsystems);
            bool ok = false;
            foreach (XRInputSubsystem s in Subsystems) ok |= s.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor);
            return ok || Subsystems.Count == 0;
        }

        void DesktopLook()
        {
            if (_lookHold.IsPressed())
            {
                Vector2 d = _look.ReadValue<Vector2>();
                _yaw += d.x * 0.12f;
                _pitch = Mathf.Clamp(_pitch - d.y * 0.12f, -85f, 85f);
            }
            Head.localPosition = new Vector3(0f, 1.6f, 0f);
            Head.localRotation = Quaternion.Euler(_pitch, _yaw, 0f);
        }

        /// <summary>Points the desktop camera somewhere. Used by the snapshot tool.</summary>
        public void DesktopLookAt(float yaw, float pitch)
        {
            _yaw = yaw;
            _pitch = pitch;
            Head.localRotation = Quaternion.Euler(_pitch, _yaw, 0f);
        }

        void UpdateHandPoses()
        {
            if (LeftHand == null) return;
            if (XrActive)
            {
                LeftHand.localPosition = _posL.ReadValue<Vector3>();
                LeftHand.localRotation = Safe(_rotL.ReadValue<Quaternion>());
                RightHand.localPosition = _posR.ReadValue<Vector3>();
                RightHand.localRotation = Safe(_rotR.ReadValue<Quaternion>());
            }
            else
            {
                // hands hover in front of the camera
                LeftHand.position = Head.TransformPoint(new Vector3(-0.22f, -0.28f, 0.45f));
                LeftHand.rotation = Head.rotation;
                RightHand.position = Head.TransformPoint(new Vector3(0.22f, -0.28f, 0.45f));
                RightHand.rotation = Head.rotation;
            }
        }

        static Quaternion Safe(Quaternion q)
        {
            return q.x == 0f && q.y == 0f && q.z == 0f && q.w == 0f ? Quaternion.identity : q;
        }

        /// <summary>
        /// The turn from the way a hand lies to the way its controller points. The hand follows the
        /// fist (a sword's blade leaves the top of it), and a controller points well below that, so
        /// a gun held like a sword has its barrel in the air. Nothing to turn by when no headset
        /// is on, or when the controller does not say where it points.
        /// </summary>
        public virtual Quaternion AimOffset(bool right)
        {
            if (!XrActive) return Quaternion.identity;
            Quaternion aim = (right ? _aimR : _aimL).ReadValue<Quaternion>();
            if (aim.x == 0f && aim.y == 0f && aim.z == 0f && aim.w == 0f) return Quaternion.identity;
            return Quaternion.Inverse((right ? RightHand : LeftHand).localRotation) * aim;
        }

        /// <summary>When the user last did something in the world with their hands or the stick.</summary>
        public float ActedAt { get; internal set; } = -100f;

        public virtual void Haptic(bool right, float amplitude, float seconds)
        {
            if (!XrActive) return;
            UnityEngine.XR.InputDevice device = InputDevices.GetDeviceAtXRNode(right ? XRNode.RightHand : XRNode.LeftHand);
            if (device.isValid) device.SendHapticImpulse(0, Mathf.Clamp01(amplitude), seconds);
        }
    }

    /// <summary>
    /// One hand's ability to pick things up. Grip grabs what the hand is touching, or failing
    /// that, what it is pointing at (which then flies to the hand). Trigger uses the held thing.
    ///
    /// Every item is held only while the grip stays squeezed. Release immediately puts it down
    /// or throws it with the shared hand-physics calculation. Touch only previews a pickup;
    /// given items wait nearby until the user explicitly presses grip.
    /// </summary>
    public sealed class Grabber : MonoBehaviour
    {
        Rig _rig;
        bool _right;
        Prop _held, _near;
        bool _gripDown, _triggerDown;
        bool _using, _replaceUse;
        bool _waitTrigger;    // a trigger already pressed at pickup must be released before use
        bool _resting, _opened;     // the text box has the keyboard; and this hand's grip has been let go of meanwhile
        Vector3 _lastPos, _velocity, _angular;
        Quaternion _lastRot = Quaternion.identity;
        Vector3 _gripOffset;
        Quaternion _gripRotation = Quaternion.identity;
        bool _aimed;          // a gun or a camera: its barrel or its lens follows where the controller points, not the fist
        static readonly Quaternion ToolGrip = Quaternion.Euler(90f, 0f, 0f);
        float _fly = 1f;
        TrailRenderer _stroke;
        Transform _tip;
        int _paintIndex;
        double _lastShot;
        double _actionTime = double.NegativeInfinity, _actionReceived;
        bool _remoteUse;
        static readonly Collider[] Hits = new Collider[16];

        /// <summary>A hand moving at least this fast when it lets go is throwing; slower, it is putting the thing down.</summary>
        public const float ThrowSpeed = 1.2f;
        /// <summary>How far the wand lifts what it points at, in metres: the help label says the same.</summary>
        public const float WandReach = 12f;

        public Prop Held => _held;
        public bool Right => _right;
        public Vector3 Velocity => _velocity;
        /// <summary>
        /// How the arm moves, which is what a blow at somebody is: on foot, what they walk or turn with is no swing. Riding, all of it is,
        /// as with a lance.
        /// </summary>
        public Vector3 Swing => World.Instance != null && World.Instance.Vehicle != null && World.Instance.Vehicle.Riding ? _velocity : _swing;
        Vector3 _swing, _lastHere;      // and where the hand was, as the user stands

        // The hand's last few speeds. A throw is let go of a moment after the arm is at its fastest,
        // and by then the hand is already slowing and curling over: taken from that one frame, every
        // throw came out weak and aimed at the floor. The fastest moments just before the release
        // are what the thrower meant.
        const int Samples = 12;
        readonly Vector3[] _recent = new Vector3[Samples];
        readonly float[] _recentAt = new float[Samples];
        int _sample;

        /// <summary>How the hand was moving as it threw: the mean of its three fastest moments in the last eighth of a second.</summary>
        public Vector3 ThrowVelocity()
        {
            Vector3 first = Vector3.zero, second = Vector3.zero, third = Vector3.zero;
            int found = 0;
            for (int i = 0; i < Samples; i++)
            {
                if (Time.time - _recentAt[i] > 0.125f) continue;
                Vector3 v = _recent[i];
                found++;
                if (v.sqrMagnitude > first.sqrMagnitude) { third = second; second = first; first = v; }
                else if (v.sqrMagnitude > second.sqrMagnitude) { third = second; second = v; }
                else if (v.sqrMagnitude > third.sqrMagnitude) third = v;
            }
            return found == 0 ? _velocity : (first + second + third) / Mathf.Min(found, 3);
        }

        public void Init(Rig rig, bool right)
        {
            _rig = rig;
            _right = right;
            _lastPos = transform.position;
            _lastHere = rig.transform.InverseTransformPoint(transform.position);
        }

        /// <summary>The hand is somewhere else all at once, with what it holds. It has not moved there, and nothing in between was struck.</summary>
        public void Leaps()
        {
            _lastPos = transform.position;
            _lastRot = transform.rotation;
            _lastHere = _rig.transform.InverseTransformPoint(transform.position);
            _velocity = _swing = _angular = Vector3.zero;
            for (int i = 0; i < Samples; i++) _recentAt[i] = float.NegativeInfinity;
            _swung = null;
            SeatHeld();
        }

        internal void SeatHeld()
        {
            if (_held == null || _held.Body == null) return;
            _held.transform.SetPositionAndRotation(TargetPosition, TargetRotation);
            (_held.Body.position, _held.Body.rotation) = (TargetPosition, TargetRotation);
        }

        void Update()
        {
            float dt = Mathf.Max(Time.deltaTime, 0.0001f);
            Vector3 v = (transform.position - _lastPos) / dt;
            _velocity = Vector3.Lerp(_velocity, v, 0.5f);
            Vector3 here = _rig.transform.InverseTransformPoint(transform.position);
            _swing = Vector3.Lerp(_swing, _rig.transform.TransformVector(here - _lastHere) / dt, 0.5f);
            _lastHere = here;
            _recent[_sample % Samples] = v;
            _recentAt[_sample++ % Samples] = Time.time;
            Quaternion dq = transform.rotation * Quaternion.Inverse(_lastRot);
            dq.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) angle -= 360f;
            if (!float.IsNaN(axis.x)) _angular = Vector3.Lerp(_angular, axis * (angle * Mathf.Deg2Rad / dt), 0.5f);
            _lastPos = transform.position;
            _lastRot = transform.rotation;

            if (_rig.Remote)
            {
                if (Time.deltaTime > 0f && _remoteUse && _held != null && _rig.Trigger(_right) > 0.4f)
                    Use(true, _rig.Trigger(_right), _actionTime + Time.timeAsDouble - _actionReceived);
                return;
            }
            HostedPlay elsewhere = _rig.Elsewhere;
            if (elsewhere != null && !elsewhere.HandReady(_right))
            {
                if (_held != null && elsewhere.MustDrop(_right)) elsewhere.Drop(this, false);
                _gripDown = _triggerDown = _waitTrigger = true;
                Near(null);
                return;
            }
            if (Rests()) return;
            float trigger = _rig.Trigger(_right);
            bool trig = trigger > 0.4f;

            bool grip = _rig.Grip(_right) > 0.55f;
            if (grip && !_gripDown)
            {
                SessionLog.Write("press", "button", _right ? "grip_right" : "grip_left", "holding", _held != null ? _held.Def.Id : null);
                if (_held == null) TryGrab();
            }
            // Grip owns the hold, for tools and ordinary props alike. Releasing never needs a timer or swing.
            if (!grip && _held != null)
            {
                if (elsewhere == null) Release(true);
                else elsewhere.Drop(this, true);
            }
            Climber climber = Climbs;
            if (climber != null)
            {
                if (!grip) climber.LetGo(_right);
                if (climber.Holds(_right)) { _gripDown = grip; _triggerDown = trig; Near(null); return; }   // a hand hanging on does nothing else
            }
            _gripDown = grip;

            if (_held == null)
            {
                if (elsewhere != null)
                {
                    if (trig && !_triggerDown && elsewhere.Interact(this)) { _triggerDown = trig; return; }
                    Reach();
                    climber?.Feel(_right);
                    _triggerDown = trig;
                    return;
                }
                if (_rig.XrActive && _rig.Pointing != null && _rig.Pointing(this, trig && !_triggerDown)) { _triggerDown = trig; return; }
                if (_rig.XrActive && World.Instance != null && World.Instance.Structures.TryInteract(transform, trig && !_triggerDown))
                { _triggerDown = trig; return; }
                // pointing an empty hand at a lever, a button, a chest a rule is about, and pulling the trigger, presses it
                if (_held == null && trig && !_triggerDown && World.Instance != null && Presses(World.Instance) != Rules.Press.None) { _triggerDown = trig; return; }
                // pointing an empty hand at something to ride and pulling the trigger gets in or on it
                if (_held == null && trig && !_triggerDown && World.Instance != null && World.Instance.TryBoard(transform)) { _triggerDown = trig; return; }
                if (_held == null) { Reach(); climber?.Feel(_right); }
            }
            if (elsewhere != null)
            {
                if (!trig) _waitTrigger = false;
                if (!_waitTrigger && trig != _triggerDown) elsewhere.Use(this, trig);
                if (_held != null && _held.Def.Behavior == "paint" && _rig.AltPressed && _right) elsewhere.Colour(this);
                _triggerDown = trig;
                return;
            }
            if (!trig) _waitTrigger = false;
            if (_held != null && !_waitTrigger) Use(trig, trigger);
            if (_held != null && !trig) EndUse(_held);
            _triggerDown = trig;

            if (_held != null && _held.Def.Behavior == "paint" && _rig.AltPressed && _right)
            {
                Colour();
            }
        }

        /// <summary>Presses what it points at, if a rule is about that. One that doesn't give is felt.</summary>
        internal Rules.Press Presses(World world, int? expected = null, float allowance = 0f)
        {
            Rules.Press came = world.Press(transform, expected, allowance);
            if (came != Rules.Press.None && came != Rules.Press.Works) _rig.Haptic(_right, 0.25f, 0.03f);
            return came;
        }

        /// <summary>
        /// While the desktop's text box has the keyboard, the keys that work the hands are letters: a hand takes, lets
        /// go of and uses nothing, and what it holds it keeps. Afterwards it keeps that if its grip was never let go
        /// of, and otherwise puts it down, which is not a throw. A key still down then was typed: it has to be
        /// pressed anew to do anything. In a headset there is no such box.
        /// </summary>
        bool Rests()
        {
            if (!_rig.Blocked && !_resting) return false;
            bool closed = _rig.Squeeze(_right) > 0.55f;
            if (!_resting) _opened = !_gripDown;
            if (!closed) _opened = true;
            _resting = _rig.Blocked;
            if (_resting)
            {
                if (_held != null) { Use(false, 0f); EndUse(_held); }
                return true;
            }
            if (_opened)
            {
                ForceRelease();
                Climbs?.LetGo(_right);
            }
            _gripDown = closed;
            _triggerDown = _rig.Trigger(_right) > 0.4f;
            _waitTrigger = true;
            return true;
        }

        /// <summary>What the hand is touching and could pick up, nearest first; null when nothing.</summary>
        Prop Touching(float radius)
        {
            Prop best = null;
            float bestScore = float.MaxValue;
            int n = Physics.OverlapSphereNonAlloc(transform.position, radius, Hits);
            for (int i = 0; i < n; i++)
            {
                Prop p = Hits[i].GetComponentInParent<Prop>();
                if (p == null || p.Held) continue;
                float d = Vector3.Distance(p.transform.position, transform.position);
                if (d < bestScore) { best = p; bestScore = d; }
            }
            return best;
        }

        static Climber Climbs => World.Instance != null && World.Instance.Vehicle != null ? World.Instance.Vehicle.Climber : null;

        /// <summary>A fresh grip press takes the nearest reachable prop, else a hold to climb by, else the prop pointed at.</summary>
        void TryGrab()
        {
            Prop best = Touching(0.16f);
            bool touch = best != null;
            if (best == null && Climbs != null && Climbs.TryTake(_right)) return;
            if (best == null && Physics.SphereCast(transform.position, 0.14f, transform.forward, out RaycastHit hit, 9f))
            {
                Prop p = hit.collider.GetComponentInParent<Prop>();
                if (p != null && !p.Held) best = p;
            }
            if (best == null)
            {
                SessionLog.Write("grab", "hand", _right ? "right" : "left", "result", "nothing in reach");
                return;
            }
            if (_rig.Elsewhere == null) Grab(best, "grip");
            else _rig.Elsewhere.Take(this, best, touch);
        }

        /// <summary>Touch previews a pickup, but never takes an item without a grip press.</summary>
        void Reach()
        {
            Near(Touching(0.16f));
        }

        void Near(Prop prop)
        {
            if (prop == _near) return;
            if (_near != null && _near.Visual != null) _near.Visual.localScale = Vector3.one;
            _near = prop;
            if (prop == null) return;
            prop.Visual.localScale = Vector3.one * 1.1f;
            _rig.Haptic(_right, 0.18f, 0.02f);
        }

        internal void Grab(Prop prop, string how)
        {
            Near(null);
            _aimed = prop.Def.Tool && (prop.Def.HasMuzzle || prop.Def.Lens != null);
            SessionLog.Write("grab", "hand", _right ? "right" : "left", "result", "took", "asset", prop.Def.Id, "id", prop.GroupId, "how", how, "given", prop.Given,
                "aim", _aimed ? (object)_rig.AimOffset(_right).eulerAngles : null);
            _rig.ActedAt = Time.time;
            if (World.Instance != null) World.Instance.Rules.Fire("grab", Rules.Of(prop));
            Fit(prop);
            prop.GetComponent<HeldItemRuntime>()?.Grabbed();
            prop.Floating = false;
            prop.Body.isKinematic = true;
            _fly = 0f;
            if (!_rig.Remote) GrabFeedback();
            _rig.OnGrabbed(prop, _right);
        }

        void Fit(Prop prop)
        {
            _held = prop;
            prop.Holder = this;
            if (_rig.Remote)
            {
                _lastShot = double.NegativeInfinity;
                _triggerDown = false;
            }
            _aimed = prop.Def.Tool && (prop.Def.HasMuzzle || prop.Def.Lens != null);
            if (prop.Def.Tool)
            {
                // a tool's handle sits in the fist and its length runs out of the top of it, as a sword's does
                _gripOffset = Vector3.zero;
                _gripRotation = prop.Def.Lens != null ? Quaternion.identity : ToolGrip;      // a camera is held upright, and looks where the hand points
            }
            else if (prop.Def.Holdable)
            {
                // sits in the palm by its centre, keeping whatever way up it was
                float r = prop.Def.Bounds.extents.magnitude * prop.transform.localScale.x;
                _gripRotation = Quaternion.Inverse(transform.rotation) * prop.transform.rotation;
                Vector3 centre = Vector3.Scale(prop.Def.Bounds.center, prop.transform.localScale);
                _gripOffset = new Vector3(0f, 0f, Mathf.Min(0.04f + r * 0.6f, 0.2f)) - _gripRotation * centre;
            }
            else
            {
                _gripOffset = transform.InverseTransformPoint(prop.transform.position);
                if (_gripOffset.magnitude > 0.35f) _gripOffset = _gripOffset.normalized * 0.3f;
                _gripRotation = Quaternion.Inverse(transform.rotation) * prop.transform.rotation;
            }
            _waitTrigger = _rig.Trigger(_right) > 0.4f;
            _rig.ShowHand(_right, false);
        }

        internal void ShowHold(Prop prop, bool pickedUp)
        {
            Near(null);
            Fit(prop);
            _fly = 1f;
            SeatHeld();
            if (!pickedUp) return;
            GrabFeedback();
            _rig.ActedAt = Time.time;
            _rig.OnGrabbed(prop, _right);
        }

        void GrabFeedback()
        {
            _rig.Haptic(_right, 0.5f, 0.05f);
            Sfx.Play("grab", transform.position, 0.6f);
        }

        internal void HideHold(bool released, bool thrown)
        {
            Prop prop = _held;
            _held = null;
            _waitTrigger = false;
            if (prop != null)
            {
                prop.Holder = null;
                prop.Visual.localPosition = Vector3.zero;
                prop.Visual.localRotation = Quaternion.identity;
                _rig.OnReleased(prop, _right);
            }
            _rig.ShowHand(_right, true);
            if (!released) return;
            if (thrown) _rig.Haptic(_right, 0.5f, 0.04f);
            Sfx.Play("release", transform.position, 0.4f);
        }


        void Release(bool thrown)
        {
            Vector3 flung = ThrowVelocity();
            bool really = thrown && flung.magnitude >= ThrowSpeed;
            Drop(thrown, really, really ? flung : _velocity, _angular);
        }

        internal void Drop(bool voluntary, bool really, Vector3 speed, Vector3 spin)
        {
            Prop prop = _held;
            _held = null;
            _waitTrigger = false;
            EndUse(prop);
            if (prop == null) return;
            prop.LetGoAt = Time.time;
            prop.Thrown = really;
            SessionLog.Write("release", "hand", _right ? "right" : "left", "asset", prop.Def.Id, "thrown", really, "speed", really ? speed.magnitude : ThrowVelocity().magnitude);
            _rig.OnReleased(prop, _right);
            prop.Holder = null;
            prop.Visual.localPosition = Vector3.zero;
            prop.Visual.localRotation = Quaternion.identity;
            prop.Body.isKinematic = false;
            prop.Body.position = prop.transform.position;
            if (really)
            {
                prop.Body.linearVelocity = LaunchVelocity(prop, speed, spin);
                prop.Body.angularVelocity = Vector3.ClampMagnitude(spin, 25f);
                if (!_rig.Remote) _rig.Haptic(_right, 0.5f, 0.04f);
            }
            else if (voluntary)
            {
                prop.Body.linearVelocity = speed;
                prop.Body.angularVelocity = Vector3.zero;
            }
            // Native item logic receives Israel's final launch velocity; never replace the hand/COM calculation.
            // A deliberate slow drop arms grenades, but only an actual throw starts disc/boomerang flight.
            prop.GetComponent<HeldItemRuntime>()?.Released(voluntary, prop.Body.linearVelocity, transform, really);
            if (World.Instance != null) World.Instance.Rules.Fire("drop", Rules.Of(prop));
            _rig.ShowHand(_right, true);
            if (!_rig.Remote) Sfx.Play("release", transform.position, 0.4f);
        }

        internal Vector3 LaunchVelocity(Prop prop, Vector3 speed, Vector3 spin)
        {
            // it leaves as its own middle was moving, which for a long thing swung by its handle is faster than the fist
            Vector3 arm = prop.Body.worldCenterOfMass - transform.position;
            return (speed + Vector3.ClampMagnitude(Vector3.Cross(spin, arm), speed.magnitude * 0.5f)) * 1.2f;
        }

        internal Vector3 Angular => _angular;

        /// <summary>Where what is held sits in the hand.</summary>
        public Pose Hold => new Pose(_gripOffset, _gripRotation);

        /// <summary>What this hand held is there again, and it has it back, as it held it, if the user is still holding on. No squeeze is asked for: they never let go.</summary>
        public bool TakeBack(Prop prop, Pose hold)
        {
            if (_held != null || prop == null || _rig.Squeeze(_right) <= 0.55f || _resting && _opened) return false;
            Grab(prop, "back");
            _gripOffset = hold.position;
            _gripRotation = hold.rotation;
            return true;
        }

        public void ForceRelease()
        {
            if (_rig.Elsewhere != null) HideHold(false, false);
            else if (_held != null) Release(false);
        }

        Vector3 TargetPosition => transform.TransformPoint(_gripOffset);
        Quaternion TargetRotation => transform.rotation * (_aimed ? _rig.AimOffset(_right) * _gripRotation : _gripRotation);

        void FixedUpdate()
        {
            if (_held == null) return;
            if (_held.Body == null) { _held = null; _rig.ShowHand(_right, true); return; }
            if (_rig.Elsewhere != null) { SeatHeld(); return; }
            _fly = Mathf.MoveTowards(_fly, 1f, Time.fixedDeltaTime / 0.14f);
            Vector3 target = Vector3.Lerp(_held.Body.position, TargetPosition, Mathf.Lerp(0.25f, 1f, _fly));
            _held.Body.MovePosition(target);
            _held.Body.MoveRotation(Quaternion.Slerp(_held.Body.rotation, TargetRotation, Mathf.Lerp(0.3f, 1f, _fly)));
            Strike();
        }

        const float Blow = 1.2f, Leap = 60f;      // m/s of its end: slower it only touches, and faster than any swing they were put somewhere else
        Prop _swung;
        Vector3 _endWas;        // as the user stands, and not in the world
        Hittable _touched;

        /// <summary>
        /// What is held against what stands fixed: once each time it comes to it, and not while it lies there. It is their arm that
        /// strikes: what they only carry past as they walk or are driven, or as a turn on the spot swings all of them round, does not.
        /// </summary>
        void Strike()
        {
            Transform whole = _rig.transform;
            Vector3 grip = TargetPosition, end = grip + TargetRotation * Vector3.up * _held.Length, was = whole.TransformPoint(_endWas);
            float round = 0.04f;
            if (!_held.Def.Tool)
            {
                Bounds b = _held.Shape.bounds;
                grip = end = b.center;
                round = Mathf.Clamp(Mathf.Min(b.extents.x, b.extents.y, b.extents.z), 0.03f, 0.3f);
            }
            bool begun = _swung == _held && _fly >= 1f;
            _swung = _held;
            _endWas = whole.InverseTransformPoint(end);
            if (!begun || Hittable.All.Count == 0) { _touched = null; return; }
            float far = Vector3.Distance(was, end), speed = far / Time.fixedDeltaTime;
            Hittable now = null;
            int n = Physics.OverlapCapsuleNonAlloc(grip, end, round, Hits, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n && now == null; i++) now = Hits[i].GetComponentInParent<Hittable>();
            // what is thin may lie between where its end was and where it is
            if (now == null && far > round && Physics.SphereCast(was, round, end - was, out RaycastHit hit, far, ~0, QueryTriggerInteraction.Ignore)) now = hit.collider.GetComponentInParent<Hittable>();
            if (now != null && now != _touched && speed > Blow && speed < Leap)
            {
                now.Blow(speed);
                _rig.Haptic(_right, Mathf.Clamp01(0.3f + speed / 25f), 0.05f);
            }
            _touched = now;
        }

        void LateUpdate()
        {
            // the mesh tracks the hand exactly; the body catches up through physics
            if (_held == null || _held.Visual == null || _fly < 1f) return;
            _held.Visual.SetPositionAndRotation(TargetPosition, TargetRotation);
        }

        // ------------------------------------------------------------------ using what is held

        internal void Colour()
        {
            _paintIndex++;
            _held.SetTint(PropSystem.PaintColor(_paintIndex));
            Sfx.Play("blip", transform.position, 0.4f, 1.3f);
        }

        internal void UseFromHeadset(bool on, float amount, double t)
        {
            if (_remoteUse == on) return;
            Use(on, amount, t);
            _triggerDown = _remoteUse = on;
            _actionTime = t;
            _actionReceived = Time.timeAsDouble;
            if (!on) EndUse(_held);
        }

        void Use(bool pressed, float amount, double? at = null)
        {
            Prop prop = _held;
            if (pressed && !_using)
            {
                _using = true;
                _rig.ActedAt = Time.time;
                _replaceUse = World.Instance != null && World.Instance.Rules.Fire("use", Rules.Of(prop));
                SessionLog.Write("use", "hand", _right ? "right" : "left", "asset", prop.Def.Id, "id", prop.GroupId, "rule", _replaceUse, "fires", prop.Def.Behavior);
            }
            if (_replaceUse) return;
            Vector3 tipPosition = TargetPosition + (TargetRotation * Vector3.up) * prop.Length;
            Vector3 aim = TargetRotation * Vector3.up;
            prop.GetComponent<HeldItemRuntime>()?.Use(pressed, pressed && !_triggerDown, tipPosition, aim);
            switch (prop.Def.Behavior)
            {
                case "paint":
                    if (pressed && _stroke == null)
                    {
                        if (_tip == null)
                        {
                            _tip = new GameObject("Tip").transform;
                            _tip.SetParent(transform, false);
                        }
                        _tip.position = tipPosition;
                        Color c = prop.Tint == Color.white ? PropSystem.PaintColor(_paintIndex) : prop.Tint;
                        _stroke = prop.System.BeginStroke(_tip, c, Mathf.Lerp(0.008f, 0.035f, amount));
                    }
                    else if (!pressed && _stroke != null)
                    {
                        prop.System.EndStroke(_stroke);
                        _stroke = null;
                    }
                    if (_tip != null) _tip.position = tipPosition;
                    if (pressed && Time.frameCount % 9 == 0) _rig.Haptic(_right, 0.12f, 0.02f);
                    break;
                case "blaster":
                    AssetDef gun = prop.Def;
                    double time = at ?? Time.time;
                    if (pressed && (!_triggerDown || gun.Automatic) && time - _lastShot > gun.FireEvery)
                    {
                        _lastShot = time;
                        Color c = prop.Tint != Color.white ? prop.Tint : gun.ShotColored ? gun.ShotColor : Pal.Neon;
                        Vector3 muzzle = gun.HasMuzzle ? TargetPosition + TargetRotation * Vector3.Scale(gun.Muzzle, prop.transform.localScale) : tipPosition + aim * 0.1f;
                        prop.System.Fire(muzzle, aim, c, gun, prop);
                        _rig.Haptic(_right, gun.Pellets > 1 ? 1f : 0.8f, gun.Pellets > 1 ? 0.12f : 0.06f);
                    }
                    break;
                case "wand":
                    if (pressed)
                    {
                        Telekinesis(tipPosition, aim);
                        if (!_triggerDown) Sfx.Play("sparkle", tipPosition, 0.5f);
                        if (Time.frameCount % 5 == 0) Fx.Burst(tipPosition, new Color(1f, 0.9f, 0.5f), new Color(0.8f, 0.6f, 1f), 2, 0.6f, 0.025f, 0.6f, -0.1f, true);
                    }
                    break;
                case "bubbles":
                    if (pressed && Time.frameCount % 4 == 0)
                    {
                        Fx.Burst(tipPosition, new Color(0.75f, 0.95f, 1f, 0.5f), new Color(1f, 1f, 1f, 0.5f), 1, 0.7f, 0.07f, 4f, -0.05f, false);
                    }
                    break;
                case "confetti":
                    if (pressed && !_triggerDown)
                    {
                        Fx.Confetti(tipPosition);
                        Sfx.Play("confetti", tipPosition, 0.9f);
                        _rig.Haptic(_right, 1f, 0.08f);
                    }
                    break;
            }
        }

        internal void StopUsing() { EndUse(_held); _triggerDown = false; }

        void EndUse(Prop prop)
        {
            if (prop != null) prop.GetComponent<HeldItemRuntime>()?.EndUse();
            _using = _replaceUse = _remoteUse = false;
            if (_stroke != null && prop != null) prop.System.EndStroke(_stroke);
            _stroke = null;
        }

        /// <summary>The wand: whatever loose thing it points at is drawn to float in front of it.</summary>
        void Telekinesis(Vector3 tip, Vector3 aim)
        {
            Prop target = null;
            float best = 0.8f;
            foreach (Prop p in _held.System.All)
            {
                if (p == null || p == _held || p.Held || p.Body.isKinematic) continue;
                Vector3 to = p.transform.position - tip;
                if (to.magnitude > WandReach) continue;
                float dot = Vector3.Dot(to.normalized, aim);
                if (dot > best) { best = dot; target = p; }
            }
            if (target == null) return;
            Vector3 hover = tip + aim * 1.4f;
            Vector3 force = (hover - target.transform.position) * 30f - target.Body.linearVelocity * 6f;
            target.Body.AddForce(Vector3.ClampMagnitude(force, 80f) * target.Body.mass - Physics.gravity * target.Body.mass);
        }
    }
}
