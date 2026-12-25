using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Whoever wears the headset, as the Mac's world has them: a head and two hands that go where the poses say (docs/hosted-play.md, "The one frame"), and take
    /// and use things as those of a player here do. It has no camera and hears no key, button or microphone, so nothing that is done at this Mac reaches it.
    /// </summary>
    public sealed class Proxy : Rig
    {
        /// <summary>In seconds: how old a pose may be and still say where they are; and the longest that a hand takes from one pose to the next.</summary>
        public const float Stale = 1f, Longest = 0.1f;
        /// <summary>Metres from where they were put, within which a pose is one from there; and for how many seconds others are passed over.</summary>
        const float Near = 2f, Under = 1f;

        /// <summary>Where all of them is at one moment: the rig in the world, and the rest in the rig.</summary>
        struct Stance
        {
            public Vector3 Rig, Head, Left, Right;
            public float Yaw;
            public Quaternion Turn, LeftTurn, RightTurn;
        }

        World _world;
        Wearer _is;
        Stance _from, _to;
        bool _known, _put;
        long _t;
        float _age = float.PositiveInfinity, _since, _span, _putAge;
        SphereCollider _left, _right;

        /// <summary>There is somebody, and their headset knows where.</summary>
        public bool Here => _known && _is.Tracked && _age <= Stale;
        /// <summary>How they were in the newest pose that counts.</summary>
        public Wearer Is => _is;
        /// <summary>They have been put somewhere, and no pose has come from there yet.</summary>
        public bool Put => _put;
        /// <summary>It is known where they stand, or did last.</summary>
        public bool Known => _known || _put;
        /// <summary>Changes when an accepted pose or a move by the world breaks continuity.</summary>
        internal uint PoseCut { get; private set; }
        /// <summary>Moves imposed by the world, which invalidate a wish's earlier pose.</summary>
        internal uint Repositioned { get; private set; }
        internal int Ride => _world.Vehicle.HostedNumber;
        /// <summary>Where they stand: their head is over it.</summary>
        public Vector3 Feet => new Vector3(Head.position.x, transform.position.y, Head.position.z);

        public static Proxy Of(World world)
        {
            var it = new GameObject("Wearer").AddComponent<Proxy>();
            it.transform.SetParent(world.transform, false);
            it._world = world;
            it.Head = new GameObject("Head").transform;
            it.Head.SetParent(it.transform, false);
            it.Head.localPosition = new Vector3(0f, 1.6f, 0f);
            it.Hands(it.transform);
            it._left = it.LeftHand.GetComponent<SphereCollider>();
            it._right = it.RightHand.GetComponent<SphereCollider>();
            it._left.enabled = it._right.enabled = false;
            it.XrActive = true;         // they have controllers, and none of this Mac's keys stands in for one
            it.Tracked = false;
            it._to = it._from = it.Now;
            world.Head = it.Head;
            world.Vehicle = it.gameObject.AddComponent<Vehicle>();
            world.Vehicle.Init(it, world, null, true);
            world.Vehicle.enabled = false;
            world.Player.Tracked = () => it.Here;
            return it;
        }

        // ------------------------------------------------------------------ what the poses say

        /// <summary>A newer pose than the last, `t` in ms of the headset's clock.</summary>
        public void Posed(in Wearer wearer, long t)
        {
            if (wearer.In != Ride) return;
            if (Ride != 0) _put = false;
            if (_put)
            {
                // it may have been on its way since before they were put there, and said where they were then
                Vector3 head = wearer.Rig + Quaternion.Euler(0f, wearer.Yaw, 0f) * wearer.Head;
                bool there = wearer.Jump != _is.Jump && (!wearer.Tracked || new Vector2(head.x - Head.position.x, head.z - Head.position.z).magnitude < Near || _putAge > Under);
                if (!there && _known) { _age = 0f; return; }
                _put = false;
            }
            bool leaps = !_known || _age > Stale || wearer.Jump != _is.Jump || wearer.In != _is.In;
            if (leaps || wearer.Tracked && !_is.Tracked) PoseCut++;
            _from = Now;
            _to.Rig = wearer.Rig;
            _to.Yaw = wearer.Yaw;
            if (wearer.Tracked) (_to.Head, _to.Turn) = (wearer.Head, wearer.Turn);
            if (wearer.Left.Tracked) (_to.Left, _to.LeftTurn) = (wearer.Left.At, wearer.Left.Turn);
            if (wearer.Right.Tracked) (_to.Right, _to.RightTurn) = (wearer.Right.At, wearer.Right.Turn);
            bool left = leaps || wearer.Left.Tracked && !_is.Left.Tracked, right = leaps || wearer.Right.Tracked && !_is.Right.Tracked;
            if (left) (_from.Left, _from.LeftTurn) = (_to.Left, _to.LeftTurn);
            if (right) (_from.Right, _from.RightTurn) = (_to.Right, _to.RightTurn);
            if (leaps) _from = _to;
            _span = leaps ? 0f : Mathf.Clamp((t - _t) / 1000f, 0f, Longest);
            _since = _age = 0f;
            _t = t;
            _is = wearer;
            _known = true;
            Tracked = wearer.Tracked;
            _left.enabled = Tracks(false);
            _right.enabled = Tracks(true);
            Stand();
            if (left) LeftGrabber.Leaps();
            if (right) RightGrabber.Leaps();
        }

        /// <summary>The world puts them there, facing that way unless it is NaN. The headset does the same when it hears of it, and until then what its poses say is old.</summary>
        public void Goes(Vector3 feet, float yaw)
        {
            float turn = float.IsNaN(yaw) ? 0f : Mathf.DeltaAngle(transform.eulerAngles.y, yaw);
            transform.RotateAround(Head.position, Vector3.up, turn);
            transform.position += new Vector3(feet.x - Head.position.x, feet.y - transform.position.y, feet.z - Head.position.z);
            _to = _from = Now;
            _put = true;
            PoseCut++;
            Repositioned++;
            _putAge = 0f;
            LeftGrabber.Leaps();
            RightGrabber.Leaps();
        }

        internal void ExitedRide()
        {
            Repositioned++;
            _from = _to = Now;
            LeftGrabber.Leaps();
            RightGrabber.Leaps();
        }

        Stance Now => new Stance
        {
            Rig = transform.position, Yaw = transform.eulerAngles.y, Head = Head.localPosition, Turn = Head.localRotation,
            Left = LeftHand.localPosition, LeftTurn = LeftHand.localRotation, Right = RightHand.localPosition, RightTurn = RightHand.localRotation
        };

        /// <summary>Once in each frame, whether the world goes on or stands: they go on from where they were to where the newest pose has them, in the time that the headset took for it.</summary>
        protected override void Update()
        {
            float dt = Time.captureDeltaTime > 0f ? Time.captureDeltaTime : Time.unscaledDeltaTime;      // (frames that are made to last so long do so for them as well)
            _age += dt;
            _since += dt;
            _putAge += dt;
            _left.enabled = Tracks(false);
            _right.enabled = Tracks(true);
            Stand();
        }

        void Stand()
        {
            float f = _span > 0f ? Mathf.Clamp01(_since / _span) : 1f;
            if (Ride == 0)
                transform.SetPositionAndRotation(Vector3.Lerp(_from.Rig, _to.Rig, f), Quaternion.Euler(0f, Mathf.LerpAngle(_from.Yaw, _to.Yaw, f), 0f));
            Head.localPosition = Vector3.Lerp(_from.Head, _to.Head, f);
            Head.localRotation = Quaternion.Slerp(_from.Turn, _to.Turn, f);
            LeftHand.localPosition = Vector3.Lerp(_from.Left, _to.Left, f);
            LeftHand.localRotation = Quaternion.Slerp(_from.LeftTurn, _to.LeftTurn, f);
            RightHand.localPosition = Vector3.Lerp(_from.Right, _to.Right, f);
            RightHand.localRotation = Quaternion.Slerp(_from.RightTurn, _to.RightTurn, f);
        }

        protected override void OnDestroy() { }

        // ------------------------------------------------------------------ what the hands ask

        Wearer.Hand Of(bool right) => right ? _is.Right : _is.Left;

        internal override bool Remote => true;
        internal override bool Blocked => false;

        internal bool Tracks(bool right) => Here && _is.Focus && Of(right).Tracked;

        internal Vector3 LatestHand(bool right) => Ride == 0
            ? _to.Rig + Quaternion.Euler(0f, _to.Yaw, 0f) * Of(right).At
            : transform.TransformPoint(Of(right).At);

        internal void Unposed()
        {
            _age = float.PositiveInfinity;
            LeftGrabber.StopUsing();
            RightGrabber.StopUsing();
            _left.enabled = _right.enabled = false;
        }

        internal void PutsDownUntracked()
        {
            if (!_known || _age == float.PositiveInfinity) return;  // prepare settles ownership after a break
            if (!Tracks(false)) LeftGrabber.ForceRelease();
            if (!Tracks(true)) RightGrabber.ForceRelease();
        }
        /// <summary>What a button does once is an action.</summary>
        public override bool AltPressed => false;
        public override bool StickClicked => false;
        bool Driving => Here && _is.Focus && Ride == _is.In;
        public override Vector2 MoveStick => Driving ? _is.Left.Stick : Vector2.zero;
        public override Vector2 TurnStick => Driving ? _is.Right.Stick : Vector2.zero;
        public override float Grip(bool right) => Squeeze(right);
        public override float Trigger(bool right) => Tracks(right) ? Of(right).Trigger : 0f;
        internal override float Squeeze(bool right) => Here ? Of(right).Grip : 0f;
        public override Quaternion AimOffset(bool right) => _known && Of(right).Tracked ? Quaternion.Inverse(Of(right).Turn) * Of(right).Points : Quaternion.identity;

        /// <summary>Felt in the hand itself, which is not here.</summary>
        public override void Haptic(bool right, float amplitude, float seconds) =>
            _world.Tell("haptic", null, "hand", right ? "r" : "l", "strength", Mathf.Clamp01(amplitude), "seconds", seconds);
    }
}
