using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ImagineVR
{
    /// <summary>
    /// The lights the custom shaders know: twelve, published as global arrays. The first four are
    /// held (flashlights, lanterns: HeldLights); the other eight are the nearest lit things in the
    /// world (a `light` on a lamp, a campfire, a beacon) and the headlights of what the user drives.
    /// They count for more after dark, and the shaders are told of them once for each image.
    /// There are no Unity lights anywhere in this project.
    /// </summary>
    public static class Lights
    {
        const int Count = 12, HeldSlots = 4;
        static readonly Vector4[] Positions = new Vector4[Count], Directions = new Vector4[Count], Colors = new Vector4[Count];
        // as the shaders have them
        static readonly Vector4[] SentPositions = new Vector4[Count], SentDirections = new Vector4[Count], SentColors = new Vector4[Count];
        static readonly List<LightSource> Nearest = new List<LightSource>();
        static float _nextSort;
        static bool _sent;
        static World _world;

        /// <summary>How often the shaders have been told, all three lists at once: for the tests that keep it down.</summary>
        public static int Writes { get; private set; }

        /// <summary>
        /// From now on the lights are this world's. They are gathered as an image is about to be drawn: by then the hands,
        /// what is in them and what the user drives are where they will be seen, and what was put out or taken away is gone.
        /// </summary>
        public static void Of(World world)
        {
            RenderPipelineManager.beginContextRendering -= Drawing;
            RenderPipelineManager.beginContextRendering += Drawing;
            _world = world;
            _nextSort = 0f;
        }

        /// <summary>The world is going, and its lights with it.</summary>
        public static void Leave(World world)
        {
            if (_world != world) return;
            RenderPipelineManager.beginContextRendering -= Drawing;
            _world = null;
            Nearest.Clear();
            Publish();
        }

        static void Drawing(ScriptableRenderContext context, List<Camera> cameras) => Publish();

        /// <summary>Tells the shaders of the lights as they now are, once, if they are not as they were told last.</summary>
        public static void Publish()
        {
            System.Array.Clear(Positions, 0, Count);
            System.Array.Clear(Directions, 0, Count);
            System.Array.Clear(Colors, 0, Count);
            if (_world != null)
            {
                HeldLights.Gather(Positions, Directions, Colors);
                if (_world.Head != null) Gather(_world);
            }
            if (_sent && Same(Positions, SentPositions) && Same(Directions, SentDirections) && Same(Colors, SentColors)) return;
            _sent = true;
            Writes++;
            System.Array.Copy(Positions, SentPositions, Count);
            System.Array.Copy(Directions, SentDirections, Count);
            System.Array.Copy(Colors, SentColors, Count);
            // always all twelve: a global array's length is fixed the first time it is set
            Shader.SetGlobalVectorArray("_ImHeldLightPositions", Positions);
            Shader.SetGlobalVectorArray("_ImHeldLightDirections", Directions);
            Shader.SetGlobalVectorArray("_ImHeldLightColors", Colors);
        }

        static bool Same(Vector4[] a, Vector4[] b)
        {
            // (to the bit: `==` calls a light that has crept a hair along the same)
            for (int i = 0; i < Count; i++) if (!a[i].Equals(b[i])) return false;
            return true;
        }

        static Vector3 _from;
        static readonly System.Comparison<LightSource> ByDistance = (a, b) => (a.transform.position - _from).sqrMagnitude.CompareTo((b.transform.position - _from).sqrMagnitude);

        /// <summary>How bright a fire is at a moment, of its full light: each of them (by its place among the lights) in its own way.</summary>
        // (slantwise through the noise: along a whole row of it there are stretches that are quite flat, and the fire stood still for up to a second and a half)
        public static float Flicker(float time, int i) => 0.85f + 0.15f * Mathf.PerlinNoise(time * 6f, i * 7.3f + time * 2.2f);

        static void Gather(World world)
        {
            Vector3 head = world.Head.position;
            if (Time.time >= _nextSort)
            {
                _nextSort = Time.time + 0.5f;
                Nearest.Clear();
                foreach (LightSource l in LightSource.All) if (l != null && l.isActiveAndEnabled && (l.transform.position - head).sqrMagnitude < (l.Range * 6f) * (l.Range * 6f)) Nearest.Add(l);
                _from = head;       // not captured from here: a closure would be made every frame, not every sort
                Nearest.Sort(ByDistance);
            }
            float night = Shader.GetGlobalFloat("_ImNight");
            float strength = 0.35f + 0.65f * night;
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            int slot = HeldSlots;
            // headlights first: what the user drives lights the road ahead of them
            Vehicle v = world.Vehicle;
            if (v != null && v.Riding && night > 0.3f && v.Lamps(out Vector3 lamp, out Vector3 ahead))
            {
                Positions[slot] = new Vector4(lamp.x, lamp.y, lamp.z, 28f);
                Directions[slot] = new Vector4(ahead.x, ahead.y, ahead.z, 0.82f);
                Color c = linear ? new Color(1f, 0.95f, 0.85f).linear : new Color(1f, 0.95f, 0.85f);
                Colors[slot] = new Vector4(c.r, c.g, c.b, 2.2f * night);
                slot++;
            }
            for (int i = 0; i < Nearest.Count && slot < Count; i++)
            {
                LightSource l = Nearest[i];
                if (l == null || !l.isActiveAndEnabled) continue;     // gone out since they were sorted
                Vector3 at = l.transform.position + l.transform.rotation * l.Offset;
                Color c = linear ? l.Color.linear : l.Color;
                float flicker = l.Flickers ? Flicker(Time.time, i) : 1f;
                Positions[slot] = new Vector4(at.x, at.y, at.z, l.Range);
                Directions[slot] = new Vector4(0f, -1f, 0f, -1f);     // all round
                Colors[slot] = new Vector4(c.r, c.g, c.b, 1.6f * l.Intensity * strength * flicker);
                slot++;
            }
        }
    }
}
