using UnityEngine;

namespace ImagineVR
{
    // ------------------------------------------------------------------ the terminal gets out of the way

    /// <summary>
    /// The window is for watching a reply being written and a place being built. Once that is done it is a board hung in front of whatever was just made, so it folds
    /// itself down to its status strip: a few seconds after the last word has been typed, or at once when the user starts doing something. The strip is where listening
    /// and thinking show, so talking does not bring the window back; the first line of a reply does. In the dark room there is nothing else to look at and it stays
    /// open. The fold button still works: what the user chooses with it stands until the next reply has come and gone. While they read back in it (ReadBack) it stays,
    /// and that button takes them to the latest line first. Who plays alone and who plays in the Mac's world share this.
    /// </summary>
    public sealed class Folding
    {
        const float ReadSeconds = 4f;
        float _foldAt = -1f, _endedAt;
        bool _chosen;

        /// <summary>There is something of a reply to read or watch.</summary>
        public void Showing(Terminal terminal)
        {
            _foldAt = -1f;
            if (!_chosen) terminal.SetCollapsed(false);
        }

        /// <summary>A turn is over.</summary>
        public void Ended()
        {
            _chosen = false;
            _endedAt = Time.time;
            _foldAt = Time.time + ReadSeconds;
        }

        /// <summary>Something is told that belongs to no reply: there is time to read it, as after one.</summary>
        public void Told(Terminal terminal)
        {
            Showing(terminal);
            Ended();
        }

        public void Reset()
        {
            _foldAt = -1f;
            _chosen = false;
        }

        /// <summary>Once a frame. `holds`: something beside it waits for them, and it stays where it is until that has gone.</summary>
        public void Tick(Terminal terminal, Rig rig, bool busy, bool dark, bool holds = false)
        {
            if (terminal.Reading)
            {
                if (rig.FoldPressed) terminal.Latest();
                _endedAt = Time.time;       // the time to read what has just ended begins when they are back
                if (_foldAt >= 0f) _foldAt = _endedAt + ReadSeconds;
                return;
            }
            if (rig.FoldPressed && !ImagineApp.Typing)
            {
                terminal.Toggle();
                _chosen = true;
                _foldAt = -1f;
            }
            if (_foldAt < 0f || busy || holds) return;
            // nothing built to get out of the way of, or something wrong they should read
            if (dark || terminal.State == TerminalState.Problem) { _foldAt = -1f; return; }
            if (terminal.Printing) _foldAt = Mathf.Max(_foldAt, Time.time + ReadSeconds);
            if (Time.time < _foldAt && rig.ActedAt <= _endedAt) return;
            _foldAt = -1f;
            terminal.SetCollapsed(true);
        }
    }
}
