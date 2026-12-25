using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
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
        readonly HostButton _eyes, _behind, _follow, _free, _tabletop, _return, _pause, _clean, _hide, _back;
        readonly TextMeshProUGUI _title, _said, _tip;
        readonly Box _under, _cross, _overGoal;
        readonly TextMeshProUGUI _goal, _mark, _arrow;
        readonly Card[] _cards;
        readonly Card _rover;
        Tray _tray;
        bool _cleanView, _hidden, _dragging, _byKeys;
        Vector2 _pressed, _aim = new Vector2(0.5f, 0.45f), _mouse;       // where a button went down, in pixels; and what is aimed at, from the picture's lower left corner
        int _toldNews = -1;
        const float Drags = 6f;     // in pixels: so far and it is no click any more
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

            _eyes = Button("Through their eyes", 296f, () => Views(SpectatorCamera.ViewMode.Eyes), 36f);
            _behind = Button("Car", 96f, () => Views(SpectatorCamera.ViewMode.Rover), 36f);
            _follow = Button("Follow", 136f, () => Views(SpectatorCamera.ViewMode.Follow), 36f);
            _free = Button("Free flight", 168f, () => Views(SpectatorCamera.ViewMode.Free), 36f);
            _tabletop = Button("Tabletop", 144f, () => Views(SpectatorCamera.ViewMode.Tabletop), 36f);
            _return = Button("Return", 120f, () => ActiveWorld?.Spectator?.ReturnToPlayer(), 36f);
            _pause = Button("Pause", 144f, TogglePause, 36f);
            _clean = Button("Clean view", 144f, () => { _cleanView = !_cleanView; Again(); }, 40f);
            _hide = Button("Hide", 144f, () => { _hidden = !_hidden; SyncVisibility(); Again(); }, 36f);
            _back = Button("Back", 136f, Host.Back, 40f);

            _title = Text("Send title", 14.5f, HostLook.Dim);
            _said = Text("Send words", 14f, HostLook.Text);
            _cards = Array.ConvertAll(new[] { Effect.Fireflies, Effect.Ducks, Effect.Hat, Rover.Kind }, kind => Made(Card.Make(At, kind, this)));
            _rover = _cards[3];
            // over the picture: where the keyboard aims, and what is there
            _cross = HostLook.Block(At, "Aim", 0f, 0f, 22f, 22f, Color.clear, 11f);
            _cross.Set(Color.clear, HostLook.Bright, 2.5f, 11f);
            _under = HostLook.Block(At, "Tip", 0f, 0f, 100f, 28f, HostLook.Of("#0B0D12", 0.92f), 5f);
            _tip = HostLook.Write(_under.transform, "Tip words", 10f, 5f, 100f, 20f, 14f, HostLook.Bright);
            _tip.textWrappingMode = TextWrappingModes.NoWrap;
            // what they are after: in words under the picture, and in it where that is
            _goal = Text("Their goal", 15f, Pal.Hex(GoalMark.Colour));
            _goal.textWrappingMode = TextWrappingModes.NoWrap;
            _goal.overflowMode = TextOverflowModes.Ellipsis;
            _overGoal = HostLook.Block(At, "Goal", 0f, 0f, 80f, 24f, HostLook.Of("#0B0D12", 0.72f), 5f);
            _mark = HostLook.Write(_overGoal.transform, "Goal words", 0f, 3f, 80f, 20f, 14f, Pal.Hex(GoalMark.Colour), "", TextAlignmentOptions.Top);
            _mark.textWrappingMode = TextWrappingModes.NoWrap;
            _arrow = HostLook.Write(At, "Way to the goal", 0f, 0f, 28f, 28f, 22f, Pal.Hex(GoalMark.Colour), "\u25B6", TextAlignmentOptions.Center);
            _arrow.rectTransform.pivot = new Vector2(0.5f, 0.5f);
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
            _tray?.Drop();
            Car?.Stays();       // nobody is at the wheel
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
                if (!_cleanView)
                    for (int i = 0; i < _cards.Length; i++)
                        if ((i == 0 ? kb.digit1Key : i == 1 ? kb.digit2Key : i == 2 ? kb.digit3Key : kb.digit4Key).wasPressedThisFrame && _cards[i].gameObject.activeInHierarchy) { Host.Select(_cards[i]); Takes(_cards[i].Kind, false); }
            }
            bool wasShowing = _view.gameObject.activeSelf;
            bool showing = SyncVisibility();
            Drives(kb, showing);
            Handles(Mouse.current);
            SpectatorCamera cam = ActiveWorld?.Spectator;
            var shown = cam != null ? (cam.Mode, cam.Paused, cam.Degraded, cam.Tracking, ActiveWorld.RoomState + (Car != null ? " with a rover" : "")) : default;
            if (showing != wasShowing || !shown.Equals(_told)) Again();
            _told = shown;
            ReadScore(now, showing && !_cleanView);
            Goals(showing && !_cleanView);
            Aims(now, showing);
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

        /// <summary>What they are after, and where that is: so somebody here can tell them the way (#262). The metres are from them, and not from who looks.</summary>
        void Goals(bool visible)
        {
            World world = visible ? ActiveWorld.World : null;
            string words = world != null ? Terminal.Plain(world.Play.Objective) : "";
            _goal.gameObject.SetActive(words.Length > 0);
            Bounds at = default;
            Camera cam = words.Length > 0 && world.Play.Goal.Find(out at) ? ActiveWorld.Spectator?.Camera : null;
            string off = cam != null ? GoalMark.Metres(Vector3.Distance(at.ClosestPoint(world.Player.Eyes), world.Player.Eyes)) : null;
            words = "Their goal" + (off != null ? ", " + off : "") + ": " + words;      // (words that are too long are cut off at the end)
            if (_goal.gameObject.activeSelf && _goal.text != words) _goal.text = words;

            Vector3 over = cam != null ? GoalMark.Over(at, cam.transform.position) : default, seen = cam != null ? cam.WorldToViewportPoint(over) : default;
            bool inside = cam != null && seen.z > 0f && seen.x > 0.02f && seen.x < 0.98f && seen.y > 0.04f && seen.y < 0.94f;
            _overGoal.gameObject.SetActive(inside);
            _arrow.gameObject.SetActive(cam != null && !inside);
            if (cam == null) return;
            RectTransform view = _view.rectTransform;
            Vector2 corner = view.anchoredPosition, size = view.sizeDelta;
            if (inside)
            {
                if (_mark.text != off) _mark.text = off;
                float wide = Mathf.Ceil(_mark.GetPreferredValues(off).x) + 16f;
                HostLook.Move(_mark.rectTransform, 0f, 3f, wide, 20f);
                HostLook.Move(_overGoal.rectTransform, Mathf.Clamp(corner.x + seen.x * size.x - wide * 0.5f, corner.x + 2f, corner.x + size.x - wide - 2f), -corner.y + (1f - seen.y) * size.y - 24f, wide, 24f);
                return;
            }
            float high = cam.fieldOfView * 0.5f, side = Mathf.Atan(Mathf.Tan(high * Mathf.Deg2Rad) * cam.aspect) * Mathf.Rad2Deg;
            float turned = GoalMark.Turn(cam.transform, over, side, high, ref _goalRight, out _);
            // from the middle of the picture that way, to where its edge is
            var way = new Vector2(Mathf.Cos(turned * Mathf.Deg2Rad), Mathf.Sin(turned * Mathf.Deg2Rad));
            Vector2 half = size * 0.5f - Vector2.one * 22f;
            float far = Mathf.Min(half.x / Mathf.Max(Mathf.Abs(way.x), 1e-4f), half.y / Mathf.Max(Mathf.Abs(way.y), 1e-4f));
            _arrow.rectTransform.anchoredPosition = corner + new Vector2(size.x * 0.5f + way.x * far, -size.y * 0.5f + way.y * far);
            _arrow.rectTransform.localRotation = Quaternion.Euler(0f, 0f, turned);
        }
        bool _goalRight = true;

        /// <summary>Dragging over the picture turns it, with shift or the other button it moves, and two fingers or the wheel come nearer.</summary>
        void Handles(Mouse mouse)
        {
            SpectatorCamera cam = ActiveWorld?.Spectator;
            if (mouse == null || cam == null || !cam.Visible) { _dragging = false; return; }
            Vector2 at = mouse.position.ReadValue();
            bool over = Within(at, out Vector2 aim);
            if (at != _mouse && over) (_aim, _byKeys) = (aim, false);
            _mouse = at;
            if (mouse.leftButton.wasPressedThisFrame) _pressed = over ? at : new Vector2(float.NaN, 0f);
            // a click is one that did not go anywhere: so the view can still be turned while something is chosen
            if (mouse.leftButton.wasReleasedThisFrame && over && (at - _pressed).magnitude < Drags)
            {
                if (Aiming) Sends();
                else if (Car is RoverCar car && !car.Held && ActiveWorld.Places.Under(Rover.Kind, cam.Camera.ViewportPointToRay(aim), 0) is { On: true } there) car.Drives(there.At);
            }
            if (cam.Mode is SpectatorCamera.ViewMode.Eyes or SpectatorCamera.ViewMode.Rover) { _dragging = false; return; }
            bool left = mouse.leftButton.isPressed, other = mouse.rightButton.isPressed;
            if (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame) _dragging = over;
            if (!left && !other) _dragging = false;
            if (_dragging) Dragged(cam, mouse.delta.ReadValue(), other || Keyboard.current != null && Keyboard.current.shiftKey.isPressed);
            float wheel = mouse.scroll.ReadValue().y;
            if (over && wheel != 0f) cam.Zoom(Mathf.Clamp(wheel, -3f, 3f));
        }

        // ------------------------------------------------------------------ what a friend here sends (#288)

        /// <summary>One thing to send. While it is chosen the arrows aim it and Enter sends it.</summary>
        sealed class Card : HostButton
        {
            WatchSheet _sheet;
            TextMeshProUGUI _side;
            public string Kind { get; private set; }

            public static Card Make(Transform at, string kind, WatchSheet sheet)
            {
                Card it = null;
                it = Make<Card>(at, kind == Rover.Kind ? "Rover" : Offers.Name(kind), 0f, 0f, 296f, 34f, 16f, () => sheet.Takes(it.Kind, true), false, true);
                (it._sheet, it.Kind) = (sheet, kind);
                it._side = HostLook.Write(it.transform, "Side", 146f, 7f, 138f, 20f, 14f, HostLook.Dim, "", TextAlignmentOptions.TopRight);
                it._side.textWrappingMode = TextWrappingModes.NoWrap;
                return it;
            }

            public void Says(string side, Color color)
            {
                if (_side.text != side) _side.text = side;
                _side.color = Leads ? HostLook.Ink : color;
            }

            public override void OnMove(AxisEventData e)
            {
                if (_sheet._tray?.Kind == null && !(this == _sheet._rover && _sheet.Car != null)) base.OnMove(e);
                else e.Use();       // (they aim, or drive)
            }

            public override void Keys(string typed, Keyboard keys, float now)
            {
                if (_sheet._tray?.Kind == null) return;
                var by = new Vector2((keys.rightArrowKey.isPressed ? 1f : 0f) - (keys.leftArrowKey.isPressed ? 1f : 0f), (keys.upArrowKey.isPressed ? 1f : 0f) - (keys.downArrowKey.isPressed ? 1f : 0f));
                if (by != Vector2.zero) _sheet.Steers(by * (keys.shiftKey.isPressed ? 0.12f : 0.4f));
            }

            public override bool Clear()
            {
                if (_sheet._tray?.Kind != null) { _sheet.LetsBe(); return true; }
                if (this != _sheet._rover || _sheet.Car == null) return false;
                _sheet.CallsBack();
                return true;
            }
        }

        // ------------------------------------------------------------------ the rover (#289)

        /// <summary>The toy car that is out, or null.</summary>
        RoverCar Car => ActiveWorld?.Authority != null ? ActiveWorld.Authority.Rover : null;
        RoverCar _wasOut;

        /// <summary>Another view. Whoever drives goes on driving: the arrows are for the car still.</summary>
        void Views(SpectatorCamera.ViewMode mode)
        {
            ActiveWorld?.Spectator?.SetMode(mode);
            if (Car != null) Host.Select(_rover);
        }

        void CallsBack() { ActiveWorld?.Rover?.End("called_back"); Again(); }

        /// <summary>Each frame: what the keys say, straight to the car, which is in this same app. The letters drive it wherever the keyboard is on this page, and the arrows while it is at its card.</summary>
        void Drives(Keyboard kb, bool showing)
        {
            RoverCar car = Car;
            SpectatorCamera cam = ActiveWorld?.Spectator;
            if (cam != null) cam.KeysTaken = car != null;
            if (car != _wasOut)
            {
                // it is there: get behind it, and the keyboard is for it
                if (car != null && cam != null) { cam.SetMode(SpectatorCamera.ViewMode.Rover); if (!_cleanView) Host.Select(_rover); }
                _wasOut = car;
                Again();
            }
            if (car == null) return;
            if (kb == null || !showing) { (car.Gas, car.Steer) = (0f, 0f); return; }
            bool arrows = !Aiming && (Host.Focus == _rover || _cleanView);
            float Of(UnityEngine.InputSystem.Controls.KeyControl letter, UnityEngine.InputSystem.Controls.KeyControl arrow) => letter.isPressed || arrows && arrow.isPressed ? 1f : 0f;
            car.Gas = Of(kb.wKey, kb.upArrowKey) - Of(kb.sKey, kb.downArrowKey);
            car.Steer = Of(kb.dKey, kb.rightArrowKey) - Of(kb.aKey, kb.leftArrowKey);
            if (kb.fKey.isPressed) car.Waves();
            if (kb.hKey.wasPressedThisFrame && !car.Honks()) _breath = Time.unscaledTime + 1.5f;
        }
        float _breath;

        /// <summary>What the car does, for whoever drives it.</summary>
        string Driving(RoverCar car) =>
            Time.unscaledTime < _breath ? "Twice is enough for now."
            : car.Held ? "Being carried. It drives again when they set it down."
            : car.Flies ? "Whee!"
            : car.Lost ? "It can't get there. Try another way."
            : car.Goal.HasValue ? "On its way there."
            : car.Stopped ? "Something is in its way."
            : "Yours to drive. They can pick it up.";

        static string No(HostWorld world, string kind) => kind == Rover.Kind ? world.Rover.No : world.Offers.No(kind);
        static bool Shut(string no) => no is "not_playing" or "watch_off" or "help_off" or "mischief_off" or "rover_off";

        bool Aiming => _tray?.Kind != null;
        static string OrNot => Controls.LetBe.Name(false) + " lets it be.";

        /// <summary>A card was pressed: it is chosen, or if the keyboard aims it already it is sent. Choosing it again makes it look different.</summary>
        void Takes(string kind, bool pressed)
        {
            bool enter = Keyboard.current != null && (Keyboard.current.enterKey.wasPressedThisFrame || Keyboard.current.numpadEnterKey.wasPressedThisFrame || Keyboard.current.spaceKey.wasPressedThisFrame);
            if (pressed && enter && _tray?.Kind == kind) { Sends(); return; }
            HostWorld world = ActiveWorld;
            if (world == null || world.Offers == null) return;
            if (_tray == null || _tray.World != world) { _tray?.Dispose(); _tray = new Tray(world); }
            if (kind == Rover.Kind && Car != null) { _tray.Drop(); CallsBack(); return; }
            // with no leave for it there is nothing to choose, and its card says so
            if (Shut(No(world, kind))) { _tray.Drop(); Again(); return; }
            _hidden = false;
            _tray.Take(kind);
            _byKeys = (enter || !pressed) && !Within(_mouse, out _);
            if (_byKeys) _aim = new Vector2(0.5f, 0.45f);
            Again();
        }

        void LetsBe() { _tray?.Drop(); Again(); }

        /// <summary>The keyboard moves what is aimed at, by so much of the picture's height in a second.</summary>
        void Steers(Vector2 by)
        {
            _byKeys = true;
            by *= Time.unscaledDeltaTime;
            _aim = new Vector2(Mathf.Clamp(_aim.x + by.x * 0.5625f, 0.01f, 0.99f), Mathf.Clamp(_aim.y + by.y, 0.01f, 0.99f));
        }

        void Sends()
        {
            Camera cam = ActiveWorld?.Spectator?.Camera;
            if (cam == null || !Aiming) return;
            _tray.Send(cam.ViewportPointToRay(_aim));
            Again();
        }

        /// <summary>Whether that place on the screen is in the picture, and where in it, from its lower left corner.</summary>
        bool Within(Vector2 screen, out Vector2 at)
        {
            at = default;
            Camera sees = _view.canvas != null ? _view.canvas.worldCamera : null;
            if (!_view.gameObject.activeInHierarchy || !RectTransformUtility.ScreenPointToLocalPointInRectangle(_view.rectTransform, screen, sees, out Vector2 local)) return false;
            Rect rect = _view.rectTransform.rect;
            at = new Vector2((local.x - rect.xMin) / rect.width, (local.y - rect.yMin) / rect.height);
            return at.x >= 0f && at.x <= 1f && at.y >= 0f && at.y <= 1f;
        }

        /// <summary>Each frame: what is under the pointer, what the cards say of themselves, and what became of the last.</summary>
        void Aims(float now, bool showing)
        {
            HostWorld world = ActiveWorld;
            Offers offers = world?.Offers;
            if (_tray != null && (world == null || _tray.World != world || world.World == null)) { _tray.Dispose(); _tray = null; }
            Camera cam = world?.Spectator?.Camera;
            if (Aiming && (!showing || _cleanView || !(Host.Focus is Card) || Shut(No(world, _tray.Kind)))) LetsBe();
            bool points = Aiming && cam != null && (_byKeys || Within(_mouse, out _));
            if (Aiming) _tray.Point(points ? cam.ViewportPointToRay(_aim) : (Ray?)null, now);
            Tips(points ? _tray.Choice : null, world);
            if (offers == null || !_title.gameObject.activeSelf) return;

            foreach (Card card in _cards)
            {
                bool chosen = Aiming && _tray.Kind == card.Kind;
                if (card.Leads != chosen) card.Leads = chosen;
                string no = No(world, card.Kind);
                if (card == _rover)
                {
                    RoverCar car = Car;
                    (string is_, Color shade) = no == "rover_off" ? ("Rover is off", HostLook.Dim) : Shut(no) ? ("paused", HostLook.Dim)
                        : car != null ? car.Held ? ("being carried", HostLook.Yellow) : (Controls.LetBe.Name(false) + " ends it", HostLook.Green) : no == "asked" ? ("…", HostLook.Yellow) : ("to drive", HostLook.Dim);
                    card.Says(is_, shade);
                    card.Label.alpha = Shut(no) ? 0.55f : 1f;
                    continue;
                }
                Offers.Offer on = null;
                foreach (Offers.Offer each in offers.OnShow) if (each.Is.Kind == card.Kind) on = each;
                string help = Effect.Helps(card.Kind) ? "Help" : "Mischief";
                (string side, Color color) = no is "help_off" or "mischief_off" ? (help + " is off", HostLook.Dim)
                    : no is "not_playing" or "watch_off" ? ("paused", HostLook.Dim)
                    : on != null ? ("on · " + Seconds(offers.Left(on)), HostLook.Green)
                    : no == "cooldown" ? ("wait " + Seconds(offers.Wait), HostLook.Yellow)
                    : no == "too_many" ? ("two are on", HostLook.Yellow)
                    : no == "asked" ? ("…", HostLook.Yellow) : (help, HostLook.Dim);
                card.Says(side, color);
                card.Label.alpha = no is "help_off" or "mischief_off" or "not_playing" or "watch_off" ? 0.55f : 1f;
            }
            if (Car != null && !Aiming)
            {
                string does = Driving(Car);
                if (_said.text != does) _said.text = does;
                _said.color = HostLook.Text;
                _toldNews = -1;
                return;
            }
            int news = (offers.News + world.Rover.News) * 16 + (_byKeys ? 8 : 0) + (Aiming ? 1 + Array.FindIndex(_cards, card => card.Kind == _tray.Kind) : 0);
            if (news == _toldNews) return;
            _toldNews = news;
            bool none = offers.No(Effect.Fireflies) == "help_off" && offers.No(Effect.Ducks) == "mischief_off" && world.Rover.No == "rover_off";
            // (of the two that may have something to say, the one that it happened to last)
            bool ofRover = world.Rover.Told != null && (offers.Last == null || world.Rover.At >= offers.Last.At);
            _said.text = Aiming && _byKeys ? "Arrows aim, " + Controls.Send.Name(false) + " sends it.\n" + OrNot : Aiming ? _tray.Kind switch
                {
                    Effect.Fireflies => "Click where the way should lead.\n" + OrNot,
                    Effect.Ducks => "Click clear ground they can see.\n" + OrNot,
                    Rover.Kind => "Click clear ground to set it down.\n" + OrNot,
                    _ => "Click what should wear it. Press the card again for another hat."
                }
                : ofRover ? world.Rover.Told : offers.Last != null ? Offers.Told(offers.Last)
                : none ? "They can allow it in the headset, under Watching & privacy." : "Free, and never in their save or score.";
            _said.color = (ofRover || offers.Last != null) && !Aiming ? HostLook.Text : HostLook.Dim;
        }

        static string Seconds(double ms) => Mathf.CeilToInt((float)(ms / 1000.0)) + " s";

        /// <summary>Beside what is aimed at: that it will do, or why not.</summary>
        void Tips(Places.Choice choice, HostWorld world)
        {
            _cross.gameObject.SetActive(choice != null && _byKeys);
            _under.gameObject.SetActive(choice != null);
            if (choice == null) return;
            string no = No(world, _tray.Kind);
            bool good = choice.Good && no == null;
            string enter = _byKeys ? "Enter" : "Click";
            _tip.text = !choice.Good ? Places.Words(choice.No) : no == "cooldown" ? "Wait " + Seconds(world.Offers.Wait) + "." : no != null ? (_tray.Kind == Rover.Kind ? RoverAsks.Words(no) : Offers.Words(no))
                : choice.Beacon ? "No safe way. " + enter + " to light it." : enter + (_tray.Kind == Rover.Kind ? " to set it down." : " to send.");
            _tip.color = good ? HostLook.Green : HostLook.Yellow;
            RectTransform view = _view.rectTransform;
            Vector2 corner = view.anchoredPosition, size = view.sizeDelta;
            float wide = Mathf.Ceil(_tip.GetPreferredValues(_tip.text).x) + 20f, x = corner.x + _aim.x * size.x, y = -corner.y + (1f - _aim.y) * size.y;
            HostLook.Move(_cross.rectTransform, x - 11f, y - 11f, 22f, 22f);
            HostLook.Move(_tip.rectTransform, 10f, 5f, wide, 20f);
            HostLook.Move(_under.rectTransform, Mathf.Clamp(x + 18f, corner.x + 4f, corner.x + size.x - wide - 4f), Mathf.Clamp(y + 18f, -corner.y + 4f, -corner.y + size.y - 32f), wide, 28f);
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
                foreach (TextMeshProUGUI each in new[] { _legend, _title, _said, _goal }) each.gameObject.SetActive(false);
                y = Say(_status, "Nobody can watch yet: whoever wears the headset has to allow it. There: X, Watching & privacy, Watch on Mac. The picture then comes up here by itself.", Pad, y, Main, 14f);
                Put(_back, Pad, y);
                return y + 40f;
            }

            if (_cleanView)
            {
                _title.gameObject.SetActive(false);
                _said.gameObject.SetActive(false);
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

            const float sx = 804f, row = 41f;
            float sy = 82f;
            SpectatorCamera.ViewMode? mode = cam?.Mode;
            bool driven = Car != null;
            _eyes.Label.text = driven ? "Their eyes" : "Through their eyes";
            Put(_eyes, sx, sy, mode == SpectatorCamera.ViewMode.Eyes, width: driven ? 192f : 296f);
            if (driven) Put(_behind, sx + 200f, sy, mode == SpectatorCamera.ViewMode.Rover);
            Put(_follow, sx, sy += row, mode == SpectatorCamera.ViewMode.Follow, width: 144f);
            Put(_tabletop, sx + 152f, sy, mode == SpectatorCamera.ViewMode.Tabletop);
            Put(_free, sx, sy += row, mode == SpectatorCamera.ViewMode.Free);
            Put(_return, sx + 176f, sy);
            _pause.Label.text = cam != null && cam.Paused ? "Resume" : "Pause";
            Put(_pause, sx, sy += row);
            _hide.Label.text = _hidden ? "Show" : "Hide";
            Put(_hide, sx + 152f, sy);

            sy += row;
            _title.gameObject.SetActive(true);
            _title.text = "Send them something · keys 1-4";
            HostLook.Move(_title.rectTransform, sx, sy, 296f, 20f);
            sy += 22f;
            foreach (Card card in _cards) { Put(card, sx, sy); sy += 37f; }
            HostLook.Move(_said.rectTransform, sx, sy + 2f, 296f, 38f);
            _said.gameObject.SetActive(true);
            _toldNews = -1;

            string controls = mode switch
            {
                _ when driven => "WASD or arrows drive it. Click the ground: it goes there.\nF waves its flag, H honks, " + Controls.LetBe.Name(false) + " calls it back.",
                SpectatorCamera.ViewMode.Eyes => "They aim this view: nothing to drag or scroll.",
                SpectatorCamera.ViewMode.Follow => "Scroll to set the distance.",
                SpectatorCamera.ViewMode.Tabletop => "Drag to turn. Shift-drag to pan. Scroll to zoom.",
                _ => "Drag to look, shift-drag to move, scroll to travel.\nWASD QE move, IJKL turn,"
            };
            bool free = mode is null or SpectatorCamera.ViewMode.Free;
            SayLines(_legend, controls + (driven ? "" : free ? " R returns, C cleans up." : "\nR returns to them. C hides the controls."), 352f, 26f, 428f, 0f);
            Put(_clean, sx, 462f);
            _clean.Label.text = "Clean";
            Put(_back, sx + 152f, 462f, width: 144f);
            HostLook.Move(_goal.rectTransform, Pad, 507f, 748f, 20f);
            return 508f;
        }
    }
}
