using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Where a friend at the Mac may put something for the wearer to see (#288): what is clear ground, which way there is safe to walk, and what may wear a hat. Only the
    /// Mac's own world can tell. It only looks, and changes nothing. When it is no, there is a word for why.
    /// </summary>
    public sealed class Places
    {
        /// <summary>In metres: how near the wearer nothing is put, how far from them it is still seen, and how far away a spot may be that they are led to.</summary>
        public const float Nearest = 1.2f, Furthest = 30f;
        const float Cell = 0.4f, Wide = 0.28f, Steps = 0.2f, Begins = 0.9f, Wades = 0.5f;
        const int MostLooks = 5000;

        /// <summary>What is under the pointer, and whether it will do.</summary>
        public sealed class Choice
        {
            public string Kind;
            /// <summary>Why it is no, as `Words` has it; null when it will do.</summary>
            public string No;
            /// <summary>Where the pointer is: on the ground, or on the thing.</summary>
            public Vector3 At;
            /// <summary>It is on something, whether that will do or not.</summary>
            public bool On;
            public readonly List<Vector3> Points = new List<Vector3>();
            public int I;
            /// <summary>What the thing is called.</summary>
            public string Name;
            public bool Good => No == null;
            /// <summary>There is no safe way: they will see a light over it.</summary>
            public bool Beacon => Good && Kind == Effect.Fireflies && Points.Count == 1;
        }

        /// <summary>Why something is refused, for whoever is at the Mac.</summary>
        public static string Words(string no) => no switch
        {
            "sky" => "Point at the ground.",
            "thing" => "Something stands there. Point at clear ground.",
            "wall" => "That is a wall. Point at clear ground.",
            "water" => "Too deep to walk in.",
            "wet" => "It can't swim. Point at dry ground.",
            "steep" => "Too steep for it.",
            "harm" => "It would hurt them to go there.",
            "stand" => "Nobody can stand there.",
            "near" => "Too close to them.",
            "far" => "Too far away from them.",
            "unseen" => "They can't see that from where they are.",
            "cramped" => "Not enough room for ducks there.",
            "ground" => "Point at something that can wear it.",
            "wearer" => "Not on the player.",
            "held" => "It is in their hand.",
            "ridden" => "They are riding it.",
            "waits" => "It is waiting for their hand.",
            "control" => "They need that: it is a control.",
            "read" => "There is something to read on it.",
            "small" => "Too small for a hat.",
            "big" => "Too big for a hat.",
            "restless" => "It won't keep still enough.",
            "has_one" => "It has a hat on already.",
            "nobody" => "Waiting to see where they are…",
            _ => "That won't do."
        };

        readonly World _world;
        readonly Proxy _wearer;
        ObjectSystem.Obstacles _there;
        static readonly Collider[] Near = new Collider[24];
        static readonly RaycastHit[] Hits = new RaycastHit[32];
        static readonly List<Vector3> Verts = new List<Vector3>();
        static readonly List<int> Tris = new List<int>();

        public Places(World world, Proxy wearer) { (_world, _wearer) = (world, wearer); }

        // ------------------------------------------------------------------ what is under the pointer

        /// <param name="hats">What wears a hat already.</param>
        public Choice Under(string kind, Ray ray, uint seed, System.Func<int, bool> hats = null)
        {
            var choice = new Choice { Kind = kind };
            float ground = Ground(ray, 90f), wall = Wall(ray, ground);
            float at = Mathf.Min(ground, wall);
            string on = ground == float.MaxValue && wall == float.MaxValue ? "sky" : wall < ground ? "wall" : null;
            if (Thing(ray, at, kind == Effect.Hat, out Hat.Thing thing, out float far)) (at, on) = (far, "thing");
            if (Wearer(ray, at, out far)) (at, on) = (far, "wearer");
            choice.On = at < float.MaxValue;
            choice.At = choice.On ? ray.GetPoint(at) : Vector3.zero;
            if (on == "thing") { choice.Name = NameOf(thing); choice.I = thing.I; }
            if (!_wearer.Here) choice.No = "nobody";
            else if (on == "wearer") choice.No = on;
            else if (kind == Effect.Hat) choice.No = on == "thing" ? MayWear(thing, hats) : "ground";
            else if (on != null) choice.No = on;
            else choice.No = kind == Rover.Kind ? Parks(choice.At) : kind == Effect.Ducks ? Patch(choice.At, seed, choice.Points) : Way(choice.At, choice.Points);
            return choice;
        }

        static string NameOf(in Hat.Thing thing) => thing.Def != null ? thing.Def.Id.Replace('_', ' ') : "thing";

        /// <summary>How far along a ray the ground, a floor, a deck or the water is.</summary>
        float Ground(Ray ray, float most)
        {
            float was = 0f;
            for (float s = 0.05f; s < most; s += 0.15f + s * 0.015f)
            {
                if (Under(ray.GetPoint(s)))
                {
                    if (was == 0f && s <= 0.05f) return float.MaxValue;     // (it looks out from under it)
                    for (int k = 0; k < 14; k++) { float mid = (was + s) * 0.5f; if (Under(ray.GetPoint(mid))) s = mid; else was = mid; }
                    return s;
                }
                was = s;
            }
            return float.MaxValue;
        }

        bool Under(Vector3 p) => p.y < Sight.Floor(_world, p, out _);

        float Wall(Ray ray, float most)
        {
            float best = float.MaxValue;
            int n = Physics.RaycastNonAlloc(ray, Hits, Mathf.Min(most, 90f), ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                RaycastHit hit = Hits[i];
                if (hit.distance >= best || !_world.Structures.Owns(hit.collider)) continue;
                // the floor of a room is a part of the house as well, and is ground
                if (hit.normal.y > 0.7f && Mathf.Abs(Sight.Floor(_world, hit.point + Vector3.up * 0.1f, out _) - hit.point.y) < 0.12f) continue;
                best = hit.distance;
            }
            return best;
        }

        bool Wearer(Ray ray, float most, out float far)
        {
            far = 0f;
            if (!_wearer.Known) return false;
            Vector3 head = _wearer.Head.position;
            // through their own eyes they are not in the picture
            if ((ray.origin - head).magnitude < 0.6f) return false;
            Vector3 middle = (head + _wearer.Feet) * 0.5f;
            var body = new Bounds(middle, new Vector3(0.45f, Mathf.Max(head.y - _wearer.Feet.y, 0.5f) + 0.3f, 0.45f));
            return body.IntersectRay(ray, out far) && far < most;
        }

        /// <summary>The first thing that the ray meets before `most`, by its own shape. A hat is for things, so there one that it only just misses will do as well.</summary>
        bool Thing(Ray ray, float most, bool eager, out Hat.Thing best, out float far)
        {
            best = default;
            far = most;
            float close = most;
            Hat.Thing nearly = default;
            foreach (Prop p in _world.Props.All) if (p != null && p.Def != null) Try(Hat.Finder.Of(p), ref best, ref far);
            foreach (Creature c in Creature.All) if (HostedState.Of(_world, c) && c.Up) Try(Hat.Finder.Of(c), ref best, ref far);
            foreach (Group g in _world.Objects.Groups)
            {
                if (HostedState.Covers(g) || g.Removing) continue;
                for (int i = 0; i < g.Items.Count; i++) if (g.Items[i].Mesh != null) Try(Hat.Finder.Of(_world, g, i), ref best, ref far);
                foreach (GameObject extra in g.Extras) if (extra != null && extra.TryGetComponent(out Mover m)) Try(Hat.Finder.Of(m), ref best, ref far);
            }
            if (best.I != 0) return true;
            if (nearly.I == 0) return false;
            (best, far) = (nearly, close);
            return true;

            void Try(in Hat.Thing thing, ref Hat.Thing first, ref float at)
            {
                Bounds box = thing.Def != null ? thing.Def.Bounds : thing.Mesh.bounds;
                Quaternion back = Quaternion.Inverse(thing.Turn);
                Vector3 from = back * (ray.origin - thing.At), way = back * ray.direction;
                var shape = new Bounds(Vector3.Scale(box.center, thing.Scale), Vector3.Scale(box.size, thing.Scale));
                Bounds round = shape;
                // what is small and far off is hard to hit
                float distance = Vector3.Dot(shape.center - from, way);
                if (eager) round.Expand(Mathf.Clamp(distance * 0.02f, 0.03f, 0.5f));
                if (!round.IntersectRay(new Ray(from, way), out float enters) || enters >= at && enters >= close) return;
                if (enters < at && Meets(thing, from, way, at, out float hit)) (first, at) = (thing, hit);
                else if (eager && enters < close) (nearly, close) = (thing, Mathf.Max(enters, 0f));
            }
        }

        /// <summary>Where a ray, as the thing has it, meets one of its faces.</summary>
        static bool Meets(in Hat.Thing thing, Vector3 from, Vector3 way, float most, out float at)
        {
            at = most;
            thing.Mesh.GetVertices(Verts);
            thing.Mesh.GetTriangles(Tris, 0);
            for (int k = 0; k + 2 < Tris.Count; k += 3)
            {
                Vector3 a = Vector3.Scale(Verts[Tris[k]], thing.Scale), u = Vector3.Scale(Verts[Tris[k + 1]], thing.Scale) - a, v = Vector3.Scale(Verts[Tris[k + 2]], thing.Scale) - a;
                Vector3 p = Vector3.Cross(way, v);
                float det = Vector3.Dot(u, p);
                if (Mathf.Abs(det) < 1e-9f) continue;
                Vector3 t = from - a;
                float x = Vector3.Dot(t, p) / det;
                if (x < 0f || x > 1f) continue;
                Vector3 q = Vector3.Cross(t, u);
                float y = Vector3.Dot(way, q) / det;
                if (y < 0f || x + y > 1f) continue;
                float s = Vector3.Dot(v, q) / det;
                if (s > 0.01f && s < at) at = s;
            }
            return at < most;
        }

        // ------------------------------------------------------------------ a hat

        /// <summary>Whether a thing may wear one; else why not.</summary>
        public string MayWear(in Hat.Thing thing, System.Func<int, bool> hats = null)
        {
            if (thing.Ridden) return "ridden";
            if (thing.Held) return "held";
            if (thing.Prop != null && thing.Prop.Floating) return "waits";
            if (hats != null && hats(thing.I)) return "has_one";
            if (Controls(thing)) return "control";
            // (this Mac writes no letters in its world: only the statement knows of them)
            if (thing.Of != null && _world.Objects.SourceOf(thing.Of) is Statement source && (source.Has("label") || source.Has("sign"))) return "read";
            Vector3 size = Vector3.Scale(thing.Def != null ? thing.Def.Bounds.size : thing.Mesh.bounds.size, thing.Scale);
            float most = Mathf.Max(size.x, size.y, size.z);
            if (most < 0.1f) return "small";
            if (most > 25f) return "big";
            if (thing.Group != null && (thing.Group.Motion.x != 0f || Mathf.Abs(thing.Group.Motion.w) > 2f)) return "restless";
            var crown = Hat.Crown.Of(thing);
            Vector3 at = thing.At + thing.Turn * (crown.At + crown.Up * (crown.Wide * 0.8f));
            float far = Vector3.Distance(at, _wearer.Head.position);
            // it is to be seen, and not to be all that is seen
            if (far < Mathf.Max(0.9f, crown.Wide * 3f)) return "near";
            if (far > Furthest) return "far";
            return Seen(at, thing) ? null : "unseen";
        }

        bool Controls(in Hat.Thing thing)
        {
            if (thing.Def != null && thing.Def.Id is "lever" or "push_button") return true;
            Rules.Subject subject = thing.Prop != null ? Rules.Of(thing.Prop) : thing.Creature != null ? Rules.Of(thing.Creature)
                : new Rules.Subject { Asset = thing.Def?.Id, Group = thing.Of, Item = thing.I };
            return _world.Rules.Handles("press", subject);
        }

        /// <summary>Whether nothing that stays put hides a place from the wearer, wherever they look just now.</summary>
        bool Seen(Vector3 at, in Hat.Thing but = default)
        {
            Vector3 from = _wearer.Head.position, way = at - from;
            float far = way.magnitude;
            for (float s = 0.5f; s < far - 0.3f; s += 0.5f) { Vector3 p = from + way * (s / far); if (p.y < _world.Terrain.HeightAt(p.x, p.z) - 0.05f && float.IsNaN(_world.Structures.FloorAt(p))) return false; }
            int n = Physics.RaycastNonAlloc(from, way / far, Hits, far - 0.05f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = Hits[i].collider;
                if (c.attachedRigidbody != null || c is MeshCollider) continue;
                if (but.Group != null && (c.transform.position - but.At).sqrMagnitude < 0.01f) continue;      // the thing itself
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ clear ground

        /// <summary>Whether a toy car may be set down there: level, dry and clear, and not at their feet, where they would step on it. Else why not.</summary>
        string Parks(Vector3 spot)
        {
            float away = Flat(spot - _wearer.Feet).magnitude;
            if (away < RoverCar.Away) return "near";
            if (away > Furthest) return "far";
            Sight.Floor(_world, spot, out bool wet);
            if (wet) return "wet";
            _there = new ObjectSystem.Obstacles(_world, spot, 3f);
            if (!Free(spot, false)) return "thing";
            for (int k = 0; k < 4; k++)
            {
                Vector3 by = Quaternion.Euler(0f, k * 90f, 0f) * new Vector3(0f, 0f, 0.15f);
                if (Mathf.Abs(Sight.Floor(_world, spot + by, out _) - spot.y) > 0.09f) return "steep";
            }
            return null;
        }

        /// <summary>From where to where ducks may walk over that spot, across what the wearer sees; else why not.</summary>
        public string Patch(Vector3 spot, uint seed, List<Vector3> points)
        {
            points.Clear();
            Vector3 feet = _wearer.Feet, away = Flat(spot - feet);
            if (away.magnitude < Nearest + 0.3f) return "near";
            if (away.magnitude > Furthest) return "far";
            Sight.Floor(_world, spot, out bool wet);
            _there = new ObjectSystem.Obstacles(_world, spot, 4f);
            if (!Free(spot, wet)) return "thing";
            if (!Seen(spot + Vector3.up * 0.3f)) return "unseen";
            Vector3 across = Vector3.Cross(Vector3.up, away.normalized) * (Sight.Chance(seed, 5) < 0.5f ? 1f : -1f);
            foreach (float length in new[] { 4.4f, 3.6f, 2.8f })
                foreach (float turn in new[] { 0f, 25f, -25f, 50f, -50f, 80f })
                    foreach (float shift in new[] { 0f, 0.3f, -0.3f })
                    {
                        Vector3 way = Quaternion.Euler(0f, turn, 0f) * across;
                        Vector3 from = spot - way * (length * (0.5f + shift)), to = from + way * length;
                        if (!Parade(ref from, ref to)) continue;
                        points.Add(from);
                        points.Add(to);
                        return null;
                    }
            return "cramped";
        }

        /// <summary>Whether ducks can go from one place to the other: over nothing steep, past nothing that stands there, and not over the wearer's feet.</summary>
        bool Parade(ref Vector3 from, ref Vector3 to)
        {
            Vector3 way = Flat(to - from);
            float far = way.magnitude;
            way /= Mathf.Max(far, 0.01f);
            Vector3 at = from;
            for (float s = 0f; ; s += 0.25f)
            {
                bool last = s >= far;
                Vector3 next = from + way * Mathf.Min(s, far);
                next.y = Sight.Floor(_world, new Vector3(next.x, at.y, next.z), out bool wet);
                if (s > 0f && Mathf.Abs(next.y - at.y) > 0.14f || !Free(next, wet) || Flat(next - _wearer.Feet).magnitude < Nearest) return false;
                if (s == 0f) from = next;
                at = next;
                if (last) { to = next; return true; }
            }
        }

        /// <summary>Is there room for a duck?</summary>
        bool Free(Vector3 at, bool wet) => _there.Clear(at, 0.24f, 0.05f, 0.6f) && !Solid(at + Vector3.up * 0.32f, 0.22f, true) && (at.x * at.x + at.z * at.z) < World.Radius * World.Radius;

        static bool Solid(Vector3 at, float wide, bool alive, System.Func<Collider, bool> but = null)
        {
            int n = Physics.OverlapSphereNonAlloc(at, wide, Near, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = Near[i];
                if (c is MeshCollider || but != null && but(c)) continue;
                if (c.attachedRigidbody != null && !(alive && c.GetComponentInParent<Creature>() != null)) continue;
                return true;
            }
            return false;
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // ------------------------------------------------------------------ a safe way

        /// <summary>The way from the wearer to a spot that they can walk, in no more points than are said. One alone when there is none but the spot will do; else why not.</summary>
        public string Way(Vector3 spot, List<Vector3> points)
        {
            points.Clear();
            Vector3 feet = _wearer.Feet, away = Flat(spot - feet);
            if (away.magnitude < Nearest + 0.3f) return "near";
            if (away.magnitude > Furthest) return "far";
            _there = new ObjectSystem.Obstacles(_world, (feet + spot) * 0.5f, away.magnitude * 0.5f + 8f);
            string no = Stands(ref spot);
            if (no != null) return no;
            List<Vector3> way = Search(feet, spot);
            if (way == null || !Shorter(way, points)) { points.Clear(); points.Add(spot); }
            return null;
        }

        string Stands(ref Vector3 at)
        {
            Vector3 p = at;
            float floor = _world.Footing(p, _world.SurfaceHeight(p.x, p.z)), water = _world.Terrain.WaterY;
            at.y = floor;
            if (!float.IsNaN(water) && water - floor > Wades) return "water";
            if (_world.Play.Zones.Harms(at + Vector3.up * 0.5f)) return "harm";
            return Fits(at) ? null : "stand";
        }

        /// <summary>Does somebody fit in there who stands on it?</summary>
        bool Fits(Vector3 floor) =>
            (floor.x * floor.x + floor.z * floor.z) < World.Radius * World.Radius && _there.Clear(floor, Wide, 0.3f, 1.6f)
            && !Solid(floor + Vector3.up * 0.75f, Wide, false, c => c.GetComponentInParent<StructureDoor>() is StructureDoor door && !_world.Structures.IsLocked(door.Id));

        /// <summary>One step on, from where `from` is on the floor.</summary>
        bool Step(Vector3 from, ref Vector3 to)
        {
            to.y = from.y;
            float rise = Mathf.Max(0.3f, Flat(to - from).magnitude * 0.9f);
            return Stands(ref to) == null && Mathf.Abs(to.y - from.y) <= rise;
        }

        bool Straight(Vector3 from, Vector3 to)
        {
            Vector3 way = Flat(to - from), at = from;
            int n = Mathf.Max(1, Mathf.CeilToInt(way.magnitude / Steps));
            for (int k = 1; k <= n; k++)
            {
                Vector3 next = from + way * (k / (float)n);
                if (!Step(at, ref next)) return false;
                at = next;
            }
            return Mathf.Abs(at.y - to.y) < 0.4f;
        }

        struct Spot { public Vector3 At; public float Gone; public Vector2Int From; public bool Done; }

        static readonly Vector2Int[] Ways =
        {
            new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1), new Vector2Int(1, 1), new Vector2Int(1, -1), new Vector2Int(-1, 1), new Vector2Int(-1, -1)
        };

        /// <summary>The shortest way on a grid with the wearer in the middle of it, or null.</summary>
        List<Vector3> Search(Vector3 feet, Vector3 spot)
        {
            float ground = _world.Footing(feet, _world.SurfaceHeight(feet.x, feet.z));
            feet.y = ground;
            if (Straight(feet, spot)) return new List<Vector3> { feet, spot };
            var seen = new Dictionary<Vector2Int, Spot> { [Vector2Int.zero] = new Spot { At = feet } };
            var open = new SortedSet<(float Cost, int X, int Y)> { (0f, 0, 0) };
            float direct = Flat(spot - feet).magnitude, most = direct * 1.7f + 8f;
            for (int looks = 0; open.Count > 0 && looks < MostLooks; looks++)
            {
                (float _, int x, int y) = open.Min;
                open.Remove(open.Min);
                var here = new Vector2Int(x, y);
                Spot at = seen[here];
                if (at.Done) continue;
                at.Done = true;
                seen[here] = at;
                if (Flat(spot - at.At).magnitude < Cell * 0.75f && Straight(at.At, spot))
                {
                    var way = new List<Vector3> { spot };
                    for (Vector2Int k = here; ; k = seen[k].From) { way.Add(seen[k].At); if (k == Vector2Int.zero) break; }
                    way.Reverse();
                    return way;
                }
                foreach (Vector2Int d in Ways)
                {
                    Vector2Int there = here + d;
                    bool known = seen.TryGetValue(there, out Spot next);
                    float gone = at.Gone + d.magnitude * Cell;
                    if (known && (next.Done || next.Gone <= gone)) continue;
                    Vector3 to = feet + new Vector3(there.x * Cell, 0f, there.y * Cell);
                    float left = Flat(spot - to).magnitude;
                    if (gone + left > most || !Step(at.At, ref to)) continue;
                    if (known) open.Remove((next.Gone + left, there.x, there.y));
                    seen[there] = new Spot { At = to, Gone = gone, From = here };
                    open.Add((gone + left, there.x, there.y));
                }
            }
            return null;
        }

        /// <summary>Only the corners of it, and not from under the wearer's feet. False if it has too many.</summary>
        bool Shorter(List<Vector3> way, List<Vector3> points)
        {
            points.Clear();
            points.Add(way[0]);
            for (int from = 0; from < way.Count - 1;)
            {
                int to = way.Count - 1;
                while (to > from + 1 && !Straight(way[from], way[to])) to--;
                points.Add(way[to]);
                from = to;
            }
            float cut = Begins;
            while (points.Count > 2 && Flat(points[1] - points[0]).magnitude <= cut) { cut -= Flat(points[1] - points[0]).magnitude; points.RemoveAt(0); }
            Vector3 first = Vector3.MoveTowards(Flat(points[0]), Flat(points[1]), Mathf.Min(cut, Flat(points[1] - points[0]).magnitude * 0.5f));
            first.y = points[0].y;
            Stands(ref first);
            points[0] = first;
            return points.Count <= Effect.MostPoints;
        }

        // ------------------------------------------------------------------ while it is on show

        /// <summary>Why one that is on show has to end: its thing is `gone` or `held`, or its way is `blocked`. Null while it may go on.</summary>
        public string Ends(Effect e, Hat.Finder finder)
        {
            switch (e.Kind)
            {
                case Effect.Hat: return !finder.Find(e.I, out Hat.Thing thing) ? "gone" : thing.Held || thing.Ridden ? "held" : null;
                case Effect.Ducks:
                    (Vector3 from, Vector3 to) = (e.Points[0], e.Points[1]);
                    _there = new ObjectSystem.Obstacles(_world, (from + to) * 0.5f, 4f);
                    Vector3 way = Flat(to - from), off = Flat(_wearer.Feet - from);
                    // (they may come close and look, but not stand in the way)
                    Vector3 nearest = way * Mathf.Clamp01(Vector3.Dot(off, way) / Mathf.Max(way.sqrMagnitude, 0.01f));
                    if (_wearer.Here && (off - nearest).magnitude < 0.35f) return "blocked";
                    int n = Mathf.CeilToInt(way.magnitude / 0.25f);
                    for (int k = 0; k <= n; k++)
                    {
                        Vector3 at = Vector3.Lerp(from, to, k / (float)n);
                        at.y = Sight.Floor(_world, at, out bool wet);
                        if (!Free(at, wet)) return "blocked";
                    }
                    return null;
                default:
                    if (e.Points.Count < 2) return null;
                    _there = new ObjectSystem.Obstacles(_world, (e.Points[0] + e.Points[e.Points.Count - 1]) * 0.5f, 20f + Vector3.Distance(e.Points[0], e.Points[e.Points.Count - 1]) * 0.5f);
                    for (int k = 0; k + 1 < e.Points.Count; k++) if (!Straight(e.Points[k], e.Points[k + 1])) return "blocked";
                    return null;
            }
        }
    }
}
