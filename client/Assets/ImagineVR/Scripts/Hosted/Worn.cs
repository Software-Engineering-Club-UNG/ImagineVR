using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// How whoever wears this headset is in each frame, for the Mac: docs/hosted-play.md, "The one frame". Where the poses do not go on from the one before, whatever
    /// the reason, it counts a jump: it looks for that itself, and is told of what is too short to be seen.
    /// </summary>
    public sealed class Worn
    {
        /// <summary>Metres and degrees in one frame, beyond which nobody has moved but was moved, and the same as speeds, for a frame that took long.</summary>
        const float RigLeap = 0.6f, RigFast = 30f, RigTurn = 20f, HeadLeap = 0.4f, HeadFast = 12f, HeadTurn = 50f, HeadSpin = 1500f;

        ushort _jump;
        int _in;
        Vector3 _rig, _head;
        float _yaw;
        Quaternion _turn;
        bool _there, _leapt;
        internal ushort Jump => (ushort)(_jump + (_leapt ? 1 : 0));

        /// <summary>They are somewhere else from the next pose on.</summary>
        public void Leaps() { _leapt = true; }

        /// <param name="head">Whether the headset knows where the head is; and the same of each hand.</param>
        public Wearer Of(Rig rig, bool ready, bool focus, bool head, bool left, bool right, float dt, Transform frame = null, int riding = 0)
        {
            Transform t = rig.transform;
            Vector3 at = t.InverseTransformPoint(rig.Head.position);
            Quaternion turn = Quaternion.Inverse(t.rotation) * rig.Head.rotation;
            Vector3 place = frame == null ? t.position : frame.InverseTransformPoint(t.position);
            float yaw = frame == null ? t.eulerAngles.y : Mathf.DeltaAngle(frame.eulerAngles.y, t.eulerAngles.y);
            if (head)
            {
                if (_leapt || !_there || _in != riding || Vector3.Distance(place, _rig) > Mathf.Max(RigLeap, RigFast * dt) || Mathf.Abs(Mathf.DeltaAngle(yaw, _yaw)) > RigTurn
                    || Vector3.Distance(at, _head) > Mathf.Max(HeadLeap, HeadFast * dt) || Quaternion.Angle(turn, _turn) > Mathf.Max(HeadTurn, HeadSpin * dt)) _jump++;
                _leapt = false;
                (_rig, _yaw, _head, _turn, _in) = (place, yaw, at, turn, riding);
            }
            _there = head;
            return new Wearer
            {
                Ready = ready, Focus = focus, Tracked = head, Head = at, Turn = turn, Rig = place, Yaw = yaw, Jump = _jump, In = riding,
                Left = Hand(rig, false, left), Right = Hand(rig, true, right)
            };
        }

        static Wearer.Hand Hand(Rig rig, bool right, bool tracked)
        {
            Transform hand = right ? rig.RightHand : rig.LeftHand;
            Quaternion turn = Quaternion.Inverse(rig.transform.rotation) * hand.rotation;
            return new Wearer.Hand
            {
                Tracked = tracked, At = rig.transform.InverseTransformPoint(hand.position), Turn = turn, Points = turn * rig.AimOffset(right),
                Grip = rig.Grip(right), Trigger = rig.Trigger(right), Stick = right ? rig.TurnStick : rig.MoveStick,
                Holds = tracked && rig.Grip(right) > 0.55f ? (right ? rig.RightGrabber : rig.LeftGrabber).Held?.Number ?? 0 : 0
            };
        }
    }
}
