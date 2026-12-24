using System;
using System.Collections;

namespace ImagineVR
{
    // The server keeps a place only in its memory: a restart, or half an hour without a word, and it is gone,
    // while the place still stands here. So a turn sent from a place with something in it says that the server
    // should know it (X-Session-Expected). One that does not answers 409 before it does anything else; it is
    // told of the place as after a load (Restore) and the same turn, a recording too, is sent once more. Once,
    // whatever comes of it: a server that forgets again straight away would be asked for ever.
    //
    // An older server does not know the header and answers as if the world were empty, as it always did.
    public sealed partial class TurnClient
    {
        /// <summary>Has anything been built that the server should remember? Nothing is expected of it in an empty world, nor in one just started over.</summary>
        public Func<bool> Built;

        bool _lostTalk;     // what was said went with the server's memory, and the user has not been told
        string _restoringFor;       // the request the server is being told of the place for, when it is one (for the logs)

        /// <summary>The server has turned the turn away, as it knows nothing of the place: the first time, it is asked `Again`.</summary>
        void Unknown(Turn turn)
        {
            if (turn.Forgotten)
            {
                turn.Fail("The server keeps losing this place, so that was not done. Nothing here is lost: say it again in a moment.");
                return;
            }
            SessionLog.Write("send", "result", "server forgot", "session", SessionId, "request", turn.Request, "attempt", turn.Attempts);
            turn.Forgotten = true;
            _open.Add(turn);        // it is not over: starting over or loading must still find it
        }

        IEnumerator Again(Turn turn, byte[] body, string contentType)
        {
            if (turn.Closed) yield break;
            _lostTalk = true;
            _restoringFor = turn.Request;
            if (Restored == RestoreState.InStep) Restore();     // else it is being told already, or will be when the turn is sent
            yield return RunCurrent(turn, body, contentType);   // which waits for that, and gives the turn back if it fails
        }

        /// <summary>The server has the place again but not the talk: a "make it bigger" or a character's old promise means nothing to it.</summary>
        void SayWhatIsLost(Turn turn)
        {
            if (!_lostTalk || !turn.FromUser) return;
            _lostTalk = false;
            turn.Push(Statement.Make("note", "text", "the server had forgotten this place and has it again, but not what was said before: call things by name"));
        }
    }
}
