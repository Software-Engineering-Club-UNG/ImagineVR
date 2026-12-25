using System;
using System.Collections.Generic;

namespace ImagineVR
{
    /// <summary>
    /// Formats private WishNotice progress, ordered lines, cost warnings and actionable failure
    /// guidance for the Quest UI without touching ImagineApp or TurnClient (#282 #302).
    /// </summary>
    public sealed class HostedWishView
    {
        public sealed class Entry
        {
            public readonly string Request;
            public string State, Code, Message, CostNote;
            public bool Final;
            /// <summary>The world's story, which goes on by itself: nobody can say it again, and nobody has to do anything about it.</summary>
            public bool World;
            public bool? MayHaveCost;
            public readonly List<Dictionary<string, object>> Lines = new List<Dictionary<string, object>>();

            internal Entry(string request) => Request = request;
        }

        const int MostKept = 16;

        readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();
        readonly Queue<string> _order = new Queue<string>();

        public Entry Current { get; private set; }
        public bool HasActive => Current != null && !Current.Final;

        public Entry Find(string request) => request != null && _entries.TryGetValue(request, out Entry entry) ? entry : null;

        public void Apply(WishNotice notice)
        {
            if (notice == null || string.IsNullOrEmpty(notice.Request)) return;
            if (!_entries.TryGetValue(notice.Request, out Entry entry))
            {
                entry = new Entry(notice.Request);
                _entries.Add(notice.Request, entry);
                _order.Enqueue(notice.Request);
                while (_order.Count > MostKept)
                {
                    string oldest = _order.Dequeue();
                    if (Current?.Request != oldest) _entries.Remove(oldest);
                    else _order.Enqueue(oldest);
                }
            }
            entry.World |= notice.World;
            if (notice.Line != null)
            {
                entry.Lines.Add(notice.Line);
                Current = entry;
                return;
            }
            if (notice.State != null) entry.State = notice.State;
            if (notice.Code != null) entry.Code = notice.Code;
            if (!string.IsNullOrEmpty(notice.Message)) entry.Message = notice.Message;
            else if (notice.State is "failed" or "unknown" or "not_sent") entry.Message = Guidance(notice.Code ?? notice.State);

            entry.Final = notice.Final;
            if (notice.Final)
            {
                entry.MayHaveCost = notice.MayHaveCost;
                if (notice.Code == "stale" || entry.World) entry.CostNote = null;       // one sentence says it all
                else if (notice.State == "not_sent") entry.CostNote = "Nothing was sent or billed.";
                else if (notice.State == "unknown") entry.CostNote = "I don't know what became of that. It may have cost something. Say it again if you still want it.";
                else if (notice.State is "failed" or "stopped")
                    entry.CostNote = notice.MayHaveCost == false ? "Nothing was billed." : "This may have cost something.";
                else entry.CostNote = null;
            }
            Current = entry;
        }

        public void Clear()
        {
            _entries.Clear();
            _order.Clear();
            Current = null;
        }

        public static string StatusLabel(Entry entry)
        {
            if (entry == null) return "";
            if (entry.World)
                return !entry.Final ? "The story goes on…" : entry.State == "done" ? "" : entry.State == "stopped" ? "The story stops here." :
                    entry.Code == "spending_limit" ? "The story stops here: the spending limit on the Mac is reached." : "The story pauses here.";
            switch (entry.State)
            {
                case "heard": return "Waiting for its turn…";
                case "transcribing": return "Transcribing on the Mac…";
                case "waiting": return "Waiting for Claude…";
                case "asking": return "Thinking…";
                case "building": return "Building…";
                case "done": return "Done.";
                case "stopped": return "Stopped. What is built stays.";
                case "not_sent": return "Not sent.";
                case "unknown": return entry.CostNote ?? Guidance("unknown");
                case "failed": return entry.Message ?? Guidance(entry.Code);
                default: return "";
            }
        }

        public static string Guidance(string code)
        {
            switch (code)
            {
                case "not_heard":
                case "not_made_out":
                    return "Hold the button and say it again.";
                case "speech_not_ready":
                    return "Set up speech on the Mac, or press " + Controls.Menu.Name(true) + " and choose Type a request.";
                case "no_key":
                case "key_rejected":
                case "out_of_credit":
                case "model_unavailable":
                case "spending_limit":
                case "price_unknown":
                    return "Update the AI settings on the Mac before trying again.";
                case "busy":
                case "provider_down":
                case "no_network":
                case "too_often":
                    return "Say it again in a while.";
                case "claude_off":
                    return "Switch Claude on at the Mac, then ask again.";
                case "claude_not_listening":
                    return "On the Mac, tell Claude to build for ImagineVR, then ask again.";
                case "claude_busy":
                    return "Ask again when Claude has finished the last one.";
                case "stale":
                    return HostedWishes.Stale;
                case "refused":
                    return "Ask for something else.";
                case "full":
                    return "Wait until something finishes building, or stop one.";
                case "wish_too_long":
                    return "Keep the request shorter and try again.";
                case "unknown":
                    return "I don't know what became of that. It may have cost something. Say it again if you still want it.";
                case "not_sent":
                    return "That request never left the headset.";
                case "too_slow":
                case "broke_off":
                case "broke":
                case "nobody_there":
                case "lost_place":
                case "claude_gone":
                case "claude_slow":
                case "claude_gave_up":
                    return "Say it again.";
                default:
                    return "Something went wrong. Try again.";
            }
        }
    }
}
