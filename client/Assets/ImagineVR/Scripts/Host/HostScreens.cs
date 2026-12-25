using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ImagineVR
{
    public enum HostPage { Home, Hosting, Settings, Help, Builder, Speech, Choices, Models, Spending, CloseHosting, Review, Feedback, Export, Watch }

    /// <summary>
    /// The host's screens: Home, and those that lead from it. They are made once and shown one at a time, laid out by hand for a
    /// window of HostApp.Width by Height. Everything is a button, or a line to type in, and each page has them in one order, which the keyboard goes by.
    /// Those that go by what the service says are each a HostSheet.
    /// </summary>
    public sealed class HostScreens
    {
        public const float Left = 72f;

        /// <summary>Where the name of the app stands on Home, and how large it is there compared with the opening.</summary>
        public static readonly Vector2 NameAt = new Vector2(Left, 40f);
        public const float NameSize = 92f, NameScale = 0.5f;
        /// <summary>Where Host stands: what is typed in the opening ends there.</summary>
        public static readonly Rect HostAt = new Rect(Left, 172f, 448f, 84f);

        public HostPage Page { get; private set; }
        public RectTransform Name { get; }
        /// <summary>Host is what this screen is for, and leads by its looks.</summary>
        public HostButton Host { get; }
        /// <summary>All of Home but its name and Host, which come out of the opening.</summary>
        public CanvasGroup Rest { get; }
        /// <summary>What stands at the foot of every page.</summary>
        public CanvasGroup Foot { get; }
        /// <summary>What the keyboard goes through on the page that is shown, in that order.</summary>
        public IReadOnlyList<HostButton> Order => _order;

        /// <summary>What the setup and the settings are about.</summary>
        public HostService Service { get; }
        /// <summary>Opens a page in the browser, because somebody pressed for it. (A test puts another here.)</summary>
        public Action<string> Open = Application.OpenURL;
        /// <summary>Puts something where it can be pasted from, because somebody pressed for it. (A test puts another here.)</summary>
        public Action<string> Copy = text => GUIUtility.systemCopyBuffer = text;
        /// <summary>The active hosted world on the Mac, if any, for the consent-gated spectator view (#287).</summary>
        public Func<HostWorld> World;

        readonly HostSettings _settings;
        readonly Func<IReadiness> _readiness;
        readonly Dictionary<HostPage, RectTransform> _pages = new Dictionary<HostPage, RectTransform>();
        readonly Dictionary<HostPage, HostButton[]> _fixed = new Dictionary<HostPage, HostButton[]>();
        readonly List<HostButton> _order = new List<HostButton>();
        readonly Row[] _rows = new Row[4];
        readonly Box _panel;
        readonly Dictionary<HostPage, HostSheet> _sheets = new Dictionary<HostPage, HostSheet>();
        /// <summary>The pages that led here, and what had the focus there.</summary>
        readonly Stack<(HostPage Page, HostButton Focus)> _from = new Stack<(HostPage, HostButton)>();
        HostButton _toBuilder, _toSpeech, _toChoices, _toSpending, _skip, _still, _voices, _notes, _typedInto;
        TextMeshProUGUI _kept, _keys;
        Action _confirmClose;
        bool _laid;
        int _news = -1;

        sealed class Row
        {
            public Part Part;
            public RectTransform At;
            public TextMeshProUGUI Mark, Word, Message;
            public HostButton Button;
            public Told Shown;
            public float Since = -1f;       // when it began that nothing is heard of it
        }

        public HostScreens(RectTransform frame, HostSettings settings, HostService service, Func<IReadiness> readiness, Action quit)
        {
            Service = service;
            _settings = settings;
            _readiness = readiness;
            foreach (HostPage page in (HostPage[])Enum.GetValues(typeof(HostPage)))
            {
                RectTransform at = HostLook.Place(frame, page.ToString(), 0f, 0f, HostApp.Width, HostApp.Height);
                _pages[page] = at;
            }

            TextMeshProUGUI name = HostLook.Write(frame, "Name", NameAt.x, NameAt.y, 9.6f * NameSize * HostLook.Advance, NameSize * 1.32f, NameSize, HostLook.Bright,
                "Imagine" + Terminal.Tag(Terminal.Accent, "VR"));
            Name = name.rectTransform;
            Name.localScale = Vector3.one * NameScale;

            RectTransform home = _pages[HostPage.Home];
            Rest = HostLook.Place(home, "Rest", 0f, 0f, HostApp.Width, HostApp.Height).gameObject.AddComponent<CanvasGroup>();
            Transform rest = Rest.transform;
            HostLook.Write(rest, "Tagline", Left, 108f, 520f, 26f, 16f, HostLook.Text, "Say what you imagine. Watch it get built.");
            Host = HostButton.Make(home, "Host a session", HostAt.x, HostAt.y, HostAt.width, HostAt.height, 27f, () => Go(HostPage.Hosting), true);
            HostButton Lesser(string label, float y, Action pressed) => HostButton.Make(rest, label, Left, y, HostAt.width, 54f, 19f, pressed);
            _fixed[HostPage.Home] = new[]
            {
                Host, Lesser("Settings", 282f, () => Go(HostPage.Settings)), Lesser("Connection help", 350f, () => Go(HostPage.Help)),
                HostButton.Make(rest, "Review", Left, 418f, 140f, 54f, 16f, () => Go(HostPage.Review), false, true),
                HostButton.Make(rest, "Feedback", Left + 154f, 418f, 140f, 54f, 16f, () => Go(HostPage.Feedback), false, true),
                HostButton.Make(rest, "Export", Left + 308f, 418f, 140f, 54f, 16f, () => Go(HostPage.Export), false, true),
                Lesser("Quit", 486f, quit)
            };

            _panel = HostLook.Block(rest, "Readiness", 690f, 108f, 518f, 100f, HostLook.Panel, 10f);
            _panel.Set(HostLook.Panel, HostLook.Edge, 1.25f, 10f);
            HostLook.Write(_panel.transform, "Title", 24f, 16f, 400f, 24f, 16f, HostLook.Dim, "What is ready");
            for (int i = 0; i < _rows.Length; i++) _rows[i] = Made((Part)i);

            _sheets[HostPage.Hosting] = new HostingSheet(this);
            Words(HostPage.Help, "Connection help",
                "Connect the Mac and Quest 3S to the same private Wi-Fi. Guest networks can keep devices apart.",
                "Open Host a session and then Pair a headset. In the headset, open Nearby computers and choose the name shown on this Mac.",
                "If discovery is blocked, check ImagineVR under Privacy & Security > Local Network in System Settings. If the Mac's firewall blocks incoming connections, allow ImagineVR.");
            Choices();
            ClosePage();
            _sheets[HostPage.Builder] = new BuilderSheet(this);
            _sheets[HostPage.Speech] = new SpeechSheet(this);
            _sheets[HostPage.Choices] = new ChoicesSheet(this);
            _sheets[HostPage.Models] = new ModelsSheet(this);
            _sheets[HostPage.Spending] = new SpendingSheet(this);
            _sheets[HostPage.Review] = new ReviewSheet(this);
            _sheets[HostPage.Feedback] = new FeedbackSheet(this);
            _sheets[HostPage.Export] = new ExportSheet(this);
            _sheets[HostPage.Watch] = new WatchSheet(this);

            foreach (KeyValuePair<HostPage, RectTransform> page in _pages) page.Value.gameObject.SetActive(page.Key == HostPage.Home);      // (measured first, which takes text that is there)

            string build = Application.isEditor ? "run in the editor" : "build " + HostService.Which;
            Foot = HostLook.Place(frame, "Foot", 0f, 0f, HostApp.Width, HostApp.Height).gameObject.AddComponent<CanvasGroup>();
            HostLook.Write(Foot.transform, "Version", 690f, 676f, 518f, 22f, 14f, HostLook.Dim, "Version " + Application.version + ", " + build, TextAlignmentOptions.TopRight);
            _keys = HostLook.Write(Foot.transform, "Keys", Left, 676f, 560f, 22f, 14f, HostLook.Dim,
                Key(HostApp.Next) + " next   " + Key(HostApp.Choose) + " choose   " + Key(HostApp.Back) + " back");
        }

        /// <summary>From now on there is nothing to press, and this is all there is to say.</summary>
        public void Closing() { _keys.text = Terminal.Tag(Terminal.Text, "Closing. The service is finishing first."); }

        static string Key(Control control) => Terminal.Tag(Terminal.Text, control.Name(false));

        // ------------------------------------------------------------------ pages

        /// <summary>A page that only says something.</summary>
        void Words(HostPage page, string title, params string[] said)
        {
            Transform at = Sheet(page, title, 768f, out Box sheet);
            float y = 84f;
            foreach (string each in said)
            {
                TextMeshProUGUI text = HostLook.Write(at, "Text", 32f, y, 704f, 0f, 17f, HostLook.Text, each);
                float high = HostLook.Needs(text);
                text.rectTransform.sizeDelta = new Vector2(704f, high);
                y += high + 18f;
            }
            _fixed[page] = new[] { Finish(sheet, y) };
        }

        public Transform Sheet(HostPage page, string title, float width, out Box sheet)
        {
            sheet = HostLook.Block(_pages[page], "Sheet", Left, 124f, width, 100f, HostLook.Panel, 10f);
            sheet.Set(HostLook.Panel, HostLook.Edge, 1.25f, 10f);
            HostLook.Write(sheet.transform, "Title", 32f, 28f, 600f, 36f, 25f, HostLook.Bright, title);
            return sheet.transform;
        }

        HostButton Finish(Box sheet, float y)
        {
            HostButton back = HostButton.Make(sheet.transform, "Back", 32f, y + 8f, 160f, 50f, 18f, Back);
            sheet.rectTransform.sizeDelta = new Vector2(sheet.rectTransform.sizeDelta.x, y + 8f + 50f + 32f);
            return back;
        }

        /// <summary>What there is to set up on the left, and how the app itself is on the right.</summary>
        void Choices()
        {
            const float Wide = 520f, Right = 584f;
            Transform at = Sheet(HostPage.Settings, "Settings", 1136f, out Box sheet);
            float left = 84f;
            HostButton To(string label, HostPage page)
            {
                HostButton to = HostButton.Make(at, label, 32f, left, Wide, 50f, 18f, () => Go(page));
                left += to.Explain(NotKnown) + 12f;
                return to;
            }
            _toBuilder = To("Who builds", HostPage.Builder);
            _toSpeech = To("Speech", HostPage.Speech);
            _toChoices = To("Quality and model", HostPage.Choices);
            _toSpending = To("Spending", HostPage.Spending);
            _skip = HostButton.Make(at, "Skip the opening", Right, 84f, Wide, 50f, 18f, () => { _settings.SkipOpening = !_settings.SkipOpening; Chosen(); });
            float y = 84f + _skip.Explain("ImagineVR starts with the home screen.") + 12f;
            _still = HostButton.Make(at, "Reduce motion", Right, y, Wide, 50f, 18f, () => { _settings.ReduceMotion = !_settings.ReduceMotion; Chosen(); });
            // room for the longer of the two things it may say
            y += Mathf.Max(_still.Explain(MacAsks), _still.Explain(OwnChoice)) + 12f;
            _voices = HostButton.Make(at, "Character voices", Right, y, Wide, 50f, 18f, SwitchVoices);
            y += _voices.Explain(VoicesDo) + 12f;
            _notes = HostButton.Make(at, "Notes by AI", Right, y, Wide, 50f, 18f, SwitchNotes);
            y += _notes.Explain(NotesDo + "At most $0.0123 for each session.") + 12f;
            _kept = HostLook.Write(at, "Kept", Right, y, Wide, 40f, 14.5f, HostLook.Yellow);
            _fixed[HostPage.Settings] = new[] { _toBuilder, _toSpeech, _toChoices, _toSpending, _skip, _still, _voices, _notes, Finish(sheet, Mathf.Max(left, y + 26f)) };
            Mark();
        }

        internal void DisposeHosting() => ((HostingSheet)_sheets[HostPage.Hosting]).DisposeQr();

        public void AskBeforeClosing(Action close)
        {
            _confirmClose = close;
            Go(HostPage.CloseHosting);
        }

        void ClosePage()
        {
            Transform at = Sheet(HostPage.CloseHosting, "Keep hosting?", 768f, out Box sheet);
            HostLook.Write(at, "Explanation", 32f, 84f, 704f, 66f, 18f, HostLook.Text,
                "Keep ImagineVR open to continue hosting, or end hosting and quit. Ending disconnects any paired headset.");
            _fixed[HostPage.CloseHosting] = new[]
            {
                HostButton.Make(at, "Keep hosting", 32f, 164f, 218f, 50f, 18f, Back, true),
                HostButton.Make(at, "End and quit", 266f, 164f, 218f, 50f, 18f, () => _confirmClose?.Invoke()),
                HostButton.Make(at, "Cancel", 500f, 164f, 218f, 50f, 18f, Back)
            };
            sheet.rectTransform.sizeDelta = new Vector2(768f, 246f);
        }

        /// <summary>What each of them leads to is at, in a few words.</summary>
        void Lead()
        {
            KeyPlace key = Service.Key;
            string first = NotKnown, speech = Service.Speech.Text("state"), fetching = Service.Speech.Under("download").Text("state");
            bool claude = Service.ByClaude;
            _toBuilder.Note.text = !Service.Runs ? first : claude ? "Claude. " + ClaudeIs(Service.ClaudeIs) : "OpenRouter. " + (key == KeyPlace.None ? "There is no key yet." : key == KeyPlace.Reading ? "Waiting for the Keychain." :
                key == KeyPlace.Keychain ? "The key is remembered on this Mac." : "There is a key, until ImagineVR is closed.");
            _toSpeech.Note.text = speech == null ? first : fetching == "running" || fetching == "checking" ? "Its files are being fetched." : speech == "ready" ? "Ready." : speech == "loading" ? "Getting ready." :
                speech == "missing" ? "Its files are not here yet." : "It isn't working.";
            Dictionary<string, object> chosen = Service.Choices;
            _toChoices.Note.text = chosen == null ? NotKnown : claude ? "For OpenRouter. Claude builds now." : ChoicesSheet.Wrong(chosen, "models.builder") != null ? "! The model that builds can't be used." :
                Terminal.Plain(char.ToUpperInvariant(chosen.Text("preset")[0]) + chosen.Text("preset").Substring(1) + ", with " + HostWords.Cut(ChoicesSheet.Name(chosen.Under("models").Under("builder")), 34) + ".");
            _voices.Label.text = ReviewSheet.Switch(Service.CharacterVoices == true, "Character voices");
            _notes.Label.text = ReviewSheet.Switch(Service.NotesByAi == true);
            _notes.Note.text = NotesDo + (Service.NotesByAi == null ? "" : Service.NotesCost);
            _toSpending.Note.text = chosen == null ? NotKnown : claude ? "Nothing is spent on OpenRouter while Claude builds." : chosen.Number("ceiling") is double limit ? "The limit is " + HostWords.Dollars(limit) + "." : "There is no limit.";
        }

        const string NotesDo = "After a session, what went wrong in it is put into words, for whoever mends ImagineVR. ";

        const string VoicesDo = "Characters speak with this Mac's own voices. That is free, and nothing leaves the Mac. Off, they babble.";

        void SwitchVoices()
        {
            if (Service.CharacterVoices == null) { _kept.text = "The service has to run first."; return; }
            _kept.text = "";
            Service.SwitchVoices(answer => _kept.text = answer.Good ? "" : Terminal.Plain(HostSheet.Refused(answer, "voices")));
        }

        /// <summary>It is a setting of the service, which says what it costs and keeps it.</summary>
        void SwitchNotes()
        {
            if (Service.NotesByAi == null) { _kept.text = "The service has to run first."; return; }
            _kept.text = "";
            Service.SwitchNotes(answer => _kept.text = answer.Good ? "" : Terminal.Plain(HostSheet.Refused(answer, "notes")));
        }

        static string ClaudeIs(string state)
        {
            switch (state)
            {
                case "off": return "It is switched off.";
                case "waiting": return "It isn't connected.";
                case "connected": return "It isn't waiting for wishes.";
                case "listening": return "It is waiting for wishes.";
                case "building": return "It is building.";
                default: return "";
            }
        }

        const string NotKnown = "Not known until the service runs.";
        const string OwnChoice = "The opening is a still picture, and the cursor doesn't blink. It is on by itself when this Mac asks for less motion.";
        const string MacAsks = "This Mac asks for less motion in System Settings, so nothing moves by itself, whatever is chosen here.";

        void Chosen()
        {
            _kept.text = _settings.Keep() ? "" : "This couldn't be saved. It holds until ImagineVR is closed.";
            Mark();
        }

        /// <summary>What is chosen is told by a cross and by a word.</summary>
        void Mark()
        {
            string Box(bool on) => on ? "[x] " : "[ ] ";
            string Told(bool on) => Terminal.Tag(on ? Terminal.Green : Terminal.Dim, on ? "  on" : "  off");
            _skip.Label.text = Box(_settings.SkipOpening) + "Skip the opening" + Told(_settings.SkipOpening);
            _still.Label.text = Box(_settings.Still) + "Reduce motion" + Told(_settings.Still);
            _still.Note.text = _settings.MacReducesMotion ? MacAsks : OwnChoice;
        }

        /// <summary>The page of that name, if it is one that goes by the service.</summary>
        public HostSheet Sheet(HostPage page) => _sheets.TryGetValue(page, out HostSheet sheet) ? sheet : null;

        /// <summary>The list of models, to choose one for that part of the work.</summary>
        public void Models(string role)
        {
            ((ModelsSheet)_sheets[HostPage.Models]).Role = role;
            Go(HostPage.Models);
        }

        /// <summary>The time of the frame that is shown.</summary>
        public float Now { get; private set; }
        /// <summary>Nothing is to move by itself.</summary>
        public bool Still => _settings.Still;

        public void Go(HostPage page)
        {
            if (page == Page) return;
            HostButton to = null;
            if (_from.Any(each => each.Page == page))       // it led here, so this is the way back
                while (_from.Count > 0)
                {
                    (HostPage was, HostButton focus) = _from.Pop();
                    to = focus;
                    if (was == page) break;
                }
            else _from.Push((Page, Focus));
            if (_sheets.TryGetValue(Page, out HostSheet left)) left.Closed();
            _pages[Page].gameObject.SetActive(false);
            _pages[page].gameObject.SetActive(true);
            Page = page;
            _settings.Look();
            _kept.text = "";
            Mark();
            Lead();
            if (_sheets.TryGetValue(page, out HostSheet sheet))
            {
                sheet.Opened();
                sheet.Look(Now);
            }
            Line();
            Select(to != null && _order.Contains(to) ? to : First);
        }

        /// <summary>Esc, or the button that says so: what was typed goes first, and then the page.</summary>
        public void Back()
        {
            if (_from.Count > 0) Go(_from.Peek().Page);
        }

        public void Escape()
        {
            HostButton focus = Focus;
            if (focus == null || !focus.Clear()) Back();
        }

        // ------------------------------------------------------------------ the keyboard

        public HostButton Focus
        {
            get
            {
                GameObject on = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                return on != null ? on.GetComponent<HostButton>() : null;
            }
        }

        public void Select(HostButton button) { if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(button.gameObject); }

        /// <summary>Where the keyboard begins on this page, and where it goes when what it was at has gone.</summary>
        HostButton First => _sheets.TryGetValue(Page, out HostSheet sheet) ? sheet.First : _order[0];

        /// <summary>Each frame that keys are heard: for what has the focus, and has a use for more than Enter. What was typed before it had is not for it.</summary>
        public void Type(string typed, Keyboard keys, float now)
        {
            HostButton focus = Focus;
            if (focus != null) focus.Keys(focus == _typedInto ? typed : null, keys, now);
            _typedInto = focus;
        }

        /// <summary>To the next, or the one before, and from the last to the first.</summary>
        public void Step(bool back)
        {
            int at = _order.IndexOf(Focus);
            Select(_order[at < 0 ? 0 : (at + (back ? _order.Count - 1 : 1)) % _order.Count]);
        }

        /// <summary>Puts the page's buttons in a line, with those of the rows that have one at the end of it.</summary>
        void Line()
        {
            _order.Clear();
            _order.AddRange(_sheets.TryGetValue(Page, out HostSheet sheet) ? sheet.Order : (IEnumerable<HostButton>)_fixed[Page]);
            if (Page == HostPage.Home) foreach (Row row in _rows) if (row.Shown.Button != null) _order.Add(row.Button);
            for (int i = 0; i < _order.Count; i++)
            {
                HostButton before = _order[(i + _order.Count - 1) % _order.Count], after = _order[(i + 1) % _order.Count];
                _order[i].navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = before, selectOnLeft = before, selectOnDown = after, selectOnRight = after };
            }
        }

        // ------------------------------------------------------------------ what is ready

        Row Made(Part part)
        {
            var row = new Row { Part = part, At = HostLook.Place(_panel.transform, Told.Name(part), 0f, 0f, 518f, 60f) };
            HostLook.Block(row.At, "Line", 24f, 0f, 470f, 1f, HostLook.Edge, 0f);
            row.Mark = HostLook.Write(row.At, "Mark", 24f, 12f, 24f, 24f, 17f, HostLook.Dim);
            HostLook.Write(row.At, "Name", 52f, 12f, 170f, 24f, 17f, HostLook.Bright, Told.Name(part));
            row.Word = HostLook.Write(row.At, "Word", 214f, 12f, 280f, 24f, 16f, HostLook.Text, "", TextAlignmentOptions.TopRight);
            row.Message = HostLook.Write(row.At, "Message", 52f, 37f, 442f, 20f, 14.5f, HostLook.Dim);
            row.Button = HostButton.Make(row.At, Told.Name(part) + " button", 368f, 42f, 126f, 34f, 14.5f, () => Press(row), false, true);
            row.Button.gameObject.SetActive(false);
            return row;
        }

        /// <summary>What there is to set up has a page. The rest is tried again.</summary>
        void Press(Row row)
        {
            if (row.Shown.Is == Told.Kind.Setup) Go(row.Part == Part.Speech ? HostPage.Speech : _readiness().Of(row.Part).Code == "model_unavailable" ? HostPage.Choices : HostPage.Builder);
            else _readiness().Mend(row.Part);
        }

        /// <summary>Four lines of a message at most: the rest of it ends in dots, and all four parts are always there to see.</summary>
        const float MessageLine = 19.2f, MostLines = 4f;

        /// <summary>Each frame: asks how each part is, and says so if that is something else than before. `now` is in seconds.</summary>
        public void Look(float now)
        {
            Now = now;
            bool changed = !_laid;
            string service = _readiness().Of(Part.Service).State;
            foreach (Row row in _rows)
            {
                Standing s = _readiness().Of(row.Part);
                if (s.State != null) row.Since = -1f;
                else if (row.Since < 0f) row.Since = now;
                // while it doesn't run there is nobody to say how the rest is, and no answer to wait for
                Told told = s.State == null && (service == "starting" || service == "failed" || service == "stopping") ? Told.Later : Told.Of(row.Part, s, row.Since < 0f ? 0f : now - row.Since);
                if (_laid && told.Is == row.Shown.Is && told.Word == row.Shown.Word && told.Message == row.Shown.Message && told.Button == row.Shown.Button) continue;
                row.Shown = told;
                changed = true;
            }
            if (changed) Lay();
            if (_news != Service.News) { _news = Service.News; Lead(); }
            HostSheet sheet = Sheet(Page);
            bool laid = sheet != null && sheet.Look(now);
            if (changed || laid) Line();
            if (laid && sheet.Arrived) Select(sheet.First);
            // a button that has gone away, or none at all: there is always one that the keyboard is at
            HostButton focus = Focus;
            if (EventSystem.current != null && (focus == null || !_order.Contains(focus))) Select(First);
        }

        void Lay()
        {
            _laid = true;
            float y = 50f;
            foreach (Row row in _rows)
            {
                Told t = row.Shown;
                bool button = t.Button != null;
                row.Mark.text = Notice.Mark(t.Is);
                row.Mark.color = row.Word.color = Notice.Colour(t.Is);
                row.Word.text = t.Word;
                row.Message.text = Terminal.Plain(t.Message);
                RectTransform message = row.Message.rectTransform;
                message.sizeDelta = new Vector2(button ? 300f : 442f, 0f);
                float high = Mathf.Min(HostLook.Needs(row.Message), Mathf.Ceil(MostLines * MessageLine));
                message.sizeDelta = new Vector2(message.sizeDelta.x, high);
                row.Button.gameObject.SetActive(button);
                if (button) row.Button.Label.text = t.Button;
                float all = Mathf.Max(37f + high, button ? 42f + 34f : 0f) + 13f;
                HostLook.Move(row.At, 0f, y, 518f, all);
                y += all;
            }
            _panel.rectTransform.sizeDelta = new Vector2(518f, y + 4f);
        }
    }
}
