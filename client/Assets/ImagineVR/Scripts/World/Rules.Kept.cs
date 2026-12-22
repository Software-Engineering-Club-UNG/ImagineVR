using System.Collections.Generic;

namespace ImagineVR
{
    public sealed partial class Rules
    {
        /// <summary>For a save: what has been used up, switched off or counted.</summary>
        public Dictionary<string, object> History()
        {
            var spent = new List<object>();
            var off = new List<object>();
            var fired = new Dictionary<string, object>();
            foreach (Rule r in _rules)
            {
                if (r.Spent) spent.Add(r.Id);
                if (r.Disabled) off.Add(r.Id);
                if (r.Times > 0 && r.Fired > 0) fired[r.Id] = (double)r.Fired;
            }
            return new Dictionary<string, object> { ["spent"] = spent, ["off"] = off, ["fired"] = fired };
        }

        public void Resume(Statement s)
        {
            List<string> spent = s.StrList("spent"), off = s.StrList("off");
            Dictionary<string, object> fired = s.Obj("fired");
            foreach (Rule r in _rules)
            {
                if (spent.Contains(r.Id)) r.Spent = true;
                r.Disabled = off.Contains(r.Id);
                if (fired != null && fired.TryGetValue(r.Id, out object n) && n is double d) r.Fired = (int)d;
            }
        }
    }
}
