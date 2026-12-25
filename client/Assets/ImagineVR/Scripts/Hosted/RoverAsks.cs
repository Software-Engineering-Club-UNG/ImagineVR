using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What the Mac's world asks the service of the rover, and what it is told: docs/hosted-play.md, "The rover" (#289). As with the other things that a friend sends (Offers),
    /// the service has the last word, nothing is asked twice, and nothing waits to be asked later.
    /// </summary>
    public sealed class RoverAsks
    {
        public const double AnswerMs = 3000;

        public enum Stands { None, Asked, Out }

        readonly Func<double> _clock;
        readonly Func<Dictionary<string, object>, bool> _say;
        WatchGrant _leave;
        bool _plays;
        double _asked;

        public Stands State { get; private set; }
        /// <summary>The one that is out or asked for.</summary>
        public Rover.Call Is { get; private set; }
        /// <summary>Why the last one was refused, or is over; and which of the two. Null: there has been none, or there is one.</summary>
        public string Why { get; private set; }
        public bool Refused { get; private set; }
        /// <summary>When that was, on the Mac's clock, in ms.</summary>
        public double At { get; private set; }
        /// <summary>Counts what has happened, so that whoever shows it knows when to look again.</summary>
        public int News { get; private set; }

        /// <summary>It is there from now on; and it is not any more, and why.</summary>
        public event Action<Rover.Call> Began;
        public event Action<string> Ended;

        /// <param name="clock">In ms.</param>
        /// <param name="say">False if there is nobody to say it to.</param>
        public RoverAsks(Func<double> clock, Func<Dictionary<string, object>, bool> say) { (_clock, _say) = (clock, say); }

        /// <summary>Why none can be set down just now, in the contract's words and order; null when it can.</summary>
        public string No => !_plays ? "not_playing" : !_leave.Watch ? "watch_off" : !_leave.Rover ? "rover_off" : State == Stands.Asked ? "asked" : State == Stands.Out ? "too_many" : null;

        /// <summary>Asks for it there, once. False: not just now.</summary>
        public bool Ask(Vector3 at, float yaw, uint seed, long g)
        {
            if (No != null) return false;
            var call = new Rover.Call { Id = Crypto.Hex(Crypto.Random(8)), G = g, At = at, Yaw = Mathf.DeltaAngle(0f, yaw), Seed = seed };
            Dictionary<string, object> said = call.Said();
            said["v"] = (double)_leave.Version;
            if (!_say(said)) return false;
            (Is, State, Why, _asked) = (call, Stands.Asked, null, _clock());
            News++;
            return true;
        }

        /// <summary>The Mac itself ends it: `called_back`, or `gone`.</summary>
        public void End(string why)
        {
            if (State != Stands.Out) return;
            _say(new Dictionary<string, object> { ["k"] = "rover_end", ["id"] = Is.Id, ["why"] = why });
            Over(why, false);
        }

        public void Hears(Dictionary<string, object> said)
        {
            string id = said.Text("id");
            switch (said.Text("k"))
            {
                case "rover":
                    Rover.Call call = Rover.Call.Read(said);
                    if (call == null || !_plays || State == Stands.Out) return;
                    (Is, State, Why) = (call, Stands.Out, null);
                    News++;
                    SessionLog.Write("play_along", "kind", "rover", "state", "on", "why", "");
                    Began?.Invoke(call);
                    break;
                case "rover_no":
                    if (State == Stands.Asked && Is.Id == id) Over(said.Text("code") ?? "", true);
                    break;
                case "rover_over":
                    if (State == Stands.Out && Is.Id == id) Over(said.Text("why") ?? "gone", false);
                    break;
            }
        }

        public void Allowed(WatchGrant leave) { _leave = leave; News++; }

        /// <summary>The room goes, or it doesn't: then there is none, whether or not anybody has said so.</summary>
        public void Plays(bool plays, string why = "not_playing")
        {
            if (plays != _plays) News++;
            _plays = plays;
            if (!plays && State != Stands.None) Over(why, State == Stands.Asked);
        }

        /// <summary>Somebody else is at the other end, whom it does not concern.</summary>
        public void Forget() { Plays(false); Why = null; News++; }

        /// <summary>Once in each frame: a service from before this never answers.</summary>
        public void Tick() { if (State == Stands.Asked && _clock() - _asked > AnswerMs) Over("no_answer", true); }

        void Over(string why, bool refused)
        {
            bool was = State == Stands.Out;
            (State, Is, Why, Refused, At) = (Stands.None, null, why, refused, _clock());
            News++;
            SessionLog.Write("play_along", "kind", "rover", "state", refused ? "refused" : "over", "why", why);
            if (was) Ended?.Invoke(why);
        }

        // ------------------------------------------------------------------ in words

        /// <summary>Why none can be set down, or was not.</summary>
        public static string Words(string code) => code switch
        {
            "rover_off" => "They haven't allowed the rover.",
            "too_many" => "There is one already.",
            "asked" => "It is on its way.",
            "no_answer" => "Nothing answered, so it isn't there.",
            _ => Offers.Words(code)
        };

        /// <summary>What became of the last one, in a sentence; null when there is nothing to say.</summary>
        public string Told => Why == null ? null : Refused ? "Not there. " + Words(Why) : Why switch
        {
            "called_back" => "The rover is back in its box.",
            "revoked" => "They took the rover back.",
            "new_world" => "The rover is gone, with the world it was in.",
            "not_playing" => "The rover is gone, as the game paused.",
            _ => "The rover had nowhere to stand."
        };
    }
}
