using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ImagineVR
{
    /// <summary>
    /// Consent-gated live spectator viewport on the Mac (#286 #287 #315).
    /// Can NEVER grant Watch access; displays frames strictly when Watch is granted on the headset,
    /// the room is active, and this page is visible and unhidden.
    /// </summary>
    public sealed class WatchSheet : HostSheet
    {
        readonly RawImage _view;
        readonly TextMeshProUGUI _status, _legend, _score;
        readonly HostButton _eyes, _follow, _free, _tabletop, _return, _pause, _clean, _hide, _back;
        bool _cleanView, _hidden, _dragging;
        float _nextScore;
        (SpectatorCamera.ViewMode, bool, bool, bool, string) _told;       // what the caption was written for

        HostWorld ActiveWorld => Host.World?.Invoke();

        public WatchSheet(HostScreens host) : base(host, HostPage.Watch, "Live view")
        {
            _status = Text("Watch status", 16f, HostLook.Dim);
            _legend = Text("Watch controls", 13.5f, HostLook.Dim);
            _score = Text("Watch score", 16f, HostLook.Bright);
            _score.alignment = TextAlignmentOptions.Right;
            _score.textWrappingMode = TextWrappingModes.NoWrap;
            HostLook.Move(_score.rectTransform, 804f, 58f, 296f, 24f);

            RectTransform viewRect = HostLook.Place(At, "Spectator viewport", Pad, 76f, 748f, 420f);
            _view = viewRect.gameObject.AddComponent<RawImage>();
            _view.raycastTarget = false;
            _view.color = Color.white;
            _view.gameObject.SetActive(false);

            _eyes = Button("Through their eyes", 296f, () => ActiveWorld?.Spectator?.SetMode(SpectatorCamera.ViewMode.Eyes), 40f);
            _follow = Button("Follow", 136f, () => ActiveWorld?.Spectator?.SetMode(SpectatorCamera.ViewMode.Follow), 40f);
            _free = Button("Free flight", 296f, () => ActiveWorld?.Spectator?.SetMode(SpectatorCamera.ViewMode.Free), 40f);
            _tabletop = Button("Tabletop", 144f, () => ActiveWorld?.Spectator?.SetMode(SpectatorCamera.ViewMode.Tabletop), 40f);
            _return = Button("Return to player", 296f, () => ActiveWorld?.Spectator?.ReturnToPlayer(), 40f);
            _pause = Button("Pause", 144f, TogglePause, 40f);
            _clean = Button("Clean view", 144f, () => { _cleanView = !_cleanView; Again(); }, 40f);
            _hide = Button("Hide", 144f, () => { _hidden = !_hidden; SyncVisibility(); Again(); }, 40f);
            _back = Button("Back", 136f, Host.Back, 40f);
        }

        public override void Opened()
        {
            base.Opened();
            _hidden = false;
            _nextScore = 0f;
            SyncVisibility();
        }

        public override void Closed()
        {
            ActiveWorld?.Spectator?.SetVisible(false);
            _view.texture = null;
            _view.gameObject.SetActive(false);
        }

        void TogglePause()
        {
            SpectatorCamera cam = ActiveWorld?.Spectator;
            if (cam != null) cam.SetPaused(!cam.Paused);
        }

        protected override void Move(float now)
        {
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.cKey.wasPressedThisFrame) { _cleanView = !_cleanView; Again(); }
                if (kb.rKey.wasPressedThisFrame) ActiveWorld?.Spectator?.ReturnToPlayer();
            }
            bool wasShowing = _view.gameObject.activeSelf;
            bool showing = SyncVisibility();
            Handles(Mouse.current);
            SpectatorCamera cam = ActiveWorld?.Spectator;
            var shown = cam != null ? (cam.Mode, cam.Paused, cam.Degraded, cam.Tracking, ActiveWorld.RoomState) : default;
            if (showing != wasShowing || !shown.Equals(_told)) Again();
            _told = shown;
            ReadScore(now, showing && !_cleanView);
        }

        void ReadScore(float now, bool visible)
        {
            if (!visible)
            {
                _score.gameObject.SetActive(false);
                _nextScore = 0f;
                return;
            }
            if (now < _nextScore) return;
            _nextScore = now + 0.2f;
            var shown = ActiveWorld.World.Play.Shown();
            string text = shown.Count == 0 ? "" : $"{shown[0].label} {shown[0].value}";
            if (shown.Count > 1) text += $"  ·  {shown[1].label} {shown[1].value}";
            _score.text = Terminal.Plain(text);
            _score.gameObject.SetActive(text.Length > 0);
        }

        /// <summary>Dragging over the picture turns it, with shift or the other button it moves, and two fingers or the wheel come nearer.</summary>
        void Handles(Mouse mouse)
        {
            SpectatorCamera cam = ActiveWorld?.Spectator;
            if (mouse == null || cam == null || !cam.Visible || cam.Mode == SpectatorCamera.ViewMode.Eyes) { _dragging = false; return; }
            Vector2 at = mouse.position.ReadValue();
            bool over = RectTransformUtility.RectangleContainsScreenPoint(_view.rectTransform, at, _view.canvas != null ? _view.canvas.worldCamera : null);
            bool left = mouse.leftButton.isPressed, other = mouse.rightButton.isPressed;
            if (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame) _dragging = over;
            if (!left && !other) _dragging = false;
            if (_dragging) Dragged(cam, mouse.delta.ReadValue(), other || Keyboard.current != null && Keyboard.current.shiftKey.isPressed);
            float wheel = mouse.scroll.ReadValue().y;
            if (over && wheel != 0f) cam.Zoom(Mathf.Clamp(wheel, -3f, 3f));
        }

        /// <param name="by">In pixels, as the mouse went: what is under it goes along.</param>
        public static void Dragged(SpectatorCamera cam, Vector2 by, bool moves)
        {
            if (moves) cam.Pan(by * -0.02f);
            else cam.Orbit(by * 0.2f);
        }

        bool SyncVisibility()
        {
            HostWorld world = ActiveWorld;
            bool permitted = world != null && world.Watch.Watch;
            bool active = world != null && world.RoomState == "active";
            bool minimized = Screen.width <= 1 || Screen.height <= 1;
            bool show = permitted && active && !_hidden && !minimized;
            if (world?.Spectator != null)
            {
                world.Spectator.SetVisible(show);
                _view.texture = show ? world.Spectator.Texture : null;
            }
            else _view.texture = null;
            _view.gameObject.SetActive(show && _view.texture != null);
            return _view.gameObject.activeSelf;
        }

        protected override float Lay(float y)
        {
            HostWorld world = ActiveWorld;
            bool permitted = world != null && world.Watch.Watch;
            bool active = world != null && world.RoomState == "active";
            SpectatorCamera cam = world?.Spectator;
            bool following = cam != null && (cam.Mode == SpectatorCamera.ViewMode.Eyes || cam.Mode == SpectatorCamera.ViewMode.Follow);
            bool trackingLost = following && !cam.Tracking;
            const string waiting = "Waiting for headset tracking…";

            if (!permitted)
            {
                _cleanView = false;
                _view.gameObject.SetActive(false);
                _view.texture = null;
                y = Say(_status, "Host only — watching is turned off on the headset. Permission can only be granted from VR.", Pad, y, Main, 14f);
                Put(_back, Pad, y);
                return y + 40f;
            }

            if (_cleanView)
            {
                const float high = 444f, wide = high * SpectatorCamera.DefaultWidth / SpectatorCamera.DefaultHeight;
                HostLook.Move(_view.rectTransform, (Width - wide) * 0.5f, 24f, wide, high);
                string cleanStatus = _hidden ? "View hidden. Simulation keeps running on this Mac."
                    : !active ? "Reconnecting… waiting for live world state."
                    : trackingLost ? waiting : "";
                Say(_status, cleanStatus, Pad + 368f, 487f, Width - 2f * Pad - 368f, 0f);
                _legend.gameObject.SetActive(false);
                _clean.Label.text = "Show controls";
                Put(_clean, Pad, 478f, width: 196f);
                Put(_back, Pad + 208f, 478f);
                return 518f;
            }

            HostLook.Move(_view.rectTransform, Pad, 82f, 748f, 420f);
            string statusText = _hidden ? "View hidden. Simulation keeps running on this Mac."
                : !active ? "Reconnecting… waiting for live world state."
                : $"{cam?.ModeName}{(cam != null && cam.Paused ? " · Paused" : "")}{(trackingLost ? " · " + waiting : "")}{(cam != null && cam.Degraded ? " · Reduced rate" : "")}";
            Say(_status, statusText, Pad, 60f, 748f, 0f);

            float sx = 804f, sy = 82f;
            Put(_eyes, sx, sy, cam != null && cam.Mode == SpectatorCamera.ViewMode.Eyes);
            sy += 50f;
            Put(_follow, sx, sy, cam != null && cam.Mode == SpectatorCamera.ViewMode.Follow, width: 144f);
            Put(_tabletop, sx + 152f, sy, cam != null && cam.Mode == SpectatorCamera.ViewMode.Tabletop);
            sy += 50f;
            Put(_free, sx, sy, cam != null && cam.Mode == SpectatorCamera.ViewMode.Free);
            sy += 50f;
            Put(_return, sx, sy);
            sy += 50f;
            _pause.Label.text = cam != null && cam.Paused ? "Resume" : "Pause";
            Put(_pause, sx, sy);
            _hide.Label.text = _hidden ? "Show" : "Hide";
            Put(_hide, sx + 152f, sy);
            sy += 54f;

            string controls = cam?.Mode switch
            {
                SpectatorCamera.ViewMode.Eyes => "The wearer aims this view. Dragging and scrolling are off.",
                SpectatorCamera.ViewMode.Follow => "Scroll to set the follow distance.",
                SpectatorCamera.ViewMode.Tabletop => "Drag to turn. Shift-drag to pan. Scroll to zoom.",
                _ => "Drag to look. Shift-drag to move. Scroll to travel. WASD and QE move, IJKL turn."
            };
            SayLines(_legend, controls + "\nR reframes. C hides the controls.", sx, sy, 296f, 0f);
            Put(_clean, sx, 462f);
            _clean.Label.text = "Clean";
            Put(_back, sx + 152f, 462f, width: 144f);
            return 504f;
        }
    }
}
