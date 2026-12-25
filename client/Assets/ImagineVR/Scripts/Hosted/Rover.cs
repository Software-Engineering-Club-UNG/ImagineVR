using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The toy car that a friend drives from the Mac about the wearer's feet (#289): docs/hosted-play.md, "The rover". What both ends have to know of it. It is no thing of the
    /// world: nothing that walks over what is there comes upon it, and so no save, rule, zone, count or builder does.
    /// </summary>
    public static class Rover
    {
        /// <summary>What it is called in `motion` and in the acts. The Mac's world gives this number to no thing.</summary>
        public const int Number = int.MaxValue;
        /// <summary>Among the things that a friend at the Mac can send.</summary>
        public const string Kind = "rover";
        /// <summary>In metres, from the middle of its wheels where they stand: what a hand has to touch, which is a little more than there is of it, with its flag.</summary>
        public static readonly Bounds Reach = new Bounds(new Vector3(0f, 0.14f, 0f), new Vector3(0.2f, 0.28f, 0.28f));

        /// <summary>What is said of it besides its place, in the 16 bits of `motion` that say what a thing is doing.</summary>
        public struct Doing
        {
            /// <summary>Whose hand has it: 0 nobody's, 1 the left, 2 the right.</summary>
            public int Hand;
            public bool Waves, Revs, Flies;
            /// <summary>How often it was put back with a puff and has honked, and how many acts with it the Mac has taken. They go round: modulo 8, 16 and 16.</summary>
            public int Puffs, Horns, Acts;

            public int Bits => Hand & 3 | (Waves ? 4 : 0) | (Revs ? 8 : 0) | (Flies ? 16 : 0) | (Puffs & 7) << 5 | (Horns & 15) << 8 | (Acts & 15) << 12;

            public static Doing Of(int bits) => new Doing
            {
                Hand = bits & 3, Waves = (bits & 4) != 0, Revs = (bits & 8) != 0, Flies = (bits & 16) != 0, Puffs = bits >> 5 & 7, Horns = bits >> 8 & 15, Acts = bits >> 12 & 15
            };
        }

        /// <summary>That one is set down, as it is asked for and as both ends are told.</summary>
        public sealed class Call
        {
            public string Id;
            public long G;
            public Vector3 At;
            public float Yaw;
            public uint Seed;

            public Dictionary<string, object> Said() => new Dictionary<string, object>
            {
                ["k"] = "rover", ["id"] = Id, ["g"] = (double)G, ["at"] = HostedState.Numbers(At.x, At.y, At.z), ["yaw"] = Math.Round(Yaw, 2), ["seed"] = (double)Seed
            };

            /// <summary>Null: that is none.</summary>
            public static Call Read(Dictionary<string, object> said)
            {
                if (!(said.Text("id") is string id) || !(said.Get("at") is List<object> at) || at.Count != 3 || !(said.Number("seed") is double seed) || seed < 0 || seed > uint.MaxValue) return null;
                foreach (object each in at) if (!(each is double v) || double.IsNaN(v) || Math.Abs(v) > 10000.0) return null;
                return new Call
                {
                    Id = id, G = (long)(said.Number("g") ?? 0), At = new Vector3(HostedState.Number(at, 0), HostedState.Number(at, 1), HostedState.Number(at, 2)),
                    Yaw = (float)(said.Number("yaw") ?? 0), Seed = (uint)seed
                };
            }
        }
    }

    /// <summary>
    /// How it looks, moves and sounds, by where it is put from one frame to the next: the wheels turn as far as it goes, the front ones point where it turns to, it leans out of a
    /// bend and nods as it stops. A duckling drives it. The same in the headset and in the Mac's picture; heard only where `Sounds`.
    /// </summary>
    [DefaultExecutionOrder(600)]        // after the hand that has it
    public sealed class RoverLooks : MonoBehaviour
    {
        /// <summary>Of a wheel, and where the wheels are; in metres.</summary>
        public const float Wheel = 0.037f, Track = 0.07f, Base = 0.075f;
        const float Appears = 0.4f;
        static readonly int TintId = Shader.PropertyToID("_Tint"), AppearId = Shader.PropertyToID("_Appear");
        /// <summary>Body, its dark side, stripe, flag.</summary>
        static readonly string[][] Paints =
        {
            new[] { "#FF4B3E", "#C93127", "#FFF4DC", "#2FD3C6" }, new[] { "#22B8E0", "#1688AC", "#FFF4DC", "#FF6B4A" }, new[] { "#A25BFF", "#7638C9", "#FFF4DC", "#FFC83D" }
        };

        World _world;
        Transform _body, _head, _mast;
        readonly Transform[] _wheels = new Transform[4];
        readonly List<UnityEngine.Object> _own = new List<UnityEngine.Object>();
        MeshRenderer _shadow;
        Mesh _flag;
        Vector3[] _cloth, _verts;
        AudioSource _motor, _voice;
        MaterialPropertyBlock _props;
        Vector3 _wasAt, _velocity;
        Quaternion _wasTurn;
        bool _placed, _held;
        float _t, _speed, _spin, _steer, _roll, _rollGoes, _nod, _nodGoes, _sit, _sitGoes, _mastX, _mastXGoes, _mastZ, _mastZGoes, _waving, _honked = -9f, _looks;
        int _puffs = -1, _horns = -1;

        /// <summary>Where it is, if nobody else puts it there.</summary>
        public Func<Pose> Where;
        public Rover.Doing Is;
        public bool Held, Sounds;
        /// <summary>It would be here, and is not yet: it hangs a little above the ground.</summary>
        public bool Ghost;
        /// <summary>How often it has been heard to honk and seen to puff.</summary>
        public int Honks { get; private set; }
        public int Puffed { get; private set; }
        public float Speed => _speed;
        /// <summary>In degrees: how far the wheels have turned, where the front ones point, and how far the mast of the flag is over to one side.</summary>
        public float Spun => _spin;
        public float Steers => _steer;
        public float Sways => _mastZ;

        public static RoverLooks Of(World world, uint seed, Transform under)
        {
            var it = new GameObject("Rover").AddComponent<RoverLooks>();
            it.transform.SetParent(under, false);
            it._world = world;
            it.Build(Paints[(int)(Sight.Chance(seed, 1) * Paints.Length) % Paints.Length]);
            return it;
        }

        static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);

        // ------------------------------------------------------------------ what it is made of

        void Build(string[] paint)
        {
            _props = new MaterialPropertyBlock();
            _props.SetColor(TintId, Color.white);
            _props.SetFloat(AppearId, 1f);
            _body = new GameObject("Body").transform;
            _body.SetParent(transform, false);
            Part("Car", _body, Small(Car(paint), "Rover"));
            _head = Part("Driver", _body, Small(Driver(), "Rover's driver"));
            _head.localPosition = V(0f, 0.125f, -0.022f);
            _mast = Part("Mast", _body, Small(Mast(), "Rover's mast"));
            _mast.localPosition = V(-0.045f, 0.075f, -0.1f);
            _flag = Small(Flag(paint[3]), "Rover's flag");
            _flag.MarkDynamic();
            (_cloth, _verts) = (_flag.vertices, _flag.vertices);
            Bounds cloth = _flag.bounds;
            cloth.Expand(0.05f);
            _flag.bounds = cloth;
            Part("Flag", _mast, _flag);
            Mesh wheel = Small(Tyre(paint[2]), "Rover's wheel");
            for (int i = 0; i < 4; i++)
            {
                _wheels[i] = Part("Wheel " + i, transform, wheel);
                _wheels[i].localPosition = V((i & 1) == 0 ? -Track : Track, Wheel, i < 2 ? Base : -Base);
                if ((i & 1) == 0) _wheels[i].localScale = V(-1f, 1f, 1f);
            }
            Mesh dark = Shadows.Bake(new List<Matrix4x4> { Matrix4x4.TRS(V(0f, 0.006f, 0f), Quaternion.identity, V(0.13f, 0.85f, 0.17f)) }, null);
            _own.Add(dark);
            var under = new GameObject("Shadow");
            under.transform.SetParent(transform, false);
            under.AddComponent<MeshFilter>().sharedMesh = dark;
            _shadow = under.AddComponent<MeshRenderer>();
            _shadow.sharedMaterial = Shadows.Material;
            Quietly(_shadow);
        }

        static void Quietly(MeshRenderer looks)
        {
            looks.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            looks.receiveShadows = false;
        }

        Transform Part(string name, Transform under, Mesh mesh)
        {
            if (!_own.Contains(mesh)) _own.Add(mesh);
            var part = new GameObject(name);
            part.transform.SetParent(under, false);
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer looks = part.AddComponent<MeshRenderer>();
            looks.sharedMaterial = _world.Objects.LitMaterial;
            Quietly(looks);
            looks.SetPropertyBlock(_props);
            return part.transform;
        }

        /// <summary>It is built ten times as big as it is and then made small: the builder leaves out triangles that measure a millimetre, or knows not which way they face.</summary>
        const float Times = 10f;
        static MeshBuilder Large() => new MeshBuilder().Push(Vector3.zero, Vector3.zero, Vector3.one * Times);

        static Mesh Small(MeshBuilder mb, string name)
        {
            Mesh mesh = mb.Build(name);
            Vector3[] all = mesh.vertices;
            for (int i = 0; i < all.Length; i++) all[i] /= Times;
            mesh.vertices = all;
            mesh.RecalculateBounds();
            return mesh;
        }

        static MeshBuilder Car(string[] paint)
        {
            MeshBuilder mb = Large();
            mb.Shade(0.03f);
            // the tub, the long nose, and the tail behind the seat
            mb.Col("#3B3F4C").BevelBox(V(0f, 0.036f, 0f), V(0.092f, 0.022f, 0.215f), 0.006f);
            mb.Col(paint[0]).BevelBox(V(0f, 0.062f, 0.004f), V(0.106f, 0.036f, 0.212f), 0.011f);
            mb.BevelBox(V(0f, 0.088f, 0.066f), V(0.092f, 0.03f, 0.088f), 0.011f, 0.82f, 0.72f);
            mb.BevelBox(V(0f, 0.09f, -0.081f), V(0.09f, 0.036f, 0.052f), 0.011f, 0.86f, 0.7f);
            mb.Col(paint[2]).BevelBox(V(0f, 0.1025f, 0.066f), V(0.026f, 0.006f, 0.068f), 0.002f);
            mb.BevelBox(V(0f, 0.108f, -0.081f), V(0.026f, 0.005f, 0.036f), 0.002f);
            // the sill round the seat, and a windscreen that hides nobody
            mb.Col("#2C2F39").BevelBox(V(0f, 0.081f, -0.018f), V(0.078f, 0.006f, 0.074f), 0.002f);
            foreach (float s in new[] { -1f, 1f }) mb.Col(paint[1]).BevelBox(V(s * 0.044f, 0.086f, -0.018f), V(0.013f, 0.018f, 0.082f), 0.005f);
            mb.Col("#D7F3FF").Push(V(0f, 0.108f, 0.021f), V(-28f, 0f, 0f)).BevelBox(Vector3.zero, V(0.066f, 0.024f, 0.004f), 0.0015f, 0.8f, 1f).Pop();
            // mudguards, as round as five edges are
            foreach (float s in new[] { -1f, 1f })
                foreach (float e in new[] { -1f, 1f })
                    for (int k = -1; k <= 1; k++)
                        mb.Col(k == 0 ? paint[0] : paint[1]).Push(V(s * Track, Wheel, e * Base), V(k * 48f, 0f, 0f)).BevelBox(V(0f, Wheel + 0.0105f, 0f), V(0.036f, 0.007f, 0.04f), 0.0025f).Pop();
            // two round eyes and a grin
            foreach (float s in new[] { -1f, 1f })
            {
                mb.Col("#F2F4F7").Push(V(s * 0.031f, 0.083f, 0.108f), V(90f, 0f, 0f)).Cyl(Vector3.zero, 0.0185f, 0.0185f, 0.009f, 10).Pop();
                mb.Emit(0.55f).Col("#FFE98A").Sphere(V(s * 0.031f, 0.083f, 0.116f), V(0.0145f, 0.0145f, 0.006f), 1).Emit();
            }
            for (int k = -2; k <= 2; k++) mb.Col("#2C2F39").Push(V(k * 0.0115f, 0.058f + k * k * 0.0016f, 0.1105f), V(0f, 0f, k * 16f)).BevelBox(Vector3.zero, V(0.0125f, 0.0055f, 0.004f), 0.001f).Pop();
            mb.Col("#DDE2EA").Rod(V(-0.05f, 0.038f, 0.117f), V(0.05f, 0.038f, 0.117f), 0.0065f, 6);
            mb.Rod(V(-0.047f, 0.04f, -0.113f), V(0.047f, 0.04f, -0.113f), 0.006f, 6);
            // two pipes and a wing: it is a racing car, if you ask it
            foreach (float s in new[] { -1f, 1f })
            {
                mb.Col("#C6CCD6").Rod(V(s * 0.024f, 0.053f, -0.1f), V(s * 0.027f, 0.062f, -0.128f), 0.0065f, 0.0085f, 7);
                mb.Col("#23252C").Rod(V(s * 0.027f, 0.0622f, -0.1283f), V(s * 0.0271f, 0.0625f, -0.1289f), 0.0062f, 0.0062f, 7);
                mb.Col("#FF7A6B").Emit(0.3f).BevelBox(V(s * 0.038f, 0.078f, -0.104f), V(0.014f, 0.009f, 0.006f), 0.002f).Emit();
                mb.Col("#2C2F39").BevelBox(V(s * 0.03f, 0.121f, -0.103f), V(0.005f, 0.032f, 0.013f), 0.001f);
            }
            mb.Col(paint[0]).Push(V(0f, 0.139f, -0.106f), V(-9f, 0f, 0f)).BevelBox(Vector3.zero, V(0.122f, 0.007f, 0.036f), 0.0025f).Pop();
            // a number on each side
            foreach (float s in new[] { -1f, 1f })
            {
                mb.Col("#FFFFFF").Push(V(s * 0.0535f, 0.0635f, 0f), V(0f, 0f, -s * 90f)).Cyl(Vector3.zero, 0.0165f, 0.0165f, 0.0012f, 12).Pop();
                mb.Col("#23252C").BevelBox(V(s * 0.0552f, 0.0635f, 0f), V(0.0012f, 0.019f, 0.0048f), 0.0003f);
            }
            // whoever drives, up to the neck
            mb.Shade(0.04f).Col("#FFD84A").Sphere(V(0f, 0.099f, -0.022f), V(0.026f, 0.026f, 0.025f), 1);
            foreach (float s in new[] { -1f, 1f }) mb.Col("#F7C531").Push(V(s * 0.024f, 0.1f, -0.006f), V(-60f, s * 24f, 0f)).Sphere(Vector3.zero, V(0.008f, 0.02f, 0.011f), 0).Pop();
            mb.Col("#2C2F39").Push(V(0f, 0.097f, 0.017f), V(-62f, 0f, 0f)).Torus(Vector3.zero, 0.0125f, 0.0028f, 10, 5).Pop();
            mb.Col(paint[3]).Push(V(0f, 0.117f, -0.022f)).Torus(Vector3.zero, 0.0165f, 0.0062f, 9, 5).Pop();
            return mb;
        }

        /// <summary>The head of a duckling with a helmet and goggles, about its neck.</summary>
        static MeshBuilder Driver()
        {
            MeshBuilder mb = Large();
            mb.Shade(0.03f).Col("#FFD84A").Sphere(V(0f, 0.022f, 0.002f), V(0.029f, 0.0275f, 0.0285f), 2);
            mb.Col("#FF9330").Push(V(0f, 0.0145f, 0.0325f), V(8f, 0f, 0f)).BevelBox(Vector3.zero, V(0.021f, 0.0058f, 0.022f), 0.0022f, 0.9f, 0.9f).Pop();
            mb.Col("#E87C1C").Push(V(0f, 0.0088f, 0.0295f), V(14f, 0f, 0f)).BevelBox(Vector3.zero, V(0.017f, 0.0042f, 0.015f), 0.0018f).Pop();
            // helmet, strap and goggles
            mb.Col("#8A4B2D").Push(V(0f, 0.0285f, -0.0025f), V(-10f, 0f, 0f)).Dome(Vector3.zero, 0.0318f, 0.0255f, 12, 4).Pop();
            foreach (float s in new[] { -1f, 1f })
            {
                mb.Col("#8A4B2D").Sphere(V(s * 0.0275f, 0.0165f, -0.002f), V(0.006f, 0.0125f, 0.0095f), 1);
                mb.Col("#2C2F39").Push(V(s * 0.0118f, 0.0262f, 0.0255f), V(90f, s * 16f, 0f)).Cyl(V(0f, -0.004f, 0f), 0.0118f, 0.0112f, 0.0085f, 12).Pop();
                mb.Col("#FFFFFF").Push(V(s * 0.0128f, 0.0262f, 0.0297f), V(90f, s * 16f, 0f)).Cyl(Vector3.zero, 0.0092f, 0.0088f, 0.0012f, 12).Pop();
                mb.Col("#1B1C22").Push(V(s * 0.0122f, 0.0255f, 0.0308f), V(90f, s * 16f, 0f)).Cyl(Vector3.zero, 0.005f, 0.0048f, 0.0012f, 10).Pop();
                mb.Col("#FFFFFF").Sphere(V(s * 0.0122f + 0.0018f, 0.0276f, 0.0321f), 0.0014f, 0);
            }
            mb.Col("#2C2F39").Rod(V(-0.004f, 0.0268f, 0.0295f), V(0.004f, 0.0268f, 0.0295f), 0.0018f, 5);
            return mb;
        }

        static MeshBuilder Mast()
        {
            MeshBuilder mb = Large();
            mb.Col("#2C2F39").Cyl(V(0f, 0.006f, 0f), 0.0065f, 0.005f, 0.012f, 7).Rod(V(0f, 0.012f, 0f), V(0f, 0.218f, 0f), 0.0021f, 0.0014f, 5);
            mb.Col("#FFF4DC").Sphere(V(0f, 0.221f, 0f), 0.0055f, 1);
            return mb;
        }

        const int Folds = 6;
        const float Long = 0.125f, High = 0.072f, Top = 0.214f;
        /// <summary>A pennant that points backwards from the top of the mast.</summary>
        static MeshBuilder Flag(string colour)
        {
            MeshBuilder mb = Large();
            for (int i = 0; i < Folds; i++)
            {
                float a = i / (float)Folds, b = (i + 1) / (float)Folds;
                Vector3 P(float along, float side) => V(0f, Top - High * (0.5f + side * 0.5f * (1f - along * 0.86f)), -along * Long);
                mb.Col(i == 2 || i == 3 ? "#FFF4DC" : colour);
                mb.QuadTwoSided(P(a, -1f), P(b, -1f), P(b, 1f), P(a, 1f));
            }
            return mb;
        }

        /// <summary>One wheel, whose outside is at the right.</summary>
        static MeshBuilder Tyre(string rim)
        {
            MeshBuilder mb = Large();
            mb.Push(Vector3.zero, V(0f, 0f, -90f));
            mb.Shade(0.05f).Col("#2A2C35").Cyl(V(0f, -0.0155f, 0f), Wheel * 0.92f, Wheel, 0.007f, 14).Cyl(V(0f, -0.0085f, 0f), Wheel, Wheel, 0.017f, 14).Cyl(V(0f, 0.0085f, 0f), Wheel, Wheel * 0.9f, 0.007f, 14);
            // the tread, so that it is seen to turn
            for (int k = 0; k < 14; k++) mb.Col("#3D404C").Push(Vector3.zero, V(0f, k * 360f / 14f + 12f, 0f)).BevelBox(V(Wheel, 0f, 0f), V(0.0035f, 0.024f, 0.0065f), 0.001f).Pop();
            mb.Shade(0f).Col(rim).Cyl(V(0f, 0.0145f, 0f), 0.0225f, 0.0205f, 0.003f, 12);
            for (int k = 0; k < 5; k++) mb.Col("#2A2C35").Push(Vector3.zero, V(0f, k * 72f, 0f)).Cyl(V(0.0128f, 0.0172f, 0f), 0.0042f, 0.0042f, 0.0008f, 7).Pop();
            mb.Col("#FFC83D").Cyl(V(0f, 0.017f, 0f), 0.0062f, 0.0045f, 0.0035f, 8).Pop();
            return mb;
        }

        // ------------------------------------------------------------------ how it moves

        /// <summary>It is somewhere else, and has not gone there.</summary>
        public void Leaps() => _placed = false;

        void LateUpdate()
        {
            float dt = Mathf.Clamp(PlayAlong.Passed, 0f, 0.1f);
            if (dt > 0f) Moves(dt);
        }

        internal void Moves(float dt)
        {
            if (Where != null)
            {
                Pose at = Where();
                transform.SetPositionAndRotation(at.position, at.rotation);
            }
            _t += dt;
            Vector3 here = transform.position;
            Quaternion turned = transform.rotation;
            if (!_placed || (here - _wasAt).sqrMagnitude > 0.36f || _puffs >= 0 && _puffs != Is.Puffs || Held != _held) (_wasAt, _wasTurn, _velocity) = (here, turned, Vector3.zero);
            _placed = true;
            _held = Held;
            Vector3 velocity = (here - _wasAt) / dt, was = _velocity;
            // (on the headset what it goes by comes in steps, and a picture of a car that shakes is no picture of a car)
            float soft = 1f - Mathf.Exp(-dt * 18f);
            _velocity = Vector3.Lerp(_velocity, velocity, soft);
            Vector3 up = transform.up, along = transform.forward;
            float ahead = Held ? 0f : Vector3.Dot(_velocity, along), gains = Held ? 0f : (ahead - _speed) / dt;
            _speed = ahead;
            float yaw = Held ? 0f : Mathf.DeltaAngle(0f, (turned * Quaternion.Inverse(_wasTurn)).eulerAngles.y) / dt;
            (_wasAt, _wasTurn) = (here, turned);

            bool there = !Is.Flies && !Held;
            float turns = there ? ahead : Is.Flies ? 0.6f : 0f;
            if (Is.Revs) turns = 1.7f;
            _spin = Mathf.Repeat(_spin + turns / Wheel * Mathf.Rad2Deg * dt, 360f);
            float to = there && Mathf.Abs(ahead) > 0.08f ? Mathf.Clamp(Mathf.Atan(yaw * Mathf.Deg2Rad * Base * 2f / ahead) * Mathf.Rad2Deg * 1.3f, -34f, 34f) : Is.Revs ? Mathf.Sin(_t * 5f) * 26f : there ? _steer : 0f;
            _steer = Mathf.Lerp(_steer, to, 1f - Mathf.Exp(-dt * 14f));
            for (int i = 0; i < 4; i++) _wheels[i].localRotation = Quaternion.Euler(0f, i < 2 ? _steer : 0f, 0f) * Quaternion.Euler(_spin, 0f, 0f);

            // springs: it leans out of the bend, squats as it starts, nods as it stops and sits down hard where it lands
            Spring(ref _roll, ref _rollGoes, there ? Mathf.Clamp(yaw * Mathf.Deg2Rad * ahead * 3.4f, -11f, 11f) : 0f, 260f, 17f, dt);
            Spring(ref _nod, ref _nodGoes, there ? Mathf.Clamp(-gains * 2.1f, -9f, 9f) : 0f, 240f, 13f, dt);
            float falls = Vector3.Dot(_velocity - was, up);
            if (!Held && was.y < -0.6f && falls > 0.4f) _sitGoes -= Mathf.Clamp(falls, 0f, 3f) * 0.16f;
            Spring(ref _sit, ref _sitGoes, 0f, 420f, 15f, dt);
            float hums = Held && !Is.Revs ? 0f : Mathf.Sin(_t * 95f) * Mathf.Lerp(0.0007f, 0.0003f, Mathf.Abs(ahead)) * (Is.Revs ? 2.4f : 1f);
            Honking();
            float since = _t - _honked, toot = since < 0.5f ? Mathf.Sin(since * 26f) * Mathf.Exp(-since * 7f) : 0f;
            float hangs = Ghost ? 0.035f + Mathf.Sin(_t * 3f) * 0.012f : 0f;
            _body.localPosition = V(0f, Mathf.Clamp(_sit, -0.014f, 0.02f) + hums + 0.006f * Mathf.Max(0f, toot), 0f);
            _body.localRotation = Quaternion.Euler(_nod, 0f, _roll);
            _body.localScale = V(1f + 0.05f * toot, 1f - 0.08f * toot, 1f + 0.05f * toot);
            float size = _t < Appears ? Pop(_t / Appears) : 1f;
            transform.localScale = Vector3.one * Mathf.Max(size, 0.001f);
            if (Ghost) transform.position += Vector3.up * hangs;
            _shadow.enabled = there;
            Drives(dt, yaw, toot);
            Waves(dt, ahead, gains, yaw);
            Puffing();
            Heard(ahead);
        }

        static void Spring(ref float at, ref float goes, float to, float stiff, float damp, float dt)
        {
            for (int k = 0; k < 2; k++)
            {
                goes += ((to - at) * stiff - goes * damp) * dt * 0.5f;
                at += goes * dt * 0.5f;
            }
        }

        static float Pop(float t) { float back = t - 1f; return 1f + 2.7f * back * back * back + 1.7f * back * back; }

        /// <summary>The driver looks into the bend; and when somebody has picked them up, at whoever that is.</summary>
        void Drives(float dt, float yaw, float toot)
        {
            Quaternion to = Quaternion.Euler(-toot * 14f, Mathf.Clamp(yaw * 0.22f, -38f, 38f), -_roll * 0.8f);
            if ((Held || Mathf.Abs(_speed) < 0.05f && Mathf.Repeat(_t, 7f) > 4.2f) && _world.Head != null)
            {
                Vector3 way = _body.InverseTransformPoint(_world.Head.position) - _head.localPosition;
                if (way.sqrMagnitude < 16f)
                {
                    float side = Mathf.Clamp(Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg, -105f, 105f), high = Mathf.Clamp(Mathf.Atan2(way.y, new Vector2(way.x, way.z).magnitude) * Mathf.Rad2Deg, -35f, 60f);
                    to = Quaternion.Euler(-high, side, Mathf.Sin(_t * 1.7f) * 7f);
                }
            }
            _head.localRotation = Quaternion.Slerp(_head.localRotation, to, 1f - Mathf.Exp(-dt * 9f));
            _head.localPosition = V(0f, 0.125f + Mathf.Abs(Mathf.Sin(_t * 9f)) * 0.0022f * Mathf.Clamp01(Mathf.Abs(_speed)) + Mathf.Max(0f, toot) * 0.006f, -0.022f);
        }

        void Waves(float dt, float ahead, float gains, float yaw)
        {
            _waving = Mathf.MoveTowards(_waving, Is.Waves ? 1f : 0f, dt * 5f);
            float beat = Mathf.Sin(_t * 9.5f) * 38f * _waving;
            Spring(ref _mastX, ref _mastXGoes, Mathf.Clamp(-ahead * 9f - gains * 1.4f, -24f, 24f), 150f, 5f, dt);
            Spring(ref _mastZ, ref _mastZGoes, beat + Mathf.Clamp(yaw * 0.06f, -14f, 14f), 260f, 11f, dt);
            _mast.localRotation = Quaternion.Euler(_mastX, 0f, _mastZ);
            // the cloth goes behind the mast, more of it the further out
            float wind = 0.25f + Mathf.Clamp01(Mathf.Abs(ahead)) * 0.6f + _waving * 0.9f, droop = 0.55f * (1f - Mathf.Clamp01(Mathf.Abs(ahead) * 1.4f + _waving));
            for (int i = 0; i < _cloth.Length; i++)
            {
                Vector3 p = _cloth[i];
                float out_ = -p.z / Long;
                p.x += Mathf.Sin(_t * (7f + 9f * _waving) - out_ * 6.5f) * 0.017f * out_ * wind - _mastZGoes * 0.00006f * out_;
                p.y -= droop * out_ * out_ * 0.04f;
                p.z *= 1f - droop * 0.35f;
                _verts[i] = p;
            }
            _flag.vertices = _verts;
        }

        // ------------------------------------------------------------------ what is heard, and the puff

        void Honking()
        {
            if (_horns >= 0 && _horns != Is.Horns)
            {
                _honked = _t;
                Honks++;
                if (Audible) { Speaks(); Says("toot", 0.3f, 1f); }
            }
            _horns = Is.Horns;
        }

        void Puffing()
        {
            if (_puffs >= 0 && _puffs != Is.Puffs)
            {
                Puffed++;
                _t = 0f;        // it comes anew
                _honked = -9f;
                RoverPuff.At(_world, transform.position, transform.parent);
                if (Audible) { Speaks(); Says("pop", 0.12f, 0.9f); }
            }
            _puffs = Is.Puffs;
        }

        /// <summary>By its own voice: Sfx.Play would tell the world of it, and creatures would turn their heads.</summary>
        void Says(string name, float volume, float pitch)
        {
            _voice.clip = Sfx.Get(name);
            (_voice.volume, _voice.pitch) = (volume, pitch);
            _voice.Play();
        }

        bool Audible => Sounds && !Ghost && !_world.Quiet && !_world.Aside;

        void Speaks()
        {
            if (_voice != null) return;
            _motor = Sfx.Loop("toy_motor", transform, 1f);
            _voice = new GameObject("Horn").AddComponent<AudioSource>();
            _voice.transform.SetParent(transform, false);
            _voice.playOnAwake = false;
            _voice.spatialBlend = 1f;
            _voice.dopplerLevel = 0f;
            foreach (AudioSource each in new[] { _motor, _voice })
            {
                each.transform.localPosition = V(0f, 0.06f, 0f);
                each.rolloffMode = AudioRolloffMode.Linear;
                each.minDistance = 0.6f;
                each.maxDistance = each == _motor ? 9f : 20f;
            }
        }

        /// <summary>How loud the motor is just now.</summary>
        public float Motor => _motor != null && _motor.isActiveAndEnabled ? _motor.volume : 0f;

        void Heard(float ahead)
        {
            if (!Audible) { if (_motor != null) _motor.volume = 0f; return; }
            Speaks();
            float works = Is.Revs ? 1f : Is.Flies ? 0.7f : Held ? 0f : Mathf.Clamp01(Mathf.Abs(ahead) / 1.2f);
            _looks = Mathf.Lerp(_looks, works, 0.2f);
            _motor.volume = Mathf.Lerp(0.02f, 0.085f, _looks);
            _motor.pitch = Mathf.Lerp(0.62f, 1.5f, _looks);
            if (!_motor.isPlaying) _motor.Play();
        }

        void OnDestroy()
        {
            foreach (UnityEngine.Object each in _own) Destroy(each);
            _own.Clear();
        }
    }

    /// <summary>A small puff of smoke where it was put back, or taken away. It goes by itself.</summary>
    public sealed class RoverPuff : MonoBehaviour
    {
        const int Many = 8;
        const float Lasts = 0.6f;
        readonly Transform[] _balls = new Transform[Many];
        Mesh _mesh;
        float _t;

        public static void At(World world, Vector3 at, Transform under)
        {
            var it = new GameObject("Puff").AddComponent<RoverPuff>();
            it.transform.SetParent(under != null ? under : world.transform, false);
            it.transform.SetPositionAndRotation(at + Vector3.up * 0.06f, Quaternion.identity);
            it._mesh = new MeshBuilder().Shade(0.05f).Col("#FFFFFF").Emit(0.25f).Sphere(Vector3.zero, 1f, 1).Build("Puff");
            for (int i = 0; i < Many; i++)
            {
                var ball = new GameObject("Ball");
                ball.transform.SetParent(it.transform, false);
                ball.AddComponent<MeshFilter>().sharedMesh = it._mesh;
                MeshRenderer looks = ball.AddComponent<MeshRenderer>();
                looks.sharedMaterial = world.Objects.LitMaterial;
                looks.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                it._balls[i] = ball.transform;
            }
            it.Shows();
        }

        void LateUpdate()
        {
            _t += PlayAlong.Passed;
            if (_t >= Lasts) Destroy(gameObject);
            else Shows();
        }

        void Shows()
        {
            float u = _t / Lasts, out_ = 1f - (1f - u) * (1f - u);
            for (int i = 0; i < Many; i++)
            {
                float a = i * Mathf.PI * 2f / (Many - 1) + 0.4f;
                Vector3 way = i == Many - 1 ? Vector3.up * 0.9f : new Vector3(Mathf.Cos(a), 0.25f + 0.3f * (i % 2), Mathf.Sin(a));
                _balls[i].localPosition = way * (0.05f + 0.15f * out_);
                _balls[i].localScale = Vector3.one * (Mathf.Lerp(0.045f, 0.062f, out_) * Mathf.Clamp01((1f - u) * 2.2f) * (0.8f + 0.2f * (i % 3)));
            }
        }

        void OnDestroy() { if (_mesh != null) Destroy(_mesh); }
    }
}
