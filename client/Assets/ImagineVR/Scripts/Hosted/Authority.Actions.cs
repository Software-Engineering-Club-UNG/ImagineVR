using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    public sealed partial class Authority
    {
        const int KeptActions = 256;
        const float Allowance = 0.25f;
        readonly Dictionary<long, (string Content, Dictionary<string, object> Outcome)> _actions =
            new Dictionary<long, (string, Dictionary<string, object>)>();
        long _lastAction;

        public void Unposed() => Wearer.Unposed();

        public bool Listens(string id) => Creature.Listens(_world, id);

        /// <summary>Acts are ordered for the seat, even when its connection changes.</summary>
        public Dictionary<string, object> Acted(Dictionary<string, object> said)
        {
            long a = Wire.Whole(said, "a", 1);
            var outcome = new Dictionary<string, object> { ["k"] = "outcome", ["g"] = Generation, ["a"] = a, ["rev"] = null };
            Dictionary<string, object> Refuses(string code)
            {
                outcome["code"] = code;
                return outcome;
            }

            if (said.Number("g") != Generation) return Refuses("old_world");

            var content = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (var each in said)
                if (each.Key != "e" && each.Key != "n" && each.Key != "again") content.Add(each.Key, each.Value);
            string same = MiniJson.Serialize(content);
            if (a <= _lastAction)
            {
                if (!_actions.TryGetValue(a, out var was)) return Refuses("too_old");
                if (was.Content != same) return Refuses("reused");
                return new Dictionary<string, object>(was.Outcome) { ["again"] = true };
            }
            if (a != _lastAction + 1)
            {
                outcome["from"] = _lastAction + 1;
                return Refuses("missing");
            }
            if (!_up.HasLease || !Stands) return Refuses("not_now");

            string code = said.Yes("again") ? "given_up" : Does(Statement.Wrap(said));
            // (what a hand does with the rover changes nothing in the world, and so there is nothing to commit)
            if (code == "done" && _replacing == null && !OfRover(said.Number("i")))
            {
                Look(act: a);
                outcome["rev"] = Revision;
            }
            _lastAction = a;
            _actions[a] = (same, Refuses(code));
            _actions.Remove(a - KeptActions);
            return outcome;
        }

        string Does(Statement act)
        {
            string what = act.Str("do"), side = act.Str("hand");
            if (what is "undo" or "redo" or "reset") return Replace(what);
            // (the ride aims its guns by the poses, so it matters neither where a hand is nor whether it is seen)
            if (what == "fire")
                return Wearer.Ride != 0 && act.Fields.Number("i") == Wearer.Ride && act.Fields.Number("t") is double pressed && _world.Vehicle.FireFromHeadset(pressed / 1000.0) ? "done" : "no_such";
            if (side != "l" && side != "r") return "no_such";
            bool right = side == "r";
            Grabber hand = right ? Wearer.RightGrabber : Wearer.LeftGrabber;
            bool release = what == "release";
            if (!release && !Wearer.Tracks(right)) return "not_tracked";
            bool rover = OfRover(act.Fields.Number("i"));
            if (rover && what != "grab" && !release) return "no_such";
            if (rover && Rover == null) return release ? "done" : "no_such";        // it has gone, and the hand is empty as it is
            if (release && (rover ? !Rover.HeldBy(right) : hand.Held == null || hand.Held.Number != act.Fields.Number("i"))) return "not_yours";
            if (!release && Rover != null && Rover.HeldBy(right) && !(what == "board" && act.Clears("i"))) return "held";      // that hand is full

            var frame = act.Fields.Get("at") as List<object>;
            bool located = HandAt(frame, out Vector3 at, out Quaternion turn) && act.Fields.Number("in") == Wearer.Ride;
            if (located)
            {
                if (Wearer.Ride != 0)
                {
                    Pose ride = _world.Vehicle.RideFrame;
                    at = ride.position + ride.rotation * at;
                    turn = ride.rotation * turn;
                }
                bool jumped = act.Fields.Number("jump") != Wearer.Is.Jump;
                located = !Wearer.Put && (at - (jumped ? Wearer.Feet : Wearer.LatestHand(right))).sqrMagnitude <= (jumped ? 6.25f : 1f);
            }
            if (!located || !Wearer.Tracks(right) || release && act.Flag("lost"))
            {
                if (!release) return "too_far";
                if (rover) { Rover.LetGo(); Rover.Counts(); }
                else hand.ForceRelease();
                return "done";
            }

            Transform transform = hand.transform;
            var was = new Pose(transform.position, transform.rotation);
            transform.SetPositionAndRotation(at, turn);
            try
            {
                switch (what)
                {
                    case "grab":
                        if (!rover) return Take(hand, act);
                        string taken = Rover.Takes(hand, act.Str("how"), Allowance);
                        if (taken == "done") Rover.Counts();
                        return taken;
                    case "release":
                        hand.SeatHeld();
                        bool thrown = act.Flag("thrown");
                        Vector3 speed = Vector3.ClampMagnitude(act.Vec("v", Vector3.zero), thrown ? 30f : Grabber.ThrowSpeed);
                        Vector3 spin = Vector3.ClampMagnitude(act.Vec("spin", Vector3.zero), 25f);
                        if (rover)
                        {
                            Rover.LetGo(thrown ? speed * 1.2f : speed, thrown ? spin : Vector3.zero);
                            Rover.Counts();
                            return "done";
                        }
                        hand.Drop(true, thrown && speed.magnitude >= Grabber.ThrowSpeed, speed, spin);
                        return "done";
                    case "use":
                        if (hand.Held == null || hand.Held.Number != act.Fields.Number("i")) return "not_yours";
                        if (!act.Fields.Number("t").HasValue || !(act.Fields.Get("on") is bool on)) return "no_such";
                        hand.UseFromHeadset(on, Mathf.Clamp01(act.Num("amount", 1f)), act.Fields.Number("t").Value / 1000.0);
                        return "done";
                    case "colour":
                        if (hand.Held == null || hand.Held.Number != act.Fields.Number("i")) return "not_yours";
                        if (hand.Held.Def.Behavior != "paint") return "no_such";
                        hand.Colour();
                        return "done";
                    case "press":
                        if (hand.Held != null) return "held";
                        Physics.SyncTransforms();
                        double i = act.Fields.Number("i") ?? 0;
                        return i > 0 && i <= int.MaxValue && i == Math.Floor(i) && hand.Presses(_world, (int)i, Allowance) != Rules.Press.None ? "done" : "too_far";
                    case "board":
                        if (act.Clears("i"))
                        {
                            if (!_world.Vehicle.CanGetOff) return _world.Vehicle.Riding ? "aloft" : "no_such";
                            _world.Vehicle.Dismount(true);
                            return "done";
                        }
                        if (hand.Held != null) return "held";
                        double number = act.Fields.Number("i") ?? 0;
                        return number > 0 && number <= int.MaxValue && number == Math.Floor(number) &&
                            _world.TryBoard(transform, (int)number, Allowance) ? "done" : "too_far";
                    case "door":
                        if (hand.Held != null) return "held";
                        StructureDoor door = _world.Structures.PointedDoor(transform, Allowance);
                        if (door == null || door.Id != act.Str("id")) return "too_far";
                        if (_world.Structures.IsLocked(door.Id)) return "locked";
                        _world.Structures.UseDoor(door);
                        return "done";
                    default:
                        return "no_such";
                }
            }
            finally { transform.SetPositionAndRotation(was.position, was.rotation); }
        }

        string Take(Grabber hand, Statement act)
        {
            Prop prop = _world.Props.All.Find(p => p != null && p.Number == act.Fields.Number("i"));
            if (prop == null) return "no_such";
            if (prop.Held || hand.Held != null) return "held";
            Physics.SyncTransforms();
            Vector3 at = hand.transform.position;
            switch (act.Str("how"))
            {
                case "touch":
                    if (prop.Shape == null || (prop.Shape.ClosestPoint(at) - at).sqrMagnitude > (0.16f + Allowance) * (0.16f + Allowance)) return "too_far";
                    break;
                case "point":
                    if (!Pointed(prop, at, hand.transform.forward)) return "too_far";
                    break;
                default:
                    return "no_such";
            }
            hand.Grab(prop, "grip");
            return "done";
        }

        /// <summary>
        /// Whether it lies where the hand points, by the headset's own measure and what may have moved since. Not by a wider sweep than the headset's: that would strike the ground
        /// before it came to a ball which lies on it, and would pass over what is close to the hand. The headset has seen the thing, so only what stands well before it hides it.
        /// </summary>
        static bool Pointed(Prop prop, Vector3 from, Vector3 way)
        {
            if (prop.Shape == null) return false;
            Vector3 on = prop.Shape.ClosestPoint(from), along = from;
            for (int i = 0; i < 4; i++)     // the place on it that is nearest to the line
            {
                along = from + way * Mathf.Clamp(Vector3.Dot(on - from, way), 0f, 9f + Allowance);
                on = prop.Shape.ClosestPoint(along);
            }
            if ((on - along).sqrMagnitude > (0.14f + Allowance) * (0.14f + Allowance)) return false;
            Vector3 there = on - from;
            float far = there.magnitude - Allowance;
            return far <= 0f || !Physics.Raycast(from, there.normalized, out RaycastHit hit, far, ~0, QueryTriggerInteraction.Ignore) || hit.collider.GetComponentInParent<Prop>() != null;
        }

        static bool OfRover(double? i) => i == ImagineVR.Rover.Number;

        static bool HandAt(List<object> frame, out Vector3 at, out Quaternion turn)
        {
            at = Vector3.zero;
            turn = Quaternion.identity;
            if (frame == null || frame.Count != 7) return false;
            foreach (object each in frame)
                if (!(each is double value) || double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > 100000f) return false;
            at = new Vector3(HostedState.Number(frame, 0), HostedState.Number(frame, 1), HostedState.Number(frame, 2));
            turn = new Quaternion(HostedState.Number(frame, 3), HostedState.Number(frame, 4), HostedState.Number(frame, 5), HostedState.Number(frame, 6));
            if (Quaternion.Dot(turn, turn) < 0.01f) return false;
            turn = turn.normalized;
            return true;
        }
    }
}
