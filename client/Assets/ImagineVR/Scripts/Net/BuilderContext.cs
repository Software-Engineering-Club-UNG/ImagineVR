using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>What either client knows about the player and the world when asking the builder.</summary>
    public readonly struct BuilderContext
    {
        public const int MostSaid = 6500;
        readonly string _state, _play, _history;
        readonly bool _built;
        readonly Func<int, string, int, string> _outcomes;

        public BuilderContext(string state, string play, string history, bool built, Func<int, string, int, string> outcomes = null) =>
            (_state, _play, _history, _built, _outcomes) = (state, play, history, built, outcomes);

        public void Write(Action<string, string> header, string pose, int turn, string session, int reserved = 0)
        {
            void Set(string name, string value) { if (!string.IsNullOrEmpty(value)) header(name, value); }
            string state = Ascii(_state, 1800), play = Ascii(_play, 900);
            Set("X-User-Pose", pose);
            Set("X-User-State", state);
            Set("X-Play-State", play);
            Set("X-History", _history);
            Set("X-Session-Expected", _built ? "yes" : null);
            Set("X-Outcomes", Outcomes(turn, session, MostSaid - state.Length - play.Length - reserved));
        }

        public string Outcomes(int turn, string session, int most = MostSaid) => _outcomes?.Invoke(turn, session, most);

        static string Ascii(string text, int most)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var plain = new StringBuilder(Math.Min(most, text.Length));
            foreach (char letter in text)
            {
                if (letter >= 32 && letter < 127) plain.Append(letter);
                if (plain.Length >= most) break;
            }
            return plain.ToString();
        }

        /// <summary>World metres and heading. A lost head supplies no position.</summary>
        public static BuilderPosition Where(World world, Rig rig, long generation = 0, long ride = 0, uint cut = 0)
        {
            if (world.Unbuilt) return new BuilderPosition("home", generation, ride, cut);
            if (!world.Player.Here) return new BuilderPosition(null, generation, ride, cut);
            Vector3 p = world.Player.Eyes, look = world.Player.Look;
            look.y = 0f;
            float yaw = look.sqrMagnitude > 0.01f ? Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg : rig.transform.eulerAngles.y;
            string pose = string.Format(CultureInfo.InvariantCulture, "{0:0.00},{1:0.00},{2:0.0}", p.x, p.z, yaw);
            return new BuilderPosition(pose, generation, ride, cut, world.Structures.Id, world.Structures.CurrentRoom(p));
        }

        public static string State(World world, Rig rig, Saves saves, BuilderPosition place)
        {
            var parts = new List<string>();
            Prop left = rig.LeftGrabber != null ? rig.LeftGrabber.Held : null, right = rig.RightGrabber != null ? rig.RightGrabber.Held : null;
            if (right != null) parts.Add("holding " + right.Def.Id + " in the right hand");
            if (left != null) parts.Add("holding " + left.Def.Id + " in the left hand");
            if (left == null && right == null) parts.Add("hands empty");
            var waiting = new List<string>();
            foreach (Prop p in world.Props.All) if (p != null && p.Given && !p.Held && !waiting.Contains(p.Def.Id)) waiting.Add(p.Def.Id);
            if (waiting.Count > 0) parts.Add("within reach, not yet taken: " + string.Join(", ", waiting));
            parts.Add(world.Vehicle != null && world.Vehicle.Riding ? "riding " + world.Vehicle.Asset : "on foot");
            if (world.Rules.Score != 0) parts.Add("score " + world.Rules.Score);
            if (place.Header != null && world.Player.Here) parts.Add(place.Interior(world.Structures, world.Player.Eyes));
            if (saves?.Summary != null) parts.Add(saves.Summary);
            if (saves?.Asking != null) parts.Add(saves.Asking);
            return string.Join("; ", parts);
        }
    }

    /// <summary>A hosted pose and the discontinuities across which it stops describing the wearer.</summary>
    public readonly struct BuilderPosition
    {
        public readonly string Header;
        readonly string _structure, _room;
        readonly long _generation, _ride;
        readonly uint _cut;

        public BuilderPosition(string pose, long generation, long ride, uint cut, string structure = null, string room = null) =>
            (Header, _generation, _ride, _cut, _structure, _room) = (pose, generation, ride, cut, structure, room);

        public BuilderPosition For(BuilderPosition spoken) => Header != null && Header != "home" && spoken.Header != null && spoken.Header != "home" &&
            (_generation, _ride, _cut) == (spoken._generation, spoken._ride, spoken._cut) ? spoken : this;

        public string Interior(StructureSystem structures, Vector3 eyes) => _structure == structures.Id ? structures.ContextForRoom(_room) : structures.Context(eyes);
    }
}
