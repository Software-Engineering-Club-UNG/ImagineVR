using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What a turn has made of the place, for the user to read: what is there that was not, what has changed, what has gone, and what
    /// is not as it was asked for. It is made here and from the place itself, before the turn and after it, so the numbers are those of
    /// what stands; the statements only say what of that is their doing, and not the game's or the user's own. Nobody is asked for it,
    /// and neither the server nor the AI is told: they have Outcomes.
    /// </summary>
    public sealed class Recap
    {
        /// <summary>It was stopped, or came to an end before its time.</summary>
        public bool Partial { get; private set; }
        public readonly List<string> Built = new List<string>(), Set = new List<string>(), Changed = new List<string>(), Removed = new List<string>();
        /// <summary>What is not as it was asked for: in a word or two, and all that there is to say of it.</summary>
        public readonly List<(string Brief, string Whole)> Amiss = new List<(string, string)>();

        /// <summary>Nothing came of the turn: there is nothing to tell but what it did not do.</summary>
        public bool Idle => Built.Count + Set.Count + Changed.Count + Removed.Count == 0 && !_instead;
        bool _instead;      // something stands for what there is not: that is not what was built, and is told with what is amiss

        struct Some { public string Name; public int Count; }

        sealed class Lack
        {
            public string Id;           // of what is there all the same, another thing or fewer of it: when that has gone too, nothing is said of it
            public bool Instead;
            public string Brief, Whole;
        }

        readonly World _world;
        readonly bool _amiss;
        readonly Dictionary<string, Some> _before;
        readonly HashSet<string> _touched = new HashSet<string>();
        readonly Dictionary<string, Lack> _lacks = new Dictionary<string, Lack>();
        readonly List<string> _order = new List<string>();      // of what is lacking, as it came up
        Dictionary<string, Some> _was;      // what stood before the statement being played, when that takes away

        /// <summary>A turn is about to change the place for the first time.</summary>
        /// <param name="amiss">Whether this world knows what became of each statement. One that only shows another's doesn't.</param>
        public Recap(World world, bool amiss = true)
        {
            _amiss = amiss;
            _world = world;
            _before = Standing();
        }

        public void Before(Statement s) { _was = s.Op == "remove" || s.Op == "clear" ? Standing() : null; }

        /// <summary>The world has played the statement, and `Outcomes` knows what became of it. `landed`: something did.</summary>
        public void After(Statement s, bool landed)
        {
            if (s.Op == "modify" && s.Fields.ContainsKey("locked")) return;     // it is as it was
            if (_amiss) Lacks(s, _world.Outcomes.Last);
            if (!landed) return;
            if (_was != null)
            {
                Dictionary<string, Some> now = Standing();
                bool any = false;
                foreach (string id in _was.Keys) if (!now.ContainsKey(id)) any |= _touched.Add(id);
                if (s.Op == "clear") Set.Clear();
                else if (!any) Once(Removed, Words(s.Str("id")));      // a rule, a zone: nothing that stands
                return;
            }
            string sets = Setting(s.Op), own = s.Str("id") ?? s.AutoId;
            if (sets != null) Once(Set, sets);
            switch (s.Op)
            {
                case "spawn": case "scatter": case "give": _touched.Add(Root(own)); break;
                case "road": _touched.Add("road:" + s.Str("id", "road")); break;
                case "structure": _touched.Add("structure"); break;
                case "ride": _touched.Add("ride"); break;
                case "modify":
                    if (own == "ride") _touched.Add("ride");
                    if (s.Changed != null) foreach (string id in s.Changed.Keys) _touched.Add(Root(id));
                    break;
                case "make":        // what stood and is one of these is another now
                    AssetDef made = Library.Asset(Maker.NameOf(s));
                    if (made == null) break;
                    foreach (Group g in _world.Objects.Groups) if (g.Asset == made.Id) _touched.Add(Root(g.Id));
                    foreach (Prop p in _world.Props.All) if (p != null && p.Def.Id == made.Id && p.GroupId != null) _touched.Add(Root(p.GroupId));
                    foreach (Creature c in Creature.All) if (c != null && c.Def.Id == made.Id && c.GroupId != null) _touched.Add(Root(c.GroupId));
                    break;
            }
            if (s.Moved != null) foreach (string id in s.Moved.Keys) _touched.Add(Root(id));
        }

        /// <summary>What it came to, now that the turn is over.</summary>
        public void Close(bool partial)
        {
            Partial = partial;
            Dictionary<string, Some> now = Standing();
            var built = new List<Some>();
            var changed = new List<Some>();
            var removed = new List<Some>();
            var instead = new HashSet<string>();
            foreach (Lack lack in _lacks.Values) if (lack.Instead && now.ContainsKey(lack.Id)) instead.Add(lack.Id);
            _instead = instead.Count > 0;
            foreach (KeyValuePair<string, Some> each in now) if (_touched.Contains(each.Key) && !instead.Contains(each.Key)) Add(_before.ContainsKey(each.Key) ? changed : built, each.Value);
            foreach (KeyValuePair<string, Some> each in _before) if (_touched.Contains(each.Key) && !now.ContainsKey(each.Key)) Add(removed, each.Value);
            Tell(built, Built);
            Tell(changed, Changed);
            Tell(removed, Removed);
            foreach (string key in _order)
                if (_lacks.TryGetValue(key, out Lack lack) && (lack.Id == null || now.ContainsKey(lack.Id))) Amiss.Add((lack.Brief, lack.Whole));
        }

        static void Once(List<string> list, string one) { if (!list.Contains(one)) list.Add(one); }

        static void Add(List<Some> to, Some one)
        {
            int i = to.FindIndex(o => o.Name == one.Name);
            if (i < 0) to.Add(one); else to[i] = new Some { Name = one.Name, Count = to[i].Count + one.Count };
        }

        static void Tell(List<Some> from, List<string> to) { foreach (Some one in from) to.Add(one.Count > 1 ? one.Name + " ×" + one.Count : one.Name); }

        /// <summary>What became of the statement, where that is not what it asked for. What was said of the same thing before is no longer so.</summary>
        void Lacks(Statement s, Outcomes.Result result)
        {
            if (s.Op == "remove") return;       // it is not there, which is what was wanted
            bool stands = s.Op == "spawn" || s.Op == "scatter" || s.Op == "give" || s.Op == "structure";
            string id = s.Str("id") ?? s.AutoId, key = (stands ? "thing" : s.Op) + ":" + id;
            foreach (string old in stands ? new[] { key, "modify:" + id } : new[] { key }) { _order.Remove(old); _lacks.Remove(old); }
            string asked = s.Has("asset") ? Called(s.Str("name"), s.Str("asset"), id) : Words(id ?? s.Op);
            Lack lack;
            if (result.Did == "failed" || result.Did == "skipped")
            {
                string how = stands ? " left out" : " not changed";
                lack = new Lack { Brief = asked + how, Whole = asked + " was" + how + ": " + (result.Fault ? "something went wrong with it" : ToThem(result.Why)) };
            }
            else if (result.Did == "instead")
            {
                string shown = result.Used == "cube" ? "a plain block" : Words(result.Used);
                lack = new Lack { Id = Root(id), Instead = true, Brief = asked + " shown as " + shown, Whole = "there is no " + Words(s.Str("asset")) + " to be had, so it is shown as " + shown };
            }
            else if (result.Stand >= 0)
            {
                int of = s.Int("count", 12);
                lack = new Lack { Id = Root(id), Brief = result.Stand + " of " + of + " " + asked, Whole = "only " + result.Stand + " of the " + of + " " + asked + " found room" };
            }
            else return;
            _lacks[key] = lack;
            _order.Add(key);
        }

        /// <summary>A reason as Outcomes has it, which is written for the AI, as it is said to the one it speaks of.</summary>
        static string ToThem(string why) => (why ?? "").Replace("the user stands", "you stand").Replace("beside them", "beside you").Replace("it was not moved: ", "").Replace(" What was here before still is", "");

        /// <summary>What there is one of, and is not a thing.</summary>
        static string Setting(string op)
        {
            switch (op)
            {
                case "sky": case "light": case "weather": case "fog": return op;
                case "terrain": case "sculpt": return "ground";
                case "ambience": case "music": return "sound";
                case "physics": return "gravity";
                case "player": return "you";
                case "fx": return "effects";
                case "joint": return "joints";
                case "door": return "doors";
                case "var": case "hud": case "stage": case "zone": case "when": case "story": return "the game";
                default: return null;
            }
        }

        static string Root(string id)
        {
            int dot = id != null ? id.IndexOf('.') : -1;
            return dot > 0 ? id.Substring(0, dot) : id ?? "";
        }

        /// <summary>Everything that stands, by its id: what it is called and how many of it there are. The pieces of one sculpture are one thing.</summary>
        Dictionary<string, Some> Standing()
        {
            var all = new Dictionary<string, Some>();
            void Count(string id, string name, string asset, int count)
            {
                if (string.IsNullOrEmpty(id) || count == 0 || id == "shot" || id.StartsWith(World.Cover, StringComparison.Ordinal)) return;
                string root = Root(id);
                if (root != id) { all[root] = new Some { Name = Words(root), Count = 1 }; return; }
                all.TryGetValue(id, out Some there);
                all[id] = new Some { Name = there.Name ?? Called(name, asset, id), Count = there.Count + count };
            }
            foreach (Group g in _world.Objects.Groups)
            {
                int travelling = 0;
                foreach (GameObject extra in g.Extras) if (extra != null && extra.TryGetComponent(out Mover _)) travelling++;
                Count(g.Id, g.Source?.Str("name"), g.Asset, g.Items.Count + travelling);
            }
            foreach (Creature c in Creature.All)
                if (c != null && !c.Finished && c.transform.IsChildOf(_world.transform)) Count(c.GroupId, _world.Objects.Get(c.GroupId)?.Source?.Str("name"), c.Def.Id, 1);
            foreach (Prop p in _world.Props.All) if (p != null) Count(p.GroupId, null, p.Def.Id, 1);
            if (_world.Roads != null) foreach (KeyValuePair<string, string> road in _world.Roads.Kinds()) Count("road:" + road.Key, road.Value == "dirt" ? "dirt road" : road.Value, null, 1);
            if (_world.Structures.Active) Count("structure", Words(_world.Structures.Id ?? "building"), null, 1);
            if (_world.Vehicle != null && _world.Vehicle.Riding) Count("ride", Words(_world.Vehicle.Asset) + " to ride", null, 1);
            else if (_world.Follows && _world.Ridden != null) Count("ride", Words(_world.Ridden.Def.Id) + " to ride", null, 1);
            return all;
        }

        /// <summary>What someone would call a thing: by its own name, or what it is; and a plain shape is a part of something, which its id says.</summary>
        static string Called(string name, string asset, string id)
        {
            if (!string.IsNullOrEmpty(name)) return Terminal.Plain(name);
            AssetDef def = asset != null ? Library.FindAsset(asset) : null;
            return Words(def != null && def.Primitive && !string.IsNullOrEmpty(id) ? id : asset ?? id);
        }

        /// <summary>An id as words: without the mark of the call that wrote it, and which of several it is.</summary>
        static string Words(string id)
        {
            string words = (id ?? "").Replace('_', ' ').Trim();
            foreach (string mark in new[] { "d ", "p ", "own " }) if (words.StartsWith(mark, StringComparison.Ordinal) && words.Length > mark.Length + 1) words = words.Substring(mark.Length);
            string bare = words.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').Trim();
            return Terminal.Plain(bare.Length > 0 ? bare : words);
        }

        // ------------------------------------------------------------------ as it is read

        /// <summary>What was done, in one line of no more than so many letters; `all` when nothing had to be left out of it.</summary>
        public string Brief(int room, out bool all) => Fit(room, out all, most => string.Join(" · ", Parts(most)));

        /// <summary>And what is not as it was asked for. Empty when everything is.</summary>
        public string Lacking(int room, out bool all) => Fit(room, out all, most => Listed(Amiss.ConvertAll(each => each.Brief), most));

        static string Fit(int room, out bool all, Func<int, string> said)
        {
            const int most = 12;
            string whole = said(int.MaxValue), text = whole;
            for (int n = most; n > 0 && text.Length > room; n--) text = said(n);
            all = text == whole && text.Length <= room;
            return text.Length <= room ? text : text.Substring(0, Mathf.Max(0, room - 3)) + "...";
        }

        static string Listed(List<string> list, int most) => list.Count <= most ? string.Join(", ", list) : string.Join(", ", list.GetRange(0, most)) + ", +" + (list.Count - most);

        List<string> Parts(int most)
        {
            var parts = new List<string>();
            void Say(string what, List<string> list) { if (list.Count > 0) parts.Add(what + " " + Listed(list, most)); }
            Say("built", Built);
            Say("set", Set);
            Say("changed", Changed);
            Say("removed", Removed);
            if (parts.Count == 0) parts.Add("nothing just as asked");
            return parts;
        }

        /// <summary>All of it, a line for each kind.</summary>
        public List<string> Whole()
        {
            List<string> lines = Parts(int.MaxValue);
            foreach ((string Brief, string Whole) each in Amiss) lines.Add(each.Whole);
            return lines;
        }
    }
}
