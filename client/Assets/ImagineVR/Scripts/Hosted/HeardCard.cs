using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What was heard, before anything is built of it (#185), with the three things that can be done about it. It hangs on the terminal and so goes where that goes:
    /// over its lower lines, and above the strip while it is tucked away. A hand points at a choice and pulls the trigger, and all but the first have a button as well.
    /// It stays until something is chosen or it is taken away, and moves and sounds by itself never.
    /// It knows nothing of where the words come from or go to.
    /// </summary>
    public sealed class HeardCard
    {
        /// <summary>None: past it. Card: on it, and at none of the three.</summary>
        public enum Choice { None, Card, Build, Again, Never }

        const float Width = 900f, Pad = 40f, Gap = 16f, High = 96f;
        const float Metres = 0.0012f;       // for each of these
        /// <summary>Its lower edge, in the terminal's space: just above the line that says how it stands.</summary>
        const float Bottom = -0.435f, Before = 0.05f;
        /// <summary>The words are as large as they can be in that much room. Only the longest that a wish may have make the card higher.</summary>
        const float Most = 232f, Longest = 340f;
        static readonly float[] Sizes = { 46f, 38f, 31f, 25f, 20f };
        /// <summary>There are words behind it, and none of them may be read through it.</summary>
        static readonly Color Back = HostLook.Of("#0B0D12", 1f), Raised = HostLook.Of("#1C212B", 1f), Lit = HostLook.Of("#8A4420", 1f);
        /// <summary>So many of them fit on the first of the three, which says whom it tells if that is a character.</summary>
        const int Letters = 19;
        /// <summary>So long it is only looked at: what was pressed as it came was meant for something else.</summary>
        const float Settles = 0.4f;

        sealed class Way
        {
            public Choice Is;
            public Rect At;
            public Box Box;
            public TextMeshProUGUI Name, How;
        }

        readonly GameObject _all;
        readonly Box _back;
        readonly TextMeshProUGUI _title, _words;
        readonly List<Way> _ways = new List<Way>();
        readonly Choice[] _pointed = new Choice[2];
        float _since, _high;

        /// <summary>The one that is on show, or null.</summary>
        public HostedDraft Shown { get; private set; }
        /// <summary>It has been there long enough for what is pressed to be meant for it.</summary>
        public bool Listens => Shown != null && Time.unscaledTime - _since >= Settles;

        public HeardCard(Transform terminal)
        {
            _all = new GameObject("What was heard", typeof(RectTransform), typeof(Canvas)) { layer = HostLook.Layer };
            var all = (RectTransform)_all.transform;
            all.SetParent(terminal, false);
            all.localScale = Vector3.one * Metres;
            all.pivot = new Vector2(0.5f, 0f);
            all.localPosition = new Vector3(0f, Bottom, -Before);
            var canvas = _all.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 1;        // the terminal is behind it
            _back = HostLook.Block(all, "Back", 0f, 0f, Width, 10f, Back);
            _title = HostLook.Write(all, "Title", Pad, 26f, Width - 2f * Pad, 34f, 25f, HostLook.Dim);
            _words = HostLook.Write(all, "Words", Pad, 66f, Width - 2f * Pad, 60f, Sizes[0], HostLook.Bright);
            _words.richText = false;
            Add(Choice.Build, "Build it", 320f, 36f);       // what they want nine times in ten
            Add(Choice.Again, "Say it again", 234f, 28f);
            Add(Choice.Never, "Never mind", 234f, 28f);
            _all.SetActive(false);
        }

        void Add(Choice choice, string name, float wide, float size)
        {
            float x = _ways.Count > 0 ? _ways[_ways.Count - 1].At.xMax + Gap : Pad;
            var way = new Way { Is = choice, At = new Rect(x, 0f, wide, High) };
            way.Box = HostLook.Block(_all.transform, name, way.At.x, 0f, wide, High, Raised, 10f);
            way.Name = HostLook.Write(way.Box.transform, "Name", 0f, 10f, wide, 48f, size, HostLook.Bright, name, TextAlignmentOptions.Center);
            way.How = HostLook.Write(way.Box.transform, "How", 0f, 60f, wide, 28f, 20f, HostLook.Dim, "", TextAlignmentOptions.Top);
            _ways.Add(way);
        }

        /// <summary>That one is before them, or with null nothing is.</summary>
        public void Show(HostedDraft draft, bool xr)
        {
            if (draft == Shown) return;
            Shown = draft;
            _all.SetActive(draft != null);
            _pointed[0] = _pointed[1] = Choice.None;
            if (draft == null) return;
            _since = Time.unscaledTime;
            _title.text = draft.Unsure ? draft.Message : "I heard";
            _title.color = draft.Unsure ? HostLook.Yellow : HostLook.Dim;
            _words.text = draft.Text;
            string build = draft.To == null ? "Build it" : "Tell " + TurnClient.NameOf(draft.To);
            if (build.Length > Letters) build = "Tell them";
            _ways[0].Name.text = build;
            _ways[0].Name.fontSize = build.Length > 13 ? 26f : 36f;
            float needs = 0f;
            foreach (float size in Sizes)
            {
                _words.fontSize = size;
                if ((needs = HostLook.Needs(_words)) <= Most) break;
            }
            needs = Mathf.Min(needs, Longest);
            HostLook.Move(_words.rectTransform, Pad, 66f, Width - 2f * Pad, needs + 2f);
            float top = 66f + needs + 22f;
            _high = top + High + 28f;
            foreach (Way way in _ways)
            {
                way.At.y = top;
                HostLook.Move(way.Box.rectTransform, way.At.x, top, way.At.width, High);
                way.How.text = way.Is switch
                {
                    Choice.Build => xr ? "point, trigger" : "look, click",
                    Choice.Again => "or hold " + Controls.Talk.Name(xr),
                    _ => "or " + Controls.Alt.Name(xr)
                };
            }
            ((RectTransform)_all.transform).sizeDelta = new Vector2(Width, _high);
            HostLook.Move(_back.rectTransform, 0f, 0f, Width, _high);
            _back.Set(Back, HostLook.Edge, 2f, 24f);
            Paint();
        }

        /// <summary>What is pointed at along there. Null: nobody knows where to.</summary>
        public Choice At(Ray? hand)
        {
            if (Shown == null || hand is not Ray along) return Choice.None;
            Transform all = _all.transform;
            if (Vector3.Dot(along.direction, all.forward) < 0.05f || !new Plane(all.forward, all.position).Raycast(along, out float far) || far > 6f) return Choice.None;
            Vector3 at = all.InverseTransformPoint(along.GetPoint(far));
            var place = new Vector2(at.x + Width / 2f, _high - at.y);
            foreach (Way way in _ways) if (way.At.Contains(place)) return way.Is;
            return new Rect(0f, 0f, Width, _high).Contains(place) ? Choice.Card : Choice.None;
        }

        /// <summary>That hand points there. True as it comes to a choice, which then lights up.</summary>
        public bool Points(bool right, Ray? along)
        {
            Choice now = At(along), before = _pointed[right ? 1 : 0];
            if (now == before) return false;
            _pointed[right ? 1 : 0] = now;
            Paint();
            return now > Choice.Card;
        }

        void Paint()
        {
            foreach (Way way in _ways)
            {
                bool lit = _pointed[0] == way.Is || _pointed[1] == way.Is;
                way.Box.Set(lit ? Lit : Raised, lit || way.Is == Choice.Build ? HostLook.Accent : HostLook.Edge, lit ? 4f : 2f, 10f);
                way.How.color = lit ? HostLook.Bright : HostLook.Dim;
            }
        }
    }
}
