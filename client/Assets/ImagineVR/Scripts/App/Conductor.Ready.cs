using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    public sealed partial class Conductor
    {
        Statement _ready;               // what they want to do and what it hangs on, until all of that stands
        float _firstAt = -1f, _builtAt = -1f, _usableAt = -1f;      // seconds from the asking, in the turn being played

        /// <summary>
        /// The server says what the user wants to do in this place, and all that it takes (`needs`, by the names Outcomes has for
        /// things). It has only sent that; whether it stands is known here. They are told once, and only when every bit of it does.
        /// </summary>
        void Await(Statement s)
        {
            _ready = s;
            Announce();
        }

        /// <summary>Looks again whenever something has been put there: what was wanting may have come.</summary>
        void Announce()
        {
            if (_ready == null || World.Outcomes.Wanting(_ready.StrList("needs")) != null) return;
            Statement can = _ready;
            _ready = null;
            _usableAt = Since(_current);
            SessionLog.Write("usable", "seconds", _usableAt, "first", _firstAt, "statements", _worldStatements, "request", _current.Request);
            if (!MoreToCome(_current)) return;      // the last words of the turn say as much
            Showing?.Invoke();
            Terminal.Note(can.Str("text", ""));
            Sfx.Play("done", Terminal.transform.position, 0.35f, 1.5f);
            if (Rig != null) { Rig.Haptic(true, 0.3f, 0.08f); Rig.Haptic(false, 0.3f, 0.08f); }
        }

        static float Since(Turn turn) => Time.time - turn.StartedAt;

        static bool MoreToCome(Turn turn)
        {
            if (!turn.SawDone) return true;
            foreach (Statement s in turn.Incoming) if (s.IsWorld && s.Op != "say") return true;
            return false;
        }

        void BeginTiming()
        {
            _ready = null;
            _firstAt = _builtAt = _usableAt = -1f;
        }

        void Timed(bool world)
        {
            if (_firstAt < 0f) _firstAt = Since(_current);
            if (world && _builtAt < 0f) _builtAt = Since(_current);
        }

        /// <summary>The turn is over: when there was something to see, when they could do what they wanted, and when all of it stood. -1 is never.</summary>
        void LogTimes(string outcome)
        {
            SessionLog.Write("played", "first", _firstAt, "built", _builtAt, "usable", _usableAt, "seconds", Since(_current), "statements", _worldStatements,
                "wanting", _ready != null ? World.Outcomes.Wanting(_ready.StrList("needs")) : null,
                "request", _current.Request, "outcome", outcome, "line", _current.FirstLine);
            _ready = null;
        }
    }
}
