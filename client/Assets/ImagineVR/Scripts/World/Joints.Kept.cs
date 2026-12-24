using System.Collections.Generic;

namespace ImagineVR
{
    public sealed partial class Joints
    {
        /// <summary>For a save: which links of each joint still hold, by joint id.</summary>
        public Dictionary<string, object> Holds()
        {
            var all = new Dictionary<string, object>();
            foreach (Entry e in _entries)
            {
                if (!e.Built) continue;
                var links = new List<object>();
                foreach (Link link in e.Links) links.Add((double)link.Order);
                all[e.Id] = links;
            }
            return all;
        }

        /// <summary>The same as each comes to be built: only the links that hold in the world that this one shows.</summary>
        public void Hold(Dictionary<string, List<object>> holds)
        {
            foreach (Entry e in _entries)
            {
                if (!e.Built || !holds.TryGetValue(e.Id, out List<object> links) || links.Count >= e.Links.Count) continue;
                for (int i = e.Links.Count - 1; i >= 0; i--) if (!links.Contains((double)e.Links[i].Order)) Drop(e, i);
            }
        }

        /// <summary>Lets go of what had snapped, and takes away what had been cut.</summary>
        public void Keep(Dictionary<string, object> holds)
        {
            for (int n = _entries.Count - 1; n >= 0; n--)
            {
                Entry e = _entries[n];
                if (!holds.TryGetValue(e.Id, out object v) || !(v is List<object> links)) { Cut(e.Id); continue; }
                for (int i = e.Links.Count - 1; i >= 0; i--)
                    if (!links.Contains((double)e.Links[i].Order)) Drop(e, i);
            }
            Draw();
        }
    }
}
