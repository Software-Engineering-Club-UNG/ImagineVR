using UnityEngine;

namespace ImagineVR
{
    /// <summary>What is heard and felt of a world being built, and of its news: the same for who plays alone and who plays in the Mac's world.</summary>
    public static class BuildFeel
    {
        /// <summary>A statement has done something. `firstLight`: light enters the dark room with it. `at`: where the terminal is.</summary>
        public static void Landed(Statement s, bool firstLight, World world, Rig rig, Vector3 at)
        {
            if (firstLight)
            {
                // the signature moment
                Sfx.Play("reveal", world.Player.Eyes + world.Player.Look, 0.8f);
                if (rig != null) { rig.Haptic(true, 0.4f, 0.4f); rig.Haptic(false, 0.4f, 0.4f); }
                return;
            }
            if (s.Op == "make") Sfx.Play("assemble", at, 0.5f);
            else Sfx.Play("blip", at, 0.35f, PitchFor(s.Op));
            if (rig != null) rig.Haptic(true, 0.15f, 0.03f);
        }

        /// <summary>News of the world: with its star, and a knock in both hands.</summary>
        public static void News(Terminal terminal, Rig rig, string text)
        {
            SessionLog.Write("event", "text", text);
            terminal.Event(text);
            rig.Haptic(true, 0.7f, 0.12f);
            rig.Haptic(false, 0.7f, 0.12f);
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
    }
}
