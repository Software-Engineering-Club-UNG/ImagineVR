using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace ImagineVR
{
    /// <summary>
    /// The app on the Mac: it hosts, and nobody plays in it. It is made in place of ImagineApp and has none of what that has. What
    /// it changes of the process, and all that listens for a key, goes when it goes.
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
        const int Layer = 5;        // UI

        public Camera Camera { get; private set; }

        Canvas _canvas;
        InputActionAsset _input;
        InputSystemUIInputModule _module;
        bool _held;

        bool _behindWas;
        int _rateWas;
        float _stepWas;

        void Awake()
        {
            _behindWas = Application.runInBackground;
            _rateWas = Application.targetFrameRate;
            _stepWas = Time.maximumDeltaTime;
            Application.runInBackground = true;     // a world that somebody is in goes on when the window is minimised
            Application.targetFrameRate = 60;
            Time.maximumDeltaTime = LongestStep;

            Camera = Child("Camera").AddComponent<Camera>();
            Camera.clearFlags = CameraClearFlags.SolidColor;
            Camera.backgroundColor = Color.black;
            Camera.orthographic = true;
            Camera.cullingMask = 1 << Layer;

            _canvas = Child("Screens").AddComponent<Canvas>();
            _canvas.gameObject.layer = Layer;
            _canvas.renderMode = RenderMode.ScreenSpaceCamera;
            _canvas.worldCamera = Camera;
            _canvas.planeDistance = 1f;
            _canvas.gameObject.AddComponent<GraphicRaycaster>();
            Listen();
            Fit();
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
            InputAction click = map.AddAction("Click", InputActionType.PassThrough, "<Mouse>/leftButton", expectedControlLayout: "Button");
            InputAction move = map.AddAction("Move", InputActionType.Value, expectedControlLayout: "Vector2");
            move.AddCompositeBinding("2DVector").With("Up", "<Keyboard>/upArrow").With("Down", "<Keyboard>/downArrow").With("Left", "<Keyboard>/leftArrow").With("Right", "<Keyboard>/rightArrow");
            InputAction choose = map.AddAction("Choose", InputActionType.Button, Choose.Desktop);
            choose.AddBinding("<Keyboard>/numpadEnter");
            choose.AddBinding("<Keyboard>/space");

            GameObject go = Child("Input");
            go.SetActive(false);        // until it knows its keys: it would bind a set of its own, with a gamepad's and WASD among them
            go.AddComponent<EventSystem>();
            _module = go.AddComponent<InputSystemUIInputModule>();
            _module.actionsAsset = _input;
            _module.point = InputActionReference.Create(point);
            _module.leftClick = InputActionReference.Create(click);
            _module.move = InputActionReference.Create(move);
            _module.submit = InputActionReference.Create(choose);
            _module.deselectOnBackgroundClick = false;
            go.SetActive(true);
            LetGo();
        }

        /// <summary>Whatever is held down was pressed for something else. Nothing here hears of it, nor of anything until all of it has been let go of.</summary>
        void LetGo()
        {
            _held = true;
            _module.enabled = false;
        }

        static bool AnythingDown()
        {
            Keyboard keys = Keyboard.current;
            Mouse mouse = Mouse.current;
            bool Is(UnityEngine.InputSystem.Controls.ButtonControl b) => b.isPressed || b.wasPressedThisFrame;
            return mouse != null && Is(mouse.leftButton)
                || keys != null && (Is(keys.enterKey) || Is(keys.numpadEnterKey) || Is(keys.spaceKey) || Is(keys.escapeKey));
        }

        void OnApplicationFocus(bool here) { if (_module != null) LetGo(); }

        void Update()
        {
            Fit();
            if (_held && !AnythingDown())
            {
                _held = false;
                _module.enabled = true;
            }
        }

        /// <summary>The screens as large as the window allows, with nothing of them outside it.</summary>
        void Fit()
        {
            float scale = Mathf.Max(0.1f, Mathf.Min(Camera.pixelWidth / Width, Camera.pixelHeight / Height));
            if (!Mathf.Approximately(_canvas.scaleFactor, scale)) _canvas.scaleFactor = scale;
        }

        void OnDestroy()
        {
            foreach (InputActionReference each in new[] { _module.point, _module.leftClick, _module.move, _module.submit }) Destroy(each);
            _input.Disable();
            Destroy(_input);
            Application.runInBackground = _behindWas;
            Application.targetFrameRate = _rateWas;
            Time.maximumDeltaTime = _stepWas;
        }
    }
}
