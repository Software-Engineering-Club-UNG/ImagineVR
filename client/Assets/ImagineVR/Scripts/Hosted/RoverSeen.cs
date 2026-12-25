using System;
using System.Collections.Generic;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// The rover in the headset (#289): it is where the Mac says, and may be taken in a hand like any other thing, by the same grip, the same look and the same answer. It is a
    /// `Prop` for that, but one that the world here knows nothing of, and one that pushes nothing.
    /// </summary>
    public sealed class RoverSeen
    {
        /// <summary>In steps of the Mac's world: how much longer than it has heard it goes on by its speed; and seconds that a throw is guessed at until the Mac is heard of it.</summary>
        const double On = 9;
        const float Guess = 0.5f;
        static AssetDef _def;

        struct Sample
        {
            public double Tick;
            public Vector3 At, V;
            public Quaternion Q;
        }

        readonly World _world;
        readonly List<Sample> _was = new List<Sample>();
        Sample _last;
        (Vector3 Speed, Vector3 Spin, float Age)? _flight;
        Vector3 _off;       // from where it is heard of to where it is seen: a jump between the two is none that the car makes
        Quaternion _offTurn = Quaternion.identity;
        int _hand, _acts;
        Rover.Doing _does;

        public readonly Rover.Call Is;
        public readonly Prop Prop;
        public readonly RoverLooks Looks;

        /// <summary>As big as what there is of it, and no asset of the library: nobody can wish for one.</summary>
        static AssetDef Def => _def ??= new AssetDef
        {
            Id = "rover", Desc = "A toy car that somebody at the Mac drives", Category = "", Holdable = true, Size = 0.12f, Recipe = mb => mb.BoxOn(Vector3.zero, new Vector3(0.17f, 0.12f, 0.25f))
        };

        /// <summary>Where it sits in a hand that has it turned so, as Grabber.Fit reckons it.</summary>
        internal static Vector3 Offset(Quaternion turn) => new Vector3(0f, 0f, Mathf.Min(0.04f + Def.Bounds.extents.magnitude * 0.6f, 0.2f)) - turn * Def.Bounds.center;

        public RoverSeen(World world, Rover.Call call)
        {
            (_world, Is) = (world, call);
            var go = new GameObject("Rover");
            go.transform.SetParent(world.transform, false);
            go.transform.SetPositionAndRotation(call.At, Quaternion.Euler(0f, call.Yaw, 0f));
            BoxCollider box = go.AddComponent<BoxCollider>();
            (box.center, box.size, box.isTrigger) = (Rover.Reach.center, Rover.Reach.size, true);
            Rigidbody body = go.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            Prop = go.AddComponent<Prop>();
            Prop.Def = Def;
            Prop.GroupId = "";
            Prop.Body = body;
            Prop.Number = Rover.Number;
            Prop.Visual = new GameObject("Visual").transform;
            Prop.Visual.SetParent(go.transform, false);
            Prop.Follow(0);
            Looks = RoverLooks.Of(world, call.Seed, Prop.Visual);
            Looks.Sounds = true;
            _last = new Sample { At = call.At, Q = go.transform.rotation };
        }

        public bool HeldBy(bool right) => _hand == (right ? 2 : 1);

        /// <summary>The Mac has taken an act with it. What it said before that of whose hand has it is old from now on.</summary>
        public void Did(bool grab, bool right)
        {
            _acts = _acts + 1 & 15;
            _hand = grab ? right ? 2 : 1 : 0;
            _was.Clear();
        }

        public void Hears(double tick, in HostedMotion.Thing said)
        {
            _does = Rover.Doing.Of(said.Does);
            if ((_does.Acts - _acts & 15) >= 8) return;     // it was on its way before the hand did that
            _hand = _does.Hand;
            _last = new Sample { Tick = tick, At = said.At, Q = said.Turn, V = said.Speed };
            if (_hand != 0) _was.Clear();
            else if (_was.Count == 0 || _was[_was.Count - 1].Tick < tick) _was.Add(_last);
        }

        /// <summary>Thrown just now. Until the Mac has been heard of it, it flies as far as can be told here.</summary>
        public void Throws(Vector3 speed, Vector3 spin) => _flight = (speed, spin, 0f);

        /// <summary>Where the Mac had it last: it didn't take what the hand did.</summary>
        public void Restore()
        {
            _flight = null;
            (_off, _offTurn) = (Vector3.zero, Quaternion.identity);
            if (_hand == 0) Put(_last.At, _last.Q);
            Looks.Leaps();
        }

        void Put(Vector3 at, Quaternion q)
        {
            Prop.transform.SetPositionAndRotation(at, q);
            (Prop.Body.position, Prop.Body.rotation) = (at, q);
        }

        public void Show(double tick, float dt)
        {
            (Looks.Is, Looks.Held) = (_does, Prop.Held);
            if (Prop.Held) { _flight = null; Settled(); return; }
            Transform here = Prop.transform;
            if (_flight is { } flight)
            {
                var (speed, spin, age) = flight;
                if (age < Guess && !(_was.Count > 0 && _was[0].Tick <= tick))
                {
                    Put(here.position + (speed + Physics.gravity * (dt * 0.5f)) * dt, spin.sqrMagnitude > 0f ? Quaternion.AngleAxis(spin.magnitude * dt * Mathf.Rad2Deg, spin) * here.rotation : here.rotation);
                    _flight = (speed + Physics.gravity * dt, spin, age + dt);
                    Settled();
                    return;
                }
                _flight = null;
            }
            while (_was.Count > 1 && _was[1].Tick <= tick) _was.RemoveAt(0);
            if (_was.Count == 0 || _hand != 0) { Settled(); return; }
            Sample now = _was[0];
            if (_was.Count > 1 && tick > now.Tick)
            {
                float f = (float)((tick - now.Tick) / (_was[1].Tick - now.Tick));
                now.At = Vector3.Lerp(now.At, _was[1].At, f);
                now.Q = Quaternion.Slerp(now.Q, _was[1].Q, f);
            }
            else if (tick > now.Tick) now.At += now.V * (float)(Math.Min(tick - now.Tick, On) / 90.0);
            if (_joins)
            {
                // from a hand, or from a guess: what little it is out by goes in a moment, if it is little
                _joins = false;
                _off = here.position - now.At;
                _offTurn = here.rotation * Quaternion.Inverse(now.Q);
                if (_off.sqrMagnitude > 1f) (_off, _offTurn) = (Vector3.zero, Quaternion.identity);
            }
            float left = Mathf.Exp(-dt * 11f);
            _off *= left;
            _offTurn = Quaternion.Slerp(Quaternion.identity, _offTurn, left);
            Put(now.At + _off, _offTurn * now.Q);
        }

        bool _joins;
        void Settled() => _joins = true;

        /// <summary>It is gone, and a hand that has it is empty first (Follower does that).</summary>
        public void Release(bool puff)
        {
            if (Prop == null) return;       // (its world has gone, and it with that)
            if (puff) RoverPuff.At(_world, Prop.transform.position, null);
            Prop.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(Prop.gameObject);
        }
    }
}
