using System;
using System.Collections.Generic;
using System.Linq;

namespace ImagineVR
{
    /// <summary>Serializes the authority's wishes. Only the authority can decide what a streamed line actually changed.</summary>
    public sealed class WorldWishQueue
    {
        public sealed class Wish
        {
            public readonly string Request, To;
            /// <summary>What happened in the world, when it is no wish: its story goes on from there. Nobody asked for it, so it waits for everybody who did.</summary>
            public readonly string Story;
            public readonly BuilderPosition Position;
            public int Attempt { get; internal set; } = 1;
            internal readonly Queue<Statement> Incoming = new Queue<Statement>();
            internal bool Feeding, Ended, Usable, Continues, Restore;
            internal Statement History;
            internal int Line, Landed;
            internal double Updated;
            internal Dictionary<string, object> Last;

            internal Wish(string request, string to, BuilderPosition position, string story = null) => (Request, To, Position, Story) = (request, to, position, story);
        }

        public readonly struct Applied
        {
            public readonly bool Landed, Usable, Restore;
            public readonly long Generation, Revision;

            public Applied(bool landed, bool usable, long generation, long revision, bool restore = false) =>
                (Landed, Usable, Generation, Revision, Restore) = (landed, usable, generation, revision, restore);
        }

        enum Stage { Waiting, Asking, Streaming, Restoring }

        const int PendingLimit = 8, LineLimit = 256, Kept = 32;
        const double ProgressSeconds = 10;
        readonly List<Wish> _wishes = new List<Wish>();
        readonly Queue<string> _done = new Queue<string>();
        readonly Dictionary<string, Dictionary<string, object>> _finished = new Dictionary<string, Dictionary<string, object>>();      // and what was said of it last
        readonly Action<Wish> _ask, _cut, _restore;
        readonly Action<Dictionary<string, object>> _tell;
        readonly Func<Statement, Applied> _play;
        /// <summary>Whether that character is still there to be spoken to.</summary>
        readonly Func<string, bool> _listens;
        Stage _stage;
        bool _restoringAfterEnd;
        bool _lease;
        double _now;
        long _g, _rev;

        public WorldWishQueue(Action<Wish> ask, Action<Wish> cut, Action<Wish> restore, Action<Dictionary<string, object>> tell, Func<Statement, Applied> play,
            Func<string, bool> listens = null) => (_ask, _cut, _restore, _tell, _play, _listens) = (ask, cut, restore, tell, play, listens ?? (_ => true));

        public Wish Current => _wishes.Count == 0 ? null : _wishes[0];

        public void Arrives(string request, string to, BuilderPosition position = default)
        {
            if (request == null) return;
            if (_finished.TryGetValue(request, out Dictionary<string, object> last))
            {
                if (last != null) _tell(new Dictionary<string, object>(last));      // the service hasn't heard of its end, or it wouldn't ask
                return;
            }
            if (_wishes.Count(wish => wish.Story == null) >= PendingLimit || _wishes.Any(wish => wish.Request == request)) return;
            int story = _wishes.FindIndex(Waits);
            _wishes.Insert(story < 0 ? _wishes.Count : story, new Wish(request, to, position) { Updated = _now });
            Start();
        }

        /// <summary>
        /// Something happened that the world's story wants to go on from. There is one of those at a time, and none where there is no room for it: what is left
        /// out is never heard of.
        /// </summary>
        public void Happens(string request, string story, BuilderPosition position = default)
        {
            if (_wishes.Count >= PendingLimit || _wishes.Any(wish => wish.Story != null)) return;
            _wishes.Add(new Wish(request, null, position, story) { Updated = _now });
            Start();
        }

        /// <summary>A story of which nobody has been told yet.</summary>
        bool Waits(Wish wish) => wish.Story != null && (wish != Current || _stage == Stage.Waiting);

        public void Lease(bool granted)
        {
            _lease = granted;
            Start();
        }

        void Start()
        {
            if (!_lease || _stage != Stage.Waiting || Current == null) return;
            if (Current.To != null && !_listens(Current.To))
            {
                // they were speaking to someone who has gone since: it is not quietly told to anyone else
                Wish unheard = Current;
                Tell(unheard, "failed", "nobody_there");
                Next(unheard);
                return;
            }
            _stage = Stage.Asking;
            Current.Updated = _now;
            _ask(Current);
        }

        public void Answer(Wish wish, int status, string code = null)
        {
            if (wish != Current || _stage != Stage.Asking) return;
            if (wish.Story != null && status is 403 or 409 or 429)
            {
                if (code == "not_now") _lease = false;
                Next(wish);
                return;
            }
            switch (status)
            {
                case 200:
                    wish.Feeding = true;
                    _stage = Stage.Streaming;
                    break;
                case 403 when code == "not_now":
                    _lease = false;
                    _stage = Stage.Waiting;
                    break;
                case 409 when wish.Attempt == 1:
                    _stage = Stage.Restoring;
                    _restoringAfterEnd = false;
                    _restore(wish);
                    break;
                case 403:
                case 409:
                case 429:
                    Next(wish);
                    break;
                default:
                    Tell(wish, "failed", "broke");
                    Next(wish);
                    break;
            }
        }

