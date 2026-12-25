using System;
using System.Collections.Generic;
using System.Linq;

namespace ImagineVR
{
    public sealed class WishNotice
    {
        public string Request, State, Code, Message;
        public Dictionary<string, object> Line;
        public bool? MayHaveCost;
        /// <summary>Nobody asked for it: the world's story goes on by itself.</summary>
        public bool World;
        public bool Final => State is "done" or "stopped" or "failed" or "unknown" or "not_sent";
    }

    /// <summary>What was made out of something they said, which waits for their yes (#185): docs/hosted-play.md, "Words that are shown first". It is kept in memory and nowhere else.</summary>
    public sealed class HostedDraft
    {
        public string Request, Text, Message;
        /// <summary>The recogniser was unsure of it. Else it is shown because they want to see all of them.</summary>
        public bool Unsure;
        /// <summary>The character that it was said to, or null: the builder.</summary>
        public string To;
        internal string Preferences;
        internal double Since;
    }

    /// <summary>One wearer's transient request queue, receipts and ordered private replies.</summary>
    public sealed class HostedWishes
    {
        const int MostPending = 8, MostReceipts = 32;
        /// <summary>So many letters of a wish count, and so many seconds what was shown may still be built. The Mac goes by the same.</summary>
        public const int Letters = 600;
        public const double DraftKeeps = 600.0;
        public const string Stale = "That was not built: too much has happened since. Say it again.";
        static readonly string[] Progress = { "heard", "transcribing", "waiting", "asking", "building" };

        public sealed class Upload
        {
            public string Request, Participant, Pass, ContentType, To, Preferences;
            /// <summary>Whether what was said is to be shown first, `always` or when the recogniser is `unsure`; and the wish in which these words were shown.</summary>
            public string Check, Checked;
            public byte[] Body;
            public string Path => "/v1/hosted/wish/" + Participant + "/" + Request;
        }

        sealed class Receipt
        {
            public readonly string Id;
            public Upload Upload;
            public bool Sent, Asking, Stopping, World;
            public string Check, To, Preferences, Words;
            public long Had, LastAskedHad = -1;
            public int Stage = -1;
            public Receipt(string id) => Id = id;
        }

        readonly Dictionary<string, Receipt> _open = new Dictionary<string, Receipt>();
        readonly Queue<Receipt> _sending = new Queue<Receipt>();
        readonly Queue<string> _terminal = new Queue<string>();
        readonly HashSet<string> _finished = new HashSet<string>();
        readonly List<HostedDraft> _drafts = new List<HostedDraft>();
        string _participant, _instance, _pass, _refusedPass;
        bool _active, _waitForActive;
        double _next, _now;
        long _g;
        Upload _inFlight;

        public readonly Queue<WishNotice> Notices = new Queue<WishNotice>();
        public readonly Queue<Dictionary<string, object>> Orders = new Queue<Dictionary<string, object>>();

        /// <summary>Use the receipt identity again only while the same participant holds the seat.</summary>
        public void Seat(string participant, string instance = null)
        {
            if (_participant == participant && _instance == instance) return;
            Notices.Clear();
            Outlives(each => true);
            _g = 0;
            foreach (Receipt receipt in _open.Values)
                Notices.Enqueue(new WishNotice { Request = receipt.Id, State = receipt.Sent ? "unknown" : "not_sent", MayHaveCost = receipt.Sent, World = receipt.World });
            _open.Clear();
            _sending.Clear();
            _terminal.Clear();
            _finished.Clear();
            Orders.Clear();
            _participant = participant;
            _instance = instance;
            _pass = _refusedPass = null;
            _active = _waitForActive = false;
            _inFlight = null;
            _next = 0;
        }

        public void Pass(string pass)
        {
            if (_pass == pass) return;
            Outlives(each => true);         // the line was away in between, and nobody knows what they would build it on
            _pass = pass;
            _refusedPass = null;
            _waitForActive = false;
            _next = 0;
        }

        public void Room(bool active)
        {
            bool returning = active && !_active;
            _active = active;
            if (!active) return;
            _waitForActive = false;
            if (!returning) return;
            _next = 0;
            foreach (Receipt receipt in _open.Values)
            {
                receipt.Asking = false;
                receipt.LastAskedHad = -1;
                if (receipt.Stopping) Stop(receipt);
                else if (receipt.Sent && receipt.Upload == null) Ask(receipt);
            }
        }

