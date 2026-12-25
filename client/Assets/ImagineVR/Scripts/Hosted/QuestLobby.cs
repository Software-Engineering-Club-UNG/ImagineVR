using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.XR;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace ImagineVR
{
    /// <summary>The beta headset starts here, before any world of its own or save owner is made: from here into the world of a Mac, or to play alone.</summary>
    public sealed partial class QuestLobby : MonoBehaviour
    {
        const int Rows = 8, MacsPerPage = 4;
        const float Width = 900f, Height = 720f;
        const float ScanSeconds = 25f;

        enum Page { Home, Nearby, Known, Scan, Saves, Older, Privacy, Feedback, Typing, Voice, Microphone, Connecting }

        readonly List<(string Label, Action Do)> _options = new List<(string, Action)>(Rows);
        readonly TextMeshProUGUI[] _labels = new TextMeshProUGUI[Rows];
        readonly char[] _digits = new char[6];
        TextMeshProUGUI _heading, _detail, _foot;
        Box _focus;
        Rig _rig;
        RectTransform _panel;
        MacLink _link;
        HostedPlay _play;
        Page _page;
        LinkState? _last;
        Trouble _trouble;
        int _selected, _listPage, _digit;
        bool _stickHeld, _placed, _placedInXr, _paused, _switching, _leaving, _focused = true, _menu;
        bool _reset, _wantWorkshop, _replayWorkshop, _workshopDoneOpen;
        bool _scanning, _askedPermission, _permissionPending, _startAfterPermission;
        static readonly (string Id, string Label)[] FeedbackCategories =
        {
            ("bug", "Bug or broken"), ("performance", "Slow or stuttering"), ("incorrect_generation", "Wrong build"),
            ("voice_recognition", "Misheard voice"), ("difficult_interaction", "Hard to interact"),
            ("confusing_instructions", "Confusing text"), ("comfort", "Comfort"), ("idea", "Idea"),
            ("liked", "Something I liked"), ("other", "Other")
        };
        string _scanNotice, _saveNotice, _feedbackNotice;
        float _saveNoticeEnds;
        double _scanEnds;
        int _first;      // the first choice that is on show, of more than there are rows
        bool _looked;    // at the disk, since the panel turned to what it shows
        IReadOnlyList<(string Path, string Name)> _saves;
        ReturnPoint _point, _older;
        string _pointFile, _olderFile;
        bool _hadSession, _feedbackFromMenu;
        Page _savesFrom, _privacyFrom;
        KeyPad _letters;
        string _typeNotice;
        bool _pulled, _sent;       // the trigger has written a letter already; it went, and the fingers are still on the buttons

        void Awake()
        {
            var rig = new GameObject("Lobby rig");
            rig.transform.SetParent(transform, false);
            _rig = rig.AddComponent<Rig>();
            _rig.Build();
            _rig.Cam.clearFlags = CameraClearFlags.SolidColor;
            _rig.Cam.backgroundColor = Pal.Hex("#101624");

            var display = new GameObject("Connect to a Mac", typeof(RectTransform), typeof(Canvas));
            _panel = (RectTransform)display.transform;
            _panel.SetParent(transform, false);
            _panel.sizeDelta = new Vector2(Width, Height);
            _panel.localScale = Vector3.one * 0.0013f;
            display.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            display.GetComponent<Canvas>().worldCamera = _rig.Cam;
            HostLook.Block(_panel, "Background", 0f, 0f, Width, Height, HostLook.Panel, 26f).Set(HostLook.Panel, HostLook.Edge, 2f, 26f);
            _heading = HostLook.Write(_panel, "Heading", 48f, 39f, 804f, 66f, 46f, HostLook.Bright);
            _detail = HostLook.Write(_panel, "Status", 48f, 120f, 804f, 126f, 29f, HostLook.Text);
            _focus = HostLook.Block(_panel, "Selection", 40f, 258f, 820f, 43f, HostLook.Raised);
            for (int i = 0; i < Rows; i++)
                _labels[i] = HostLook.Write(_panel, "Choice", 57f, 265f + i * 48f, 786f, 40f, 28f, HostLook.Bright);
            _foot = HostLook.Write(_panel, "Controls", 48f, 662f, 820f, 40f, 21f, HostLook.Dim);
            _letters = new KeyPad(_panel);
            _play = HostedPlay.Of(transform, _rig);
            _link = MacLink.OfThisHeadset(_play.Follower);
            _play.Types = (text, to) => _link.Wish(text, to, _play.Preferences.Header());
            _play.Speaks = (wav, to) => _link.Wish(wav, to, _play.Preferences.Header());
            _play.Stops = _link.StopWishes;
            _play.Draft = () => _link.Draft;
            _play.Builds = draft => _link.Build(draft);
            _play.LetsGo = draft => _link.LetGo(draft);
            _play.Acts = _link.Act;
            HostedVoices.Of(_play.Lines, _link);
            _play.Keeps = _link.SaveWorld;
            _play.Brings = _link.BringWorld;
            _play.Saved = () => _link.ListSoloSaves().Select(save => save.Name).ToList();
            _play.WorkshopFinished += () => { _workshopDoneOpen = _menu = true; _selected = 0; };
            _play.Follower.FirstShown += _link.NoteFirstShown;
            _link.WishChanged += _play.Hears;
            _link.Sent += _play.Sees;
            _link.Rover += _play.Drives;
            _play.SendsAway = _link.Dismiss;
            _link.SaveChanged += OnSaveChanged;
            BuildMicrophone();
            ClearCode();
        }

        void OnSaveChanged(string name, string code)
        {
            Notice(HostedPlay.SaveMessage(name, code));
            _looked = false;
            if (_link != null && _link.State == LinkState.Playing && _play.Follower.World != null && !_menu)
                _play.SaveNote(name, code);
        }

        void Notice(string text) { _saveNotice = text; _saveNoticeEnds = Time.unscaledTime + 10f; }

        /// <summary>What there is of saves, looked up when the panel turns to something else: every one of them is opened for its name, which no frame has the time for.</summary>
        void LookAtDisk()
        {
            if (_looked && _point?.SavedUtc == _link.LastSavedUtc) return;
            _looked = true;
            _saves = _link.ListSoloSaves();
            _withOlder = null;
            _pointFile = _link.PathOf(_point = _link.ReturnPoint);
            _olderFile = _link.PathOf(_older = _link.LastFromAMac);
        }

        static string NameOf(ReturnPoint point) => point.File == HostedShelf.Back ? "the world from your Mac" : point.DisplayName;

        void Place()
        {
            Vector3 forward = Vector3.ProjectOnPlane(_rig.Head.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.1f) return;
            forward.Normalize();
            _panel.localScale = Vector3.one * (_scanning ? 0.00085f : 0.0013f);
            Vector3 offset = _scanning ? Vector3.down * 0.50f : Vector3.zero;
            _panel.SetPositionAndRotation(_rig.Head.position + forward * 1.75f + offset, Quaternion.LookRotation(forward));
            _placed = true;
            _placedInXr = _rig.XrActive;
        }

        void Update()
        {
            if (_switching) return;
            if ((!_placed || _placedInXr != _rig.XrActive) && _rig.Tracked) Place();
            _link.Tick(Wearing());
            TickMicrophone(_focused && !_paused && _head().Worn);
            if (_page == Page.Scan && !_paused && _focused) ReadScan();
            LinkState state = _link.State;
            World world = _play.Follower.World;
            if (state != LinkState.Playing)
            {
                _menu = _reset = _workshopDoneOpen = false;
                if (_page == Page.Typing) Go(Page.Connecting);      // what is written stays for when they are back
            }
            else if (world != null && _focused && !_paused && _rig.MenuPressed) { _menu = !_menu; _reset = _workshopDoneOpen = _looked = false; if (_page is Page.Typing or Page.Voice or Page.Microphone) Go(Page.Connecting); }
            // in the world the panel is only there when they want it
            _play.Workshop = _link.Workshop;
            _play.WatchLabel = _link.WatchLabel;
            bool plays = state == LinkState.Playing && world != null && !_menu;
            _play.Tick(Time.deltaTime, plays && _focused && !_paused);
            if (state == LinkState.Playing && world != null)
            {
                if (_wantWorkshop && !_link.Workshop)
                {
                    _wantWorkshop = false;
                    _link.StartWorkshop();
                }
                else if (_replayWorkshop && !_link.Workshop && world.Props.All.Count == 0 && world.Objects.Groups.Count == 0)
                {
                    _replayWorkshop = false;
                    _link.StartWorkshop();
                }
            }
            if (_panel.gameObject.activeSelf == plays)
            {
                _panel.gameObject.SetActive(!plays);
                if (!plays) Place();
            }
            if (!_scanning) _rig.Cam.clearFlags = world != null ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
            if (_last != state)
            {
                if (state is LinkState.Lobby or LinkState.Playing or LinkState.Paused) _hadSession = true;
                if (state is LinkState.Idle or LinkState.Lobby) _play.Forget();
                if (_last == LinkState.WantsCode) ClearCode();
                if (_leaving && state == LinkState.Idle && !_hadSession) Go(Page.Home);
                if (_page == Page.Voice || _page == Page.Microphone && _microphoneFrom != Page.Home) Go(Page.Connecting);
                _last = state;
                _selected = 0;
                _looked = false;
                if (state == LinkState.Lobby) _saveNotice = null;       // it was of another game
            }
            Trouble trouble = _link.Trouble;
            if (_trouble != trouble)
            {
                if (state == LinkState.WantsCode && trouble != null) ClearCode();
                _trouble = trouble;
            }
            _options.Clear();
            if (!plays) LookAtDisk();
            if (_saveNotice != null && Time.unscaledTime > _saveNoticeEnds) _saveNotice = null;
            string title, text;
            if (_page == Page.Connecting) Connected(state, out title, out text);
            else Choices(out title, out text);
            _heading.text = Terminal.Plain(title);
            _detail.text = Terminal.Plain(text);
            _selected = Mathf.Clamp(_selected, 0, Mathf.Max(0, _options.Count - 1));
            if (!_focused || _paused) return;
            if (plays) return;
            if (_rig.FoldPressed) Place();
            _letters.Show(_page == Page.Typing);
            if (_page == Page.Typing) Write();
            else if (state == LinkState.WantsCode && _page == Page.Connecting) CodeInput();
            else Selection();
            Draw(state);
        }

        void Draw(LinkState state)
        {
            // what is chosen is always on show, however many there are
            _first = Mathf.Clamp(Mathf.Clamp(_first, _selected - Rows + 1, _selected), 0, Mathf.Max(0, _options.Count - Rows));
            for (int i = 0; i < Rows; i++)
            {
                int at = _first + i;
                string text = at < _options.Count ? (at == _selected ? "›  " : "   ") + _options[at].Label : "";
                if (_labels[i].text != text) _labels[i].text = text;
                _labels[i].color = at == _selected ? HostLook.Accent : HostLook.Bright;
            }
            DrawMicrophone();
            _focus.gameObject.SetActive(_options.Count > 0);
            HostLook.Move(_focus.rectTransform, 40f, 258f + (_selected - _first) * 48f, 820f, 43f);
            _foot.text = _page == Page.Typing
                ? $"point and {Controls.Pull(true, true).ToLowerInvariant()}, or {Controls.StickR.Name(true)} and {Controls.Talk.Name(true)} · {Controls.Alt.Name(true)} back"
                : state == LinkState.WantsCode && _page == Page.Connecting
                ? $"{Controls.StickR.Name(true)} edit · {Controls.Talk.Name(true)} submit · {Controls.Alt.Name(true)} back"
                : (_options.Count > Rows ? $"{_selected + 1} of {_options.Count} · " : "") + $"{Controls.StickR.Name(true)} select · {Controls.Talk.Name(true)} choose · {Controls.Alt.Name(true)} back · {Controls.Fold.Name(true)} recenter";
        }

        void Choices(out string title, out string text)
        {
            text = "";
            switch (_page)
            {
                case Page.Nearby:
                    title = "Nearby computers";
                    var found = _link.Nearby.Macs;
                    text = found.Count == 0 ? Trouble.Of(_link.Nearby.Trouble)?.Message ?? "Looking for Macs on this network…" : "Choose the name shown on your Mac.";
                    List(found, mac => mac.Alias + (found.Count(other => other.Alias == mac.Alias) > 1 ? $" · {mac.Address}:{mac.Port}" : "") +
                        (mac.Speaks ? "" : " · update needed"), mac => Connect(() => _link.Choose(mac)));
                    Option("Scan desktop QR", () => Go(Page.Scan));
                    Option("Back", () => Go(Page.Home));
                    break;
                case Page.Known:
                    title = "Remembered Macs";
                    text = "Choose a Mac to reconnect without a code.";
                    List(_link.Known, mac => mac.Alias, mac => Connect(() => _link.Join(mac)));
                    Option("Back", () => Go(Page.Home));
                    break;
                case Page.Saves:
                    bool inWorld = _savesFrom == Page.Connecting && _link.State == LinkState.Playing;
                    title = inWorld ? "Saves" : "Bring a saved world";
                    if (inWorld)
                    {
                        text = SavedStatusText() + (_saves.Count > 0 ? "  Choose a save to bring here." : "");
                        Option("Save current world", SaveCurrent);
                    }
                    else text = _saveNotice ?? (_saves.Count == 0 ? "No saved worlds are on this headset yet." : "Choose a world to send to the Mac. Only the selected world is sent.");
                    List(_saves, save => save.Name, save =>
                    {
                        if (_link.BringWorld(save.Name) != null)
                        {
                            Notice("Sending \"" + save.Name + "\" to the Mac…");
                            Go(_savesFrom);
                            if (inWorld) _menu = false;
                        }
                    });
                    if (WithOlder().Count > 0) Option("Older versions…", () => { _olderWorld = null; Go(Page.Older); });
                    Option("Back", () => Go(_savesFrom));
                    break;
                case Page.Older: OfOlder(out title, out text); break;
                case Page.Privacy:
                    title = "Watching & privacy";
                    // (there is room for three lines, and each choice says itself whether it is on. The last sentence is what they agree to: it is never the one to be shortened)
                    text = (_link.WatchEnabled
                        ? "Help: fireflies. Mischief: ducks and hats; " + Controls.Alt.Name(_rig.XrActive) + " sends them away."
                        : "Watch shows the Mac your world, never sound, saves or keys.") + " Research keeps your words on the Mac; a few may go to its AI for notes.";
                    Option(_link.WatchEnabled ? "Watch on Mac: On" : "Watch on Mac: Off", () => _link.SetWatch(!_link.WatchEnabled, _link.WatchEnabled && _link.HelpEnabled, _link.WatchEnabled && _link.MischiefEnabled, _link.WatchEnabled && _link.RoverEnabled));
                    if (_link.WatchEnabled)
                    {
                        Option(_link.HelpEnabled ? "Help from Mac: On" : "Help from Mac: Off", () => _link.SetWatch(true, !_link.HelpEnabled, _link.MischiefEnabled, _link.RoverEnabled));
                        Option(_link.MischiefEnabled ? "Mischief from Mac: On" : "Mischief from Mac: Off", () => _link.SetWatch(true, _link.HelpEnabled, !_link.MischiefEnabled, _link.RoverEnabled));
                        Option(_link.RoverEnabled ? "Rover (toy car): On" : "Rover (toy car): Off", () => _link.SetWatch(true, _link.HelpEnabled, _link.MischiefEnabled, !_link.RoverEnabled));
                        Option("Return to Host only", _link.ReturnToHostOnly);
                    }
                    Option(_link.ResearchEnabled ? "Research recording: On" : "Research recording: Off", () => _link.SetResearch(!_link.ResearchEnabled));
                    if (_link.ResearchVersion > 0) Option("Delete session research", _link.DeleteResearch);
                    Option("Back", () => Go(_privacyFrom));
                    break;
                case Page.Feedback:
                    title = "Mark a moment";
                    text = _feedbackNotice ?? "Marks the current moment without changing the world or calling the AI.";
                    List(FeedbackCategories, cat => cat.Label, cat =>
                    {
                        _feedbackNotice = "Sending marker…";
                        _link.SendFeedback(cat.Id, null, null, (ok, msg) =>
                        {
                            _feedbackNotice = msg;
                            if (_feedbackFromMenu) { _play.Terminal.Note(msg); _menu = false; }
                        });
                        if (_feedbackFromMenu) Go(Page.Connecting);
                    });
                    Option("Back", () => Go(Page.Connecting));
                    break;
                case Page.Typing:
                    title = "Type a request";
                    text = (_typeNotice ?? "It goes to the AI, as if you had said it.") + "\n" + _letters.Draft;
                    break;
                case Page.Voice: OfVoice(out title, out text); break;
                case Page.Microphone: Microphone(out title, out text); break;
                case Page.Scan:
                    title = "Scan desktop QR";
                    text = _scanNotice ?? (_scanning
                        ? "Look at the QR code above this panel. Hold still so the headset can read it."
                        : "Point the headset at the QR code shown on your Mac. Scanning needs access to spatial data.");
                    if (_scanning) Option("Cancel scan", () => StopScan("The scan stopped."));
                    else if (!_permissionPending && (!_askedPermission || SpatialAllowed())) Option("Start scan", StartScan);
                    Option("Nearby computers", () => Go(Page.Nearby));
                    Option("Back", () => Go(Page.Home));
                    break;
                default:
                    title = "ImagineVR";
                    text = "Connect to a Mac to play in a hosted session, or play standalone on this headset.";
                    Option("Nearby computers", () => Go(Page.Nearby));
                    Option("Scan desktop QR", () => Go(Page.Scan));
                    if (_link.Known.Count > 0) Option("Remembered Macs", () => Go(Page.Known));
                    Option("Play standalone", Standalone);
                    Option("Try the microphone", () => OpenMicrophone(Page.Home));
                    // the app may have been closed, or the Mac gone, before they could say what is to become of it
                    if (_olderFile != null) Option("Last world from a Mac · saved " + When(_older.SavedUtc), () => Standalone(_olderFile, NameOf(_older)));
                    break;
            }
        }

        void Connected(LinkState state, out string title, out string text)
        {
            string alias = _link.Alias ?? "Mac";
            text = _trouble?.Message ?? "";
            if (_trouble?.MacBuild != null && _trouble.HeadsetBuild != null)
                text += $"  Mac {_trouble.MacBuild} · Quest {_trouble.HeadsetBuild}.";
            switch (state)
            {
                case LinkState.WantsCode:
                    title = alias;
                    if (text.Length == 0) text = $"Enter the six digits shown on the Mac. Your headset is {_link.Label}.";
                    text += "\n" + string.Join("   ", _digits.Select((digit, i) => i == _digit ? "[" + digit + "]" : digit.ToString()));
                    return;
                case LinkState.WantsYes:
                    title = "Connect to " + alias;
                    text = "Confirm the Mac name shown beside the QR code.";
                    Option("Confirm this Mac", _link.Confirm);
                    break;
                case LinkState.Lobby:
                    title = "Connected to " + alias;
                    if (_saveNotice != null) text = _saveNotice;
                    else if (text.Length == 0) text = (_link.WatchLabel != null ? _link.WatchLabel + " · " : "") + "The Mac processes speech and runs the world. Watching is off until you turn it on.";
                    Option("Enter world", _link.Enter);
                    Option("Try local workshop", () => { _wantWorkshop = true; _link.Enter(); });
                    if (_saves.Count > 0) Option("Bring a saved world", () => OpenSaves(Page.Connecting));
                    OptionOfVoice();
                    Option("Watching & privacy", () => OpenPrivacy(Page.Connecting));
                    if (_link.WatchEnabled) Option("Return to Host only", _link.ReturnToHostOnly);
                    if (_link.Remembered == false) Option("Remember this Mac", _link.Remember);
                    break;
                case LinkState.Entering:
                    title = "Getting the world ready";
                    break;
                case LinkState.Playing:
                    title = "Playing on " + alias;
                    if (_menu)
                    {
                        if (_workshopDoneOpen)
                        {
                            title = "Workshop complete";
                            text = "You tried picking up, throwing, pressing and switching lights with no AI charges. Choose what to do next.";
                            Option("Make your own world", () =>
                            {
                                _workshopDoneOpen = _menu = false;
                                _play.ShowFirstRequestGuide();
                            });
                            Option("Try again", () =>
                            {
                                _workshopDoneOpen = _menu = false;
                                if (_link.Workshop)
                                {
                                    _replayWorkshop = true;
                                    _link.Act("reset", null);
                                }
                                else _link.StartWorkshop();
                            });
                            Option("Leave", Leave);
                        }
                        else if (_reset)
                        {
                            title = "Start over?";
                            text = "This clears the hosted world and its undo history.";
                            Option("Keep playing", () => { _reset = false; _selected = 0; });
                            Option("Clear world", () =>
                            {
                                if (_link.Act("reset", null) != null) _menu = _reset = false;
                            });
                            if (!_link.Workshop) Option("Try local workshop", () =>
                            {
                                if (_link.StartWorkshop() != null) _menu = _reset = false;
                            });
                        }
                        else
                        {
                            text = (_link.Workshop ? "LOCAL WORKSHOP · Free practice · Not saved over your world\n" : "") +
                                (_link.WatchLabel != null ? _link.WatchLabel + " · " : "") +
                                (_link.ResearchEnabled ? "Research recording: ON · " : "") + SavedStatusText();
                            Option("Back to the world", () => _menu = false);
                            Option("Type a request", () => { _typeNotice = null; Go(Page.Typing); });
                            OptionOfVoice();
                            Option("Mark feedback", () => { _feedbackFromMenu = true; _feedbackNotice = null; Go(Page.Feedback); });
                            Option("Watching & privacy", () => OpenPrivacy(Page.Connecting));
                            if (_link.WatchEnabled) Option("Return to Host only", _link.ReturnToHostOnly);
                            Option("Saves", () => OpenSaves(Page.Connecting));
                            Option("Start over…", () => { _reset = true; _selected = 0; });
                        }
                    }
                    break;
                case LinkState.Paused:
                    if (_link.Ending)
                    {
                        title = "Saving to your headset";
                        text = _link.SavingNow ? "Finishing the last save before closing…" : "Closing the session…";
                    }
                    else
                    {
                        title = "Session paused";
                        if (text.Length == 0) text = "Trying to reconnect to " + alias + ".";
                        if (_link.SecondsLeft is double left) text += $"  {Mathf.CeilToInt((float)left)} s left.";
                    }
                    break;
                case LinkState.Waiting:
                    title = "Waiting for " + alias;
                    break;
                case LinkState.Idle:
                    title = "Connection ended";
                    if (_hadSession) text = EndSummaryText(text);
                    Recovery();
                    break;
                default:
                    title = "Connecting to " + alias;
                    break;
            }
            Option(state == LinkState.Idle ? "Back" : "Disconnect", Leave);
        }

        void Recovery()
        {
            if (_hadSession && _pointFile != null) Option("Go on alone with that world", () => Standalone(_pointFile, NameOf(_point)));
            if (_hadSession) Option("Your own world", () => Standalone(null, null));
            if (_trouble == null) return;
            foreach (NextStep step in _trouble.Steps)
            {
                switch (step)
                {
                    case NextStep.Again: Option("Connect again", _link.Again); break;
                    case NextStep.PairAnew: Option("Pair again", _link.PairAnew); break;
                    case NextStep.ScanQr: Option("Scan desktop QR", () => Go(Page.Scan)); break;
                    case NextStep.Nearby: Option("Nearby computers", () => Go(Page.Nearby)); break;
                }
            }
            Option("Nearby computers", () => Go(Page.Nearby));
        }

        void OpenSaves(Page from)
        {
            _savesFrom = from;
            Go(Page.Saves);
        }

        void OpenPrivacy(Page from)
        {
            _privacyFrom = from;
            Go(Page.Privacy);
        }

        void SaveCurrent()
        {
            string name = "Hosted " + DateTime.Now.ToString("yyyy-MM-dd HH-mm");
            if (_link.SaveWorld(name) != null) Notice("Saving \"" + name + "\" on this headset…");
        }

        string SavedStatusText()
        {
            if (_saveNotice != null) return _saveNotice;
            if (_link.SavingNow) return "Saving on this headset…";
            if (_link.SaveError != null) return HostedPlay.SaveMessage("world", _link.SaveError);
            if (_link.LastSavedUtc is DateTime saved) return "Saved at " + When(saved) + ".";
            return "No save of this hosted world yet.";
        }

        static string When(DateTime utc)
        {
            DateTime then = utc.ToLocalTime();
            return then.Date == DateTime.Now.Date ? then.ToString("HH:mm") : then.ToString("d MMM, HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }

        string EndSummaryText(string baseText)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(baseText)) parts.Add(baseText);
            if (_link.LastSavedUtc is DateTime saved)
                parts.Add("Saved at " + When(saved) + ".");
            if (_link.LastEnd is { } end && end.Unsaved)
                parts.Add(_link.LastSavedUtc != null ? "Some recent changes after that save may be missing." : "That world was not saved on this headset.");
            return string.Join("  ", parts);
        }

        void ClearCode()
        {
            for (int i = 0; i < _digits.Length; i++) _digits[i] = '0';
            _digit = 0;
        }

        void CodeInput()
        {
            Vector2 move = Stick();
            if (Mathf.Abs(move.x) > Mathf.Abs(move.y))
                _digit = Mathf.Clamp(_digit + (move.x > 0f ? 1 : -1), 0, _digits.Length - 1);
            else if (move.y != 0f)
                _digits[_digit] = (char)('0' + (_digits[_digit] - '0' + (move.y > 0f ? 1 : 9)) % 10);
            if (_rig.TalkPressed && _link.Type(new string(_digits))) ClearCode();
            if (_rig.AltPressed) Leave();
        }

        /// <summary>
        /// Letters, and at the end the wish. The world hears none of it: the panel is before it until the fingers are off the buttons again, or what
        /// they hold would go off with the last pull, and the microphone open with the last press.
        /// </summary>
        void Write()
        {
            float pull = _rig.Trigger(true);
            bool pulls = pull > 0.55f && !_pulled;
            _pulled = pull > (_pulled ? 0.3f : 0.55f);
            if (_sent)
            {
                if (_pulled || _rig.TalkHeld) return;
                _sent = _menu = false;
                Go(Page.Connecting);
                return;
            }
            if (_rig.AltPressed) { Go(Page.Connecting); return; }
            _letters.Steer(_rig.Stick, Time.unscaledTime);
            bool points = _letters.Point(PointsAt());
            if (!_rig.TalkPressed && !(pulls && points)) return;
            _rig.Haptic(true, 0.2f, 0.02f);
            switch (_letters.Press())
            {
                case KeyPad.Act.Wrote: _typeNotice = null; break;
                case KeyPad.Act.Send when _play.Type(_letters.Text.Trim()):
                    _letters.Clear();
                    _typeNotice = "Sent.";
                    _sent = true;
                    break;
                case KeyPad.Act.Send: _typeNotice = "Not sent just now. It is still here."; break;
            }
        }

        /// <summary>Where on the panel the right hand points, from the top left corner.</summary>
        Vector2? PointsAt()
        {
            if (!_rig.XrActive) return null;
            Transform hand = _rig.RightHand;
            var ray = new Ray(hand.position, hand.rotation * _rig.AimOffset(true) * Vector3.forward);
            if (!new Plane(_panel.forward, _panel.position).Raycast(ray, out float far) || far > 6f) return null;
            Vector3 at = _panel.InverseTransformPoint(ray.GetPoint(far));
            return new Vector2(at.x + Width / 2f, Height / 2f - at.y);
        }

        void Selection()
        {
            Vector2 move = Stick();
            if (Mathf.Abs(move.y) > Mathf.Abs(move.x))
                _selected = _options.Count > 0 ? (_selected + (move.y > 0f ? -1 : 1) + _options.Count) % _options.Count : 0;      // round and round: the last, which leaves, is one step up
            if (_rig.AltPressed)
            {
                if (_page == Page.Saves) Go(_savesFrom);
                else if (_page == Page.Older) BackFromOlder();
                else if (_page == Page.Privacy) Go(_privacyFrom);
                else if (_page == Page.Feedback) Go(Page.Connecting);
                else if (_page == Page.Voice) Go(Page.Connecting);
                else if (_page == Page.Microphone) Go(_microphoneFrom);
                else if (_menu) _menu = false;
                else if (_page == Page.Connecting) Leave();
                else Go(Page.Home);
            }
            else if (_rig.TalkPressed && _options.Count > 0) _options[_selected].Do();
        }

        Vector2 Stick()
        {
            Vector2 move = _rig.Stick;
            if (move.sqrMagnitude < 0.15f) _stickHeld = false;
            if (_stickHeld || move.sqrMagnitude < 0.55f) return Vector2.zero;
            _stickHeld = true;
            return move;
        }

        void Option(string label, Action choose)
        {
            if (!_options.Any(each => each.Label == label)) _options.Add((label, choose));
        }

        void List<T>(IReadOnlyList<T> all, Func<T, string> name, Action<T> choose)
        {
            _listPage = Mathf.Clamp(_listPage, 0, Mathf.Max(0, (all.Count - 1) / MacsPerPage));
            int first = _listPage * MacsPerPage;
            foreach (T item in all.Skip(first).Take(MacsPerPage)) Option(name(item), () => choose(item));
            if (_listPage > 0) Option("Previous", () => { _listPage--; _selected = 0; });
            if (first + MacsPerPage < all.Count) Option("Next", () => { _listPage++; _selected = 0; });
        }

        void Go(Page page)
        {
            if (_page == Page.Scan && page != Page.Scan)
            {
                StopScan(null);
                _startAfterPermission = false;
            }
            if (_page == Page.Microphone) DropSample();
            _page = page;
            _link.Nearby.Search(this, page == Page.Nearby && !_paused);
            _selected = _listPage = 0;
            _leaving = _looked = _sent = false;
            _pulled = true;      // a trigger that is held while the panel turns has to be let go of first
        }

        static bool SpatialAllowed()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return Permission.HasUserAuthorizedPermission(QuestQrTracker.Permission);
#else
            return false;
#endif
        }

        void StartScan()
        {
            if (QuestFeature.Qr == null || !QuestFeature.Passthrough)
            {
                _scanNotice = "QR tracking is unavailable on this headset. You can still pair through Nearby computers.";
                return;
            }
            if (!SpatialAllowed())
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (_askedPermission) return;
                _askedPermission = _permissionPending = true;
                _scanNotice = "Allow spatial data access to scan the code.";
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionGranted += _ =>
                {
                    if (this == null) return;
                    _permissionPending = false;
                    _startAfterPermission = _page == Page.Scan;
                };
                callbacks.PermissionDenied += _ =>
                {
                    if (this == null) return;
                    _permissionPending = false;
                    _scanNotice = "Spatial data permission is off. You can still pair through Nearby computers.";
                };
                Permission.RequestUserPermission(QuestQrTracker.Permission, callbacks);
#endif
                return;
            }

            if (!QuestFeature.Qr.Start(out _scanNotice)) return;
            _scanning = true;
            _scanEnds = Time.realtimeSinceStartupAsDouble + ScanSeconds;
            _rig.Cam.backgroundColor = Color.clear;
            Place();
        }

        void ReadScan()
        {
            if (_startAfterPermission)
            {
                _startAfterPermission = false;
                StartScan();
            }
            if (!_scanning) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (QuestFeature.Qr == null || now >= _scanEnds)
            {
                StopScan("No pairing code was found. Enlarge the code on the Mac and try again.");
                return;
            }
            string text = QuestFeature.Qr.Read(now, out string failure);
            if (failure != null) StopScan(failure);
            if (text != null && _link.Scan(text)) Go(Page.Connecting);
        }

        void StopScan(string reason)
        {
            if (_scanning)
            {
                _scanning = false;
                QuestFeature.Qr?.Stop();
                _rig.Cam.backgroundColor = Pal.Hex("#101624");
                Place();
            }
            _scanNotice = reason;
        }

        void Connect(Action connect)
        {
            Go(Page.Connecting);
            connect();
        }

        void Leave()
        {
            bool over = _link.State == LinkState.Idle;      // what became of the session has been read: nothing more will change by itself
            _link.Leave();
            if (over) _hadSession = false;
            if (_link.State == LinkState.Idle && !_hadSession) Go(Page.Home);
            else _leaving = true;
        }

        void Standalone() => Standalone(null, null);

        void Standalone(string savePath, string label)
        {
            _switching = true;
            _link.Dispose();
            _link = null;
            DestroyImmediate(_play.gameObject);
            Library.ForgetMade();
            _rig.gameObject.SetActive(false);
            _panel.gameObject.SetActive(false);
            Destroy(_rig.gameObject);
            Destroy(_panel.gameObject);
            ImagineApp.StartWithSave = savePath;
            ImagineApp.StartWithSaveLabel = label;
            Startup.Role = Role.Player;
            gameObject.AddComponent<ImagineApp>();
            Destroy(this);
        }

        /// <summary>The headset is on a head, as far as it says so, and it knows where it is. (No test has one, so it says this for itself.)</summary>
        Func<(bool Worn, bool Tracked)> _head = () =>
        {
            var head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            return (!head.TryGetFeatureValue(CommonUsages.userPresence, out bool present) || present, head.TryGetFeatureValue(CommonUsages.isTracked, out bool valid) && valid);
        };

        Wearer Wearing()
        {
            (bool worn, bool tracked) = _head();
            return _play.Wearing(_focused && !_paused && _rig.XrActive && worn, _focused && !_paused, tracked && _rig.Tracked, _holds(XRNode.LeftHand), _holds(XRNode.RightHand));
        }

        Func<XRNode, bool> _holds = Held;

        /// <summary>The headset knows where that hand is.</summary>
        static bool Held(XRNode node) => InputDevices.GetDeviceAtXRNode(node).TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && tracked;

        void OnApplicationFocus(bool focused)
        {
            _focused = focused;
            if (!focused && _link != null)
            {
                if (_scanning) StopScan("The scan was paused. Choose Start scan when you're ready.");
                TickMicrophone(false);
                _link.Tick(Wearing());
            }
        }

        void OnApplicationPause(bool paused)
        {
            _paused = paused;
            if (_link == null) return;
            _link.Nearby.Search(this, _page == Page.Nearby && !paused);
            if (paused)
            {
                if (_scanning) StopScan("The scan was paused. Choose Start scan when you're ready.");
                TickMicrophone(false);
                _link.Tick(Wearing());
                _link.Away();
            }
        }

        void OnDestroy()
        {
            if (_scanning) QuestFeature.Qr?.Stop();
            _check?.Close();
            _link?.Dispose();
        }
    }
}
