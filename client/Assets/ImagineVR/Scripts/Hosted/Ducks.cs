using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// A mother duck and her ducklings, one behind the other across a clear patch. They hop out of nowhere at one end and into nowhere at the other. The last one stops
    /// halfway to look about, finds itself alone, and hurries after with its wings going. On water they swim.
    /// </summary>
    public sealed class Ducks : Sight
    {
        public const int Many = 6;
        /// <summary>Metres from one to the next, from the mother to the first, and of one step.</summary>
        const float Gap = 0.33f, First = 0.48f, Stride = 0.155f, Size = 1.2f;
        /// <summary>Seconds that a hop in or out takes, that the last one looks about, and how much faster than the others it then runs.</summary>
        const float Hop = 0.4f, Looks = 2.3f, Hurry = 1.5f;

        static readonly int GaitId = Shader.PropertyToID("_Gait"), FlexId = Shader.PropertyToID("_Flex"), AppearId = Shader.PropertyToID("_Appear");

        sealed class Duck
        {
            public Transform At;
            public MeshRenderer Looks;
            public ShadowCaster Shadow;
            public float Behind, Size, Step, Legs, Phase;
        }

        readonly World _world;
        readonly Vector3 _from, _way, _side;
        readonly float _long;
        readonly uint _seed;
        readonly Duck[] _ducks = new Duck[Many];
        readonly MaterialPropertyBlock _props = new MaterialPropertyBlock();

        public Ducks(World world, Effect of, Transform under) : base("Ducks", under)
        {
            _world = world;
            _seed = of.Seed;
            _from = of.Points[0];
            Vector3 way = of.Points[1] - _from;
            _long = Mathf.Max(way.magnitude, 0.01f);
            _way = way / _long;
            _side = new Vector3(-_way.z, 0f, _way.x).normalized;
            Mesh mother = Own(Mother((int)(Chance(_seed, 1) * 3f)).Build("Duck")), young = Own(Duckling().Build("Duckling"));
            for (int i = 0; i < Many; i++)
            {
                Mesh mesh = i == 0 ? mother : young;
                MeshRenderer looks = Part(i == 0 ? "Mother" : "Duckling " + i, mesh, world.Objects.LitMaterial);
                float size = Size * (i == 0 ? 1f : Mathf.Lerp(0.92f, 1.1f, Chance(_seed, 10 + i)));
                if (i == Many - 1) size = Size * 0.84f;     // the last is the smallest
                _ducks[i] = new Duck
                {
                    At = looks.transform, Looks = looks, Size = size, Behind = i == 0 ? 0f : First + (i - 1) * Gap, Step = i == 0 ? Stride * 1.5f : Stride, Legs = i == 0 ? 0.1f : 0.05f,
                    Phase = Chance(_seed, 20 + i) * Mathf.PI * 2f, Shadow = Shadows.Cast(looks.transform, mesh.bounds)
                };
            }
            Speaks(2);
            Talk(of.Seconds);
        }

        /// <summary>Metres in a second: so fast that the last of them is over at the other end when the time is.</summary>
        float Pace(float length) => (_long + _ducks[Many - 1].Behind) / Mathf.Max(length - Hop * 2f, 0.5f);

        /// <summary>
        /// The mother as she comes and when she is halfway, the ducklings now and then, and a hurried row from the last one when it sees that they have gone. All of it is
        /// soft: it may be behind somebody.
        /// </summary>
        void Talk(float length)
        {
            float pace = Pace(length), low = Mathf.Lerp(0.92f, 1.08f, Chance(_seed, 5));
            void Say(float at, int who, string name, float volume, float pitch) => Cues.Add(new Cue { At = at, Who = who, Name = name, Volume = volume, Pitch = pitch });
            Say(Hop * 1.2f, 0, "quack", 0.085f, low);
            float half = _long * 0.5f / pace + Hop * 0.5f;
            Say(half, 0, "quack", 0.105f, low * 1.04f);
            Say(half + 0.34f, 0, "quack", 0.09f, low * 0.96f);
            float alone = (_long * Stops + _ducks[Many - 1].Behind) / pace + Hop * 0.5f + Looks * 0.88f;
            for (int k = 0; k < 6; k++) Say(alone + k * 0.21f, Many - 1, "peep", 0.13f, 1.12f + 0.05f * (k % 2) + 0.02f * k);
            for (int k = 0; ; k++)
            {
                float at = 1.4f + (k + Chance(_seed, 40 + k) * 0.7f) * 1.5f;
                if (at > length - 1.2f) break;
                if (at > alone - 0.4f && at < alone + 1.6f) continue;     // (then it is the last one's turn)
                Say(at, 1 + (int)(Chance(_seed, 60 + k) * (Many - 2)), "peep", 0.09f, Mathf.Lerp(0.92f, 1.1f, Chance(_seed, 80 + k)));
            }
        }

        /// <summary>How far along the last one stops, as a share of the way.</summary>
        float Stops => Mathf.Lerp(0.3f, 0.45f, Chance(_seed, 3));

        protected override bool Where(int who, out Vector3 at)
        {
            at = _ducks[who].At.position + Vector3.up * (who == 0 ? 0.25f : 0.12f);
            return _ducks[who].Looks.enabled;
        }

        public override void Show(float t, float length)
        {
            float pace = Pace(length);
            for (int i = 0; i < Many; i++)
            {
                Duck d = _ducks[i];
                float gone = Mathf.Max(0f, t - Hop * 0.5f) * pace - d.Behind, speed = pace, look = 0f, flap = 0f;
                if (i == Many - 1) gone = Dawdles(gone, pace, ref speed, ref look, ref flap);
                float into = Mathf.Clamp01((gone / pace + Hop * 0.5f) / Hop), over = Mathf.Clamp01(((_long - gone) / pace + Hop * 0.5f) / Hop);
                bool there = into > 0f && over > 0f;
                d.Looks.enabled = there;
                d.Shadow.Fade = there ? 0.8f : 0f;
                if (!there) continue;
                float s = Mathf.Clamp(gone, 0f, _long), bend = s * 3.4f + Chance(_seed, 2) * 6f, wide = 0.11f * Ease(s / 0.6f) * Ease((_long - s) / 0.6f);
                Vector3 at = _from + _way * s + _side * (Mathf.Sin(bend) * wide);
                at.y = Floor(_world, at, out bool wet);
                float step = gone / d.Step * Mathf.PI + d.Phase, roll = Mathf.Sin(step) * 9f, bob = Mathf.Abs(Mathf.Cos(step)) * 0.012f, sway = Mathf.Sin(step) * 5f;
                if (i == 0) roll *= 0.75f;
                if (wet) (roll, sway, bob) = (Mathf.Sin(t * 2.1f + d.Phase) * 3f, 0f, Mathf.Sin(t * 1.7f + d.Phase) * 0.008f - d.Legs * 1.25f);
                if (speed <= 0f) (roll, bob) = (0f, wet ? bob : 0f);
                float hop = (1f - into) * into * 4f * 0.13f + (1f - over) * over * 4f * 0.2f;
                float turn = Mathf.Atan2(_way.x, _way.z) * Mathf.Rad2Deg - Mathf.Cos(bend) * wide * 3.4f * 57f + sway + look;
                float size = d.Size * Mathf.Min(Pop(into), Pop(over));
                // it lands: a little flatter, and up again
                float flat = 1f - 0.16f * Mathf.Sin(Mathf.Clamp01((gone / pace - Hop * 0.5f) / 0.22f) * Mathf.PI);
                d.At.SetPositionAndRotation(at + Vector3.up * (hop + bob), Quaternion.Euler(-hop * 90f * (over < 1f ? 1f : -1f), turn, roll));
                d.At.localScale = new Vector3(size / Mathf.Sqrt(flat), size * flat, size / Mathf.Sqrt(flat));
                _props.SetFloat(AppearId, 1f);
                _props.SetVector(GaitId, new Vector4(step, wet || speed <= 0f ? 0f : d.Step * 0.42f, d.Legs, 0f));
                _props.SetVector(FlexId, new Vector4(t * 34f, flap, 0f, 0f));
                d.Looks.SetPropertyBlock(_props);
            }
            Says(_world, t);
        }

        /// <summary>How far the last one has got, which would have come as far as `gone` with the others.</summary>
        float Dawdles(float gone, float pace, ref float speed, ref float look, ref float flap)
        {
            float stops = _long * Stops, t = (gone - stops) / pace;
            if (t <= 0f) return gone;
            if (t < Looks)
            {
                // one way, the other way, and then where they went
                speed = 0f;
                float u = t / Looks, first = Chance(_seed, 4) < 0.5f ? 1f : -1f;
                look = first * (75f * Ease(u / 0.14f) - 145f * Ease((u - 0.36f) / 0.16f) + 70f * Ease((u - 0.8f) / 0.1f));
                // a start, when it sees that they have gone
                flap = u > 0.86f ? 5f : 0f;
                return stops;
            }
            float ran = stops + (t - Looks) * pace * (1f + Hurry);
            if (ran >= gone) return gone;
            speed = pace * (1f + Hurry);
            flap = 5f;
            return ran;
        }

        // ------------------------------------------------------------------ how they are made: standing on nothing's height, looking along z

        static readonly string[][] Feathers =
        {
            new[] { "#F7F2E6", "#FFFFFF", "#F7F2E6", "#FF9A2E" },      // a white one
            new[] { "#8A6B4B", "#C9AE86", "#2F7D4F", "#F2B632" },      // a green head
            new[] { "#5B4636", "#D8C3A0", "#7A5C42", "#E88A2D" },      // a brown one
        };

        static MeshBuilder Mother(int which)
        {
            string[] of = Feathers[Mathf.Clamp(which, 0, Feathers.Length - 1)];
            var mb = new MeshBuilder();
            Feet(mb, 0.052f, 0.1f, 1.35f, of[3]);
            mb.Shade(0.05f).Col(of[0]).Sphere(V(0f, 0.185f, -0.015f), V(0.105f, 0.1f, 0.155f), 1);
            mb.Col(of[1]).Sphere(V(0f, 0.17f, 0.05f), V(0.085f, 0.085f, 0.105f), 1);
            mb.Col(of[0]).Push(V(0f, 0.235f, -0.14f), V(-62f, 0f, 0f)).Cone(Vector3.zero, 0.055f, 0.11f, 5).Pop();
            foreach (float s in new[] { -1f, 1f }) mb.Col(of[1]).Sphere(V(s * 0.098f, 0.2f, -0.03f), V(0.026f, 0.062f, 0.11f), 0);
            mb.Col(of[2]).Rod(V(0f, 0.215f, 0.08f), V(0f, 0.325f, 0.116f), 0.05f, 0.038f, 6).Sphere(V(0f, 0.352f, 0.125f), V(0.056f, 0.055f, 0.063f), 1);
            if (which == 1) mb.Col("#FFFFFF").Cyl(V(0f, 0.262f, 0.097f), 0.047f, 0.046f, 0.016f, 6);
            Face(mb, V(0f, 0.352f, 0.125f), 0.06f, of[3], 1f, 0.1f);
            return mb;
        }

        static MeshBuilder Duckling()
        {
            var mb = new MeshBuilder();
            Feet(mb, 0.027f, 0.05f, 0.8f, "#FF9330");
            mb.Shade(0.04f).Col("#FFD84A").Sphere(V(0f, 0.095f, -0.005f), V(0.057f, 0.054f, 0.072f), 1);
            mb.Col("#FFE58A").Push(V(0f, 0.115f, -0.066f), V(-58f, 0f, 0f)).Cone(Vector3.zero, 0.024f, 0.045f, 4).Pop();
            foreach (float s in new[] { -1f, 1f }) mb.Col("#F7C531").Sphere(V(s * 0.055f, 0.1f, -0.008f), V(0.014f, 0.028f, 0.04f), 0);
            // the head is as big as the rest of it
            mb.Col("#FFD84A").Sphere(V(0f, 0.178f, 0.034f), V(0.05f, 0.048f, 0.05f), 1);
            mb.Col("#F7C531").Cone(V(0f, 0.219f, 0.028f), 0.01f, 0.032f, 4);
            Face(mb, V(0f, 0.178f, 0.034f), 0.05f, "#FF9330", 0.9f, 0.6f);
            return mb;
        }

        static void Feet(MeshBuilder mb, float apart, float high, float size, string color)
        {
            foreach (float s in new[] { -1f, 1f })
            {
                mb.Col(color).Rod(V(s * apart, 0.008f * size, 0f), V(s * apart, high * 1.15f, 0f), 0.009f * size, 4);
                mb.Tri(V(s * apart, 0.012f * size, -0.012f * size), V(s * apart - 0.028f * size, 0.004f, 0.05f * size), V(s * apart + 0.028f * size, 0.004f, 0.05f * size), Vector3.up);
                mb.Tri(V(s * apart, 0.012f * size, -0.012f * size), V(s * apart - 0.028f * size, 0.004f, 0.05f * size), V(s * apart + 0.028f * size, 0.004f, 0.05f * size), Vector3.down);
            }
        }

        /// <param name="front">How far to the front the eyes are: the old have them at the sides.</param>
        static void Face(MeshBuilder mb, Vector3 head, float r, string bill, float size, float front)
        {
            mb.Col(bill).Push(head + V(0f, -r * 0.18f, r * 0.8f), V(6f, 0f, 0f)).BevelBox(V(0f, 0f, r * 0.45f), V(r * 1.05f, r * 0.3f, r * 1.1f) * size, r * 0.12f, 0.75f).Pop();
            float side = Mathf.Sqrt(0.92f - front * front);
            foreach (float s in new[] { -1f, 1f })
            {
                mb.Col("#FFFFFF").Sphere(head + V(s * r * side * 0.92f, r * 0.3f, r * front * 0.95f), r * 0.26f, 0);
                mb.Col("#17171A").Sphere(head + V(s * r * side * 1.1f, r * 0.33f, r * front * 1.1f), r * 0.16f, 0);
            }
        }
    }
}
