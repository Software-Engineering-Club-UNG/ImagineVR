using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>How well it builds, and with what: the preset on the left, and on the right the models, of which most people need to see one.</summary>
    public sealed class ChoicesSheet : HostSheet
    {
        const float Wide = 520f, Right = 584f, Low = 40f;

        /// <summary>What each model is for, as the service calls it and as it is called here.</summary>
        /// <summary>That one builds nothing, and doesn't go with the model that does (docs/desktop-service.md, "Session notes").</summary>
        public const string Notes = "notes";
        /// <summary>What is chosen for that part of the work.</summary>
        public static Dictionary<string, object> Of(Dictionary<string, object> choices, string role)
        {
            if (role != Notes) return choices.Under("models").Under(role);
            Dictionary<string, object> notes = choices.Under("notes");
            return notes == null ? null : new Dictionary<string, object> { ["id"] = notes.Text("model"), ["chosen"] = notes.Yes("chosen"), ["price"] = notes.Get("price") };
        }

        public static readonly (string Role, string Name, string For)[] Roles =
        {
            ("builder", "Building", "building"), ("modelling", "Modelling", "modelling things"), ("detail", "Detail", "detail and games"), ("characters", "Characters", "what characters say")
        };
        static readonly (string Id, string Name)[] Presets = { ("fast", "Fast"), ("balanced", "Balanced"), ("quality", "Quality") };

        readonly Notice _state, _said;
        readonly TextMeshProUGUI _heading, _else;
        readonly HostButton[] _presets, _models;
        readonly HostButton _instead, _others, _notes, _back;
        bool _open, _busy;
        Told.Kind _kind;
        string _words, _suggested;

        public ChoicesSheet(HostScreens host) : base(host, HostPage.Choices, "Quality and model")
        {
            _state = new Notice(At, "State", 17f);
            _presets = Presets.Select(each => Button(each.Name, Wide, () => Choose("preset", each.Id))).ToArray();
            _said = new Notice(At, "Said");
            _heading = Text("Heading", 15.5f, HostLook.Text);
            _models = Roles.Select(each => Button(each.Name, Wide, () => Host.Models(each.Role), Low)).ToArray();
            _instead = Button("Use another", Wide, () => Choose("models", new Dictionary<string, object> { ["builder"] = _suggested }));
            _others = Button("Other models", Wide, () => _open = !_open);
            _else = Text("Else", 14.5f, HostLook.Dim);
            _notes = Button("Notes by", Wide - 172f, () => Host.Models(Notes));
            _back = Button("Back", 160f, Host.Back);
        }

        public override void Opened()
        {
            base.Opened();
            _words = null;
            _open = Roles.Skip(1).Any(each => Service.Choices.Under("models").Under(each.Role).Yes("chosen"));
            Service.ReadChoices();
        }

        void Choose(string what, object which)
        {
            if (_busy || what == "preset" && (string)which == Service.Choices.Text("preset")) return;
            _busy = true;
            Service.Choose(new Dictionary<string, object> { [what] = which }, answer =>
            {
                _busy = false;
                (_kind, _words) = answer.Good ? (Told.Kind.Good, Next) : (Told.Kind.Wrong, Refused(answer, what == "models" ? "models.builder" : what));
                Again();
            });
        }

        /// <summary>What is wrong with it, in the service's words, or null.</summary>
        public static string Wrong(Dictionary<string, object> choices, string field)
        {
            string all = string.Join(" ", choices.Each("problems").Where(each => each.Text("field") == field).Select(each => each.Text("message")));
            return all == "" ? null : all;
        }

        public static string Name(Dictionary<string, object> model) => model.Text("name") ?? model.Text("id") ?? "";

        protected override float Lay(float y)
        {
            Dictionary<string, object> at = Service.Choices, models = at.Under("models"), builder = models.Under("builder");
            bool claude = Service.ByClaude;
            // (beside the title: with everything open there is no line to spare below it)
            float below = _state.Put(Told.Kind.Waiting, at == null ? NotUp : claude ? "Claude builds now. This is for OpenRouter." : null, at == null ? Pad : Right, at == null ? y : 34f, Wide);
            if (at == null) y = below;
            Say(_heading, at == null ? null : claude ? "OpenRouter builds with" : "It builds with", Right, y, Wide, 0f);
            if (at == null)
            {
                Waiting = true;
                _said.Put(_kind, null, Pad, y, Wide);
                Say(_else, null, 0f, 0f, 0f, 0f);
                Put(_back, Pad, y);
                return y + High;
            }
            float left = y, right = y + 30f;
            for (int i = 0; i < Presets.Length; i++)
            {
                bool chosen = Presets[i].Id == at.Text("preset");
                _presets[i].Label.text = (chosen ? "(•) " : "( ) ") + Presets[i].Name;
                float high = _presets[i].Explain(Terminal.Plain(at.Each("presets").FirstOrDefault(each => each.Text("id") == Presets[i].Id).Text("about")));
                Put(_presets[i], Pad, left);
                if (chosen) First = _presets[i];
                left += high + 10f;
            }
            left = _said.Put(_kind, _words ?? Wrong(at, ""), Pad, left, Wide, 8f);

            string wrong = Wrong(at, "models.builder");
            _models[0].Label.text = Terminal.Plain(HostWords.Cut(Name(builder), 44));
            float next = _models[0].Explain(Terminal.Plain(wrong != null ? "! " + wrong : HostWords.Prices(builder.Under("price"))));
            Put(_models[0], Right, right);
            right += next + 8f;
            Dictionary<string, object> instead = builder.Under("instead");
            _suggested = instead.Text("id");
            if (_suggested != null)
            {
                _instead.Label.text = Terminal.Plain("Use " + HostWords.Cut(Name(instead), 36));
                object dearer = instead.Get("dearer");
                next = _instead.Explain(Terminal.Plain((dearer is true ? "It is dearer. " : dearer is false ? "It is no dearer. " : "It may be dearer. ") + HostWords.Prices(instead.Under("price"))));
                Put(_instead, Right, right, true);
                right += next + 8f;
            }
            bool any = Roles.Skip(1).Any(each => models.Under(each.Role).Yes("chosen"));
            _others.Label.text = (_open ? "[-] " : "[+] ") + "Other models";
            next = _others.Explain(_open ? "" : any ? "Some parts of the work are done by other models." : "For parts of the work. The one above does all of it now.");
            Put(_others, Right, right);
            right += next + 8f;
            for (int i = 1; _open && i < Roles.Length; i++)
            {
                Dictionary<string, object> model = models.Under(Roles[i].Role);
                bool own = model.Yes("chosen"), bad = own && Wrong(at, "models." + Roles[i].Role) != null;
                _models[i].Label.text = Terminal.Plain(Roles[i].Name.PadRight(12) + (bad ? "! " : "") + (own ? HostWords.Cut(Name(model), bad ? 29 : 31) : "as above"));
                Put(_models[i], Right, right);
                right += Low + 4f;
            }
            // what else would send something out: nothing here turns it on, and if something has, that is said
            Dictionary<string, object> optional = at.Under("optional");
            bool pictures = optional.Yes("pictures"), voices = optional.Yes("paid_voices");
            string more = pictures || voices ? "! " + (pictures && voices ? "Pictures and voices are" : pictures ? "Pictures are" : "Voices are") + " made by other services too, which are sent what they are to make and may charge for it." :
                _open ? null : "Nothing goes to other services: pictures and voices made by them are off.";
            right = Say(_else, more, Right, right, Wide, 0f);
            Put(_back, Pad, left);
            if (Of(at, Notes) is Dictionary<string, object> notes)
            {
                bool lost = Wrong(at, "models." + Notes) != null;
                _notes.Label.text = Terminal.Plain((lost ? "! " : "") + "Notes by " + HostWords.Cut(HostWords.Tail(notes.Text("id")), lost ? 16 : 18));
                Put(_notes, Pad + 172f, left);
            }
            return Mathf.Max(left + High, right);
        }
    }

    /// <summary>All the models that OpenRouter offers, of which one is chosen for one kind of work. The list is one that was fetched before, unless somebody has another fetched.</summary>
    public sealed class ModelsSheet : HostSheet
    {
        const float Tall = 268f, Aside = 704f, Wide = 400f;
        const int Letters = 40;

        readonly Notice _state, _compared, _said;
        readonly HostField _search;
        readonly HostList _list;
        readonly HostButton _use, _as, _fetch, _back;
        readonly TextMeshProUGUI _heads, _columns, _age, _none, _name, _about;

        string _role = "builder";
        string[] _words = new string[0];
        IReadOnlyList<HostModel> _all;
        readonly List<HostModel> _shown = new List<HostModel>();
        bool _sought, _busy;
        Told.Kind _kind;
        string _told;

        /// <summary>What it is chosen for.</summary>
        public string Role { get => _role; set { _role = value; _sought = false; } }
        /// <summary>The one that is marked, or null.</summary>
        public HostModel Marked => _list.At < _shown.Count ? _shown[_list.At] : null;
        public HostList List => _list;

        public ModelsSheet(HostScreens host) : base(host, HostPage.Models, "Models")
        {
            _state = new Notice(At, "State", 17f);
            _search = Field("Search", "Search by name", false, () => Host.Select(_shown.Count > 0 ? _list : (HostButton)_search));
            _search.Changed = () => { _sought = false; Again(); };
            _heads = Text("Heads", 14.5f, HostLook.Dim);
            // over what is on the side of each row (Fill)
            _columns = HostLook.Write(At, "Columns", 0f, 0f, 0f, 0f, 14.5f, HostLook.Dim, "size".PadLeft(6) + "read".PadLeft(9) + "write".PadLeft(9), TextAlignmentOptions.TopRight);
            _list = Made(HostList.Make(At, "The list", 0f, 0f, Main, Tall, 14.5f, () => Use(Marked)));
            _list.Fill = Fill;
            _list.Moved = () => { _told = null; Again(); };
            _none = Text("None", 15.5f, HostLook.Text);
            _name = Text("Model", 18f, HostLook.Bright);
            _about = Text("About", 14.5f, HostLook.Dim);
            _compared = new Notice(At, "Compared", 14.5f);
            _use = Button("Use this model", Wide, () => Use(Marked));
            _as = Button("As for building", Wide, () => Use(null));
            _said = new Notice(At, "Said", 14.5f);
            _back = Button("Back", 160f, Host.Back);
            _fetch = Button("Fetch the list", 214f, Fetch);
            _age = Text("Age", 14.5f, HostLook.Dim);
        }

        public override void Opened()
        {
            base.Opened();
            _search.Set("");
            _all = null;
            _sought = false;
            _told = null;
            ((RectTransform)At).Find("Title").GetComponent<TextMeshProUGUI>().text = "A model for " + (_role == ChoicesSheet.Notes ? "the notes of a session" : ChoicesSheet.Roles.First(each => each.Role == _role).For);
            Service.ReadChoices();
            Service.ReadModels();
        }

        Dictionary<string, object> Now => ChoicesSheet.Of(Service.Choices, _role);

        /// <summary>Nothing given: the one for building does this too.</summary>
        void Use(HostModel model)
        {
            if (_busy || model != null && (!model.For(_role) || Current(model))) return;
            _busy = true;
            Service.Choose(new Dictionary<string, object> { ["models"] = new Dictionary<string, object> { [_role] = model?.Id } }, answer =>
            {
                _busy = false;
                (_kind, _told) = answer.Good ? (Told.Kind.Good, "Chosen. " + Next) : (Told.Kind.Wrong, Refused(answer, "models." + _role));
                if (answer.Good && model == null) _sought = false;
                else _list.Set(_shown.Count, _list.At);
                Again();
            });
        }

        void Fetch()
        {
            if (_busy) return;
            _busy = true;
            (_kind, _told) = (Told.Kind.Busy, "Asking OpenRouter for its list.");
            Service.FetchModels(answer =>
            {
                _busy = false;
                bool well = answer.Good && answer.Said.Under("catalogue").Text("state") == "fresh";
                (_kind, _told) = !answer.Good ? (Told.Kind.Wrong, answer.Message) : well ? (Told.Kind.Good, "The list is up to date.") :
                    (Told.Kind.Wrong, "OpenRouter's list couldn't be fetched." + (Service.Models.Count > 0 ? " This is the last one." : " Try it again later."));
                Again();
            });
        }

        bool Current(HostModel model) => model.Id == Now.Text("id") && (_role == "builder" || Now.Yes("chosen"));

        /// <summary>Those that are looked for, with the one that is chosen marked, or the same one as before if only the list is another.</summary>
        void Seek()
        {
            if (_sought && _all == Service.Models) return;
            string marked = _all != null && _sought ? Marked?.Id : null;
            _all = Service.Models;
            _sought = true;
            _words = _search.Text.ToLowerInvariant().Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            _shown.Clear();
            if (_all != null) foreach (HostModel each in _all) if (each.Has(_words)) _shown.Add(each);
            marked = marked ?? (_words.Length == 0 ? Now.Text("id") : null);
            _list.Set(_shown.Count, Mathf.Max(0, _shown.FindIndex(each => each.Id == marked)));
        }

        void Fill(int i, HostList.Row row)
        {
            HostModel model = _shown[i];
            bool can = model.For(_role);
            bool current = Current(model);
            row.Mark.text = can ? "" : "✗";
            row.Name.text = (current ? "✓ " : "") + Terminal.Plain(HostWords.Cut(model.Name, current ? Letters - 2 : Letters));
            row.Name.color = can ? HostLook.Text : HostLook.Dim;
            row.Side.text = HostWords.Reads(model.Context).PadLeft(6) + (!can ? "can't be used".PadLeft(18) :
                model.In == null || model.Out == null ? "price not known".PadLeft(18) : HostWords.Price(model.In).PadLeft(9) + HostWords.Price(model.Out).PadLeft(9));
            row.Side.color = can ? HostLook.Text : HostLook.Dim;
        }

        protected override float Lay(float y)
        {
            Seek();
            Dictionary<string, object> choices = Service.Choices, list = Service.Catalogue;
            bool up = choices != null && list != null;
            Waiting = !up;
            bool any = up && _all.Count > 0;
            y = _state.Put(any ? Told.Kind.Wrong : Told.Kind.Waiting, !up ? NotUp : any ? null : "There is no list of models here yet. Fetching it is free and takes no key.", Pad, y, Main);
            float top = y;
            _heads.gameObject.SetActive(any);
            _columns.gameObject.SetActive(any);
            _none.gameObject.SetActive(false);
            _name.gameObject.SetActive(false);
            _about.gameObject.SetActive(false);
            _compared.Put(_kind, null, 0f, 0f, 0f);
            float side = top;
            if (any)
            {
                Put(_search, Pad, y, false, Main);
                y += High + 9f;
                Say(_heads, "Prices are for a million tokens", Pad + 12f, y, 300f, 0f);
                HostLook.Move(_columns.rectTransform, Pad + Main - 246f, y, 220f, 22f);
                y += 27f;
                if (_shown.Count > 0) Put(_list, Pad, y);
                else Say(_none, "No model has all of these words in its name.", Pad + 12f, y + 12f, Main - 24f, 0f);
                y += Tall + 12f;
                First = _search;
                if (Marked != null) side = About(Marked, side);
            }
            // one that is gone isn't in the list, and is still what was chosen
            string wrong = up && (Marked == null || Marked.Id != Now.Text("id")) ? ChoicesSheet.Wrong(choices, "models." + _role) : null;
            side = _said.Put(_told != null ? _kind : Told.Kind.Setup, _told ?? (wrong != null ? HostWords.Cut(ChoicesSheet.Name(Now), 40) + ": " + wrong : null), any ? Aside : Pad, any ? side : y, any ? Wide : Main, 12f);
            if (!any) y = side;
            else if (_role != "builder" && Now.Yes("chosen"))
            {
                _as.Label.text = _role == ChoicesSheet.Notes ? "The usual one" : "As for building";
                Put(_as, Aside, side);
            }

            Put(_back, Pad, y);
            if (up) Put(_fetch, Pad + 176f, y, !any);
            string age = up ? HostWords.Age(list.Text("fetched"), list.Text("state")) : null;
            float wide = any ? Main - 408f : 600f, high = Say(_age, age, Pad + 408f, y, wide, 0f) - y;
            Say(_age, age, Pad + 408f, y + (High - high) * 0.5f, wide, 0f);
            return y + High;
        }

        float About(HostModel model, float y)
        {
            y = Say(_name, HostWords.Cut(model.Name, 66), Aside, y, Wide, 4f);
            var about = new List<string> { HostWords.Cut(model.Id, 80), HostWords.Prices(model.In, model.Out) };
            if (model.Above.Count > 0) about.Add("When it reads more than " + HostWords.Count(model.Above[0].Number("tokens") ?? 0.0) + " at once: " + HostWords.Price(model.Above[0].Number("in")) + " and " + HostWords.Price(model.Above[0].Number("out")) + ".");
            if (model.Context is double reads) about.Add("Reads up to " + HostWords.Count(reads) + " tokens at once.");
            if (model.ThinksFirst) about.Add("Thinks before it writes, so the first thing appears later.");
            if (model.Expires != null) about.Add("Offered until " + model.Expires.Split('T')[0] + ".");
            _about.gameObject.SetActive(true);
            _about.text = string.Join("\n", about.Select(Terminal.Plain));
            HostLook.Move(_about.rectTransform, Aside, y, Wide, 0f);
            float high = HostLook.Needs(_about);
            _about.rectTransform.sizeDelta = new Vector2(Wide, high);
            y += high + 12f;
            if (!model.For(_role)) return _compared.Put(Told.Kind.Wrong, model.WhyNot != null ? HostWords.WhyNot(model.WhyNot) : "This model can't do this part of the work.", Aside, y, Wide);
            if (Current(model)) return _compared.Put(Told.Kind.Good, "This one is chosen.", Aside, y, Wide);
            Dictionary<string, object> price = Now.Under("price");
            (Told.Kind kind, string words) = HostWords.Against(model.Worth, HostModel.WorthOf(price.Number("in"), price.Number("out")), HostWords.Cut(ChoicesSheet.Name(Now), 40));
            y = _compared.Put(kind, words, Aside, y, Wide);
            Put(_use, Aside, y);
            return y + High + 12f;
        }
    }

    /// <summary>What was spent, each kind of figure by itself, and a limit that somebody may set on it.</summary>
    public sealed class SpendingSheet : HostSheet
    {
        const float Often = 3f;

        readonly Notice _state, _limit, _said;
        readonly TextMeshProUGUI _since, _last;
        readonly TextMeshProUGUI[] _what = new TextMeshProUGUI[4], _much = new TextMeshProUGUI[4];
        readonly HostField _field;
        readonly HostButton _set, _none, _back;
        float _next;
        bool _busy;
        Told.Kind _kind;
        string _words;

        public SpendingSheet(HostScreens host) : base(host, HostPage.Spending, "Spending")
        {
            (string, string) from = ("Where these come from", "Most are what OpenRouter says that a request cost. Where it didn't say, it is worked out from its prices, and where a request broke off it is a guess. They are kept apart, and the bill is OpenRouter's."),
                limit = ("The limit", "It is ImagineVR's own, and counts what is shown here. A request that could go over it isn't sent, so it stops a little short. With it, no model is asked whose price isn't known."),
                sure = ("To be sure", "Only a limit that you set for the key at openrouter.ai holds for the key itself.");
            Beside(from, limit, sure);
            Beside(("While Claude builds", "Nothing is spent on OpenRouter. The limits of your own Claude plan apply, and ImagineVR doesn't know them."), from, limit, sure);
            _state = new Notice(At, "State", 17f);
            _since = Text("Since", 15.5f, HostLook.Text);
            for (int i = 0; i < _what.Length; i++)
            {
                _what[i] = Text("What", 15.5f, HostLook.Text);
                _much[i] = HostLook.Write(At, "Much", 0f, 0f, 0f, 0f, 15.5f, HostLook.Bright, "", TextAlignmentOptions.TopRight);
            }
            _last = Text("Last", 14.5f, HostLook.Dim);
            _limit = new Notice(At, "Limit");
            _field = Field("Limit in dollars", "in US dollars", false, Set);
            _field.Changed = () => { _words = null; Again(); };
            _set = Button("Set the limit", 214f, Set);
            _none = Button("No limit", 160f, () => Choose(null));
            _said = new Notice(At, "Said");
            _back = Button("Back", 160f, Host.Back);
        }

        public override void Opened()
        {
            base.Opened();
            _words = null;
            _field.Set("");
            _next = 0f;
            Service.ReadChoices();
        }

        protected override void Move(float now)
        {
            if (now < _next) return;
            _next = now + Often;
            Service.ReadSpending();
        }

        void Set()
        {
            if (!HostWords.Amount(_field.Text, out double amount)) { Say(Told.Kind.Wrong, "That is no amount. Write it in US dollars, like 2.50."); return; }
            if (amount <= 0.0) { Say(Told.Kind.Wrong, "A limit has to be more than nothing."); return; }
            Choose(amount);
        }

        void Say(Told.Kind kind, string words)
        {
            (_kind, _words) = (kind, words);
            Again();
        }

        void Choose(double? limit)
        {
            if (_busy) return;
            _busy = true;
            Service.Choose(new Dictionary<string, object> { ["ceiling"] = limit }, answer =>
            {
                _busy = false;
                if (answer.Good) _field.Set("");
                Service.ReadSpending();
                Say(answer.Good ? Told.Kind.Good : Told.Kind.Wrong, answer.Good ? Next : Refused(answer, "ceiling"));
            });
        }

        protected override float Lay(float y)
        {
            Dictionary<string, object> spent = Service.Spent, all = spent.Under("session"), last = spent.Under("last_turn"), way = spent.Under("under_way");
            bool up = spent != null && Service.Choices != null;
            Waiting = !up;
            ShowBeside(Service.ByClaude ? 1 : 0);
            float below = _state.Put(Told.Kind.Waiting, !up ? NotUp : Service.ByClaude ? "Claude builds now, and spends nothing here." : null, up ? Pad + 170f : Pad, up ? 34f : y, up ? Main - 170f : Main);
            if (!up) y = below;
            y = Say(_since, up ? (Service.Starts > 1 ? "Since the service was last started" : "Since ImagineVR was opened") + ", for " + Requests(all.Number("requests")) + ":" : null, Pad, y, Main, 8f);
            double more = spent.Number("unresolved_at_most") ?? 0.0, unpriced = all.Number("unpriced") ?? 0.0;
            var rows = new[]
            {
                ("Confirmed by OpenRouter", HostWords.Dollars(all.Number("confirmed") ?? 0.0)),
                ("Worked out from its prices", HostWords.Dollars(all.Number("calculated") ?? 0.0)),
                (more > 0.0 ? "Guessed, and up to " + HostWords.Dollars(more) + " more" : "Guessed", HostWords.Dollars(all.Number("estimated") ?? 0.0)),
                ("Nobody knows the price", Requests(unpriced))
            };
            for (int i = 0; i < rows.Length; i++)
            {
                Say(_much[i], up ? rows[i].Item2 : null, Pad + Main - 220f, y, 220f, 0f);
                y = Say(_what[i], up ? rows[i].Item1 : null, Pad + 26f, y, Main - 246f, 4f);
            }
            string line = last == null ? "Nothing has been asked for yet." : "The last thing you asked for: " + Kinds(last) + ".";
            if ((way.Number("requests") ?? 0.0) > 0.0) line += " " + Requests(way.Number("requests")) + " under way, for " + HostWords.Dollars(way.Number("at_most") ?? 0.0) + " at most" + ((way.Number("unpriced") ?? 0.0) > 0.0 ? ", and some without a known price." : ".");
            if ((spent.Under("notes").Number("requests") ?? 0.0) > 0.0) line += " For the notes of sessions: " + Kinds(spent.Under("notes")) + ", which is counted above.";
            y = Say(_last, up ? line : null, Pad, y + 4f, Main, 10f);

            double? limit = up ? spent.Number("ceiling") : null, left = spent.Number("left");
            bool near = limit != null && left <= limit * 0.2;
            y = _limit.Put(limit == null ? Told.Kind.Absent : near ? Told.Kind.Setup : Told.Kind.Waiting, !up ? null : limit == null ? "There is no limit." :
                left <= 0.0 ? "The limit of " + HostWords.Dollars(limit.Value) + " is reached. Raise it to go on building." :
                near ? "Only " + HostWords.Dollars(left ?? 0.0) + " is left of the limit of " + HostWords.Dollars(limit.Value) + ". What could go over it isn't built." :
                "The limit is " + HostWords.Dollars(limit.Value) + ", and " + HostWords.Dollars(left ?? 0.0) + " of it is left.", Pad, y, Main, 10f);
            if (up)
            {
                Put(_field, Pad, y, false, limit == null ? Main - 230f : Main - 406f);
                Put(_set, Pad + Main - (limit == null ? 214f : 390f), y);
                if (limit != null) Put(_none, Pad + Main - 160f, y);
                y += High + 14f;
            }
            y = _said.Put(_kind, up ? _words ?? ChoicesSheet.Wrong(Service.Choices, "ceiling") : null, Pad, y, Main, 10f);
            Put(_back, Pad, y);
            return y + High;
        }

        static string Requests(double? number) => HostWords.Count(number ?? 0.0) + (number == 1.0 ? " request" : " requests");

        /// <summary>Every kind that there was any of, each with what it is.</summary>
        static string Kinds(Dictionary<string, object> money)
        {
            var kinds = new List<string>();
            foreach (var (name, word) in new[] { ("confirmed", "confirmed"), ("calculated", "worked out"), ("estimated", "guessed") })
                if (money.Number(name) is double cost && cost > 0.0) kinds.Add(HostWords.Dollars(cost) + " " + word);
            if (money.Number("unpriced") is double unknown && unknown > 0.0) kinds.Add(Requests(unknown) + " without a known price");
            return kinds.Count > 0 ? string.Join(", ", kinds) : "nothing";
        }
    }
}
