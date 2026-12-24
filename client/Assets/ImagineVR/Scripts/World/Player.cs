using System;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Who plays here, and the one way to ask where they are. There may be nobody: no headset has come yet, it has gone
    /// again, or it does not know where it is. Nobody is not somebody at the middle of the place, where a camera is that
    /// has not been moved yet; and somebody may well stand there.
    ///
    /// `Here` is asked before anything happens to them or because of them. With nobody here nothing is entered or left,
    /// come near, chased, looked at, aimed at or hurt, and what they were in they still are in, so that coming back is no
    /// arrival and earns nothing. `Eyes` always has an answer, the last there was, for what has to be measured from
    /// somewhere whether or not anyone is here: how much detail is drawn, where a storm is, where a sound comes from.
    /// </summary>
    public sealed class Player
    {
        readonly World _world;
        Vector3 _eyes = new Vector3(0f, 1.6f, 0f), _look = Vector3.forward;
        bool _missed;               // a saved place was put up while nobody was here
        int _backAt = -1000;

        /// <summary>Whether what `World.Head` says is where they are, asked of whoever moves it. Null: it always is.</summary>
        public Func<bool> Tracked;

        public Player(World world) { _world = world; }

        /// <summary>There is somebody, and it is known where.</summary>
        public bool Here => _world.Head != null && (Tracked == null || Tracked());

        /// <summary>Where their eyes are; with nobody here, where they were last, and before anyone has come over the middle of the place.</summary>
        public Vector3 Eyes => Here ? _world.Head.position : _eyes;

        /// <summary>Which way they look, or did last.</summary>
        public Vector3 Look => Here ? _world.Head.forward : _look;

        /// <summary>
        /// They are only just back, and a saved place was put up while they were away: where they are now is where they
        /// were left in it, and nothing they are found in or next to has been reached by them.
        /// </summary>
        public bool JustBack => Time.frameCount - _backAt < 8;      // as long as it takes every rule to have looked once

        /// <summary>Once a frame, before anything asks.</summary>
        public void Tick()
        {
            if (!Here) { _missed |= _world.Restoring; return; }
            _eyes = _world.Head.position;
            _look = _world.Head.forward;
            if (!_missed) return;
            _missed = false;
            _backAt = Time.frameCount;
            _world.Rules.Changed();
        }
    }
}
