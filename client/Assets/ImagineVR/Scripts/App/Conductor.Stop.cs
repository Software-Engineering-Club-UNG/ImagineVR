using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    public sealed partial class Conductor
    {
        readonly List<GameObject> _speeches = new List<GameObject>();    // characters' voices, each a thing of its own where they stand
        float _begunAt;     // when the turn being played began to be

        /// <summary>Goes up whenever what is being said is cut short: a voice asked for before then is not wanted when it comes.</summary>
        public int Hushed { get; private set; }

        /// <summary>
        /// The user wants no more of what is in hand. It ends here and now, wherever it is (being sent, thought
        /// about, written, waiting to be played or made in detail), and so does what waits behind it: no server
        /// is needed, and nothing of it that comes later counts. What was built of it stays, and is the place:
        /// the next request and the story go on from there. False when nothing was in hand.
        /// </summary>
        public bool Stop()
        {
            if (!Busy) return false;
            Turn turn = _current;
            bool changed = turn != null && _landed > 0, ahead = turn != null && turn.Sent && (_held || Unplayed(turn));
            int dropped = 0;
            foreach (Turn waiting in _turns) if (waiting.FromUser) dropped++;
            foreach (Turn waiting in _turns) Unheard(waiting);
            if (turn != null) Unheard(turn);
            SessionLog.Write("stop", "changed", changed, "statements", turn != null ? _worldStatements : 0, "server_ahead", ahead, "dropped", dropped, "request", turn?.Request);
            Abort();

            List<string> pictures = turn != null && World.Pictures != null ? World.Pictures.Abandon(_begunAt) : null;
            if (Saves != null && pictures != null && pictures.Count > 0) Saves.Ledger.Unpicture(pictures);
            bool loading = Saves != null && Saves.Loading;
            if (!loading)       // a place on its way back up is ended by whoever is putting it there
            {
                World.EndTurn();
                Recount(true);
                if (Saves != null) { if (turn != null && !changed) Saves.Unmark(); Saves.TurnEnded(); }
            }
            // the server remembers what it sent, and not what was played: what is here is what there is
            if (ahead && Saves != null) Client.Restore(true);

            Terminal.Note((loading ? "stopped: the saved place is still put up" : changed ? "stopped: what is built stays" : "stopped: nothing was changed") +
                (dropped > 0 ? ". What you asked for after it is dropped too" : ""));
            if (Terminal.State != TerminalState.Listening) Terminal.SetState(TerminalState.Ready);
            TurnEnded?.Invoke(changed);
            return true;
        }

        int _lastNumber;

        /// <summary>A number for a request that has to wait: one digit, and as long as can be not one that was in use, so that who presses an old one takes nothing else back.</summary>
        int NextNumber()
        {
            for (int i = 0; i < 9; i++)
            {
                _lastNumber = _lastNumber % 9 + 1;
                if (!_turns.Exists(t => t.Number == _lastNumber) && !HasStarted(_lastNumber)) return _lastNumber;
            }
            return 0;       // more wait than there are digits: this one can only be stopped with the rest
        }

        /// <summary>Is this number the request being answered or built now, which is stopped and not taken back?</summary>
        public bool HasStarted(int number) => number > 0 && _current != null && _current.Number == number;

        /// <summary>
        /// Takes back the one request of the user's that waits under this number, before the server has heard of it.
        /// What is in hand, a story's own turn and whatever else waits are left as they are. False when none of them
        /// waits under it, or no longer.
        /// </summary>
        public bool Withdraw(int number)
        {
            Turn turn = number > 0 ? _turns.Find(t => t.Number == number) : null;
            if (turn == null) return false;
            turn.Closed = true;     // which is how its request finds that it is not to be sent
            _turns.Remove(turn);
            SessionLog.Write("withdraw", "number", number, "text", turn.Private ? null : turn.Said, "left", _turns.Count, "request", turn.Request);
            if (turn.IsAudio) Terminal.FillPrompt(turn.PromptHandle, "(taken back)");
            Terminal.FillNote(turn.NoteHandle, "#" + number + " taken back: it was never sent");
            ShowWaiting();
            // (it waited for a saved place, and not for a turn)
            if (!Busy && Terminal.State == TerminalState.Thinking) Terminal.SetState(TerminalState.Ready);
            return true;
        }

        /// <summary>Has the server written, or is it still to write, something of this turn that is not in the world?</summary>
        static bool Unplayed(Turn turn)
        {
            if (!turn.SawDone) return true;
            foreach (Statement s in turn.Incoming) if (s.IsWorld && s.Op != "say") return true;
            return false;
        }

        /// <summary>What was said aloud and never came back as words is not left looking as if it still might.</summary>
        void Unheard(Turn turn)
        {
            if (turn.IsAudio && turn.Said == null && turn.PromptHandle != null) Terminal.FillPrompt(turn.PromptHandle, "(stopped)");
        }

        void Hush()
        {
            Hushed++;       // (which is how a voice on its way finds that it is not wanted)
            _voice.Stop();
            Unsay();
            foreach (GameObject speech in _speeches) if (speech != null) Destroy(speech);
            _speeches.Clear();
        }
    }
}
