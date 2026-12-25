using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What the friend at the Mac has asked the service to show the wearer, and what became of it: docs/hosted-play.md, "Play along" (#288). The service has the last word;
    /// what is known of its answer beforehand is only for whoever would press. Nothing is asked twice, and nothing waits to be asked later.
    /// </summary>
    public sealed class Offers
    {
        public const double BetweenMs = 5000, AnswerMs = 3000;
        public const int AtOnce = 2;
        const int Keeps = 8;

        public enum Stands { Asked, On, Over, Refused }

        public sealed class Offer
        {
            public Effect Is;
            public Stands State;
            /// <summary>Why it is over or was refused, in the contract's words. `no_answer`: nobody said anything.</summary>
            public string Why;
            /// <summary>On the Mac's clock, in ms: when it got to where it stands.</summary>
            public double At;
        }

        readonly Func<double> _clock;
        readonly Func<Dictionary<string, object>, bool> _say;
        readonly List<Offer> _all = new List<Offer>();
        WatchGrant _leave;
        bool _plays;
        double _next = double.NegativeInfinity;

        /// <summary>One is on show from now on; one is not any more, and why.</summary>
        public event Action<Effect> Began;
        public event Action<string, string> Ended;
        /// <summary>Counts what has happened, so that whoever shows it knows when to look again.</summary>
        public int News { get; private set; }

        /// <param name="clock">In ms.</param>
        /// <param name="say">False if there is nobody to say it to.</param>
        public Offers(Func<double> clock, Func<Dictionary<string, object>, bool> say) { (_clock, _say) = (clock, say); }

        /// <summary>The newest, whatever became of it.</summary>
        public Offer Last => _all.Count > 0 ? _all[_all.Count - 1] : null;
        public Offer Find(string id) => _all.Find(o => o.Is.Id == id);
        public IEnumerable<Offer> OnShow { get { foreach (Offer o in _all) if (o.State == Stands.On) yield return o; } }
        public int Count { get { int n = 0; foreach (Offer o in _all) if (o.State == Stands.On) n++; return n; } }

        /// <summary>How many ms it is until the next one may go.</summary>
        public double Wait => Math.Max(0.0, _next - _clock());

        /// <summary>How many ms one goes on.</summary>
        public double Left(Offer o) => o.State == Stands.On ? Math.Max(0.0, o.At + o.Is.Ms - _clock()) : 0.0;

        /// <summary>Why nothing of that kind can be sent just now, in the contract's words and order; null when it can.</summary>
        public string No(string kind)
        {
            if (!_plays) return "not_playing";
            if (!_leave.Watch) return "watch_off";
            if (Effect.Helps(kind) ? !_leave.Help : !_leave.Mischief) return Effect.Helps(kind) ? "help_off" : "mischief_off";
            if (Last?.State == Stands.Asked) return "asked";
            if (Wait > 0.0) return "cooldown";
            return Count >= AtOnce ? "too_many" : null;
        }

        // ------------------------------------------------------------------ what is asked

        /// <summary>Asks for it, once. Null: it could not be asked just now, and it will not be asked later either.</summary>
        public Offer Ask(Effect what, long g)
        {
            if (No(what.Kind) != null) return null;
            what.Id = Crypto.Hex(Crypto.Random(8));
            what.G = g;
            Dictionary<string, object> said = what.Said();
            said["k"] = "effect";
            said["v"] = (double)_leave.Version;
            if (!_say(said)) return null;
            var offer = new Offer { Is = what, State = Stands.Asked, At = _clock() };
            Keep(offer);
            return offer;
        }

        /// <summary>The Mac's own world ends one: `gone`, `held` or `blocked`.</summary>
        public void End(string id, string why)
        {
            Offer o = Find(id);
            if (o == null || o.State != Stands.On) return;
            _say(new Dictionary<string, object> { ["k"] = "effect_end", ["id"] = id, ["why"] = why });
            Turns(o, Stands.Over, why);
        }

        // ------------------------------------------------------------------ what is heard

        public void Hears(Dictionary<string, object> said)
        {
            string id = said.Text("id");
            if (id == null) return;
            Offer o = Find(id);
            switch (said.Text("k"))
            {
                case "effect":
                    Effect what = Effect.Read(said);
                    if (what == null || !_plays || o != null && o.State != Stands.Asked && o.Why != "no_answer") return;
                    if (o == null) Keep(o = new Offer());
                    o.Is = what;
                    _next = _clock() + BetweenMs;
                    Turns(o, Stands.On, null);
                    break;
                case "effect_no":
                    string code = said.Text("code") ?? "";
                    if (code == "cooldown") _next = Math.Max(_next, _clock() + (said.Number("wait_ms") ?? 0));
                    if (o != null && o.State != Stands.On && o.State != Stands.Over) Turns(o, Stands.Refused, code);
                    break;
                case "effect_over":
                    if (o != null && o.State == Stands.On) Turns(o, Stands.Over, said.Text("why") ?? "expired");
                    break;
            }
        }

        public void Allowed(WatchGrant leave)
        {
            _leave = leave;
            News++;
        }

        /// <summary>The room goes, or it doesn't: then nothing is on show, whether or not anybody has said so.</summary>
        public void Plays(bool plays, string why = "not_playing")
        {
            if (plays == _plays && plays) return;
            if (plays != _plays) News++;
            _plays = plays;
            if (plays) return;
            foreach (Offer o in _all.ToArray())
                if (o.State == Stands.On) Turns(o, Stands.Over, why);
                else if (o.State == Stands.Asked) Turns(o, Stands.Refused, why);
        }

        /// <summary>Somebody else is at the other end, whom it does not concern.</summary>
        public void Forget()
        {
            Plays(false);
            _all.Clear();
            _next = double.NegativeInfinity;
            News++;
        }

        /// <summary>Once in each frame: what is over by the clock is over, and a service from before this never answers.</summary>
        public void Tick()
        {
            foreach (Offer o in _all)
                if (o.State == Stands.On && _clock() >= o.At + o.Is.Ms) { Turns(o, Stands.Over, "expired"); return; }
                else if (o.State == Stands.Asked && _clock() - o.At > AnswerMs) { Turns(o, Stands.Refused, "no_answer"); return; }
        }

        void Keep(Offer o)
        {
            _all.Add(o);
            if (_all.Count > Keeps) _all.RemoveAll(each => _all.Count > Keeps && each.State != Stands.On && each != o);
            News++;
        }

        void Turns(Offer o, Stands to, string why)
        {
            bool was = o.State == Stands.On;
            (o.State, o.Why, o.At) = (to, why, _clock());
            News++;
            SessionLog.Write("play_along", "kind", o.Is.Kind, "state", to.ToString().ToLowerInvariant(), "why", why ?? "");
            if (to == Stands.On) Began?.Invoke(o.Is);
            else if (was) Ended?.Invoke(o.Is.Id, why);
        }

        // ------------------------------------------------------------------ in words

        /// <summary>What it is called to whoever sends it.</summary>
        public static string Name(string kind) => kind switch { Effect.Fireflies => "Fireflies", Effect.Ducks => "Duck parade", _ => "Silly hat" };

        /// <summary>Why it is not sent, or was not shown.</summary>
        public static string Words(string code) => code switch
        {
            "not_playing" => "The game is paused.",
            "watch_off" => "They haven't allowed watching.",
            "help_off" => "They haven't allowed Help.",
            "mischief_off" => "They haven't allowed Mischief.",
            "asked" => "One is on its way.",
            "cooldown" => "Give them a moment first.",
            "too_many" => "Two are on show. Wait for one to end.",
            "stale_grant" => "They have just changed what they allow. Try again.",
            "wrong_scope" or "new_world" => "The world has just changed. Try again.",
            "no_answer" => "Nothing answered, so it wasn't shown.",
            _ => "That place won't do."
        };

        /// <summary>What became of one, in a sentence.</summary>
        public static string Told(Offer o)
        {
            string name = Name(o.Is.Kind);
            bool hat = o.Is.Kind == Effect.Hat;
            if (o.State == Stands.Asked) return name + ": on its way.";
            if (o.State == Stands.On) return hat ? "They can see the hat now." : o.Is.Kind == Effect.Ducks ? "They can see the ducks now." : o.Is.Points.Count == 1
                ? "No safe way there: they see a light over it." : "They can see the way now.";
            if (o.State == Stands.Refused) return "Not sent. " + Words(o.Why);
            return o.Why switch
            {
                "dismissed" => "They sent it away.",
                "revoked" => "They took " + (Effect.Helps(o.Is.Kind) ? "Help" : "Mischief") + " back.",
                "new_world" => name + ": over, with the world it was in.",
                "not_playing" => name + ": over, as the game paused.",
                "gone" => "What wore the hat is gone.",
                "held" => "They picked it up, so the hat is off.",
                "blocked" => "Something got in the way.",
                _ => name + ": all done."
            };
        }
    }
}