        /// <summary>False means that the reader must pause until there is room, or has already been cancelled.</summary>
        public bool Line(Wish wish, Statement line)
        {
            if (wish != Current || !wish.Feeding || wish.Ended || wish.Incoming.Count >= LineLimit) return false;
            wish.Incoming.Enqueue(line);
            return true;
        }

        public void End(Wish wish)
        {
            if (wish == Current && wish.Feeding) wish.Ended = true;
        }

        /// <summary>Play one line only after the authority has checked its current lease.</summary>
        public void Play()
        {
            Wish wish = Current;
            if (!_lease || _stage != Stage.Streaming || wish == null) return;
            if (wish.Incoming.Count == 0)
            {
                if (!wish.Ended) return;
                Tell(wish, "failed", "broke");
                Next(wish);
                return;
            }
            Statement line = wish.Incoming.Dequeue();
            Applied result = _play(line);
            wish.Restore |= result.Restore;
            if (line.Op == "history") wish.History = line;
            _g = result.Generation;
            _rev = result.Revision;
            wish.Line++;
            if (result.Landed) wish.Landed++;
            bool changed = wish.Usable != result.Usable;
            wish.Usable = result.Usable;
            if (line.Op == "done")
            {
                Tell(wish, "done");
                if (wish.Restore) Continue(wish);
                else Next(wish);
            }
            else if (changed || result.Landed && wish.Landed == 1 || line.Op is "say" or "think" or "note" or "error" or "transcript" or "prefs" or "saves")
                Tell(wish);
        }

        public void Stop(string request)
        {
            _wishes.RemoveAll(Waits);       // whoever says stop doesn't want that to begin next
            if (request == null)
            {
                foreach (Wish waiting in _wishes.Skip(1).ToArray()) Complete(waiting);
                if (Current is Wish current) Stop(current.Request);
                return;
            }
            Wish wish = _wishes.Find(each => each.Request == request);
            if (wish == null || (wish == Current && _stage == Stage.Restoring && _restoringAfterEnd)) return;
            if (Current != wish || _stage == Stage.Waiting) { Complete(wish); Start(); return; }
            bool accepted = wish.Feeding;
            bool asking = _stage == Stage.Asking;
            wish.Feeding = false;
            wish.Incoming.Clear();
            _cut(wish);
            if (accepted)
            {
                Tell(wish, "stopped");
                Continue(wish);
            }
            else
            {
                if (asking) Tell(wish, "stopped");
                Next(wish);
            }
        }

        void Continue(Wish wish)
        {
            _stage = Stage.Restoring;
            _restoringAfterEnd = wish.Continues = true;
            _restore(wish);
        }

        public void Restored(Wish wish, bool success)
        {
            if (wish != Current || _stage != Stage.Restoring) return;
            if (_restoringAfterEnd) { Next(wish); return; }
            if (!success)
            {
                Tell(wish, "failed", "lost_place");
                Next(wish);
                return;
            }
            wish.Attempt++;
            _stage = Stage.Waiting;
            Start();
        }

        public void Time(double now)
        {
            _now = now;
            if (Current is Wish wish && !Waits(wish) && now - wish.Updated >= ProgressSeconds) Tell(wish);
        }

        public void Again()
        {
            if (Current is Wish wish && !Waits(wish)) Tell(wish);
        }

        /// <summary>A spoken history action keeps waiting requests for the world that comes next.</summary>
        public void ReplacedForHistory()
        {
            _wishes.RemoveAll(Waits);       // that happened in the other one
            _lease = false;
            _g = _rev = 0;
        }

        public void Gone()
        {
            Wish was = Current;
            if (was != null) { was.Feeding = false; was.Incoming.Clear(); }
            _wishes.Clear();
            _finished.Clear();
            _done.Clear();
            _stage = Stage.Waiting;
            _lease = false;
            _g = _rev = 0;
            if (was != null) _cut(was);
        }

        void Tell(Wish wish, string over = null, string code = null)
        {
            wish.Updated = _now;
            wish.Last = new Dictionary<string, object>
            {
                ["k"] = "played", ["request"] = wish.Request, ["line"] = wish.Line, ["landed"] = wish.Landed,
                ["usable"] = wish.Usable, ["over"] = over, ["code"] = code, ["g"] = _g, ["rev"] = _rev
            };
            _tell(new Dictionary<string, object>(wish.Last));
        }

        void Complete(Wish wish)
        {
            _wishes.Remove(wish);
            _finished[wish.Request] = wish.Last != null && wish.Last["over"] != null ? wish.Last : null;
            _done.Enqueue(wish.Request);
            if (_done.Count > Kept) _finished.Remove(_done.Dequeue());
        }

        void Next(Wish wish)
        {
            wish.Feeding = false;
            wish.Incoming.Clear();
            Complete(wish);
            _stage = Stage.Waiting;
            if (Current is Wish next) next.Updated = _now;
            Start();
        }
    }
}
