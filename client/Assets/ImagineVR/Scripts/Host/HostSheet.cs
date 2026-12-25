using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A page that goes by what the service says: what there is to do on the left, and beside it what there is to know. It is laid out
    /// anew whenever something is news, from top to bottom, and whatever isn't placed then isn't there.
    /// </summary>
    public abstract class HostSheet
    {
        /// <summary>Said where nothing can be shown yet, and after something was chosen: when it counts.</summary>
        protected const string NotUp = "The service has to run first. The home screen says how it is.", Next = "It applies to the next thing you ask for.";
        protected const float Pad = 32f, Top = 84f, Width = HostApp.Width - 2f * HostScreens.Left, Main = 640f, High = 48f;
        const float Soon = 1f, BesideAt = 712f, BesideWide = 392f, Small = 14.5f;

        protected readonly HostScreens Host;
        protected readonly Transform At;
        readonly Box _box;
        readonly List<HostButton> _made = new List<HostButton>();
        readonly List<(RectTransform At, float To)> _sides = new List<(RectTransform, float)>();
        RectTransform _beside;
        float _besideTo;
        int _news = -1;
        bool _again = true, _waited;
        float _opened, _was;

        /// <summary>It lacks what it is about, which may only be on its way: said by Lay.</summary>
        protected bool Waiting;
        /// <summary>That came just now, so soon after somebody opened it that they haven't had time to do anything: they begin where the page does.</summary>
        public bool Arrived { get; private set; }

        /// <summary>What the keyboard goes through, in that order.</summary>
        public readonly List<HostButton> Order = new List<HostButton>();
        /// <summary>Where it begins, and where it goes when what it was at has gone.</summary>
        public HostButton First { get; protected set; }

        protected HostService Service => Host.Service;

        protected HostSheet(HostScreens host, HostPage page, string title)
        {
            Host = host;
            At = host.Sheet(page, title, Width, out _box);
        }

        /// <summary>What is known beside what is to be done: a word and what it means, one under the other. A page may have more than one of these, and shows the first (`ShowBeside`).</summary>
        protected void Beside(params (string Word, string Means)[] all)
        {
            float y = 28f;
            RectTransform side = HostLook.Place(At, "Aside", 0f, 0f, Width, 0f);
            HostLook.Block(side, "Between", BesideAt - 26f, 28f, 1f, 10f, HostLook.Edge, 0f);
            foreach ((string word, string means) in all)
            {
                HostLook.Write(side, "Word", BesideAt, y, BesideWide, 22f, Small, HostLook.Bright, word);
                TextMeshProUGUI text = HostLook.Write(side, "Means", BesideAt, y + 22f, BesideWide, 0f, Small, HostLook.Dim, means);
                float high = HostLook.Needs(text);
                text.rectTransform.sizeDelta = new Vector2(BesideWide, high);
                y += 22f + high + 16f;
            }
            _sides.Add((side, y));
            side.gameObject.SetActive(_sides.Count == 1);
            if (_sides.Count == 1) (_beside, _besideTo) = _sides[0];
        }

        protected void ShowBeside(int which)
        {
            for (int i = 0; i < _sides.Count; i++) _sides[i].At.gameObject.SetActive(i == which);
            (_beside, _besideTo) = _sides[which];
        }

        protected void ShowBeside(bool visible)
        {
            if (_beside != null) _beside.gameObject.SetActive(visible);
        }

        protected HostButton Button(string label, float width, Action pressed, float high = High)
        {
            HostButton button = HostButton.Make(At, label, 0f, 0f, width, high, 17f, () => { pressed(); Again(); });
            _made.Add(button);
            return button;
        }

        protected HostField Field(string name, string hint, bool masked, Action entered)
        {
            HostField field = HostField.Make(At, name, 0f, 0f, 100f, High, 17f, hint, masked, () => { entered(); Again(); });
            _made.Add(field);
            return field;
        }

        protected T Made<T>(T button) where T : HostButton { _made.Add(button); return button; }

        protected TextMeshProUGUI Text(string name, float size, Color color) => HostLook.Write(At, name, 0f, 0f, 0f, 0f, size, color);

        /// <summary>Puts a button there, at the end of the order. `leads`: it is the one thing to do here now.</summary>
        protected void Put(HostButton button, float x, float y, bool leads = false, float width = 0f)
        {
            var at = (RectTransform)button.transform;
            if (width > 0f && width != at.sizeDelta.x) button.Widen(width);
            HostLook.Move(at, x, y, at.sizeDelta.x, at.sizeDelta.y);
            button.gameObject.SetActive(true);
            button.Leads = leads;
            Order.Add(button);
            if (leads) First = button;
        }

        /// <summary>Says multi-line text while neutralizing TMP rich-text tags without flattening newlines.</summary>
        protected static string PlainLines(string text) =>
            string.IsNullOrEmpty(text) ? "" : text.Replace('<', '[').Replace('>', ']').Replace("\r", "");

        /// <summary>Says multi-line text there, preserving explicit line breaks, and answers where the next thing may begin.</summary>
        protected static float SayLines(TextMeshProUGUI text, string words, float x, float y, float width, float gap)
        {
            bool there = !string.IsNullOrEmpty(words);
            text.gameObject.SetActive(there);
            if (!there) return y;
            text.text = PlainLines(words);
            HostLook.Move(text.rectTransform, x, y, width, 0f);
            float high = HostLook.Needs(text);
            text.rectTransform.sizeDelta = new Vector2(width, high);
            return y + high + gap;
        }

        /// <summary>Says it there, and answers where the next thing may begin.</summary>
        protected static float Say(TextMeshProUGUI text, string words, float x, float y, float width, float gap)
        {
            bool there = !string.IsNullOrEmpty(words);
            text.gameObject.SetActive(there);
            if (!there) return y;
            text.text = Terminal.Plain(words);
            HostLook.Move(text.rectTransform, x, y, width, 0f);
            float high = HostLook.Needs(text);
            text.rectTransform.sizeDelta = new Vector2(width, high);
            return y + high + gap;
        }

        /// <summary>Why nothing was changed, as the service says it of that field.</summary>
        internal static string Refused(ServiceAnswer answer, string field)
        {
            Dictionary<string, object> why = answer.Said.Each("problems").FirstOrDefault(each => each.Text("field") == field) ?? answer.Said.Each("problems").FirstOrDefault();
            if (why.Text("code") == "changed_since") return "Something was changed elsewhere meanwhile. This is how it is now: choose again if you still want to.";
            return why.Text("message") ?? answer.Message;
        }

        /// <summary>It has to be laid out anew.</summary>
        protected void Again() { _again = true; }

        /// <summary>Somebody has come to it, or left it.</summary>
        public virtual void Opened()
        {
            Again();
            _opened = Host.Now;
            _waited = false;
        }
        public virtual void Closed() { }

        /// <summary>What moves on it, each frame.</summary>
        protected virtual void Move(float now) { }
        /// <summary>Places everything from `y` on, and answers where that ends.</summary>
        protected abstract float Lay(float y);

        /// <summary>Each frame that it is shown. True when it was laid out anew.</summary>
        public bool Look(float now)
        {
            foreach (HostButton each in _made) if (each is HostList list && list.isActiveAndEnabled) list.Glide(Mathf.Clamp(now - _was, 0f, 0.1f), Host.Still);
            _was = now;
            Move(now);
            if (!_again && Service.News == _news) return false;
            _again = Waiting = false;
            _news = Service.News;
            Order.Clear();
            First = null;
            float y = Mathf.Max(Lay(Top), _besideTo);
            foreach (HostButton each in _made) if (!Order.Contains(each)) each.gameObject.SetActive(false);
            if (First == null) First = Order[0];
            Arrived = _waited && !Waiting && now - _opened < Soon;
            _waited = Waiting;
            _box.rectTransform.sizeDelta = new Vector2(Width, y + Pad);
            Transform between = _beside != null ? _beside.Find("Between") : null;
            if (between != null) ((RectTransform)between).sizeDelta = new Vector2(1f, y + Pad - 56f);
            return true;
        }
    }

    /// <summary>Numbers as the host's screens have them.</summary>
    public static class HostWords
    {
        static readonly CultureInfo Plain = CultureInfo.InvariantCulture;

        /// <summary>What day it is. (A test, and a picture, have another.)</summary>
        public static Func<DateTimeOffset> Today = () => DateTimeOffset.UtcNow;

        /// <summary>To the cent where there are cents, and as exactly as it takes where there are none.</summary>
        public static string Dollars(double amount)
        {
            if (amount == 0.0) return "$0.00";
            if (amount < 0.00005) return "under $0.0001";
            return "$" + amount.ToString(amount >= 1.0 ? "#,0.00" : amount >= 0.01 ? "0.00##" : "0.0000", Plain);
        }

        /// <summary>A price for a million tokens. What isn't known isn't free.</summary>
        public static string Price(double? amount) => amount == null ? "not known" : amount == 0.0 ? "free" : Dollars(amount.Value);

        public static string Prices(Dictionary<string, object> price) => Prices(price.Number("in"), price.Number("out"));
        public static string Prices(double? reads, double? writes) => reads == null || writes == null ? "What it costs isn't known." : reads == 0.0 && writes == 0.0 ? "It is free." :
            Price(reads) + " to read and " + Price(writes) + " to write a million tokens.";

        /// <summary>Whether it is dearer than the one that is in use, which is said before anybody chooses it. (HostModel.Worth)</summary>
        public static (Told.Kind, string) Against(double? worth, double? now, string name)
        {
            if (worth == null) return (Told.Kind.Setup, "What it costs isn't known, so it may cost more than " + name + ".");
            if (now == null) return (Told.Kind.Setup, "Whether it is dearer than " + name + " isn't known.");
            if (now <= 0.0) return worth > 0.0 ? (Told.Kind.Setup, "Dearer: " + name + " is free.") : (Told.Kind.Waiting, "It is free, as " + name + " is.");
            double times = worth.Value / now.Value;
            if (times > 1.02) return (Told.Kind.Setup, "Dearer than " + name + ", about " + (times >= 1.95 ? Count(Math.Round(times)) + " times as much" : Count(Math.Round((times - 1.0) * 100.0)) + "% more") + " for the same world.");
            return (Told.Kind.Waiting, times < 0.98 ? "Costs less than " + name + "." : "Costs about the same as " + name + ".");
        }

        /// <summary>Why a model can be used for nothing here: the list has only a word for it (docs/desktop-service.md).</summary>
        public static string WhyNot(string code)
        {
            switch (code)
            {
                case "not_offered": case "expired": return "It can't be used: OpenRouter doesn't offer it any more.";
                case "batch_only": return "It can't be used: it only answers in batches, hours later.";
                case "not_text": return "It can't be used: it doesn't take or write text alone.";
                case "reads_too_little": return "It can't be used: it can't read as much as ImagineVR has to tell it.";
                case "writes_too_little": return "It can't be used: it can't write enough in one go.";
                default: return "It can't be used the way ImagineVR has to.";
            }
        }

        public static string Cut(string text, int letters) => text.Length <= letters ? text : text.Substring(0, letters - 1) + "…";

        /// <summary>How many tokens it reads at once, short.</summary>
        public static string Reads(double? tokens) => tokens == null ? "?" : tokens >= 1e6 ? (tokens.Value / 1e6).ToString("0.##", Plain) + "M" : Math.Floor(tokens.Value / 1e3).ToString("0", Plain) + "K";

        /// <summary>How old the list is.</summary>
        public static string Age(string fetched, string state)
        {
            if (!DateTimeOffset.TryParse(fetched, Plain, DateTimeStyles.AssumeUniversal, out DateTimeOffset then)) return null;
            double hours = Math.Max(0.0, (Today() - then).TotalHours);
            string ago = hours < 1.0 ? "less than an hour" : hours < 2.0 ? "an hour" : hours < 48.0 ? Count(Math.Floor(hours)) + " hours" : Count(Math.Floor(hours / 24.0)) + " days";
            return "Fetched " + ago + " ago." + (state == "stale" ? " It may be out of date." : "");
        }

        /// <summary>An amount as people write it. With "1,000" nobody can tell which they mean, so that is none.</summary>
        public static bool Amount(string text, out double amount)
        {
            amount = 0.0;
            string bare = text.Trim().TrimStart('$').Trim();
            return Regex.IsMatch(bare, @"^(\d{1,8}(\.\d{1,6})?|\.\d{1,6}|\d{1,8},\d{1,2})$") && double.TryParse(bare.Replace(',', '.'), NumberStyles.AllowDecimalPoint, Plain, out amount);
        }

        /// <summary>The clock of this place. (A test, and a picture, have another.)</summary>
        public static Func<DateTimeOffset, DateTimeOffset> Here = at => at.ToLocalTime();

        /// <summary>When a session was, as somebody remembers it.</summary>
        public static string When(double? utcMs) => utcMs == null ? "Some time" : Here(DateTimeOffset.FromUnixTimeMilliseconds((long)utcMs.Value)).ToString("d MMM, HH:mm", Plain);
        /// <summary>The name of a model without who makes it, where there is only its id.</summary>
        public static string Tail(string id) => (id ?? "").Split('/').Last();
        /// <summary>How long it was, to the minute.</summary>
        public static string Lasted(double? ms) => ms == null ? "—" : ms < 60000.0 ? Math.Round(ms.Value / 1000.0).ToString("0", Plain) + " s" : Math.Round(ms.Value / 60000.0).ToString("0", Plain) + " min";
        /// <summary>How far into it something was: minutes and seconds.</summary>
        public static string Into(double ms) => Math.Floor(ms / 60000.0).ToString("0", Plain) + ":" + (Math.Floor(ms / 1000.0) % 60.0).ToString("00", Plain);

        public static string Megabytes(double bytes) => Math.Ceiling(bytes / 1e6).ToString("#,0", Plain) + " MB";
        public static string Count(double number) => number.ToString("#,0", Plain);
        public static string Of(double done, double all) => Math.Floor(done / 1e6).ToString("#,0", Plain) + " of " + Megabytes(all);
    }
}
