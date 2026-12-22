using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What the rider sees of the body of their own ride, and so where words can stand without
    /// being inside or behind it. Read from the ride's meshes once, as triangles around the eye in
    /// the ride's frame; asking afterwards allocates nothing.
    /// </summary>
    public sealed class RideView
    {
        /// <summary>Nothing to read is brought nearer than this.</summary>
        public const float Nearest = 0.65f;
        const float Margin = 0.04f, Reach = 2.6f;

        // for each triangle: a corner as seen from the eye, and its two edges
        readonly List<Vector3> _tris = new List<Vector3>();
        float _minX = float.MaxValue, _maxX = float.MinValue;
        bool _offCentre;

        /// <param name="eye">Where the rider's eyes are, in the frame of `frame`.</param>
        public static RideView Of(Transform frame, Transform body, Vector3 eye)
        {
            var view = new RideView();
            foreach (MeshFilter filter in body.GetComponentsInChildren<MeshFilter>())
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null || !mesh.isReadable) continue;
                Matrix4x4 m = frame.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                Vector3[] verts = mesh.vertices;
                for (int i = 0; i < verts.Length; i++)
                {
                    verts[i] = m.MultiplyPoint3x4(verts[i]) - eye;
                    view._minX = Mathf.Min(view._minX, verts[i].x);
                    view._maxX = Mathf.Max(view._maxX, verts[i].x);
                }
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    int[] tri = mesh.GetTriangles(sub);
                    for (int i = 0; i + 2 < tri.Length; i += 3)
                    {
                        Vector3 a = verts[tri[i]], b = verts[tri[i + 1]], c = verts[tri[i + 2]];
                        if (a.z < 0f && b.z < 0f && c.z < 0f) continue;      // behind them: words are never put there
                        Vector3 low = Vector3.Min(a, Vector3.Min(b, c)), high = Vector3.Max(a, Vector3.Max(b, c));
                        if (Vector3.Max(low, Vector3.Min(high, Vector3.zero)).sqrMagnitude > Reach * Reach) continue;   // further than any words stand
                        view._tris.Add(a);
                        view._tris.Add(b - a);
                        view._tris.Add(c - a);
                    }
                }
            }
            // a body that reaches well to one side of the rider is one they sit off-centre in
            view._offCentre = view._maxX > view._minX && Mathf.Abs(view._maxX + view._minX) > 0.3f;
            return view;
        }

        /// <summary>How far along a ray from the eye the body is, or infinity.</summary>
        float Hit(Vector3 ray)
        {
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < _tris.Count; i += 3)
            {
                Vector3 e1 = _tris[i + 1], e2 = _tris[i + 2];
                Vector3 p = Vector3.Cross(ray, e2);
                float det = Vector3.Dot(e1, p);
                if (det > -1e-9f && det < 1e-9f) continue;
                Vector3 s = -_tris[i];
                float u = Vector3.Dot(s, p) / det;
                if (u < 0f || u > 1f) continue;
                Vector3 q = Vector3.Cross(s, e1);
                float v = Vector3.Dot(ray, q) / det;
                if (v < 0f || u + v > 1f) continue;
                float t = Vector3.Dot(e2, q) / det;
                if (t > 0.02f && t < nearest) nearest = t;
            }
            return nearest;
        }

        /// <summary>
        /// The furthest a flat panel of this size (as it would be at `reference` metres) can stand in
        /// this direction with nothing of the ride between it and the eye. It is scaled with its
        /// distance, so it covers the same part of the view wherever it stands.
        /// </summary>
        public float Room(Quaternion facing, Vector2 size, float reference)
        {
            float room = float.PositiveInfinity;
            for (int x = -2; x <= 2; x++)
                for (int y = -1; y <= 1; y++)
                {
                    var at = new Vector3(x * 0.25f * size.x, y * 0.5f * size.y, reference);
                    float length = at.magnitude;
                    float hit = Hit(facing * (at / length));
                    room = Mathf.Min(room, (hit - Margin) * reference / length);
                }
            return room;
        }

        /// <summary>Which way a panel faces whose top edge is this far below the horizon.</summary>
        public static Quaternion Facing(float yaw, float top, float height, float reference)
        {
            return Quaternion.Euler(top + Mathf.Atan2(height * 0.5f, reference) * Mathf.Rad2Deg, yaw, 0f);
        }

        // yaw, and how far below the horizon the top edge is, best first: low ahead like a
        // dashboard, then off to a side, higher as the body gets in the way, never across the middle
        // of the way ahead
        static readonly Vector2[] Spots =
        {
            new Vector2(0f, 16f), new Vector2(22f, 15f), new Vector2(-22f, 15f), new Vector2(22f, 10f), new Vector2(-22f, 10f),
            new Vector2(26f, 5f), new Vector2(-26f, 5f), new Vector2(36f, 12f), new Vector2(-36f, 12f),
            new Vector2(42f, 8f), new Vector2(-42f, 8f),        // last: a body that fills the front
        };
        const float Enough = 0.7f;
        const float Lowest = 27f;       // a tall panel is raised, so its foot is not lost below the view

        /// <summary>
        /// Where the panel goes: the first spot with room enough, else the roomiest. The distance is
        /// never less than <see cref="Nearest"/>.
        /// </summary>
        public void Find(Vector2 size, float reference, out Quaternion facing, out float distance)
        {
            float tall = 2f * Mathf.Atan2(size.y * 0.5f, reference) * Mathf.Rad2Deg;
            facing = Facing(0f, Spots[0].y, size.y, reference);
            distance = 0f;
            // sitting off to one side (a car), the middle of the dashboard is looked at first
            float side = _offCentre ? Mathf.Sign(_maxX + _minX) : 0f;
            for (int i = side != 0f ? -1 : 0; i < Spots.Length; i++)
            {
                Vector2 spot = i < 0 ? new Vector2(22f * side, 15f) : Spots[i];
                Quaternion look = Facing(spot.x, Mathf.Max(4f, Mathf.Min(spot.y, Lowest - tall)), size.y, reference);
                float room = Mathf.Min(Room(look, size, reference), reference);
                if (room > distance) { distance = room; facing = look; }
                if (distance >= Enough) break;
            }
            distance = Mathf.Max(distance, Nearest);
        }
    }
}