        public void Lost()
        {
            _active = false;
            _inFlight = null;
            Orders.Clear();
        }

        // ------------------------------------------------------------------ what waits for a yes

        /// <summary>The oldest of those that they have not answered yet, or null.</summary>
        public HostedDraft Draft => _drafts.Count > 0 ? _drafts[0] : null;

        /// <summary>The world that stands now. What was said to another is not built in this one.</summary>
        public void World(long g)
        {
            if (_g != 0 && _g != g) Outlives(each => true);
            _g = g;
        }

        /// <summary>What time it is. After ten minutes nobody means it any more.</summary>
        public void Look(double now)
        {
            _now = now;
            if (_drafts.Count > 0) Outlives(each => now - each.Since > DraftKeeps);
        }

        /// <summary>Those can't be built any more. However many they are, that is said once.</summary>
        void Outlives(Predicate<HostedDraft> which)
        {
            HostedDraft first = _drafts.Find(which);
            if (first == null) return;
            _drafts.RemoveAll(which);
            Notices.Enqueue(new WishNotice { Request = first.Request, State = "failed", Code = "stale", Message = Stale, MayHaveCost = false });
        }

        /// <summary>They said yes to it: from here on `request` is a wish as every other, sent again until it is answered. False: not just now, or that is not there any more.</summary>
        public bool Build(string draft, string request)
        {
            HostedDraft said = _drafts.Find(each => each.Request == draft);
            if (said == null) return false;
            byte[] body = System.Text.Encoding.UTF8.GetBytes(MiniJson.Serialize(new Dictionary<string, object> { ["text"] = said.Text }));
            if (!Add(request, body, "application/json", said.To, said.Preferences, null, draft)) return false;
            _drafts.Remove(said);
            return true;
        }

        /// <summary>They don't want it. The Mac needs no word of that.</summary>
        public void LetGo(string draft) => _drafts.RemoveAll(each => each.Request == draft);

        public bool Add(string request, byte[] body, string contentType, string to = null, string preferences = null, string check = null, string checkedIn = null)
        {
            if (!_active || _participant == null || _open.Count >= MostPending || _open.ContainsKey(request) || _finished.Contains(request)) return false;
            var receipt = new Receipt(request)
            {
                Check = check, To = to, Preferences = preferences,
                Upload = new Upload { Request = request, Participant = _participant, Body = body, ContentType = contentType, To = to, Preferences = preferences, Check = check, Checked = checkedIn }
            };
            _open.Add(request, receipt);
            _sending.Enqueue(receipt);
            return true;
        }

        /// <summary>Requests the free local workshop with the exact body required by docs/hosted-play.md.</summary>
        public bool AddWorkshop(string request) =>
            Add(request, System.Text.Encoding.UTF8.GetBytes("{\"workshop\":true}"), "application/json");

        public Upload Next(double now)
        {
            while (_sending.Count > 0 && _sending.Peek().Upload == null) _sending.Dequeue();
            if (!_active || _pass == null || _pass == _refusedPass || _waitForActive || _inFlight != null || now < _next || _sending.Count == 0) return null;
            Receipt receipt = _sending.Peek();
            receipt.Sent = true;
            Upload up = receipt.Upload;
            _next = now + 1;
            return _inFlight = new Upload { Request = up.Request, Participant = _participant, Pass = _pass, Body = up.Body, ContentType = up.ContentType, To = up.To, Preferences = up.Preferences, Check = up.Check, Checked = up.Checked };
        }

        public void Answer(Upload sent, int status, Dictionary<string, object> answer)
        {
            if (_inFlight != sent) return;
            _inFlight = null;
            if (!_open.TryGetValue(sent.Request, out Receipt receipt) || receipt.Upload == null) return;
            string code = answer.Text("code");
            if (status == 401)
            {
                if (sent.Pass == _pass) _refusedPass = sent.Pass;
                return;
            }
            if (status == 409 && code == "not_now")
            {
                if (sent.Pass == _pass) _waitForActive = true;
                return;
            }
            if (status == 0 || status == 408 || status >= 500) return;
            if (status == 200 && answer.Text("state") == null) return;
            receipt.Upload = null;
            _next = 0;
            if (status == 200) Turn(sent.Request, answer, false);
            else Finish(receipt, new WishNotice
            {
                Request = sent.Request, State = code == "unknown" ? "unknown" : "failed",
                Code = code ?? "not_understood", Message = answer.Text("message"), MayHaveCost = code == "unknown"
            });
        }

