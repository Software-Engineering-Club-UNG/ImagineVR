using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ImagineVR
{
    /// <summary>
    /// A list as long as it needs to be, of which there are only as many rows as can be seen: those that go out at one end are written anew and
    /// come in at the other. For the keyboard it is one thing: the arrows go through it and out at its ends, Tab goes past it, and Enter takes the row that is marked.
    /// </summary>
    public sealed class HostList : HostButton, IScrollHandler
    {
        public const float High = 44f;
        /// <summary>How far it goes for what the system calls one step of a wheel, which is six of Unity's. A trackpad sends parts of one.</summary>
        const float Step = High * 1.5f / 6f;

        public sealed class Row
        {
            public RectTransform At;
            public Box Back;
            public TextMeshProUGUI Mark, Name, Side;
            public int Shows = -1;
        }

        readonly List<Row> _rows = new List<Row>();
        RectTransform _view;
        Box _bar;
        float _scroll, _to, _tall;
        bool _again;

        /// <summary>How many there are, and which of them is marked.</summary>
        public int Count { get; private set; }
        public int At { get; private set; }
        /// <summary>How many rows were made for it.</summary>
        public int Made => _rows.Count;
        /// <summary>Writes one of them into a row.</summary>
        public Action<int, Row> Fill;
        /// <summary>Another is marked.</summary>
        public Action Moved;

        /// <param name="side">How much of a row is for what stands at its right.</param>
        public static HostList Make(Transform parent, string name, float x, float y, float width, float height, float size, Action chosen, float side = 216f)
        {
            HostList list = Make<HostList>(parent, name, x, y, width, height, size, chosen, false, false);
            list.Label.gameObject.SetActive(false);
            list.Unmarked();
            list._tall = height;
            list._view = HostLook.Place(list.transform, "View", 2f, 2f, width - 4f, height - 4f);
            list._view.gameObject.AddComponent<RectMask2D>();
            for (int i = 0; i < Mathf.CeilToInt(height / High) + 1; i++)
            {
                var row = new Row { At = HostLook.Place(list._view, "Row", 0f, 0f, width - 4f, High) };
                row.Back = HostLook.Block(row.At, "Back", 4f, 2f, width - 22f, High - 4f, Color.clear, 5f);
                float top = (High - size * 1.32f) * 0.5f;
                row.Mark = HostLook.Write(row.At, "Mark", 12f, top, 24f, size * 1.32f, size, HostLook.Accent);
                row.Name = HostLook.Write(row.At, "Name", 36f, top, width - 36f - side - 30f, size * 1.32f, size, HostLook.Text);
                row.Name.textWrappingMode = TextWrappingModes.NoWrap;
                row.Side = HostLook.Write(row.At, "Side", width - side - 26f, top, side, size * 1.32f, size, HostLook.Text, "", TextAlignmentOptions.TopRight);
                row.Side.textWrappingMode = TextWrappingModes.NoWrap;
                list._rows.Add(row);
            }
            list._bar = HostLook.Block(list.transform, "Bar", width - 10f, 4f, 4f, 0f, HostLook.Dim, 2f);
            return list;
        }

        /// <summary>Another height, up to the one that it was made with.</summary>
        public void Tall(float height)
        {
            if (height == _tall) return;
            _tall = height;
            var at = (RectTransform)transform;
            at.sizeDelta = new Vector2(at.sizeDelta.x, height);
            _view.sizeDelta = new Vector2(_view.sizeDelta.x, height - 4f);
            _again = true;
            See();
        }

        float End => Mathf.Max(0f, Count * High - (_tall - 4f));

        /// <summary>Another list, or the same one with something else in it, with that one marked and to be seen.</summary>
        public void Set(int count, int at)
        {
            Count = count;
            At = Mathf.Clamp(at, 0, Mathf.Max(0, count - 1));
            _again = true;
            See();
            _scroll = _to;
            Draw();
        }

        /// <summary>Scrolls so far that the marked one is all there.</summary>
        void See() { _to = Mathf.Clamp(_to, Mathf.Max(0f, (At + 1) * High - (_tall - 4f)), At * High); }

        void Mark(int at)
        {
            at = Mathf.Clamp(at, 0, Mathf.Max(0, Count - 1));
            if (at == At) return;
            At = at;
            _again = true;
            See();
            Moved?.Invoke();
        }

        public override void OnMove(AxisEventData e)
        {
            int to = At + (e.moveDir == MoveDirection.Down ? 1 : e.moveDir == MoveDirection.Up ? -1 : 0);
            if (to != At && to >= 0 && to < Count) Mark(to);
            else base.OnMove(e);
        }

        public override void Keys(string typed, Keyboard keys, float now)
        {
            int page = Mathf.Max(1, (int)(_tall / High) - 1);
            if (keys.pageDownKey.wasPressedThisFrame) Mark(At + page);
            else if (keys.pageUpKey.wasPressedThisFrame) Mark(At - page);
            else if (keys.homeKey.wasPressedThisFrame) Mark(0);
            else if (keys.endKey.wasPressedThisFrame) Mark(Count - 1);
        }

        /// <summary>A click marks the row that is under it.</summary>
        public override void OnPointerClick(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || !RectTransformUtility.ScreenPointToLocalPointInRectangle(_view, e.position, e.pressEventCamera, out Vector2 at)) return;
            int row = Mathf.FloorToInt((_scroll - at.y) / High);
            if (row >= 0 && row < Count) Mark(row);
        }

        public void OnScroll(PointerEventData e) { _to = Mathf.Clamp(_to - e.scrollDelta.y * Step, 0f, End); }

        /// <summary>Each frame: it glides to where it is going, unless nothing is to move by itself.</summary>
        public void Glide(float seconds, bool still)
        {
            _to = Mathf.Clamp(_to, 0f, End);
            float before = _scroll;
            _scroll = still || Mathf.Abs(_to - _scroll) < 0.5f ? _to : Mathf.Lerp(_scroll, _to, 1f - Mathf.Exp(-22f * seconds));
            if (_scroll != before || _again) Draw();
        }

        void Draw()
        {
            int first = (int)(_scroll / High);
            for (int i = first; i < first + _rows.Count; i++)
            {
                Row row = _rows[i % _rows.Count];
                bool there = i < Count;
                if (row.At.gameObject.activeSelf != there) row.At.gameObject.SetActive(there);
                if (!there) { row.Shows = -1; continue; }
                row.At.anchoredPosition = new Vector2(0f, _scroll - i * High);
                if (row.Shows == i && !_again) continue;
                row.Shows = i;
                Fill(i, row);
                if (i == At) row.Mark.text = ">";
                row.Back.Set(i == At ? HostLook.Raised : Color.clear, i == At ? HostLook.Edge : Color.clear, 1.25f, 5f);
            }
            _again = false;
            float all = Count * High, seen = _tall - 8f;
            _bar.enabled = End > 0f;
            float bar = Mathf.Max(24f, seen * seen / Mathf.Max(all, 1f));
            if (End > 0f) HostLook.Move(_bar.rectTransform, _bar.rectTransform.anchoredPosition.x, 4f + (seen - bar) * (_scroll / End), 4f, bar);
        }

        protected override void Dress(SelectionState state)
        {
            base.Dress(state == SelectionState.Highlighted || state == SelectionState.Pressed && !Marked ? SelectionState.Normal : state);
        }
    }
}
