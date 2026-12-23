using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>What the runtime worked out the long way, before it was made quicker: the quick way has to come to the same.</summary>
    static class RuntimeAsItWas
    {
        static float Across(Vector3 a, Vector3 b) { a -= b; a.y = 0f; return a.sqrMagnitude; }

        public static Rules.Subject NearestThing(World world, string target, out bool found, bool any = false)
        {
            Vector3 user = world.Head != null ? world.Head.position : Vector3.zero;
            Rules.Subject best = default;
            float bestD = float.MaxValue;
            bool own = false;
            if (target == "player") { found = true; return world.Rules.OfPlayer(); }
            void Offer(in Rules.Subject s)
            {
                bool its = !any && s.Group == target;
                if (!its && (own || !Rules.Names(target, s))) return;
                if (its && !own) { own = true; bestD = float.MaxValue; }
                float d = Across(s.Position, user);
                if (d < bestD) { bestD = d; best = s; }
            }
            if (target != "any" && !string.IsNullOrEmpty(target))
            {
                foreach (Creature c in Creature.All) if (c != null && c.Up) Offer(Rules.Of(c));
                foreach (Prop p in world.Props.All) if (p != null && p.GroupId != "shot") Offer(Rules.Of(p));
                foreach (Hittable h in Hittable.All) if (h != null) Offer(Rules.Of(h));
                foreach (Group g in world.Objects.Groups)
                    foreach (Placement p in g.Items)
                    {
                        var at = new Vector3(p.Position.x, world.Terrain.HeightAt(p.Position.x, p.Position.z) + p.Position.y, p.Position.z);
                        Offer(new Rules.Subject { Asset = g.Asset, Group = g.Id, Position = at, Item = any ? p.Number : 0 });
                    }
            }
            found = bestD < float.MaxValue;
            return best;
        }

        public static bool Contains(bool sphere, float radius, Vector3 size, float yaw, Vector3 centre, Vector3 p)
        {
            Vector3 d = p - centre;
            if (sphere) return d.magnitude <= radius;
            d = Quaternion.Euler(0f, -yaw, 0f) * d;
            Vector3 h = size * 0.5f;
            return Mathf.Abs(d.x) <= h.x && Mathf.Abs(d.y) <= h.y && Mathf.Abs(d.z) <= h.z;
        }

        public static bool Crossed(bool sphere, float radius, Vector3 size, float yaw, Vector3 centre, Vector3 start, Vector3 way)
        {
            float gone = way.magnitude;
            if (sphere) return (start + way * Mathf.Clamp01(Vector3.Dot(centre - start, way) / (gone * gone)) - centre).magnitude <= radius;
            Quaternion square = Quaternion.Euler(0f, -yaw, 0f);
            Vector3 from = square * (start - centre), along = square * way, half = size * 0.5f;
            float first = 0f, last = 1f;
            for (int k = 0; k < 3; k++)
            {
                if (Mathf.Abs(along[k]) < 1e-5f)
                {
                    if (Mathf.Abs(from[k]) > half[k]) return false;
                    continue;
                }
                float a = (-half[k] - from[k]) / along[k], b = (half[k] - from[k]) / along[k];
                first = Mathf.Max(first, Mathf.Min(a, b));
                last = Mathf.Min(last, Mathf.Max(a, b));
            }
            return first <= last;
        }

        /// <summary>A route, looked along from its first point each time.</summary>
        public sealed class Route
        {
            readonly List<Vector3> _points;
            readonly List<float> _at = new List<float>();
            readonly bool _loop;
            readonly float _length;
            public int Looks;

            public Route(List<Vector3> points, bool loop)
            {
                _points = new List<Vector3>(points);
                _loop = loop;
                if (loop && _points.Count > 2) _points.Add(_points[0]);
                float d = 0f;
                for (int i = 0; i < _points.Count; i++)
                {
                    if (i > 0) d += Vector3.Distance(Flat(_points[i - 1]), Flat(_points[i])) + 0.001f;
                    _at.Add(d);
                }
                _length = Mathf.Max(d, 0.01f);
            }

            static Vector3 Flat(Vector3 p) => new Vector3(p.x, 0f, p.z);

            public Vector3 At(float distance, out Vector3 heading)
            {
                distance = _loop ? Mathf.Repeat(distance, _length) : Mathf.Clamp(distance, 0f, _length);
                int i = 1;
                while (i < _points.Count - 1) { Looks++; if (_at[i] >= distance) break; i++; }
                Vector3 a = _points[i - 1], b = _points[i];
                heading = b - a;
                return Vector3.Lerp(a, b, Mathf.InverseLerp(_at[i - 1], _at[i], distance));
            }
        }
    }
}
