using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Whether a blow lands. Who fights whom, and from how near, is settled on the map (Creature.Fight); a floor or a
    /// wall between two who are close there is seen only here, at the moment the arm comes down. And whether it is seen.
    /// </summary>
    public sealed partial class Creature
    {
        static readonly RaycastHit[] Between = new RaycastHit[24];
        /// <summary>From the user's eyes down to their feet, or near enough, whatever they stand or sit on.</summary>
        const float UserTall = 1.5f;

        /// <summary>
        /// Can it strike that creature, or with none the user, who is `d` away on the map? No further than `far` there, no
        /// further than that up or down either, and with nothing solid between them.
        /// </summary>
        bool Lands(Creature foe, float d, float far)
        {
            Vector3 at = foe != null ? foe.transform.position : User;
            float foot = foe != null ? at.y : at.y - UserTall, top = foe != null ? at.y + foe._height : at.y + 0.1f, wide = _radius + (foe != null ? foe._radius : 0f);
            // what flies comes down to strike, and can be struck when it does, though it is not seen to
            float low = transform.position.y - _lift, high = transform.position.y + _height;
            float over = Mathf.Max(0f, Mathf.Max(foot - (foe != null ? foe._lift : 0f) - high, low - top)), aside = Mathf.Max(0f, d - wide), reach = far - wide;
            if (d >= far || aside * aside + over * over >= reach * reach) return false;

            // over a table, or under a rail: one way through is enough
            Vector3 from = transform.position + Vector3.up * (_height * 0.6f);
            for (int i = 0; i < 3; i++)
                if (Clear(from, new Vector3(at.x, Mathf.Lerp(foot, top, i == 0 ? 0.6f : i == 1 ? 0.9f : 0.3f), at.z))) return true;
            return false;
        }

        /// <summary>
        /// The character of that world whom somebody with their head there is speaking to, if any: someone with a persona or a name, within five metres, that they are
        /// looking at and can see: nobody hears through a wall or a closed door. What they say goes to that character and not to the builder.
        /// </summary>
        public static string Addressed(World world, Transform head)
        {
            if (world == null || head == null) return null;
            string best = null;
            float bestScore = float.MaxValue;
            Physics.SyncTransforms();       // a door that has just swung
            foreach (Creature c in All)
            {
                if (!HostedState.Of(world, c) || !c.Up || string.IsNullOrEmpty(c.GroupId) || !c.Talks) continue;
                Vector3 to = c.transform.position + Vector3.up * (c.Height * 0.8f) - head.position;
                float d = to.magnitude;
                if (d > 5f) continue;
                float angle = Vector3.Angle(head.forward, to);
                if (angle > 28f) continue;
                float score = d + angle * 0.08f;
                if (score < bestScore && c.Seen(head.position)) { bestScore = score; best = c.GroupId; }
            }
            return best;
        }

        /// <summary>Is there still someone by that id in that world to speak to? One knocked over who will get up again counts.</summary>
        public static bool Listens(World world, string id)
        {
            foreach (Creature c in All) if (HostedState.Of(world, c) && c.GroupId == id && c.Talks && !c.Finished) return true;
            return false;
        }

        /// <summary>Is it in plain sight from there? Over a counter, or under an awning, its face or its middle is enough.</summary>
        public bool Seen(Vector3 from)
        {
            Vector3 foot = transform.position;
            return Clear(from, foot + Vector3.up * (_height * 0.8f)) || Clear(from, foot + Vector3.up * (_height * 0.45f));
        }

        /// <summary>Nothing that stays where it is stands between. Living things, the user and what lies about loose are no cover.</summary>
        static bool Clear(Vector3 from, Vector3 to)
        {
            Vector3 way = to - from;
            float length = way.magnitude;
            if (length < 0.01f) return true;
            int n = Physics.RaycastNonAlloc(from, way / length, Between, length, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = Between[i].collider;
                if (c.GetComponentInParent<Creature>() == null && c.GetComponentInParent<Prop>() == null && c.GetComponentInParent<Rig>() == null) return false;
            }
            return n < Between.Length;      // with more than can be told, a wall may be among them
        }
    }
}
