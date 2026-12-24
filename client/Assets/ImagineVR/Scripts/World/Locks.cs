using System;
using System.Collections.Generic;

namespace ImagineVR
{
    /// <summary>
    /// The things that are to stay as they are until the user says otherwise (`locks-v1`). A `modify` with `locked` says which: it is
    /// kept with the thing's own statement, in every save, and goes when the thing does. The server holds each builder to it before
    /// anything is sent (imagine/locks.py). This is the last word on it, for a server that knows nothing of locks: what a turn is about
    /// to do is cut down to what is not locked. What the game's own rules and the user's hands do to a thing is nobody's business here.
    /// </summary>
    public sealed class Locks
    {
        readonly World _world;

        public Locks(World world) { _world = world; }

        /// <summary>What is locked here, by the ids of whole things: `castle` is `castle.flag` as well.</summary>
        public HashSet<string> Held()
        {
            var held = new HashSet<string>();
            void Look(string id) { if (id != null && _world.Objects.SourceOf(id)?.Flag("locked") == true) held.Add(Whole(id)); }
            foreach (Group g in _world.Objects.Groups) if (!g.Removing) Look(g.Id);
            foreach (Prop p in _world.Props.All) if (p != null) Look(p.GroupId);
            foreach (Creature c in Creature.All) if (c != null) Look(c.GroupId);
            return held;
        }

        static string Whole(string id)
        {
            int dot = id.IndexOf('.');
            return dot > 0 ? id.Substring(0, dot) : id;
        }

        /// <summary>
        /// As much of a statement as is about nothing that is locked, and in `left` what it was about that is. `over`: it would have
        /// taken that away with all the rest, and whatever follows it was written for the place there would be then.
        /// </summary>
        public List<Statement> Within(Statement s, List<string> left, out bool over)
        {
            HashSet<string> held = Held();
            var free = new List<Statement>();
            string id = s.Str("id");
            over = false;
            bool Holds(string one) => one != null && held.Contains(Whole(one));
            void Leave(string one) { if (Holds(one) && !left.Contains(Whole(one))) left.Add(Whole(one)); }
            void Rooms() { foreach (string one in held) if (_world.Objects.Targets(one).Exists(piece => _world.Objects.SourceOf(piece)?.Has("room") == true)) Leave(one); }
            switch (held.Count > 0 ? s.Op : "")
            {
                case "spawn": case "scatter": case "give": Leave(id); break;
                case "make": foreach (string one in held) if (MadeOf(one, Maker.NameOf(s))) Leave(one); break;
                case "joint": Leave(s.Str("a")); Leave(s.Str("to")); break;
                case "clear": foreach (string one in held) Leave(one); over = true; break;
                case "structure": Rooms(); over = left.Count > 0; break;
                case "remove" when _world.Structures.Active && id == _world.Structures.Id: Rooms(); over = left.Count > 0; break;
                case "arrange":
                {
                    List<string> all = s.StrList("ids"), others = all.FindAll(one => !Holds(one));
                    foreach (string one in all) Leave(one);
                    if (left.Count > 0 && others.Count > 2) free.Add(With(s, "ids", others.ConvertAll(one => (object)one)));
                    break;
                }
                case "remove": case "modify":
                {
                    if (id == null || id == "ride" && s.Op == "modify" || s.Fields.ContainsKey("locked")) break;
                    List<string> all = _world.Objects.Targets(id), others = all.FindAll(one => !Holds(one));
                    foreach (string one in all) Leave(one);
                    // (what is said of a thing is said of its pieces, and not to be said twice)
                    if (left.Count > 0) foreach (string one in others) if (!others.Exists(o => one.StartsWith(o + ".", StringComparison.Ordinal))) free.Add(With(s, "id", one));
                    break;
                }
            }
            if (left.Count == 0) free.Add(s);
            return free;
        }

        static Statement With(Statement s, string key, object value) =>
            new Statement { Op = s.Op, Fields = new Dictionary<string, object>(s.Fields) { [key] = value }, Turn = s.Turn, Line = s.Line };

        /// <summary>Is a thing, or a piece of it, one of these, or made with one for a part?</summary>
        bool MadeOf(string id, string name)
        {
            var kinds = new HashSet<string> { name };
            for (int n = 0; n != kinds.Count;)
            {
                n = kinds.Count;
                foreach (AssetDef def in Library.AssetList) if (def.Made && def.Uses.Overlaps(kinds)) kinds.Add(def.Id);
            }
            foreach (Group g in _world.Objects.Groups) if (Whole(g.Id) == id && kinds.Contains(g.Asset)) return true;
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId != null && Whole(p.GroupId) == id && kinds.Contains(p.Def.Id)) return true;
            foreach (Creature c in Creature.All) if (c != null && c.GroupId != null && Whole(c.GroupId) == id && kinds.Contains(c.Def.Id)) return true;
            return false;
        }
    }
}
