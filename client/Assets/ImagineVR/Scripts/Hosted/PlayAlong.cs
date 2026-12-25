using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR
{
    /// <summary>One thing to see from the friend at the Mac, as docs/hosted-play.md, "Play along", has it. Both apps draw it from these fields and nothing else.</summary>
    public sealed class Effect
    {
        public const string Fireflies = "fireflies", Ducks = "ducks", Hat = "hat";
        public const int MostPoints = 16, Longest = 15000;

        public string Id, Kind;
        public long G;
        public uint Seed;
        /// <summary>The service's clock when it began, and how long it lasts, both in ms.</summary>
        public double Start;
        public int Ms;
        /// <summary>The way of the fireflies, or from where to where the ducks walk. One point alone: a light over that spot.</summary>
        public readonly List<Vector3> Points = new List<Vector3>();
        /// <summary>The number of the thing that wears the hat.</summary>
        public int I;

        public float Seconds => Ms / 1000f;
        public static bool Helps(string kind) => kind == Fireflies;

        /// <summary>Null for what this cannot draw.</summary>
        public static Effect Read(Dictionary<string, object> said)
        {
            var e = new Effect { Id = said.Text("id"), Kind = said.Text("kind"), G = (long)(said.Number("g") ?? 0), Start = said.Number("start") ?? 0 };
            double seed = said.Number("seed") ?? -1, ms = said.Number("ms") ?? 0, i = said.Number("i") ?? 0;
            if (string.IsNullOrEmpty(e.Id) || !(seed >= 0 && seed <= uint.MaxValue) || !(ms > 0)) return null;
            (e.Seed, e.Ms) = ((uint)seed, (int)Math.Min(ms, Longest));
            if (e.Kind == Hat)
            {
                if (!(i >= 1 && i <= int.MaxValue)) return null;
                e.I = (int)i;
                return e;
            }
            if (!(said.Get("points") is List<object> points) || points.Count > MostPoints) return null;
            foreach (object each in points)
            {
                if (!(each is List<object> p) || p.Count != 3) return null;
                foreach (object n in p) if (!(n is double)) return null;
                e.Points.Add(new Vector3(HostedState.Number(p, 0), HostedState.Number(p, 1), HostedState.Number(p, 2)));
            }
            return e.Kind == Fireflies && e.Points.Count > 0 || e.Kind == Ducks && e.Points.Count == 2 ? e : null;
        }

        /// <summary>What says where, as the Mac asks for it.</summary>
        public Dictionary<string, object> Said()
        {
            var said = new Dictionary<string, object> { ["id"] = Id, ["g"] = (double)G, ["kind"] = Kind, ["seed"] = (double)Seed, ["ms"] = (double)Ms };
            if (Kind == Hat) { said["i"] = (double)I; return said; }
            var points = new List<object>(Points.Count);
            foreach (Vector3 p in Points) points.Add(HostedState.Numbers(p.x, p.y, p.z));
            said["points"] = points;
            return said;
        }
    }

    /// <summary>How one of them looks. It has no body, makes no sound and is known to nothing else in the world.</summary>
    public abstract class Sight
    {
        protected readonly GameObject Root;
        readonly List<Object> _own = new List<Object>();

        /// <summary>What it costs when all of it is seen.</summary>
        public int Triangles { get; protected set; }
        public int Draws { get; protected set; }

        protected Sight(string name, Transform under)
        {
            Root = new GameObject(name);
            Root.transform.SetParent(under, false);
        }

        /// <summary>As it is `t` seconds after it began, of `length`.</summary>
        public abstract void Show(float t, float length);

        protected T Own<T>(T made) where T : Object { _own.Add(made); return made; }

        protected MeshRenderer Part(string name, Mesh mesh, params Material[] looks)
        {
            var part = new GameObject(name);
            part.transform.SetParent(Root.transform, false);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = looks;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            Draws += mesh.subMeshCount;
            for (int sub = 0; sub < mesh.subMeshCount; sub++) Triangles += (int)mesh.GetIndexCount(sub) / 3;
            return renderer;
        }

        /// <summary>It is gone at once.</summary>
        public void Release()
        {
            if (Root != null)       // (else its world has gone, and it with that)
            {
                Root.SetActive(false);
                Object.Destroy(Root);
            }
            foreach (Object each in _own) Object.Destroy(each);
            _own.Clear();
        }

        // ------------------------------------------------------------------ what more than one of them needs

        protected static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);

        /// <summary>By chance, but the same for the same seed on every device: nought to one.</summary>
        public static float Chance(uint seed, int which)
        {
            uint h = seed ^ (uint)which * 0x9E3779B9u;
            h = (h ^ h >> 16) * 0x85EBCA6Bu;
            h = (h ^ h >> 13) * 0xC2B2AE35u;
            return ((h ^ h >> 16) & 0xFFFFFFu) / 16777216f;
        }

        protected static float Ease(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }

        /// <summary>From nought to one, and a little over it on the way.</summary>
        protected static float Pop(float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            float back = t - 1f;
            return 1f + 2.7f * back * back * back + 1.7f * back * back;
        }

        /// <summary>What something small stands on there: the ground, a floor, a deck, or the water. `near` is on it, or a little over or under it.</summary>
        public static float Floor(World world, Vector3 near, out bool wet)
        {
            float ground = world.Footing(near, world.SurfaceHeight(near.x, near.z)), water = world.Terrain.WaterY;
            wet = !float.IsNaN(water) && water > ground + 0.02f;
            return wet ? water : ground;
        }
    }

    /// <summary>
    /// What a friend at the Mac sends the wearer to see (#288): fireflies, ducks and a hat. The one system that draws it, in the headset and on the Mac alike, from what
    /// the service has said. Nothing here is in a save, a commit, a rule or the score, and none of it is there for longer than the service said.
    /// </summary>
    public sealed class PlayAlong : IDisposable
    {
        sealed class Shown
        {
            public Effect Is;
            public Sight Looks;
            public float T;
        }

        readonly World _world;
        readonly Transform _root;
        readonly List<Shown> _shown = new List<Shown>();

        public PlayAlong(World world)
        {
            _world = world;
            _root = new GameObject("Play along").transform;
            _root.SetParent(world.transform, false);
        }

        /// <summary>How long this frame is on the wall, whatever the world's own clock does. (Frames that are made to order say how long they are.)</summary>
        public static float Passed => Time.captureDeltaTime > 0f ? Time.captureDeltaTime : Time.unscaledDeltaTime;

        public World World => _world;
        public int Count => _shown.Count;
        public Effect At(int i) => _shown[i].Is;
        public Sight LooksOf(string id) => _shown.Find(s => s.Is.Id == id)?.Looks;
        public Effect Find(string id) => _shown.Find(s => s.Is.Id == id)?.Is;
        /// <summary>How many seconds it goes on, or nought.</summary>
        public float Left(string id) { Shown s = _shown.Find(x => x.Is.Id == id); return s != null ? Mathf.Max(0f, s.Is.Seconds - s.T) : 0f; }

        public static Sight Of(World world, Effect effect, Transform under)
        {
            switch (effect.Kind)
            {
                case Effect.Fireflies: return new Fireflies(world, effect, under);
                case Effect.Ducks: return new Ducks(world, effect, under);
                case Effect.Hat: return new Hat(world, effect, under);
                default: return null;
            }
        }

        /// <param name="late">How many seconds ago it began.</param>
        public void Show(Effect effect, float late = 0f)
        {
            if (effect == null || late >= effect.Seconds || Find(effect.Id) != null) return;
            var one = new Shown { Is = effect, Looks = Of(_world, effect, _root), T = Mathf.Max(0f, late) };
            if (one.Looks == null) return;
            _shown.Add(one);
            one.Looks.Show(one.T, effect.Seconds);
        }

        /// <summary>One is over. Whatever nobody has here is passed over.</summary>
        public bool Over(string id)
        {
            int i = _shown.FindIndex(s => s.Is.Id == id);
            if (i < 0) return false;
            _shown[i].Looks.Release();
            _shown.RemoveAt(i);
            return true;
        }

        /// <summary>As the headset is told: one, which began so many seconds ago; or one that is over; or neither, and then all of them are.</summary>
        public void Hears(Effect effect, float late, string over)
        {
            if (effect != null) Show(effect, late);
            else if (over != null) Over(over);
            else Clear();
        }

        public void Clear()
        {
            foreach (Shown one in _shown) one.Looks.Release();
            _shown.Clear();
        }

        /// <summary>Once in each frame.</summary>
        public void Tick(float dt)
        {
            for (int i = _shown.Count - 1; i >= 0; i--)
            {
                Shown one = _shown[i];
                one.T += dt;
                if (one.T >= one.Is.Seconds) Over(one.Is.Id);
                else one.Looks.Show(one.T, one.Is.Seconds);
            }
        }

        public void Dispose()
        {
            Clear();
            if (_root != null) Object.Destroy(_root.gameObject);
        }
    }
}
