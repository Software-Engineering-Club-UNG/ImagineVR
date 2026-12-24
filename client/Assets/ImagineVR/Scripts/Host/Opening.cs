using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The first thing to be seen: a prompt in the dark, a line that types itself, and the wood that it asks for growing round the name
    /// of the app. What was typed is then the button that hosts. It is a picture for every moment of three seconds (`At`),
    /// so nothing can hold it up, and it asks for nothing: no sound, no network, no world.
    /// </summary>
    public sealed class Opening
    {
        /// <summary>Home is there by then, whatever else is going on.</summary>
        public const float Longest = 3f;
        /// <summary>How long the still one is there, which has nothing to wait for.</summary>
        public const float LongestStill = 2f;
        public const string Line = "Imagine a forest at sunrise.";

        const float Size = 24f, Pad = 24f, TypedFrom = 0.4f, TypedTo = 1.15f, HomeFrom = 2.4f, HomeTo = 2.85f, RestTo = 2.95f;
        /// <summary>Where the prompt is until it becomes the button.</summary>
        static readonly Rect PromptAt = new Rect(388f, 560f, 504f, 66f);

        readonly HostScreens _screens;
        readonly Clearing _wood;
        readonly CanvasGroup _host, _words;
        readonly TextMeshProUGUI _name, _line;
        readonly Box _prompt, _cursor;

        public Opening(RectTransform frame, HostScreens screens, Clearing wood)
        {
            _screens = screens;
            _wood = wood;
            _name = screens.Name.GetComponent<TextMeshProUGUI>();
            _host = screens.Host.gameObject.AddComponent<CanvasGroup>();
            _prompt = HostLook.Block(frame, "Prompt", PromptAt.x, PromptAt.y, PromptAt.width, PromptAt.height, Color.clear, 7f);
            _prompt.transform.SetAsFirstSibling();      // behind the button that it becomes, or it hides what that says
            _words = HostLook.Place(_prompt.transform, "Words", 0f, 0f, PromptAt.width, PromptAt.height).gameObject.AddComponent<CanvasGroup>();
            float top = (PromptAt.height - Size * 1.32f) * 0.5f;
            HostLook.Write(_words.transform, "Mark", Pad, top, Size, Size * 1.32f, Size, HostLook.Accent, ">");
            _line = HostLook.Write(_words.transform, "Line", Pad + 2f * Size * HostLook.Advance, top, PromptAt.width, Size * 1.32f, Size, HostLook.Bright, Line);
            _cursor = HostLook.Cursor(_words.transform, 0f, top + Size * 0.13f, Size, HostLook.Accent);
        }

        static float Ease(float from, float to, float t)
        {
            t = Mathf.Clamp01((t - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        /// <summary>How it looks so many seconds after it began.</summary>
        public void At(float t)
        {
            float typed = Mathf.Clamp01((t - TypedFrom) / (TypedTo - TypedFrom)), home = Ease(HomeFrom, HomeTo, t);
            _wood.Show(Ease(1f, 2.15f, t), Ease(1.35f, 2.4f, t), Ease(1.65f, 2.4f, t), home);
            Write(Mathf.RoundToInt(typed * Line.Length), typed > 0f && typed < 1f ? 1f : HostLook.Breath(typed <= 0f ? t : t - TypedTo));
            Name(Ease(1.5f, 2.05f, t), home);

            // the prompt goes to where the button is, takes its colour on the way, and is the button
            float dark = Ease(1.3f, 1.9f, t);
            foreach (RectTransform each in new[] { _prompt.rectTransform, (RectTransform)_screens.Host.transform })
                HostLook.Move(each, Mathf.Lerp(PromptAt.x, HostScreens.HostAt.x, home), Mathf.Lerp(PromptAt.y, HostScreens.HostAt.y, home),
                    Mathf.Lerp(PromptAt.width, HostScreens.HostAt.width, home), Mathf.Lerp(PromptAt.height, HostScreens.HostAt.height, home));
            Color box = HostLook.Panel;
            box.a *= dark;
            _prompt.Set(Color.Lerp(box, HostLook.Accent, home), Color.clear, 0f, 7f);
            _words.alpha = 1f - Ease(HomeFrom, HomeFrom + 0.2f, t);
            _host.alpha = Ease(HomeFrom + 0.12f, HomeFrom + 0.36f, t);
            Others(Ease(HomeTo - 0.1f, RestTo, t));
        }

        /// <summary>All of it at once, and nothing that moves.</summary>
        public void Still()
        {
            _wood.Show(1f, 1f, 1f, 0f);
            Write(Line.Length, 1f);
            Name(1f, 0f);
            _prompt.Set(HostLook.Panel, Color.clear, 0f, 7f);
            _host.alpha = 0f;
            Others(0f);
        }

        /// <summary>Home, as it is from then on.</summary>
        public void End()
        {
            _wood.Show(1f, 1f, 1f, 1f);
            Name(1f, 1f);
            HostLook.Move((RectTransform)_screens.Host.transform, HostScreens.HostAt.x, HostScreens.HostAt.y, HostScreens.HostAt.width, HostScreens.HostAt.height);
            _host.alpha = 1f;
            Others(1f);
            _prompt.gameObject.SetActive(false);
        }

        void Write(int letters, float cursor)
        {
            _line.maxVisibleCharacters = letters;
            RectTransform at = _cursor.rectTransform;
            at.anchoredPosition = new Vector2(Pad + (2.25f + letters) * Size * HostLook.Advance, at.anchoredPosition.y);
            _cursor.canvasRenderer.SetAlpha(cursor);
        }

        void Name(float there, float home)
        {
            _name.alpha = there;
            float width = 9f * HostScreens.NameSize * HostLook.Advance;
            var middle = new Vector2((HostApp.Width - width) * 0.5f, 92f);
            Vector2 at = Vector2.Lerp(middle, HostScreens.NameAt, home);
            _screens.Name.anchoredPosition = new Vector2(at.x, -at.y);
            _screens.Name.localScale = Vector3.one * Mathf.Lerp(1f, HostScreens.NameScale, home);
        }

        void Others(float there) { _screens.Rest.alpha = _screens.Foot.alpha = there; }
    }
}
