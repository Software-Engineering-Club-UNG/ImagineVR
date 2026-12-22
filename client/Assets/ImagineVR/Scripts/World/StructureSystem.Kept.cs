using System.Collections.Generic;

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
