using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Where the rider's eyes go on something the model invented. A library vehicle's seat was chosen
    /// by looking from it; a made one says nothing, or names a part that is not where a head goes, and
    /// the eyes end up inside the body or behind a panel. Worked out from the mesh itself, once, on
    /// getting in: nothing here runs while riding.
    ///
    /// Only what is drawn counts: a face seen from behind is not, so a glass cabin or a hull round the
    /// rider hides nothing.
    /// </summary>
    public static class Seats
    {
        const float Step = 0.08f, Over = 0.45f, Arm = 0.75f;

        struct Tri { public Vector3 A, B, C; public bool Glass; }

        /// <summary>
        /// The eyes, lifted if need be. `spoken` is a seat the make or the ride gave: it stands unless it is
        /// inside something solid or something is right in front of it. Otherwise they are also raised to
        /// see over the nose.
        /// </summary>
        public static Vector3 Clear(AssetDef def, Vector3 eyes, bool spoken)
        {
            List<Tri> tris = Read(def.Mesh);
            float top = def.Bounds.max.y;
            for (float y = eyes.y; y <= top + Over; y += Step)
            {
                var at = new Vector3(eyes.x, y, eyes.z);
                // a hand's breadth clear underneath too: eyes lying in the top face of a box are not out of it
                if (!Buried(tris, at + Vector3.down * 0.12f) && !Blocked(tris, at, spoken)) return at;
            }
            return new Vector3(eyes.x, Mathf.Max(eyes.y, top + Over), eyes.z);
        }

        /// <summary>Is anything drawn close enough in front and below to say that they are in something?</summary>
        public static bool SomethingToHold(AssetDef def, Vector3 eyes)
        {
            List<Tri> tris = Read(def.Mesh);
            for (float pitch = 25f; pitch <= 60f; pitch += 7f)
                for (float yaw = -20f; yaw <= 20f; yaw += 10f)
                    if (Seen(tris, eyes, Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward, Arm)) return true;
            return false;
        }

        /// <summary>A bar on two posts in front of them, for a ride that came with nothing to hold.</summary>
        public static void AddBar(Transform visual, Vector3 eyes, Material material)
        {
            var mb = new MeshBuilder();
            Vector3 left = eyes + new Vector3(-0.34f, -0.44f, 0.55f), right = eyes + new Vector3(0.34f, -0.44f, 0.55f);
            mb.Col(Pal.Metal).Rod(left, right, 0.028f, 0.028f, 6);
            mb.Col(Pal.MetalDark);
            foreach (Vector3 end in new[] { left, right }) mb.Rod(end + new Vector3(0f, -0.45f, 0.08f), end, 0.022f, 0.022f, 4);
            var bar = new GameObject("GrabBar");
            bar.transform.SetParent(visual, false);
            bar.AddComponent<MeshFilter>().sharedMesh = mb.Build("GrabBar");
            bar.AddComponent<MeshRenderer>().sharedMaterial = material;
        }

        static List<Tri> Read(Mesh mesh)
        {
            Vector3[] v = mesh.vertices;
            var looks = new List<Vector2>();
            mesh.GetUVs(1, looks);
            int[] t = mesh.GetTriangles(0);     // the solid ones: the second set is halos
            var tris = new List<Tri>(t.Length / 3);
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                bool glass = looks.Count > t[i] && Finishes.Plain(looks[t[i]].y) == 4f;
                tris.Add(new Tri { A = v[t[i]], B = v[t[i + 1]], C = v[t[i + 2]], Glass = glass });
            }
            return tris;
        }

        /// <summary>Straight up (a hair askew, to miss edges) from inside a solid leaves by more backs than fronts.</summary>
        static bool Buried(List<Tri> tris, Vector3 from)
        {
            var up = new Vector3(0.0131f, 1f, 0.0173f).normalized;
            int depth = 0;
            foreach (Tri t in tris)
                if (!t.Glass && Hit(t, from, up, out _, out bool front)) depth += front ? -1 : 1;
            return depth > 0;
        }

        static bool Blocked(List<Tri> tris, Vector3 from, bool spoken)
        {
            for (float yaw = -9f; yaw <= 9f; yaw += 9f)
                for (float pitch = 0f; pitch <= (spoken ? 0f : 14f); pitch += 7f)
                    if (Seen(tris, from, Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward, spoken ? 1f : 2.5f)) return true;
            return false;
        }

        static bool Seen(List<Tri> tris, Vector3 from, Vector3 way, float reach)
        {
            foreach (Tri t in tris)
                if (Hit(t, from, way, out float d, out bool front) && front && d <= reach) return true;
            return false;
        }

        static bool Hit(Tri t, Vector3 from, Vector3 way, out float distance, out bool front)
        {
            distance = 0f;
            front = false;
            Vector3 ab = t.B - t.A, ac = t.C - t.A, p = Vector3.Cross(way, ac);
            float det = Vector3.Dot(ab, p);
            if (det > -1e-9f && det < 1e-9f) return false;
            Vector3 s = from - t.A;
            float u = Vector3.Dot(s, p) / det;
            if (u < 0f || u > 1f) return false;
            Vector3 q = Vector3.Cross(s, ab);
            float w = Vector3.Dot(way, q) / det;
            if (w < 0f || u + w > 1f) return false;
            distance = Vector3.Dot(ac, q) / det;
            front = Vector3.Dot(Vector3.Cross(ab, ac), way) < 0f;
            return distance > 0.001f;
        }
    }
}
