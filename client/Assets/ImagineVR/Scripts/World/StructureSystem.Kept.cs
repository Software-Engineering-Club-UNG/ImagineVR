using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    public sealed partial class StructureSystem
    {
        public void LeftDoors(List<object> open, List<object> shut)
        {
            foreach (var d in doors)
            {
                if (d.Value.WantsOpen) open.Add(d.Key);
                if (locked.Contains(d.Key)) shut.Add(d.Key);
            }
        }

        /// <summary>One door as it is in the world that this one shows: it swings there.</summary>
        public void KeepDoor(string id, bool open, bool shut)
        {
            if (!doors.TryGetValue(id, out StructureDoor door)) return;
            if (shut) locked.Add(id);
            else locked.Remove(id);
            if (door.WantsOpen != open) door.Set(open ? "open" : "close");
        }

        /// <summary>The light in these rooms is what the shaders draw by: another world's may have been, while it was built.</summary>
        public void Lit()
        {
            if (Active) PublishLighting();
            else Shader.SetGlobalInt("_ImRoomCount", 0);
        }

        /// <summary>Every door as it was left, at once and without a sound.</summary>
        public void KeepDoors(List<string> open, List<string> shut)
        {
            locked.Clear();
            foreach (var d in doors)
            {
                if (shut.Contains(d.Key)) locked.Add(d.Key);
                d.Value.Snap(open.Contains(d.Key));
            }
        }
    }
}
