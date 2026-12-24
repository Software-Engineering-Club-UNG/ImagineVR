using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    public sealed partial class PlaySystem
    {
        /// <summary>How far the game has got, for a save.</summary>
        public Dictionary<string, object> Progress()
        {
            var vars = new Dictionary<string, object>();
            foreach (string name in _order) vars[name] = _vars[name];
            var all = new Dictionary<string, object> { ["vars"] = vars, ["objective"] = Objective };
            if (Stage != null) { all["stage"] = Stage; all["elapsed"] = (double)(Time.time - _stageStarted); all["goal"] = _goal; }
            if (PlayerMax > 0f) { all["hp"] = (double)PlayerHealth; all["max"] = (double)PlayerMax; }
            if (_deadUntil > 0f) all["down"] = (double)Mathf.Max(_deadUntil - Time.time, 0f);
            if (Checkpoint != Vector3.zero) all["checkpoint"] = new List<object> { (double)Checkpoint.x, (double)Checkpoint.y, (double)Checkpoint.z };
            // (an older headset reads the same place, and it is what it takes it for)
            if (all.ContainsKey("checkpoint") && !_asEyes) all["feet"] = true;
            return all;
        }

        /// <summary>By how much a counter changes in a second by itself.</summary>
        public double RateOf(string name) => _defs.TryGetValue(name, out VarDef d) ? d.Rate : 0.0;

        /// <summary>Puts the numbers back as they were: nothing is announced, entered or won again.</summary>
        public void Resume(Statement s)
        {
            Dictionary<string, object> vars = s.Obj("vars");
            if (vars != null)
                foreach (KeyValuePair<string, object> pair in vars)
                {
                    object value = pair.Value;
                    if (value is double n) value = double.IsNaN(n) ? 0.0 : Math.Min(Math.Max(n, -1e11), 1e11);     // as Set holds it
                    else if (!(value is string || value is bool)) continue;
                    if (!_vars.ContainsKey(pair.Key)) _order.Add(pair.Key);
                    _vars[pair.Key] = value;
                }
            string stage = s.Str("stage");
            if (stage != null && _stages.ContainsKey(stage)) { Stage = stage; _stageStarted = Time.time - s.Num("elapsed"); }
            else if (stage == null) Stage = null;       // theirs was taken away: the first of the others began as it was put back, and is not to
            Objective = s.Str("objective", "");
            // (a save from before this was written has the goal itself to go by)
            _goal = Stage != null && s.Flag("goal", Objective.Length > 0 && Objective == _stages[Stage].Goal);
            if (s.Has("max")) { PlayerMax = s.Num("max"); PlayerHealth = Mathf.Clamp(s.Num("hp", PlayerMax), 0f, PlayerMax); }
            if (s.TryVec3("checkpoint", out Vector3 at))
            {
                Checkpoint = at;
                _asEyes = !s.Flag("feet");
            }
            // Whoever had fallen has paid for it, and lies there for what was left of it. A save from before that was
            // written says only that they have no health: nothing else would ever get them up.
            _deadUntil = PlayerMax > 0f && PlayerHealth <= 0f ? Time.time + Mathf.Clamp(s.Num("down", Fallen), 0f, Fallen) : -1f;
            Forget();
            _world.Rules.Changed();
            if (Hud != null) Hud.Changed();
        }

        /// <summary>What has moved or tipped is taken as it now lies: no `tip` or `rest` for having been put there.</summary>
        public void Forget() => _tracks.Clear();
    }
}
