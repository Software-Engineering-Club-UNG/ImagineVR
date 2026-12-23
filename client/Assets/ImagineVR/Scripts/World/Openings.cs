using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The body of a thing that can be gone through: an arch, a tunnel, a table, a hoop, a hut with a
    /// doorway. One box round all of such a thing fills the way through it, so its body is a few boxes
    /// round what it is built of. Anything else keeps the one box: this says nothing about it.
    /// </summary>
    public static class Openings
    {
        /// <summary>The most boxes one body is made of.</summary>
        public const int Most = 12;
        const int Considered = 40;      // what the search looks at: more pieces than this are first joined to their neighbours
        const int Kept = 3;

        /// <summary>The boxes for a thing built of these pieces, or null when no way leads into it.</summary>
        public static List<Bounds> Shapes(List<Bounds> pieces)
        {
            if (pieces == null || pieces.Count < 2) return null;
            Bounds all = pieces[0];
            foreach (Bounds b in pieces) all.Encapsulate(b);
            float largest = Mathf.Max(all.size.x, Mathf.Max(all.size.y, all.size.z));
            if (largest < 0.0001f) return null;

            var boxes = new List<Bounds>();
            float thin = Mathf.Min(0.05f, largest * 0.08f);
            foreach (Bounds b in pieces)
            {
                if (Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z)) < largest * 0.04f) continue;     // a knob, a rivet, a lantern
                boxes.Add(new Bounds(b.center, Vector3.Max(b.size, Vector3.one * thin)));
            }
            for (int i = boxes.Count - 1; i >= 0; i--)
                for (int j = 0; j < boxes.Count; j++)
                    if (j != i && Within(boxes[i], boxes[j])) { boxes.RemoveAt(i); break; }
            if (boxes.Count < 2) return null;
            if (boxes.Count > 200)
            {
                boxes.Sort((a, b) => Volume(b).CompareTo(Volume(a)));
                boxes.RemoveRange(200, boxes.Count - 200);
            }
            all = boxes[0];
            foreach (Bounds b in boxes) all.Encapsulate(b);
            Join(boxes, Considered, null, 0f);

            List<Bounds> ways = Ways(boxes, all);
            // joined with the ways through kept clear; with too many of them for that, the biggest are
            for (; ways.Count > 0; ways.RemoveAt(ways.Count - 1))
            {
                var joined = new List<Bounds>(boxes);
                if (Join(joined, Most, ways, Volume(all) * 0.005f)) return joined.Count > 1 ? joined : null;
            }
            return null;
        }

        static float Volume(Bounds b) => b.size.x * b.size.y * b.size.z;

        static bool Within(Bounds a, Bounds b)
        {
            Vector3 slack = Vector3.one * 0.0001f;
            return Vector3.Max(a.max - slack, b.max) == b.max && Vector3.Min(a.min + slack, b.min) == b.min;
        }

        /// <summary>
        /// Puts neighbours together, those that enclose the least empty space first, until there are no
        /// more than so many and no two are as good as one. False when that cannot be done without
        /// closing one of the ways through.
        /// </summary>
        static bool Join(List<Bounds> boxes, int most, List<Bounds> ways, float waste)
        {
            while (boxes.Count > 1)
            {
                int first = -1, second = -1;
                float least = float.MaxValue;
                for (int i = 0; i < boxes.Count; i++)
                    for (int j = i + 1; j < boxes.Count; j++)
                    {
                        Bounds a = boxes[i], b = boxes[j], both = a;
                        both.Encapsulate(b);
                        Vector3 shared = Vector3.Max(Vector3.Min(a.max, b.max) - Vector3.Max(a.min, b.min), Vector3.zero);
                        float empty = Volume(both) - Volume(a) - Volume(b) + shared.x * shared.y * shared.z;
                        if (empty >= least) continue;
                        bool closes = false;
                        if (ways != null) foreach (Bounds way in ways) if (both.Intersects(way)) { closes = true; break; }
                        if (closes) continue;
                        least = empty;
                        first = i;
                        second = j;
                    }
                if (boxes.Count <= most && (first < 0 || least > waste)) return true;
                if (first < 0) return false;
                Bounds one = boxes[first];
                one.Encapsulate(boxes[second]);
                boxes[first] = one;
                boxes.RemoveAt(second);
            }
            return true;
        }

        /// <summary>The ways through it and into it, the widest first: straight, with something standing on either side.</summary>
        static List<Bounds> Ways(List<Bounds> boxes, Bounds all)
        {
            var found = new List<Bounds>();
            for (int axis = 0; axis < 3; axis++)
            {
                if (Way(boxes, all, axis, 0f, 1f, out Bounds through)) { found.Add(through); continue; }
                // not through, but most of the way in: a doorway, the mouth of a cave, an open box from above
                if (axis != 1 && Way(boxes, all, axis, 0f, 0.6f, out Bounds near)) found.Add(near);
                if (Way(boxes, all, axis, 0.4f, 1f, out Bounds far)) found.Add(far);
            }
            found.Sort((a, b) => Volume(b).CompareTo(Volume(a)));
            if (found.Count > Kept) found.RemoveRange(Kept, found.Count - Kept);
            return found;
        }

        /// <summary>The biggest clear way along one axis, between two parts of its depth (0..1).</summary>
        static bool Way(List<Bounds> boxes, Bounds all, int axis, float from, float to, out Bounds way)
        {
            way = default;
            int across = axis == 0 ? 2 : 0, up = axis == 1 ? 2 : 1;
            float lo = all.min[axis] + all.size[axis] * from, hi = all.min[axis] + all.size[axis] * to, slack = all.size[axis] * 0.02f;
            var blocking = new List<Bounds>();
            foreach (Bounds b in boxes) if (b.max[axis] > lo + slack && b.min[axis] < hi - slack) blocking.Add(b);
            List<float> us = Lines(blocking, all, across), vs = Lines(blocking, all, up);
            int columns = us.Count - 1, rows = vs.Count - 1;
            if (columns < 3 || rows < 1) return false;
            var full = new bool[columns, rows];
            foreach (Bounds b in blocking)
                for (int i = 0; i < columns; i++)
                {
                    float u = (us[i] + us[i + 1]) * 0.5f;
                    if (u < b.min[across] || u > b.max[across]) continue;
                    for (int j = 0; j < rows; j++) { float v = (vs[j] + vs[j + 1]) * 0.5f; if (v > b.min[up] && v < b.max[up]) full[i, j] = true; }
                }

            float best = 0f;
            var stopped = new bool[columns];
            for (int bottom = 0; bottom < rows; bottom++)
            {
                for (int i = 0; i < columns; i++) stopped[i] = false;
                for (int top = bottom; top < rows; top++)
                {
                    for (int i = 0; i < columns; i++) stopped[i] |= full[i, top];
                    float height = vs[top + 1] - vs[bottom];
                    for (int start = 1; start < columns - 1; start++)
                    {
                        if (stopped[start] || !stopped[start - 1]) continue;
                        int end = start;
                        while (end + 1 < columns && !stopped[end + 1]) end++;
                        if (end >= columns - 1) break;
                        float width = us[end + 1] - us[start], narrow = Mathf.Min(width, height);
                        // big enough to be meant: for a person, or a good part of the thing it is in
                        bool opening = narrow >= 0.5f || narrow >= Mathf.Max(all.size[across], all.size[up]) * 0.15f;
                        // and a way in is a dent unless it goes in some distance
                        if (opening && to - from < 1f) opening = hi - lo >= narrow * 0.5f;
                        if (opening && width * height > best && Beside(full, vs, start - 1, bottom, top) >= height * 0.5f && Beside(full, vs, end + 1, bottom, top) >= height * 0.5f)
                        {
                            best = width * height;
                            Vector3 centre = default, size = default;
                            centre[axis] = (lo + hi) * 0.5f; size[axis] = hi - lo;
                            centre[across] = (us[start] + us[end + 1]) * 0.5f; size[across] = width;
                            centre[up] = (vs[bottom] + vs[top + 1]) * 0.5f; size[up] = height;
                            way = new Bounds(centre, size * 0.98f);
                        }
                        start = end;
                    }
                }
            }
            return best > 0f;
        }

        static float Beside(bool[,] full, List<float> vs, int column, int bottom, int top)
        {
            float sum = 0f;
            for (int j = bottom; j <= top; j++) if (full[column, j]) sum += vs[j + 1] - vs[j];
            return sum;
        }

        /// <summary>Every edge there is along one axis, in order.</summary>
        static List<float> Lines(List<Bounds> boxes, Bounds all, int axis)
        {
            var lines = new List<float> { all.min[axis], all.max[axis] };
            foreach (Bounds b in boxes) { lines.Add(Mathf.Max(b.min[axis], all.min[axis])); lines.Add(Mathf.Min(b.max[axis], all.max[axis])); }
            lines.Sort();
            float least = all.size[axis] * 0.002f;
            for (int i = lines.Count - 1; i > 0; i--) if (lines[i] - lines[i - 1] < least) lines.RemoveAt(i);
            return lines;
        }
    }
}
