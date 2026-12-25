using System;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace ImagineVR
{
    /// <summary>
    /// The app on the Mac: it hosts, and nobody plays in it. It is made in place of ImagineApp and has none of what that has. It
    /// begins with the opening and goes on to Home. What it changes of the process, and all that listens for a key, goes when it goes.
    /// </summary>
    public sealed class HostApp : MonoBehaviour
    {
        /// <summary>The least it is laid out for. A larger window, or a screen with more dots, shows the same larger and sharper.</summary>
        public const float Width = 1280f, Height = 720f;

        /// <summary>What the host's screens are used with, by where it is and by name. None of the player's is bound here (Controls).</summary>
        public static readonly Control
            Next = new Control(null, "<Keyboard>/tab"),
            Choose = new Control(null, "<Keyboard>/enter"),
            Back = new Control(null, "<Keyboard>/escape");

        /// <summary>The longest that one frame may count for: when the Mac wakes, or the window comes back, what was missed is not made up for.</summary>
        const float LongestStep = 0.05f;

        public Camera Camera { get; private set; }
        public HostScreens Screens { get; private set; }
        /// <summary>The opening is being shown, and Home is not there yet.</summary>
        public bool IsOpening { get; private set; }
        /// <summary>The service that does the work. It is started when this opens and ended when it closes.</summary>
        public HostService Service { get; private set; }
        /// <summary>The world that is played in, or null as long as nobody can come.</summary>
        public HostWorld World { get; private set; }
        /// <summary>Which one that is. (Only tests and pictures put another here.)</summary>
        public static Func<HostService> Made = HostService.OfThisMac;
        /// <summary>How ready everything is: what the service says. (Only tests and pictures put another here.)</summary>
        public IReadiness Readiness;
        /// <summary>In seconds, and never slower than it is: what is shown at what time goes by it. Tests and pictures have one of their own.</summary>
        public Func<double> Clock = () => Time.realtimeSinceStartupAsDouble;
        public Action Quit = () => Application.Quit();

        HostSettings _settings;
        Opening _opening;
        double _began = -1.0;
        Canvas _canvas;
        InputActionAsset _input;
        InputAction _back, _next, _other;
        InputSystemUIInputModule _module;
        bool _held, _closing, _endOnClose, _endingRoomForQuit, _roomEndAnswered;
        double _endingRoomUntil;
        Keyboard _typing;
        readonly StringBuilder _typed = new StringBuilder();

        IntPtr _going;
        bool _behindWas;
        int _rateWas;
        float _stepWas;

        void Awake()
        {
            _behindWas = Application.runInBackground;
            _rateWas = Application.targetFrameRate;
            _stepWas = Time.maximumDeltaTime;
            Application.runInBackground = true;     // a world that somebody is in goes on when the window is minimised
            _going = MacSystem.GoOn("ImagineVR hosts");
            Application.targetFrameRate = 60;
            Time.maximumDeltaTime = LongestStep;

            FirstWindow();
            Service = Made();
            Readiness = Service;
            Application.wantsToQuit += MayClose;

            Camera = Child("Camera").AddComponent<Camera>();
            Camera.clearFlags = CameraClearFlags.SolidColor;
            Camera.backgroundColor = Color.black;
            Camera.orthographic = true;
            Camera.cullingMask = 1 << HostLook.Layer;

            _canvas = Child("Screens").AddComponent<Canvas>();
            _canvas.gameObject.layer = HostLook.Layer;
            _canvas.renderMode = RenderMode.ScreenSpaceCamera;
            _canvas.worldCamera = Camera;
            _canvas.planeDistance = 1f;
            _canvas.vertexColorAlwaysGammaSpace = true;     // or the dark of the opening has a dozen shades, and is seen in stripes
            _canvas.gameObject.AddComponent<GraphicRaycaster>();
            Listen();
            Fit();

            _settings = new HostSettings(Path.Combine(ImagineApp.Data, "host.json"));
            var wood = new GameObject("Clearing") { layer = HostLook.Layer }.AddComponent<Clearing>();
            wood.raycastTarget = false;
            wood.transform.SetParent(_canvas.transform, false);
            wood.rectTransform.anchorMin = Vector2.zero;
            wood.rectTransform.anchorMax = Vector2.one;
            wood.rectTransform.sizeDelta = Vector2.zero;
            RectTransform frame = HostLook.Place(_canvas.transform, "Frame", 0f, 0f, Width, Height);
            frame.anchorMin = frame.anchorMax = frame.pivot = new Vector2(0.5f, 0.5f);
            Screens = new HostScreens(frame, _settings, Service, () => Readiness, () => Quit());
            Screens.World = () => World;
            _opening = new Opening(frame, Screens, wood);
            IsOpening = !_settings.SkipOpening;
            if (IsOpening) Show(0f);
            else _opening.End();
        }

        void Show(float seconds)
        {
            if (_settings.Still) _opening.Still();
            else _opening.At(seconds);
        }

        GameObject Child(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            return go;
        }

        /// <summary>The mouse, and as many keys as it takes to do without one.</summary>
        void Listen()
        {
            _input = ScriptableObject.CreateInstance<InputActionAsset>();
            InputActionMap map = _input.AddActionMap("Host");
            InputAction point = map.AddAction("Point", InputActionType.PassThrough, "<Mouse>/position", expectedControlLayout: "Vector2");
            point.wantsInitialStateCheck = true;        // a mouse that has not moved since is somewhere all the same
            InputAction click = map.AddAction("Click", InputActionType.PassThrough, "<Mouse>/leftButton", expectedControlLayout: "Button");
            InputAction scroll = map.AddAction("Scroll", InputActionType.PassThrough, "<Mouse>/scroll", expectedControlLayout: "Vector2");
            InputAction move = map.AddAction("Move", InputActionType.Value, expectedControlLayout: "Vector2");
            move.AddCompositeBinding("2DVector").With("Up", "<Keyboard>/upArrow").With("Down", "<Keyboard>/downArrow").With("Left", "<Keyboard>/leftArrow").With("Right", "<Keyboard>/rightArrow");
            InputAction choose = map.AddAction("Choose", InputActionType.Button, Choose.Desktop);
            choose.AddBinding("<Keyboard>/numpadEnter");
            choose.AddBinding("<Keyboard>/space");
            _back = map.AddAction("Back", InputActionType.Button, Back.Desktop);
            _next = map.AddAction("Next", InputActionType.Button, Next.Desktop);
            _other = map.AddAction("Other", InputActionType.Button, "<Keyboard>/shift");

            GameObject go = Child("Input");
            go.SetActive(false);        // until it knows its keys: it would bind a set of its own, with a gamepad's and WASD among them
            go.AddComponent<EventSystem>();
            _module = go.AddComponent<InputSystemUIInputModule>();
            _module.actionsAsset = _input;
            _module.point = InputActionReference.Create(point);
            _module.leftClick = InputActionReference.Create(click);
            _module.scrollWheel = InputActionReference.Create(scroll);
            _module.move = InputActionReference.Create(move);
            _module.submit = InputActionReference.Create(choose);
            _module.deselectOnBackgroundClick = false;
            go.SetActive(true);
            _back.Enable();
            _next.Enable();
            _other.Enable();        // (the module sees to the rest)
            LetGo();
        }

        /// <summary>Whatever is held down was pressed for something else. Nothing here hears of it, nor of anything until all of it has been let go of.</summary>
        void LetGo()
        {
            _held = true;
            _module.enabled = false;
        }

        /// <summary>Letters come from the keyboard that is in use, as they are on it, and are kept until the frame has come to them.</summary>
        void Hear(Keyboard keys)
        {
            if (keys == _typing) return;
            if (_typing != null) _typing.onTextInput -= Typed;
            _typing = keys;
            if (_typing != null) _typing.onTextInput += Typed;
        }

        void Typed(char letter) { _typed.Append(letter); }

        /// <summary>One of what the screens are used with: a click, or a key that chooses or goes back.</summary>
        static bool Any(Func<ButtonControl, bool> how)
        {
            Keyboard keys = Keyboard.current;
            Mouse mouse = Mouse.current;
            return mouse != null && how(mouse.leftButton)
                || keys != null && (how(keys.enterKey) || how(keys.numpadEnterKey) || how(keys.spaceKey) || how(keys.escapeKey));
        }

        static bool Skipped() => Any(b => b.wasPressedThisFrame);
        static bool AnythingDown() => Any(b => b.isPressed || b.wasPressedThisFrame);

        void OnApplicationFocus(bool here) { if (_module != null) LetGo(); }

        void Update()
        {
            Fit();
            Hear(Keyboard.current);
            double now = Clock();
            Service.Tick(now);
            Worlds();
            if (_closing)
            {
                if (_endingRoomForQuit)
                {
                    if ((!_roomEndAnswered || Service.HostedRoom.Text("state") == "ending") && now < _endingRoomUntil) return;
                    _endingRoomForQuit = false;
                    Service.End();
                }
                if (Service.Gone) Quit();
                return;
            }
            if (_began < 0.0) _began = now;     // when it is first seen, and not when it was made
            float shown = (float)(now - _began);
            if (IsOpening)
            {
                if (shown < (_settings.Still ? Opening.LongestStill : Opening.Longest) && !Skipped()) Show(shown);
                else
                {
                    IsOpening = false;
                    _opening.End();
                    LetGo();        // what it was skipped with is not for Home
                }
            }
            else if (_held && !AnythingDown())
            {
                _held = false;
                _module.enabled = true;
            }
            else if (!_held)
            {
                if (_back.WasPressedThisFrame()) Screens.Escape();
                if (_next.WasPressedThisFrame()) Screens.Step(_other.IsPressed());
                if (_typing != null) Screens.Type(_typed.Length > 0 ? _typed.ToString() : null, _typing, shown);
            }
            _typed.Clear();
            Screens.Look(shown);
            Screens.Host.Cursor.canvasRenderer.SetAlpha(_settings.Still ? 1f : HostLook.Breath(shown));
        }

        /// <summary>As long as somebody may come there is a world for them, which only the service that runs just then knows.</summary>
        void Worlds()
        {
            bool open = Service.Runs && Service.HostingOpen && !_closing;
            if (open == (World != null)) return;
            if (!open) World.End();
            World = open ? HostWorld.Of(transform, Service.Speaks) : null;
        }

        /// <summary>
        /// The first time, the window is as small as the project asks for, on any display. It is made to go with this one: most of it, and
        /// all of the window to be seen. Unity remembers what somebody made of it later.
        /// </summary>
        static void FirstWindow()
        {
            if (Application.isEditor || Application.isBatchMode || Screen.fullScreenMode != FullScreenMode.Windowed || Screen.width != (int)Width || Screen.height != (int)Height) return;
            Vector2Int size = Fitting(Screen.mainWindowDisplayInfo.workArea.size);
            Screen.SetResolution(size.x, size.y, FullScreenMode.Windowed);
        }

        /// <summary>How large the first window is where there is so much room.</summary>
        public static Vector2Int Fitting(Vector2Int room)
        {
            float scale = 0.85f * Mathf.Min(room.x / Width, room.y / Height);
            if (scale <= 0f) scale = 1f;        // nobody knows
            return new Vector2Int(Mathf.RoundToInt(Width * scale), Mathf.RoundToInt(Height * scale));
        }

        /// <summary>The screens as large as the window allows, with nothing of them outside it.</summary>
        void Fit()
        {
            float scale = Mathf.Max(0.1f, Mathf.Min(Camera.pixelWidth / Width, Camera.pixelHeight / Height));
            if (!Mathf.Approximately(_canvas.scaleFactor, scale)) _canvas.scaleFactor = scale;
        }

        /// <summary>How long the last frame may stay up while the service goes. It is nearly always gone by then.</summary>
        const double LastFrame = 1.0;

        /// <summary>
        /// Somebody closes the app, by whatever way there is. The service goes first. If that takes longer than a moment the app stays, says so,
        /// and closes when it is gone.
        /// </summary>
        public bool MayClose()
        {
            if (!_closing && !_endOnClose && Service.Runs && Service.HostingOpen)
            {
                if (IsOpening)
                {
                    IsOpening = false;
                    _opening.End();
                }
                Screens.AskBeforeClosing(() => { _endOnClose = true; Quit(); });
                return false;
            }
            if (!_closing && _endOnClose && Service.Runs && Service.HostingOpen)
            {
                _closing = true;
                _endingRoomForQuit = true;
                _roomEndAnswered = false;
                _endingRoomUntil = Clock() + 10.5;
                LetGo();
                Screens.Closing();
                Service.Hosting("room/end", true, new System.Collections.Generic.Dictionary<string, object>(), _ => _roomEndAnswered = true);
                return false;
            }
            Service.End();
            if (Service.Wait(LastFrame)) return true;
            _closing = true;
            LetGo();
            Screens.Closing();
            return false;
        }

        void OnDestroy()
        {
            Application.wantsToQuit -= MayClose;
            if (World != null) World.End();
            Screens?.DisposeHosting();
            Service.EndNow();
            Hear(null);
            foreach (InputActionReference each in new[] { _module.point, _module.leftClick, _module.scrollWheel, _module.move, _module.submit }) Destroy(each);
            _input.Disable();
            Destroy(_input);
            MacSystem.Rest(_going);
            Application.runInBackground = _behindWas;
            Application.targetFrameRate = _rateWas;
            Time.maximumDeltaTime = _stepWas;
        }
    }
}
