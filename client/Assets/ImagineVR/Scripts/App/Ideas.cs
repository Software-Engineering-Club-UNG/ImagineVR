using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    // ------------------------------------------------------------------ what to try next

    /// <summary>
    /// An empty prompt is the hardest part of a sandbox: the user has to think of something. So there is always one idea beside the talk hint, chosen from what the
    /// world is missing right now, and never the same one twice running. None of them is a feature: each is just a sentence the general machinery can already do.
    /// </summary>
    public sealed class Ideas
    {
        static readonly string[] Places =
        {
            "a pirate island at sunset", "a neon city in the rain", "a snowy village at night", "the moon, with a golf club",
            "a canyon to fly a dragon through", "a jungle temple", "a haunted graveyard", "an alien planet with two suns",
            "a medieval castle on a cliff", "the bottom of the ocean",
        };
        static readonly string[] ToHold = { "give me a flamethrower", "give me a lightsaber", "give me a bow", "give me a rocket launcher", "give me a giant hammer", "give me a paintbrush" };
        static readonly string[] ToRide = { "let me ride a dragon", "put me in a monster truck", "let me fly a jet", "let me ride a giant snail", "put me on a hoverboard", "let me drive a tank" };
        static readonly string[] Alive = { "fill it with dinosaurs", "send robots after me", "add a herd of deer", "make it rain frogs", "put whales in the sky" };
        static readonly string[] React = { "make them explode when hit", "make them turn gold when hit", "when I hit one, spawn two more", "make them burst into confetti" };
        static readonly string[] Twist = { "turn off gravity", "shrink me to mouse size", "make me a giant", "make it night", "make everything huge", "set up bowling", "add a storm", "build me a racetrack" };
        string _last;

        public string Next(World world, Rig rig, bool riding)
        {
            var pool = new List<string>();
            if (world.Unbuilt) pool.AddRange(Places);
            else
            {
                bool holding = rig.LeftGrabber.Held != null || rig.RightGrabber.Held != null;
                if (!holding) pool.AddRange(ToHold);
                if (!riding) pool.AddRange(ToRide);
                if (Creature.All.Count == 0) pool.AddRange(Alive);
                else if (world.Rules.Count == 0) { pool.AddRange(React); pool.AddRange(React); }   // the most fun, so the likeliest
                pool.AddRange(Twist);
            }
            pool.Remove(_last);
            return _last = pool[Random.Range(0, pool.Count)];
        }
    }
}
