using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Who builds: OpenRouter with a key of one's own, or the Claude that somebody uses on this Mac already (HostClaude.cs). The key is put in, checked,
    /// replaced and forgotten here. What goes where is beside it before there is a key to type. It says that there is one and never which, and nothing is
    /// asked of the provider until somebody presses for it.
    /// </summary>
    public sealed partial class BuilderSheet : HostSheet
    {
        readonly HostField _field;
        readonly HostButton _paste, _remember, _session, _check, _replace, _forget, _really, _rather, _again, _speech, _back;
        readonly Notice _state, _trouble, _said, _other;
        readonly TextMeshProUGUI _label, _builds, _note;
        readonly HostButton _get, _byAi;
        readonly TextMeshProUGUI _suggest;
        string _notSwitched;

        bool _replacing, _sure, _busy, _rejected;
        Told.Kind _kind;
        string _words, _budget;

        public BuilderSheet(HostScreens host) : base(host, HostPage.Builder, "Who builds")
        {
            Beside(("Stays on this Mac", "What is said is turned into text here. The sound isn't sent anywhere."),
                ("Goes to OpenRouter and the maker of the model", "That text, and what stands in the world. It is sent when you ask for something to be built, or talk to a character."),
                ("What it costs", "You need a key of your own from openrouter.ai, and what you build is paid for with your credit there. Setting it up is free: nothing on these screens builds anything."),
                ("Without a key", "If you use Claude on this Mac already, it can build for you instead."));
            MakeClaude();
            _state = new Notice(At, "State", 17f);
            _builds = Text("Builds with", 14.5f, HostLook.Dim);
            _trouble = new Notice(At, "Keychain");
            _label = Text("Label", 15.5f, HostLook.Text);
            _field = Field("Your key", "Paste it here", true, () => Host.Select(First));
            _field.Changed = Again;
            _paste = Button("Paste", 112f, _field.Paste);
            _remember = Button("Remember on this Mac", 312f, () => Use(true));
            _session = Button("Use for this session", 312f, () => Use(false));
            _check = Button("Check the key", 312f, Check);
            _replace = Button("Replace", 150f, () => { _replacing = true; Say(Told.Kind.Absent, null); });
            _forget = Button("Forget", 150f, () => { _sure = true; Say(Told.Kind.Setup, "The key will be taken out of use, and out of the Keychain if it is there. OpenRouter doesn't show a key twice."); });
            _really = Button("Forget it", 312f, Forget);
            _rather = Button("Keep it", 312f, () => { _sure = false; Say(Told.Kind.Absent, null); });
            _again = Button("Ask the Keychain again", 312f, () => Service.ReadKeychain());
            _get = Button("Get a key in the browser", 312f, () => Host.Open("https://openrouter.ai/keys"));
            _note = Text("Note", 14.5f, HostLook.Dim);
            _said = new Notice(At, "Said");
            _other = new Notice(At, "Budget");
            _speech = Button("Set up speech", 312f, () => Host.Go(HostPage.Speech));
            _suggest = Text("Suggested", 14.5f, HostLook.Dim);
            _byAi = Button("Notes by AI", 312f, () => Service.SwitchNotes(answer => { _notSwitched = answer.Good ? null : Terminal.Plain(Refused(answer, "notes")); Again(); }));
            _back = Button("Back", 160f, Host.Back);
        }

        public override void Opened()
        {
            base.Opened();
            _replacing = _sure = _rejected = _given = false;
            _field.Set("");
            Say(Told.Kind.Absent, null);
            Service.ReadChoices();
        }

        /// <summary>What was typed doesn't wait there for somebody to come back to it.</summary>
        public override void Closed() { _field.Set(""); }

        void Say(Told.Kind kind, string words, string budget = null)
        {
            _kind = kind;
            _words = words;
            _budget = budget;
            Again();
        }

        void Use(bool remember)
        {
            if (_busy) return;
            if (_field.Empty) { Say(Told.Kind.Setup, "Paste a key first."); Host.Select(_field); return; }
            string key = _field.Text;
            _field.Set("");
            _busy = true;
            Say(Told.Kind.Busy, "Handing it over.");
            Service.UseKey(key, remember, (answer, kept) =>
            {
                _busy = false;
                if (!answer.Good) { Say(Told.Kind.Wrong, answer.Message); Host.Select(_field); return; }
                _replacing = _rejected = false;
                if (kept == null || kept == KeyAnswer.Done) Say(Told.Kind.Good, "The key is in use. Whether OpenRouter takes it is not known until you check it.");
                else Say(Told.Kind.Setup, Why(kept.Value) + " The key is used until ImagineVR is closed, and is kept nowhere.");
            });
        }

        void Check()
        {
            if (_busy) return;
            _busy = true;
            Say(Told.Kind.Busy, "Asking OpenRouter.");
            Service.CheckKey(answer =>
            {
                _busy = false;
                bool good = answer.Said.Text("result") == "accepted";
                _rejected = answer.Said.Text("result") == "key_rejected";
                Say(good ? Told.Kind.Good : Told.Kind.Wrong, answer.Message, Budget(answer.Said.Under("budget")));
            });
        }

        void Forget()
        {
            if (_busy) return;
            _busy = true;
            _sure = false;
            Say(Told.Kind.Busy, "Forgetting it.");
            Service.ForgetKey(answer =>
            {
                _busy = false;
                bool gone = answer == KeyAnswer.Done || answer == KeyAnswer.NotThere || answer == KeyAnswer.Unavailable && Service.Kept != KeyAnswer.Done;
                if (gone) Say(Told.Kind.Good, "The key is forgotten.");
                else Say(Told.Kind.Wrong, "The key is out of use, but it is still kept. " + Why(answer));
            });
        }

        static string Why(KeyAnswer answer)
        {
            switch (answer)
            {
                case KeyAnswer.Locked: return "This Mac's Keychain is locked.";
                case KeyAnswer.Refused: return "This Mac's Keychain didn't let ImagineVR in.";
                default: return "This Mac's Keychain can't be used here.";
            }
        }

        /// <summary>What that one key may still spend. What is left on the account is another matter, and nobody here knows it.</summary>
        public static string Budget(Dictionary<string, object> budget)
        {
            if (budget == null) return null;
            if (!(budget.Number("limit") is double limit)) return "This key has no limit of its own. What is left on your account isn't known here.";
            string resets = budget.Text("resets"), when = resets == "daily" ? " today" : resets == "weekly" ? " this week" : resets == "monthly" ? " this month" : "";
            return budget.Number("left") is double left ? "This key may still spend " + HostWords.Dollars(left) + when + ", of a limit of " + HostWords.Dollars(limit) + "." : "This key has a limit of " + HostWords.Dollars(limit) + when + ".";
        }

        protected override float Lay(float y)
        {
            _suggest.gameObject.SetActive(false);
            y = Choice(y);
            ShowBeside(Service.ByClaude ? 1 : 0);
            y = Service.ByClaude ? LayClaude(y) : LayKey(y);
            // never the other of the two: whoever presses Enter without a look has changed nothing
            if (First == null && Service.Choices.Text("by") != null) First = Service.ByClaude ? _claude : _openRouter;
            return y;
        }

        /// <summary>What else there is, for whoever has got as far as building. It is off until they switch it on.</summary>
        float Suggest(float y)
        {
            if (Service.NotesByAi == null) return y;
            y = Say(_suggest, _notSwitched ?? "After a session, what went wrong in it can be put into words. " + Service.NotesCost, Pad, y, Main, 8f);
            _byAi.Label.text = ReviewSheet.Switch(Service.NotesByAi == true);
            Put(_byAi, Pad, y);
            return y + High + 8f;
        }

        float LayKey(float y)
        {
            HideClaude();
            Waiting = Service.Key == KeyPlace.Reading || !Service.Runs;
            bool up = Service.Runs, has = up && (Service.Key == KeyPlace.Session || Service.Key == KeyPlace.Keychain), kept = Service.Kept == KeyAnswer.Done;
            bool asking = up && !has && Service.Key == KeyPlace.None || _replacing && has;
            string words = !up ? NotUp : Service.Key == KeyPlace.Reading ? "Waiting for this Mac's Keychain. It may be asking you something." :
                Service.Key == KeyPlace.Keychain ? "There is a key, and it is remembered on this Mac." : Service.Key == KeyPlace.Session ? "There is a key. It is used until ImagineVR is closed." : "There is no key yet.";
            y = _state.Put(!up ? Told.Kind.Waiting : Service.Key == KeyPlace.Reading ? Told.Kind.Busy : has ? Told.Kind.Good : Told.Kind.Setup, words, Pad, y, Main, 14f);
            string builds = has && !_replacing ? Builds() : null;
            y = Say(_builds, builds, Pad + 26f, builds != null ? y - 8f : y, Main - 26f, 14f);

            // what of the Keychain is in the way, or is there beside what is in use
            bool barred = up && !has && Service.Kept != KeyAnswer.NotThere && !kept;
            string trouble = !up || Service.Key == KeyPlace.Reading ? null :
                Service.Key == KeyPlace.Session && kept ? "Another key is still remembered on this Mac. It is used again the next time." :
                Service.Key == KeyPlace.None && kept ? "One that was forgotten is still in the Keychain. It isn't used." :
                barred ? Why(Service.Kept) + (Service.Kept == KeyAnswer.Unavailable ? " A key can't be remembered, but it can be used for this session." : " If a key is remembered there, it can't be read.") : null;
            y = _trouble.Put(Told.Kind.Setup, trouble, Pad, y, Main);

            _label.gameObject.SetActive(false);
            _note.gameObject.SetActive(false);
            if (asking)
            {
                y = Say(_label, "Your OpenRouter key", Pad, y, Main, 6f);
                Put(_field, Pad, y, false, Main - 124f);
                Put(_paste, Pad + Main - 112f, y);
                y += High + 12f;
                bool can = Service.Kept != KeyAnswer.Unavailable;
                if (can) Put(_remember, Pad, y, !_field.Empty);
                Put(_session, can ? Pad + 328f : Pad, y, !can && !_field.Empty);
                y += High + 8f;
                y = Say(_note, can ? "Remembered means kept in this Mac's Keychain. Otherwise it is gone when ImagineVR closes." : "It is gone when ImagineVR closes.", Pad, y, Main, 14f);
                if (_field.Empty) First = _field;
            }
            else if (has && _sure)
            {
                y = _said.Put(_kind, _words, Pad, y, Main);
                Put(_rather, Pad, y, true);
                Put(_really, Pad + 328f, y);
                y += High + 14f;
            }
            // as long as nothing was done here, what is wrong is what the last request found out
            string why = Service.Building.Text("why");
            bool wrong = has && !_replacing && _words == null && Service.Building.Text("state") == "not_ready" && why != "no_key";
            bool rejected = _rejected || wrong && why == "key_rejected";
            if (has && !asking && !_sure)
            {
                Put(_check, Pad, y, !rejected && (wrong || why == "not_asked" && _kind != Told.Kind.Good || _kind == Told.Kind.Wrong));
                Put(_replace, Pad + 328f, y, rejected);
                Put(_forget, Pad + 328f + 162f, y);
                y += High + 8f;
                y = Say(_note, _words == null ? "Checking asks OpenRouter whether it takes the key. That is free." : null, Pad, y, Main, 14f);
            }
            if (!_sure) y = _said.Put(wrong ? Told.Kind.Wrong : _kind, wrong ? Service.Building.Text("message") : _words, Pad, y, Main, 8f);
            y = _other.Put(Told.Kind.Waiting, _budget, Pad, y, Main);
            if (has && !_replacing && !_sure && !wrong && trouble == null && (_words == null || _kind == Told.Kind.Good)) y = Suggest(y);

            Put(_back, Pad, y + 4f);
            if (barred && Service.Kept != KeyAnswer.Unavailable) Put(_again, Pad + 328f, y + 4f);
            else if (asking && !has) Put(_get, Pad + 328f, y + 4f);
            if (has && !_replacing && !_sure && Service.Speech.Text("state") == "missing") Put(_speech, Pad + 328f, y + 4f, First == null);
            return y + 4f + High;
        }

        /// <summary>What it is used for, and what that costs.</summary>
        string Builds()
        {
            Dictionary<string, object> model = Service.Choices.Under("models").Under("builder"), price = model.Under("price");
            if (model == null) return null;
            return "It builds with " + ChoicesSheet.Name(model) + ". " + HostWords.Prices(price);
        }
    }

    /// <summary>Speech: what it needs, from where, and how far it has come. Nothing is fetched before somebody presses for it.</summary>
    public sealed class SpeechSheet : HostSheet
    {
        readonly Notice _state, _coming, _said;
        readonly HostButton _fetch, _stop, _remove, _try, _voices, _key, _back;
        readonly Box _bar, _done;
        readonly TextMeshProUGUI _note, _aloud;
        bool _busy;
        string _words, _notSwitched;

        public SpeechSheet(HostScreens host) : base(host, HostPage.Speech, "Speech")
        {
            Beside(("Stays on this Mac", "What is said in the headset is turned into text here. The sound isn't sent anywhere, and nothing else takes over by itself."),
                ("What it needs", "One set of files, fetched once from huggingface.co and free to use (MIT licence). As with any download, they see this Mac's address on the internet."),
                ("Without it", "Requests can be typed in the headset, and everything else works."));
            _state = new Notice(At, "State", 17f);
            _bar = HostLook.Block(At, "Bar", 0f, 0f, Main, 14f, HostLook.Raised, 5f);
            _bar.Set(HostLook.Raised, HostLook.Edge, 1.25f, 5f);
            _done = HostLook.Block(_bar.transform, "Done", 0f, 0f, 0f, 14f, HostLook.Green, 5f);
            _note = Text("Note", 14.5f, HostLook.Dim);
            _coming = new Notice(At, "Coming");
            _said = new Notice(At, "Said");
            _fetch = Button("Download", 312f, () => Ask(Service.FetchSpeech));
            _stop = Button("Cancel", 312f, () => Ask(Service.StopFetching));
            _remove = Button("Remove what came", 312f, () => Ask(Service.StopFetching));
            _try = Button("Try again", 312f, () => Ask(Service.TrySpeech));
            _aloud = Text("Aloud", 14.5f, HostLook.Dim);
            _voices = Button("Character voices", 312f, () => Service.SwitchVoices(answer => { _notSwitched = answer.Good ? null : Terminal.Plain(Refused(answer, "voices")); Again(); }));
            _key = Button("Set up who builds", 312f, () => Host.Go(HostPage.Builder));
            _back = Button("Back", 160f, Host.Back);
        }

        public override void Opened()
        {
            base.Opened();
            _words = _notSwitched = null;
        }

        void Ask(System.Action<System.Action<ServiceAnswer>> what)
        {
            if (_busy) return;
            _busy = true;
            _words = null;
            what(answer =>
            {
                _busy = false;
                _words = answer.Good ? null : answer.Message;
                Again();
            });
        }

        protected override float Lay(float y)
        {
            Dictionary<string, object> speech = Service.Speech, coming = speech.Under("download");
            string state = speech.Text("state"), code = speech.Text("code"), fetching = coming.Text("state") ?? "none";
            double size = coming.Number("size") ?? 0.0, done = coming.Number("done") ?? 0.0, lacking = coming.Number("lacking") ?? 0.0;
            bool under = fetching == "running" || fetching == "checking", missing = state == "missing";

            Waiting = state == null;
            Told.Kind kind;
            string words;
            if (state == null) (kind, words) = (Told.Kind.Waiting, NotUp);
            else if (under) (kind, words) = (Told.Kind.Busy, fetching == "running" ? "Fetching the files for speech." : "All of it is here, and is being tried out.");
            else if (state == "loading") (kind, words) = (Told.Kind.Busy, "Getting ready. Typing works already.");
            else if (state == "ready") (kind, words) = (Told.Kind.Good, "Ready. What is said in the headset is understood on this Mac." + (speech.Text("copy") == "shared" ? " It uses files that another program had fetched, and only reads them." : ""));
            else (kind, words) = (missing ? Told.Kind.Setup : Told.Kind.Wrong, speech.Text("message"));
            y = _state.Put(kind, words, Pad, y, Main);

            bool bar = under || missing && done > 0.0;
            _bar.gameObject.SetActive(bar);
            if (bar)
            {
                HostLook.Move(_bar.rectTransform, Pad, y, Main, 14f);
                float so = fetching == "checking" || size <= 0.0 ? 1f : Mathf.Clamp01((float)(done / size));
                _done.rectTransform.sizeDelta = new Vector2(Mathf.Max(6f, Main * so), 14f);
                y += 14f + 10f;
            }
            y = Say(_note, fetching == "checking" ? HostWords.Megabytes(size) : bar ? HostWords.Of(done, size) + (under ? "" : " are here already.") :
                missing ? "It is a download of " + HostWords.Megabytes(size) + ". Nothing is fetched until you say so." : null, Pad, y, Main, 14f);
            y = _coming.Put(Told.Kind.Wrong, fetching == "failed" ? coming.Text("message") : null, Pad, y, Main);

            bool room = lacking <= 0.0, offered = missing && !under;
            y = _said.Put(Told.Kind.Setup, offered && !room ? HostWords.Megabytes(lacking) + " more have to be free on this Mac's disk. Once there is room, it can be downloaded here." : _words, Pad, y, Main);
            if (offered && room)
            {
                _fetch.Label.text = done > 0.0 ? "Go on" : fetching == "failed" ? "Try again" : "Download";
                Put(_fetch, Pad, y, true);
            }
            if (offered && done > 0.0) Put(_remove, room ? Pad + 328f : Pad, y);
            if (fetching == "running") Put(_stop, Pad, y);
            if (state == "failed" && (code == "load_failed" || code == "not_heard")) Put(_try, Pad, y, true);
            if (Order.Count > 0) y += High + 14f;

            _aloud.gameObject.SetActive(false);
            if (Service.CharacterVoices is bool aloud)
            {
                y = Say(_aloud, _notSwitched ?? "Characters answer with the voices that this Mac has. That is free, and nothing is sent anywhere. Without them they only babble.", Pad, y, Main, 8f);
                _voices.Label.text = ReviewSheet.Switch(aloud, "Character voices");
                Put(_voices, Pad, y);
                y += High + 14f;
            }

            Put(_back, Pad, y + 4f);
            if (state == "ready" && (Service.ByClaude ? Service.Building.Text("state") == "not_ready" : Service.Building.Text("key") == "none")) Put(_key, Pad + 328f, y + 4f, true);
            return y + 4f + High;
        }
    }
}
