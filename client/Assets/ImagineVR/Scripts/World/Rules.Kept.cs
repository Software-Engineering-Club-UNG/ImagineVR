using System;
using System.Collections.Generic;
using UnityEngine;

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

        // ------------------------------------------------------------------ what has been put off

        /// <summary>The most that is written down of it, in characters: a rule may say a great deal, and a place must not be too big to save for what is only about to happen in it.</summary>
        const int MaxKept = 64 * 1024;

        /// <summary>
        /// For a save: what has been put off and not done yet, in the order it is due. Each brings the action itself, as the
        /// rule it is from may be gone by then; the play time that is left of its delay; where it was written from; and whom
        /// it is about, as `whose` puts it. Of more than there is room for it is the last that is left out, so that
        /// what is kept is still done in its order.
        /// </summary>
        public List<object> Waiting(Func<Subject, Dictionary<string, object>> whose)
        {
            var list = new List<object>();
            int size = 0;
            foreach (Pending p in _pending)
            {
                var one = new Dictionary<string, object> { ["in"] = (double)Mathf.Max(p.At - Time.time, 0f), ["do"] = p.Action, ["who"] = whose(p.Subject) };
                if (p.Frame != Pose.identity) one["frame"] = new List<object> { (double)p.Frame.position.x, (double)p.Frame.position.z, (double)p.Frame.rotation.eulerAngles.y };
                size += MiniJson.Serialize(one).Length;
                if (size > MaxKept) break;
                list.Add(one);
            }
            return list;
        }

        /// <summary>
        /// What was waiting when the place was left, or noted for an undo, waits again for what was left of it.
        ///
        /// It is part of how the place was, like the score, and an undo puts it back in the same way. So what the turn
        /// that is undone had put off goes with its rules; what was put off by a rule which that turn took away is there
        /// again, like the rule; and what was waiting then and has been done since is done again, because what it did has
        /// just been taken back with everything else: the throw is not counted, and the ball not given, until it is.
        /// </summary>
        public void Await(Statement kept, Func<Dictionary<string, object>, Subject> whom)
        {
            foreach (Creature c in Creature.All) c.Awaited = false;      // unless a `respawn` below is for it
            if (kept == null) return;
            foreach (Dictionary<string, object> one in kept.ObjList("list"))
            {
                Statement s = Statement.Wrap(one);
                Dictionary<string, object> action = s.Obj("do"), who = s.Obj("who");
                if (action == null || who == null || !(one.TryGetValue("in", out object left) && left is double)) continue;
                Statement a = Statement.Wrap(action);
                if (a.Str("act") == null) continue;
                // there is never more left of a delay than all of it
                float wait = Mathf.Clamp(s.Num("in"), 0f, Mathf.Max(a.Num("delay"), 0f));
                PutOff(new Pending { At = Time.time + wait, Action = action, Subject = whom(who), Frame = s.Frame() });
            }
        }

        /// <summary>Not a moment of any delay goes by while a place is being put back.</summary>
        void Hold(float dt)
        {
            for (int i = 0; i < _pending.Count; i++)
            {
                Pending p = _pending[i];
                p.At += dt;
                _pending[i] = p;
            }
        }
    }
}
