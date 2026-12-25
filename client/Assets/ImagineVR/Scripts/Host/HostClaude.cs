using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The half of "Who builds" that is about Claude (#325; docs/desktop-service.md, "Who builds"): it is switched on, given the tools once, and told to begin.
    /// ImagineVR can't call Claude, so somebody has to say the last of these in a chat. Nothing here changes Claude's own settings: its app asks for
    /// itself, and the line for Claude Code is only copied.
    /// </summary>
    public sealed partial class BuilderSheet
    {
        const float Often = 1f;

        HostButton _openRouter, _claude, _on, _add, _line, _tell, _off;
        TextMeshProUGUI _tools, _begin, _sentence;
        bool _given;            // the tools, as far as this page has seen: then the next thing is to tell it
        float _nextLook;

        void MakeClaude()
        {
            Beside(("Stays on this Mac", "What is said is turned into text here. The sound isn't sent anywhere."),
                ("Goes to Claude", "That text, as the words of a player, and what stands in the world. It goes the way that your own chats with Claude go. OpenRouter is asked nothing."),
                ("What it costs", "There is no key. It counts towards the limits of your own Claude plan."),
                ("To be careful with", "Whoever wears the headset speaks to your Claude. Leave its questions for permission switched on, most of all in Claude Code."));
            _openRouter = Button("OpenRouter", 312f, () => By("openrouter"));
            _claude = Button("Claude", 312f, () => By("claude"));
            _tools = Text("Tools", 15.5f, HostLook.Text);
            _begin = Text("Begin", 15.5f, HostLook.Text);
            _sentence = Text("Sentence", 14.5f, HostLook.Bright);
            _on = Button("Switch on", 312f, () => Let(true));
            _add = Button("Add to the Claude app", 312f, () =>
            {
                Host.Open(new Uri(Service.Claude.Text("bundle")).AbsoluteUri);
                Gave("The Claude app asks you in a window of its own. If nothing opens, it isn't on this Mac.");
            });
            _line = Button("Copy the line for Claude Code", 312f, () =>
            {
                Host.Copy(Service.Claude.Text("line"));
                Gave("Copied. Paste it into Terminal and press Return. A Claude Code that is open already has to be opened anew.");
            });
            _tell = Button("Copy", 160f, () =>
            {
                Host.Copy(Service.Claude.Text("say"));
                Say(Told.Kind.Good, "Copied. Paste it into a new chat with Claude and send it.");
            });
            _off = Button("Disconnect", 312f, () => Let(false));
        }

        void Gave(string words)
        {
            _given = true;
            Say(Told.Kind.Good, words);
        }

        void By(string who)
        {
            if (_busy || who == Service.Choices.Text("by")) return;
            _busy = true;
            _replacing = _sure = _rejected = _given = false;
            _field.Set("");
            Say(Told.Kind.Absent, null);
            Service.Choose(new Dictionary<string, object> { ["by"] = who }, answer =>
            {
                _busy = false;
                if (answer.Good && Service.ByClaude) Service.ReadClaude();
                Say(Told.Kind.Wrong, answer.Good ? null : Refused(answer, "by"));
            });
        }

        void Let(bool on)
        {
            if (_busy) return;
            _busy = true;
            Say(Told.Kind.Absent, null);
            Service.LetClaudeIn(on, answer =>
            {
                _busy = false;
                Say(Told.Kind.Wrong, answer.Good ? null : answer.Message);
            });
        }

        /// <summary>Claude comes and goes in another window: whoever waits for it here sees it at once.</summary>
        protected override void Move(float now)
        {
            if (!Service.ByClaude || now < _nextLook) return;
            _nextLook = now + Often;
            Service.ReadClaude();
        }

        /// <summary>The two of them, if the service knows of two.</summary>
        float Choice(float y)
        {
            string by = Service.Choices.Text("by");
            if (by == null) return y;
            _openRouter.Label.text = (by == "claude" ? "( ) " : "(•) ") + "OpenRouter";
            _claude.Label.text = (by == "claude" ? "(•) " : "( ) ") + "Claude";
            float high = Mathf.Max(_openRouter.Explain("With a key of your own."), _claude.Explain("The one you use on this Mac."));
            foreach (HostButton each in new[] { _openRouter, _claude }) ((RectTransform)each.transform).sizeDelta = new Vector2(312f, high);
            Put(_openRouter, Pad, y);
            Put(_claude, Pad + 328f, y);
            return y + high + 18f;
        }

        void HideClaude() { foreach (TextMeshProUGUI each in new[] { _tools, _begin, _sentence }) each.gameObject.SetActive(false); }

        float LayClaude(float y)
        {
            HideClaude();
            foreach (TextMeshProUGUI each in new[] { _builds, _label, _note }) each.gameObject.SetActive(false);
            foreach (Notice each in new[] { _trouble, _other }) each.Put(Told.Kind.Absent, null, Pad, y, Main);

            Dictionary<string, object> at = Service.Claude;
            string state = at.Text("state");
            bool move = at.Yes("move_first"), on = at.Yes("on");
            Waiting = state == null;
            (Told.Kind kind, string words) = state == null ? (Told.Kind.Waiting, Service.Runs ? "Asking how it stands with Claude." : NotUp) :
                move ? (Told.Kind.Setup, "Move ImagineVR to the Applications folder first, and open it from there. Where macOS runs it from now is no lasting place, and Claude wouldn't find it again.") : Stands(state);
            y = _state.Put(kind, words, Pad, y, Main);

            if (state == "off" && !move)
            {
                Put(_on, Pad, y, true);
                y += High + 8f;
                y = Say(_note, "After that you give Claude the tools, once, and tell it to begin.", Pad, y, Main, 14f);
            }
            else if (state == "listening" || state == "building")
                y = Say(_note, "Speak your wish in the headset. Keep that chat with Claude open for as long as you play.", Pad + 26f, y - 6f, Main - 26f, 14f);
            else if (state != null && !move)
            {
                bool first = state == "waiting", bundle = at.Text("bundle") != null;
                if (first)
                {
                    y = Say(_tools, "1. Give Claude the tools. Once is enough.", Pad, y, Main, 6f);
                    if (bundle) Put(_add, Pad, y, !_given);
                    Put(_line, bundle ? Pad + 328f : Pad, y, !bundle && !_given);
                    y += High + 14f;
                }
                y = Say(_begin, (first ? "2. Then say" : "Say") + " this to it, in a new chat:", Pad, y, Main, 6f);
                Put(_tell, Pad + Main - 160f, y, !first || _given);
                y = Mathf.Max(Say(_sentence, at.Text("say"), Pad, y, Main - 184f, 0f), y + High) + 14f;
            }
            y = _said.Put(_kind, _words, Pad, y, Main);

            Put(_back, Pad, y + 4f);
            if (on) Put(_off, Pad + 328f, y + 4f);
            return y + 4f + High;
        }

        static (Told.Kind, string) Stands(string state)
        {
            switch (state)
            {
                case "off": return (Told.Kind.Setup, "Claude is switched off. Nothing gets in until you switch it on.");
                case "waiting": return (Told.Kind.Waiting, "Waiting for Claude.");
                case "connected": return (Told.Kind.Setup, "Claude has the tools, and isn't waiting for wishes yet. Tell it to build.");
                case "listening": return (Told.Kind.Good, "Ready. Claude is waiting for wishes.");
                case "building": return (Told.Kind.Good, "Claude is building.");
                default: return (Told.Kind.Waiting, "It says \"" + state + "\", which this version doesn't know.");
            }
        }
    }
}
