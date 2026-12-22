using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What the user's hands have hold of while they climb. A grip closed on something climbable
    /// holds on to that spot; the hand that took hold last leads, and the body is moved so that it
    /// stays there (see Vehicle.Climb.cs): pull down and you go up, hand over hand.
    ///
    /// It has nothing to do with holding things. A hand that touches something loose takes that, and
    /// a hand that is climbing holds nothing.
    /// </summary>
    public sealed class Climber
    {
        sealed class Grasp
        {
            public Component On;        // the Climbable, or the collider of any solid thing (`player.climb`)
            public Vector3 Local;       // the spot, in its space: something that travels carries its climber along
            public Vector3 Was;         // where that spot was last frame
            public bool Felt;
        }

        readonly Rig _rig;
        readonly Vehicle _vehicle;
        readonly Grasp _left = new Grasp(), _right = new Grasp();
        bool _leadRight;
        static readonly Collider[] Near = new Collider[16];

        /// <summary>`player.climb`: anything solid can be climbed, not only what is meant to be.</summary>
        public bool Anything;

        public Climber(Rig rig, Vehicle vehicle) { _rig = rig; _vehicle = vehicle; }

        Grasp Of(bool right) => right ? _right : _left;
        Transform Hand(bool right) => right ? _rig.RightHand : _rig.LeftHand;

        public bool Holds(bool right) => Of(right).On != null;
        public bool Active => Holds(true) || Holds(false);

        /// <summary>The leading hand, or the other when what the leading one held is gone.</summary>
        Grasp Lead
        {
            get
            {
                if (!Holds(_leadRight) && Holds(!_leadRight)) { _leadRight = !_leadRight; Hold(_leadRight, HandPoint(_leadRight)); }
                return Of(_leadRight);
            }
        }

        /// <summary>The world point the leading hand has hold of.</summary>
        public Vector3 Point { get { Grasp g = Lead; return g.On.transform.TransformPoint(g.Local); } }
        public bool LeadRight => _leadRight;
        public Vector3 LeadHand => Hand(_leadRight).position;

        Vector3 HandPoint(bool right)
        {
            // on the desktop a hand hangs in front of the camera, and what it holds is a spot it was pointed at
            Grasp g = Of(right);
            return _rig.XrActive || g.On == null ? Hand(right).position : g.On.transform.TransformPoint(g.Local);
        }

        void Hold(bool right, Vector3 at)
        {
            Grasp g = Of(right);
            g.Local = g.On.transform.InverseTransformPoint(at);
            g.Was = at;
        }

        /// <summary>A fresh squeeze of the grip: takes hold if there is something to climb there.</summary>
        public bool TryTake(bool right)
        {
            if (_vehicle.Riding) return false;
            float size = _vehicle.Size;
            Component found = null;
            Vector3 at = Hand(right).position;
            if (_rig.XrActive) found = Find(at, 0.15f * size);
            else
                for (int i = 0; i < 9 && found == null; i++)
                {
                    at = _rig.Head.position + _rig.Head.forward * ((0.2f + 0.15f * i) * size);
                    found = Find(at, 0.12f * size);
                }
            if (found == null) return false;
            Of(right).On = found;
            _leadRight = right;
            Hold(right, at);
            _rig.ActedAt = Time.time;
            _rig.Haptic(right, 0.5f, 0.05f);
            Sfx.Play("grab", at, 0.5f, 0.85f);
            SessionLog.Write("climb", "hand", right ? "right" : "left", "on", found.name, "at", at);
            return true;
        }

        public void LetGo(bool right)
        {
            Grasp g = Of(right);
            if (ReferenceEquals(g.On, null)) return;
            g.On = null;
            if (_leadRight != right || !Holds(!right)) return;
            // the other hand has slid along while this one led: it holds on where it is now
            _leadRight = !right;
            Hold(_leadRight, HandPoint(_leadRight));
        }

        /// <summary>Both hands open at once: the user has been put somewhere else.</summary>
        public void Drop() { _left.On = _right.On = null; }

        /// <summary>The user was turned: the leading hand holds on where it has been turned to.</summary>
        public void Rehold() { if (Lead.On != null) Hold(_leadRight, HandPoint(_leadRight)); }

        /// <summary>How far the body must move for the leading hand to be back where it took hold, and how much of that is the thing itself moving.</summary>
        public Vector3 Pull(out Vector3 carried)
        {
            Grasp g = Lead;
            Vector3 point = Point;
            carried = point - g.Was;
            g.Was = point;
            return _rig.XrActive ? point - LeadHand : carried;
        }

        /// <summary>Desktop: whether the hold could be moved this far and still be on the surface, or no more than `over` beyond it.</summary>
        public bool CanSlide(Vector3 step, float over) => Reaches(Lead.On, Point + step, 0.12f * _vehicle.Size + over);
        public void Slide(Vector3 step) { Vector3 to = Point + step; Hold(_leadRight, to); }

        static bool Reaches(Component on, Vector3 at, float reach)
        {
            if (on is Climbable c) return c.Distance(at) <= reach;
            return on is Collider solid && Vector3.Distance(solid.ClosestPoint(at), at) <= reach;
        }

        Component Find(Vector3 at, float reach)
        {
            Component best = null;
            float nearest = reach;
            foreach (Climbable c in Climbable.All)
            {
                float d = c.Distance(at);
                if (d <= nearest) { nearest = d; best = c; }
            }
            if (best != null || !Anything) return best;
            int n = Physics.OverlapSphereNonAlloc(at, reach, Near, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++) if (Firm(Near[i])) return Near[i];
            return null;
        }

        /// <summary>Something that stays where it is when leaned on: scenery, walls, and what travels a path. Not the ground, a creature, or anything loose.</summary>
        public static bool Firm(Collider c)
        {
            if (c == null || c is MeshCollider || c is CharacterController) return false;
            return c.attachedRigidbody == null || c.attachedRigidbody.GetComponent<Mover>() != null;
        }

        /// <summary>A tick in an empty hand as it comes to something it could climb: how a user finds out that they can.</summary>
        public void Feel(bool right)
        {
            if (!_rig.XrActive || Climbable.All.Count == 0 || _vehicle.Riding || Time.frameCount % 6 != (right ? 0 : 3)) return;
            Vector3 at = Hand(right).position;
            float reach = 0.15f * _vehicle.Size;
            bool near = false;
            foreach (Climbable c in Climbable.All) if (c.Distance(at) <= reach) { near = true; break; }
            Grasp g = Of(right);
            if (near && !g.Felt) _rig.Haptic(right, 0.18f, 0.02f);
            g.Felt = near;
        }
    }
}
