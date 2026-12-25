using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Takes turns in order and plays each one's statements into the terminal and the world at a
    /// readable pace. A statement is shown as a tool call at the same moment it is applied, so
    /// what the terminal says and what the user sees never drift apart.
    /// </summary>
    public sealed partial class Conductor : MonoBehaviour
    {
        public World World;
        public Terminal Terminal;
        public TurnClient Client;
        public Rig Rig;
        public Saves Saves;
        public Preferences Preferences;

        /// <summary>Seconds between world statements, so each one can be seen landing.</summary>
        public float Pace = 0.34f;

        readonly List<Turn> _turns = new List<Turn>();      // those that wait, the next one first
        Turn _current;
        float _nextAt;
        bool _problem;
        bool _firstLight = true;
        AudioSource _voice;
        int _worldStatements, _landed;      // of the turn being played: how many it had for the world, and how many of those did something there
        bool _held, _over;      // something in it was about a thing that is locked, and was not played; and so is nothing more of it
        Recap _recap;       // of the turn being played, when it is the user's and for the builder, from its first statement for the world on

        public bool Busy => _current != null || _turns.Count > 0;
        public bool IsCurrent(Turn turn) => _current == turn;
        public void CancelPending()
        {
            if (_current != null) _current.Closed = true;
            foreach (Turn turn in _turns) turn.Closed = true;
            _turns.Clear(); _current = null; _nextAt = 0; _ready = null;
            _event = null;   // a story that was waiting went with its turn: the next place may ask at once
            ShowWaiting();
        }

        /// <summary>A turn finished. True when it changed the world.</summary>
        public event System.Action<bool> TurnEnded;
        /// <summary>A statement of a turn has changed the world.</summary>
        public event System.Action<Statement> Landed;
        /// <summary>The reply has something to read or watch: a plan, a tool call, words. Not raised for talk that was not meant for us.</summary>
        public event System.Action Showing;

        /// <summary>Stops everything in hand: nothing queued or half played is carried on with.</summary>
        public void Abort()
        {
            CancelPending();
            _problem = false;
            Hush();
        }

        void Awake()
        {
            var go = new GameObject("Voiceover");
            go.transform.SetParent(transform, false);
            _voice = go.AddComponent<AudioSource>();
            _voice.playOnAwake = false;
            _voice.spatialBlend = 0.6f;
        }

        // ------------------------------------------------------------------ submitting

        public void SubmitText(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return;
            Turn turn = Client.SendText(text);
            turn.PromptHandle = Terminal.Prompt(text);
            Addressee(turn);
            Enqueue(turn);
        }

        public void SubmitAudio(byte[] wav)
        {
            Turn turn = Client.SendAudio(wav);
            turn.PromptHandle = Terminal.Prompt(Terminal.Ellipsis);
            Addressee(turn);
            Enqueue(turn);
        }

        /// <summary>Under what they said, who it is for: always when that is a character, and for the builder when it has to wait.</summary>
        void Addressee(Turn turn)
        {
            bool waits = Busy;
            if (turn.Recipient == null && !waits) return;
            if (waits) turn.Number = NextNumber();
            turn.NoteHandle = Terminal.OpenNote((turn.Number > 0 ? "#" + turn.Number + " " : "") + (waits ? "waiting its turn, " : "") + "to " + Whom(turn));
        }

        static string Whom(Turn turn) => turn.Recipient == null ? "the builder" : TurnClient.NameOf(turn.Recipient);

        /// <summary>What of the user's waits stands at the foot of the terminal, and the status line says who the next of it is for, however far the prompt has scrolled.</summary>
        void ShowWaiting()
        {
            string next = null;
            _asked.Clear();
            foreach (Turn turn in _turns)
            {
                if (!turn.FromUser) continue;
                if (next == null) next = turn.Recipient == null ? "builder" : TurnClient.NameOf(turn.Recipient);
                _asked.Add(new Terminal.Request { Number = turn.Number, Text = turn.Said, To = turn.Recipient == null ? null : Whom(turn) });
            }
            Terminal.Waiting = next;
            Terminal.SetRequests(_asked);
        }
        readonly List<Terminal.Request> _asked = new List<Terminal.Request>();

        /// <summary>
        /// A story calling the director back. Not shown as something the user said; and never two at
        /// once: one waiting is enough, and later ones while it waits are dropped (the server rate-limits them too).
        /// </summary>
        public void SubmitEvent(string note)
        {
            if (string.IsNullOrEmpty(note) || _event != null) return;
            _event = Client.SendEvent(note);
            Enqueue(_event);
        }
        Turn _event;   // the one story turn waiting or playing

        /// <summary>Plays statements from a script instead of the server: demos, tests, the replay tool.</summary>
        public Turn SubmitScript(string ndjson, string label = null)
        {
            var turn = new Turn { StartedAt = Time.time, Said = label };
            SessionLog.Write("demo", "label", label);
            if (label != null) turn.PromptHandle = Terminal.Prompt(label);
            turn.Push(Statement.Make("status", "state", "building"));
            foreach (string line in ndjson.Split('\n'))
            {
                if (Statement.TryParse(line, out Statement s) && s.Op != "transcript") turn.Push(s);
            }
            if (!turn.SawDone) turn.Push(Statement.Make("done", "outcome", "world_changed"));
            Enqueue(turn);
            return turn;
        }

        void Enqueue(Turn turn)
        {
            _turns.Add(turn);
            if (_current != null || _turns.Count > 1) ShowWaiting();
            if (_current == null && Terminal.State != TerminalState.Listening) Terminal.SetState(TerminalState.Thinking);
        }

        // ------------------------------------------------------------------ playing

        void Update()
        {
            HearNext();
            if (Saves != null && Saves.Loading) return;   // a saved place is going back up: what follows waits for it
            if (_current == null)
            {
                if (_turns.Count == 0) return;
                _current = _turns[0];
                _turns.RemoveAt(0);
                ShowWaiting();
                _problem = false;
                _worldStatements = _landed = 0;
                _recap = null;
                _held = _over = false;
                _begunAt = Time.time;
                BeginTiming();
                if (Saves != null) Saves.BeginTurn(_current.Said);
                if (Terminal.State != TerminalState.Listening) Terminal.SetState(TerminalState.Thinking);
            }

            while (_current != null && _current.Incoming.Count > 0 && (Saves == null || !Saves.Loading))
            {
                Statement next = _current.Incoming.Peek();
                bool world = next.IsWorld && next.Op != "say";
                if (world && (Time.time < _nextAt || World.Terrain.Generating)) break;
                _current.Incoming.Dequeue();
                Play(next, world);
            }
        }

        void Play(Statement s, bool world)
        {
            if (s.Op != "status") SessionLog.Write("play", "op", s.Op, "statement", Preferences.ForLog(_current, s, MiniJson.Serialize(s.Fields)));
            if (s.Op != "status" && s.Op != "transcript" && s.Op != "done") Timed(world);
            switch (s.Op)
            {
                case "transcript":
                {
                    string text = s.Str("text", "");
                    _current.Said = text;
                    if (Saves != null) Saves.Asked = text;
                    if (_current.PromptHandle != null) Terminal.FillPrompt(_current.PromptHandle, text.Length > 0 ? text : "(nothing heard)");
                    else Terminal.Prompt(text);
                    return;
                }
                case "status":
                    if (Terminal.State == TerminalState.Listening) return;
                    Terminal.SetState(s.Str("state") == "building" ? TerminalState.Building : TerminalState.Thinking, s.Str("state") == "waiting" ? "Waiting for Claude" : null);
                    return;
                case "note":
                    Showing?.Invoke();
                    Terminal.Note(s.Str("text", ""));
                    return;
                case "think":
                    Showing?.Invoke();
                    Terminal.Think(s.Str("text", ""));
                    return;
                case "error":
                    Showing?.Invoke();
                    _problem = true;
                    Terminal.Error(s.Str("message", "Something went wrong."));
                    Terminal.SetState(TerminalState.Problem, "Something went wrong. Try again.");
                    Sfx.Play("error", Terminal.transform.position, 0.6f);
                    if (Rig != null) Rig.Haptic(true, 0.6f, 0.15f);
                    return;
                case "ready":
                    Await(s);
                    return;
                case "done":
                    LogTimes(s.Str("outcome"));
                    if (_current == _event) _event = null;   // before the turn is ended: its rules may ask again
                    World.EndTurn();
                    Recount(_problem || s.Str("outcome") == "failed");
                    if (Saves != null) { if (_landed == 0) Saves.Unmark(); Saves.TurnEnded(); }
                    if (_held && Saves != null) Client.Restore(true);     // the server supposes that all of it was
                    if (!_problem)
                    {
                        if (Terminal.State != TerminalState.Listening) Terminal.SetState(TerminalState.Ready);
                        if (_worldStatements > 0) Sfx.Play("done", Terminal.transform.position, 0.5f);
                    }
                    _current = null;
                    TurnEnded?.Invoke(_worldStatements > 0 && !_problem);
                    return;
                case "say":
                    Showing?.Invoke();
                    Terminal.Say(s.Str("text", ""));
                    if (s.Has("audio")) Speak(s.Str("audio"));
                    return;
            }
            if (!world) return;   // unknown operation from a newer server: skip it
            if (s.Op == "saves")
            {
                Showing?.Invoke();
                Terminal.Tool(s);
                if (Saves != null) Saves.Handle(s);
                if (Saves != null && Saves.Loading) _recap = null;      // what was built before it has gone
                return;
            }
            if (s.Op == "history")
            {
                Showing?.Invoke();
                Terminal.Tool(s);
                if (Saves != null) Saves.Retrace(s);
                return;
            }
            if (s.Op == "prefs")        // it is of no place, so the world and what is written down of it have no part in this
            {
                Showing?.Invoke();
                if (s.Str("act") != "applied") Terminal.Tool(s);
                if (Preferences != null) Preferences.Handle(s);
                return;
            }

            if (Terminal.State != TerminalState.Listening && Terminal.State != TerminalState.Building) Terminal.SetState(TerminalState.Building);
            bool firstLight = s.Op == "sky" && World.IsDark && _firstLight;
            Showing?.Invoke();
            Terminal.Tool(s);
            List<Statement> free = Free(s);
            foreach (Statement each in free) Build(each);
            if (free.Count == 0) return;
            _worldStatements++;
            Announce();
            _nextAt = Time.time + (firstLight ? 1.1f : Pace);

            if (firstLight)
            {
                // the signature moment: light enters the dark room
                _firstLight = false;
                Sfx.Play("reveal", World.Player.Eyes + World.Player.Look, 0.8f);
                if (Rig != null) { Rig.Haptic(true, 0.4f, 0.4f); Rig.Haptic(false, 0.4f, 0.4f); }
            }
            else
            {
                if (s.Op == "make") Sfx.Play("assemble", Terminal.transform.position, 0.5f);
                else Sfx.Play("blip", Terminal.transform.position, 0.35f, PitchFor(s.Op));
                if (Rig != null) Rig.Haptic(true, 0.15f, 0.03f);
            }
        }

        /// <summary>As much of a statement as is about nothing that is locked, and the user is told of the rest. A server that knows of locks has seen to that already.</summary>
        List<Statement> Free(Statement s)
        {
            if (_over) return new List<Statement>();
            var left = new List<string>();
            List<Statement> free = World.Locks.Within(s, left, out _over);
            if (left.Count == 0) return free;
            _held = true;
            SessionLog.Write("locked", "op", s.Op, "left", string.Join(", ", left));
            string them = string.Join(", ", left.ConvertAll(id => id.Replace('_', ' ')));
            Terminal.Note(_over ? "locked: " + them + ". This would have taken that away, so nothing more is built. Unlock it first, and ask again" : "locked, and left as it was: " + them);
            return free;
        }

        /// <summary>The world plays it, and it is written down.</summary>
        void Build(Statement s)
        {
            if (Saves != null && s.Op != "speak" && s.Op != "narrate") Saves.Mark();     // what is only said changes nothing
            if (s.Op == "clear") Unsay();
            if (_recap == null && !_current.IsEvent && _current.Recipient == null) _recap = new Recap(World);
            _recap?.Before(s);
            // (what has an id that is in use takes the place of what had it, even where it finds no room itself)
            bool over = s.Op == "ride" ? World.Vehicle != null && World.Vehicle.Riding : Saves != null && (s.Op == "spawn" || s.Op == "scatter" || s.Op == "give") && Saves.Ledger.Has(s.Str("id"));
            bool vain = s.Op == "remove" && Saves != null && !Saves.Ledger.Names(s.Str("id")) && World.Objects.Targets(s.Str("id")).Count == 0 && s.Str("id") != World.Structures.Id;
            World.Apply(s);
            bool landed = over || !vain && !World.Outcomes.Idle;
            if (landed)
            {
                _landed++;
                Landed?.Invoke(s);
            }
            _recap?.After(s, landed);
            if (Saves != null) Saves.Record(s);
        }

        /// <summary>The turn is over: what it made of the place is there to read, until another has changed it. One that did nothing leaves the one before it.</summary>
        void Recount(bool partial)
        {
            if (_recap == null) return;
            _recap.Close(partial);
            SessionLog.Write("recap", "partial", partial, "of", string.Join("; ", _recap.Whole()));
            if (!_recap.Idle) Terminal.SetRecap(_recap);
            _recap = null;
        }

        static float PitchFor(string op)
        {
            switch (op)
            {
                case "sky": return 0.75f;
                case "terrain": return 0.67f;
                case "make": return 0.84f;
                case "when": return 1.5f;
                case "spawn": return 1.0f;
                case "scatter": return 1.12f;
                case "give": return 1.33f;
                case "weather": return 1.26f;
                case "remove": case "clear": return 0.56f;
                default: return 0.94f;
            }
        }

        /// <summary>Lets the dark-room reveal play again after a reset.</summary>
        public void ResetFirstLight() { _firstLight = true; }
    }
}