        /// <param name="answers">It came where the lines come, so it may be the answer to `ask`, behind all that was missing. The answer to an upload is neither.</param>
        public void Turn(string request, Dictionary<string, object> said, bool answers = true)
        {
            if (!Find(request, out Receipt receipt)) return;
            receipt.Sent = true;
            receipt.World |= said.Text("by") == "world";
            string state = said.Text("state");
            long told = (long)(said.Number("told") ?? 0);
            bool answeredAsk = receipt.Asking && answers;
            if (answers) receipt.Asking = false;
            if (told > receipt.Had && state != "unknown" && !(answeredAsk && receipt.LastAskedHad == receipt.Had))
            {
                Ask(receipt);
                return;
            }
            var notice = new WishNotice { Request = request, State = state, Code = said.Text("code"), Message = said.Text("message"), World = receipt.World };
            if (notice.Final)
            {
                if (state == "stopped" && notice.Code is "check" or "unsure" && receipt.Check != null && !string.IsNullOrWhiteSpace(receipt.Words))
                {
                    string words = receipt.Words.Trim();
                    _drafts.Add(new HostedDraft
                    {
                        Request = request, Text = words.Length > Letters ? words.Substring(0, Letters) : words, Message = notice.Message, Unsure = notice.Code == "unsure",
                        To = receipt.To, Preferences = receipt.Preferences, Since = _now
                    });
                }
                if (state is "failed" or "stopped") notice.MayHaveCost = said.Number("asked") != 0;
                if (state == "unknown") notice.MayHaveCost = true;
                Finish(receipt, notice);
                return;
            }
            int stage = Array.IndexOf(Progress, state);
            if (stage <= receipt.Stage) return;
            receipt.Stage = stage;
            Notices.Enqueue(notice);
        }

        public void Told(string request, long index, Dictionary<string, object> line)
        {
            if (line == null || !Find(request, out Receipt receipt) || index <= receipt.Had) return;
            receipt.Sent = true;
            if (index != receipt.Had + 1 && !receipt.Asking) { Ask(receipt); return; }
            receipt.Had = index;
            receipt.LastAskedHad = -1;
            if (receipt.Check != null)
            {
                if (line.Text("op") == "transcript") receipt.Words = line.Text("text");
                else if (line.Text("kind") is "check" or "unsure") return;      // what can be done about it is before them
            }
            Notices.Enqueue(new WishNotice { Request = request, Line = line, World = receipt.World });
        }

        public void Stop()
        {
            foreach (Receipt receipt in _open.Values.ToArray())
            {
                receipt.Upload = null;
                if (!receipt.Sent) Finish(receipt, new WishNotice { Request = receipt.Id, State = "not_sent", MayHaveCost = false });
                else if (!receipt.Stopping) Stop(receipt);
            }
            Orders.Enqueue(new Dictionary<string, object> { ["k"] = "stop" });
        }

        void Stop(Receipt receipt)
        {
            receipt.Stopping = true;
            Orders.Enqueue(new Dictionary<string, object> { ["k"] = "stop", ["request"] = receipt.Id });
        }

        bool Find(string request, out Receipt receipt)
        {
            receipt = null;
            if (string.IsNullOrEmpty(request) || _finished.Contains(request)) return false;
            if (_open.TryGetValue(request, out receipt)) return true;
            if (_open.Count >= MostReceipts) return false;
            _open.Add(request, receipt = new Receipt(request));
            return true;
        }

        void Ask(Receipt receipt)
        {
            if (receipt.Asking) return;
            receipt.Asking = true;
            receipt.LastAskedHad = receipt.Had;
            Orders.Enqueue(new Dictionary<string, object> { ["k"] = "ask", ["request"] = receipt.Id, ["had"] = receipt.Had });
        }

        void Finish(Receipt receipt, WishNotice notice)
        {
            receipt.Upload = null;
            _open.Remove(receipt.Id);
            _finished.Add(receipt.Id);
            _terminal.Enqueue(receipt.Id);
            if (_terminal.Count > MostReceipts) _finished.Remove(_terminal.Dequeue());
            Notices.Enqueue(notice);
        }
    }
}
