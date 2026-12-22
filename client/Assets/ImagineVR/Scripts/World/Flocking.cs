using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Moving together: one mechanism for a flock of birds, a school of fish and a herd of sheep,
    /// told apart only by its numbers. Each member minds its few nearest fellows: not too close
    /// (separation), going their way (alignment), not left behind (cohesion). Flat, on the ground
    /// plane; nothing here allocates.
    /// </summary>
    public struct Flocking
    {
        /// <summary>The most fellows one member minds, however big the crowd.</summary>
        public const int Most = 8;

        public struct Mate
        {
            public Vector3 Offset;      // from the member to this fellow
            public Vector3 Velocity;
        }

        public float Range;             // how far off a fellow is still noticed
        public float Spacing;           // closer than this and it gives way
        public float Comfort;           // further than this from the middle of them and it closes up
        public float Separate, Align, Cohere;

        /// <summary>Keeps the nearest `Most` of those offered. Returns how many are held.</summary>
        public static int Keep(Mate[] mates, int count, Vector3 offset, Vector3 velocity)
        {
            int slot = count;
            if (count >= Most)
            {
                slot = 0;
                for (int i = 1; i < count; i++) if (mates[i].Offset.sqrMagnitude > mates[slot].Offset.sqrMagnitude) slot = i;
                if (offset.sqrMagnitude >= mates[slot].Offset.sqrMagnitude) return count;
            }
            else count++;
            mates[slot].Offset = offset;
            mates[slot].Velocity = velocity;
            return count;
        }

        /// <summary>The change of velocity (m/s) that its fellows ask of a member moving at `velocity`.</summary>
        public Vector3 Pull(Vector3 velocity, Mate[] mates, int count)
        {
            if (count <= 0) return Vector3.zero;
            Vector3 apart = Vector3.zero, middle = Vector3.zero, going = Vector3.zero;
            for (int i = 0; i < count; i++)
            {
                Vector3 o = mates[i].Offset;
                float d = o.magnitude;
                if (d < Spacing && d > 0.001f) apart -= o / d * (1f - d / Spacing);
                middle += o;
                going += mates[i].Velocity;
            }
            middle /= count;
            going /= count;
            float far = middle.magnitude;
            Vector3 pull = apart * Separate + (going - velocity) * Align;
            if (far > Comfort) pull += middle / far * (Mathf.Min(far - Comfort, 3f) * Cohere);
            return pull;
        }
    }
}
