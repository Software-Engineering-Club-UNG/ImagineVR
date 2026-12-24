using System;
using System.Collections.Generic;
using System.Globalization;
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
        protected const float Pad = 32f, Top = 84f, Width = HostApp.Width - 2f * HostScreens.Left, Main = 640f, High = 48f;
        const float BesideAt = 712f, BesideWide = 392f, Small = 14.5f;

        protected readonly HostScreens Host;
        protected readonly Transform At;
        readonly Box _box;
        readonly List<HostButton> _made = new List<HostButton>();
        readonly List<TextMeshProUGUI> _beside = new List<TextMeshProUGUI>();
        float _besideTo;
        int _news = -1;
        bool _again = true;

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

        /// <summary>What is known beside what is to be done: a word and what it means, one under the other.</summary>
        protected void Beside(params (string Word, string Means)[] all)
        {
            float y = 28f;
            HostLook.Block(At, "Between", BesideAt - 26f, 28f, 1f, 10f, HostLook.Edge, 0f);
            foreach ((string word, string means) in all)
            {
                HostLook.Write(At, "Word", BesideAt, y, BesideWide, 22f, Small, HostLook.Bright, word);
                TextMeshProUGUI text = HostLook.Write(At, "Means", BesideAt, y + 22f, BesideWide, 0f, Small, HostLook.Dim, means);
                float high = HostLook.Needs(text);
                text.rectTransform.sizeDelta = new Vector2(BesideWide, high);
                _beside.Add(text);
                y += 22f + high + 16f;
            }
            _besideTo = y;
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

        /// <summary>It has to be laid out anew.</summary>
        protected void Again() { _again = true; }

        /// <summary>Somebody has come to it, or left it.</summary>
        public virtual void Opened() { Again(); }
        public virtual void Closed() { }

        /// <summary>What moves on it, each frame.</summary>
        protected virtual void Move(float now) { }
        /// <summary>Places everything from `y` on, and answers where that ends.</summary>
        protected abstract float Lay(float y);

        /// <summary>Each frame that it is shown. True when it was laid out anew.</summary>
        public bool Look(float now)
        {
            Move(now);
            if (!_again && Service.News == _news) return false;
            _again = false;
            _news = Service.News;
            Order.Clear();
            First = null;
            float y = Mathf.Max(Lay(Top), _besideTo);
            foreach (HostButton each in _made) if (!Order.Contains(each)) each.gameObject.SetActive(false);
            if (First == null) First = Order[0];
            _box.rectTransform.sizeDelta = new Vector2(Width, y + Pad);
            Transform between = At.Find("Between");
            if (between != null) ((RectTransform)between).sizeDelta = new Vector2(1f, y + Pad - 56f);
            return true;
        }
    }

    /// <summary>Numbers as the host's screens have them.</summary>
    public static class HostWords
    {
        static readonly CultureInfo Plain = CultureInfo.InvariantCulture;

        /// <summary>To the cent where there are cents, and as exactly as it takes where there are none.</summary>
        public static string Dollars(double amount)
        {
            if (amount == 0.0) return "$0.00";
            if (amount < 0.00005) return "under $0.0001";
            return "$" + amount.ToString(amount >= 1.0 ? "#,0.00" : amount >= 0.01 ? "0.00##" : "0.0000", Plain);
        }

        /// <summary>A price for a million tokens. What isn't known isn't free.</summary>
        public static string Price(double? amount) => amount == null ? "not known" : amount == 0.0 ? "free" : Dollars(amount.Value);

        public static string Megabytes(double bytes) => Math.Ceiling(bytes / 1e6).ToString("#,0", Plain) + " MB";
        public static string Count(double number) => number.ToString("#,0", Plain);
        public static string Of(double done, double all) => Math.Floor(done / 1e6).ToString("#,0", Plain) + " of " + Megabytes(all);
    }
}
