using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Zones fixed to things: one that hangs on nothing, or on itself, does nothing; one whose thing turns up works from then on.</summary>
    public class ZoneTests
    {
        GameObject _root, _head;
        World _world;
        float _frame;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = _frame = 1f / 72f;
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += _frame) yield return null; }

        double Ask(string function, params string[] args) => _world.Play.World(function, new List<string>(args));

        Prop Only(string id)
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) return p;
            Assert.Fail("no prop " + id);
            return null;
        }

        // ------------------------------------------------------------------ what a zone stands on

        [UnityTest]
        public IEnumerator AZoneStandsOnTheGroundHoweverLateItIsMade()
        {
            Play("{\"op\":\"terrain\",\"type\":\"hills\",\"height\":0.5,\"size\":\"wide\",\"seed\":1}");
            Play("{\"op\":\"zone\",\"id\":\"z\",\"at\":[4,1.5,28],\"radius\":2,\"show\":\"ring\"}");
            Assert.IsTrue(_world.Terrain.Generating, "precondition: the ground is not there yet");
            foreach (string next in new[] { null, "\"hills\",\"height\":1,\"seed\":2", "\"flat\"" })
            {
                if (next != null) Play("{\"op\":\"terrain\",\"type\":" + next + "}");
                while (_world.Terrain.Generating) yield return null;
                yield return Seconds(0.1f);
                float ground = _world.Terrain.HeightAt(4f, 28f);
                if (next != "\"flat\"") Assert.Greater(Mathf.Abs(ground), 0.5f, "precondition: not where nothing would be noticed");
                Assert.IsTrue(_world.Play.ZoneCentre("z", out Vector3 at));
                Assert.AreEqual(ground + 1.5f, at.y, 0.01f, next ?? "the first ground");
                _head.transform.position = new Vector3(4f, ground + 1.6f, 28f);
                yield return Seconds(0.1f);
                Assert.AreEqual(1.0, Ask("inside", "z"));
            }
            _world.Terrain.Sculpt(GroundEdit.Dig, 4f, 28f, 3f, 1.5f);
            yield return Seconds(0.5f);
            Assert.Less(_world.Terrain.HeightAt(4f, 28f), -0.4f, "precondition: dug");
            Assert.IsTrue(_world.Play.ZoneCentre("z", out Vector3 still));
            Assert.AreEqual(1.5f, still.y, 0.01f, "a hole dug in it does not take it down");
        }

        // ------------------------------------------------------------------ what goes through one

        /// <summary>A ball through a hoop is in its net for a twentieth of a second, a hard shot for less: whenever that is, it went through.</summary>
        [UnityTest]
        public IEnumerator WhatGoesThroughAZoneIsCountedOnceHoweverFastItGoes()
        {
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"zone\",\"id\":\"net\",\"at\":[0,2.85,6],\"size\":[0.4,0.3,0.4]}");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"basketball\",\"at\":[3,1,3],\"physics\":true}");
            Play("{\"op\":\"when\",\"id\":\"in\",\"event\":\"enter\",\"target\":\"ball\",\"zone\":\"net\",\"do\":[{\"act\":\"add\",\"var\":\"n\"}]}");
            yield return null;
            Prop ball = Only("ball");
            int goes = 0;
            foreach (Vector3 way in new[] { new Vector3(0f, -4.7f, 3.3f), new Vector3(20f, 0f, 0f), new Vector3(0f, -9f, 0f), new Vector3(0f, 1f, -35f) })
                for (int late = 0; late < 5; late++)
                {
                    for (int i = 0; i < late; i++) yield return null;      // at another moment each time
                    ball.Unpark();
                    ball.Body.position = ball.transform.position = new Vector3(0f, 2.85f, 6f) - way * 0.1f;
                    ball.Body.linearVelocity = way;
                    yield return Seconds(0.3f);
                    Assert.AreEqual(++goes, _world.Play.Number("n"), "at " + way.magnitude + " m/s, " + late + " frames later");
                }
            // and past it is not through it
            foreach (Vector3 beside in new[] { Vector3.right * 0.5f, Vector3.left * 0.5f, Vector3.forward * 0.5f })
            {
                ball.Body.position = ball.transform.position = new Vector3(0f, 3.75f, 6f) + beside;
                ball.Body.linearVelocity = Vector3.down * 9f;
                yield return Seconds(0.3f);
            }
            // nor is being put down on the other side of it
            for (int i = 0; i < 6; i++)
            {
                ball.Body.position = ball.transform.position = new Vector3(0f, 2.85f, i % 2 == 0 ? 5f : 7f);
                ball.Body.linearVelocity = Vector3.zero;
                yield return Seconds(0.05f);
            }
            Assert.AreEqual(goes, _world.Play.Number("n"), "it was never in it");
        }

        // ------------------------------------------------------------------ what a zone hangs on

        /// <summary>
        /// Finding a zone's place must have no way back to finding a zone's place. Read from the compiled
        /// methods and not tried out: a stack that overflows takes Unity, and every test after it, down.
        /// The tests that build a circle of zones ask this first.
        /// </summary>
        static void NoWayBack()
        {
            MethodInfo from = typeof(Zones).GetMethod("CentreOf", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(from, "the method that finds a zone's place has another name now: tell this test");
            var cameFrom = new Dictionary<MethodBase, MethodBase>();
            var open = new Queue<MethodBase>();
            open.Enqueue(from);
            while (open.Count > 0)
            {
                MethodBase at = open.Dequeue();
                foreach (MethodBase called in Calls(at))
                {
                    if (called == from)
                    {
                        string path = at.Name + " > " + from.Name;
                        for (MethodBase m = at; m != from; ) { m = cameFrom[m]; path = m.Name + " > " + path; }
                        Assert.Fail("a zone fixed to a zone would never stop looking for its place: " + path);
                    }
                    if (cameFrom.ContainsKey(called)) continue;
                    cameFrom[called] = at;
                    open.Enqueue(called);
                }
            }
            Assert.Greater(cameFrom.Count, 3, "the trace read nothing");
        }

        /// <summary>What a method of the play layer calls of the play layer.</summary>
        static List<MethodBase> Calls(MethodBase method)
        {
            var calls = new List<MethodBase>();
            byte[] il = method.GetMethodBody()?.GetILAsByteArray();
            if (il == null) return calls;
            for (int i = 0; i < il.Length;)
            {
                OpCode code = il[i] == 0xFE ? Codes[0xFE00 | il[i + 1]] : Codes[il[i]];
                i += code.Size;
                switch (code.OperandType)
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget: case OperandType.ShortInlineI: case OperandType.ShortInlineVar: i += 1; break;
                    case OperandType.InlineVar: i += 2; break;
                    case OperandType.InlineI8: case OperandType.InlineR: i += 8; break;
                    case OperandType.InlineSwitch: i += 4 + 4 * BitConverter.ToInt32(il, i); break;
                    case OperandType.InlineMethod:
                        MethodBase called = null;
                        try { called = method.Module.ResolveMethod(BitConverter.ToInt32(il, i)); } catch (ArgumentException) { }
                        Type owner = called != null ? called.DeclaringType : null;
                        while (owner != null && owner.DeclaringType != null) owner = owner.DeclaringType;
                        if (owner == typeof(Zones) || owner == typeof(Rules) || owner == typeof(PlaySystem)) calls.Add(called);
                        i += 4;
                        break;
                    default: i += 4; break;
                }
            }
            return calls;
        }

        static readonly Dictionary<int, OpCode> Codes = ReadCodes();

        static Dictionary<int, OpCode> ReadCodes()
        {
            var codes = new Dictionary<int, OpCode>();
            foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
                if (field.GetValue(null) is OpCode code) codes[code.Value & 0xFFFF] = code;
            return codes;
        }

        [Test]
        public void FindingAZonesPlaceNeverComesBackToItself() => NoWayBack();

        [UnityTest]
        public IEnumerator ZonesFixedToThemselvesOrToEachOtherDoNothingAndTheRestIsBuilt()
        {
            NoWayBack();
            _head.transform.position = new Vector3(0f, 0.5f, 0f);      // in the middle of the world, where a zone with no place must not be
            Play("{\"op\":\"player\",\"health\":100}");
            Play("{\"op\":\"var\",\"name\":\"in\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"enter\",\"zone\":\"qa\",\"do\":[{\"act\":\"add\",\"var\":\"in\"}]}");
            Play("{\"op\":\"zone\",\"id\":\"qa\",\"shape\":\"sphere\",\"on\":\"qa\",\"radius\":30.0,\"show\":\"beam\",\"effect\":{\"damage\":5.0,\"push\":[3.0,0.0,0.0]}}");      // as the server repairs it
            Play("{\"op\":\"zone\",\"id\":\"qb\",\"on\":\"qc\",\"radius\":30,\"effect\":{\"damage\":5,\"gravity\":0}}");
            Play("{\"op\":\"zone\",\"id\":\"qc\",\"on\":\"qb\",\"radius\":30,\"effect\":{\"kill\":true}}");
            Play("{\"op\":\"spawn\",\"id\":\"post\",\"asset\":\"cube\",\"at\":[0,0,5]}");
            yield return Seconds(2.5f);
            Assert.AreEqual(3, _world.Play.Zones.Count);
            Assert.IsNotNull(_world.Objects.Get("post"), "what comes after a bad zone is still built");
            Assert.AreEqual(100f, _world.Play.PlayerHealth, "nothing is hurt by a zone that is nowhere");
            Assert.AreEqual(0.0, _world.Play.Number("in"));
            Assert.AreEqual(0.0, Ask("inside", "qa"));
            Field field = _world.Play.Zones.At(Vector3.zero, Vector3.up);
            Assert.IsFalse(field.HasGravity);
            Assert.AreEqual(Vector3.zero, field.Push);
            Assert.IsFalse(_world.Play.ZoneCentre("qa", out _), "it has no place to give: nobody is sent there");
            Assert.IsNull(GameObject.Find("Zone_qa"), "nor is anything shown");
        }

        [UnityTest]
        public IEnumerator AZoneFollowsTheThingThatSharesItsName()
        {
            NoWayBack();
            Play("{\"op\":\"spawn\",\"id\":\"cup\",\"asset\":\"cube\",\"at\":[6,1,0],\"scale\":0.3,\"physics\":true}");
            Prop cup = Only("cup");
            cup.Body.isKinematic = true;
            Play("{\"op\":\"zone\",\"id\":\"cup\",\"on\":\"cup\",\"radius\":1,\"offset\":[0,0.5,0]}");
            foreach (var at in new[] { new Vector3(6f, 1f, 0f), new Vector3(-4f, 2f, 7f) })
            {
                cup.Body.position = cup.transform.position = at;
                yield return Seconds(0.1f);
                Assert.IsTrue(_world.Play.ZoneCentre("cup", out Vector3 centre));
                Assert.Less(Vector3.Distance(at + Vector3.up * 0.5f, centre), 0.05f, "it goes where its thing goes");
                Assert.AreEqual(0.0, Ask("inside", "cup"));
                _head.transform.position = at;
                yield return Seconds(0.1f);
                Assert.AreEqual(1.0, Ask("inside", "cup"));
                _head.transform.position = new Vector3(0f, 1.6f, 0f);
                yield return Seconds(0.1f);
            }
        }

        [UnityTest]
        public IEnumerator AZoneWorksFromWhenItsThingTurnsUp()
        {
            Play("{\"op\":\"player\",\"health\":100}");
            Play("{\"op\":\"var\",\"name\":\"in\",\"value\":0}");
            Play("{\"op\":\"zone\",\"id\":\"heat\",\"on\":\"stove\",\"radius\":2,\"show\":\"beam\",\"effect\":{\"damage\":5}}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"enter\",\"zone\":\"heat\",\"do\":[{\"act\":\"add\",\"var\":\"in\"}]}");
            yield return Seconds(1.5f);
            Assert.AreEqual(100f, _world.Play.PlayerHealth);
            Assert.IsFalse(_world.Play.ZoneCentre("heat", out _));
            Play("{\"op\":\"spawn\",\"id\":\"stove\",\"asset\":\"cube\",\"at\":[0,0,1]}");
            yield return Seconds(1.5f);
            Assert.IsTrue(_world.Play.ZoneCentre("heat", out Vector3 centre));
            Assert.Less(Vector3.Distance(centre, new Vector3(0f, 0f, 1f)), 0.1f);
            Assert.AreEqual(1.0, _world.Play.Number("in"));
            Assert.Less(_world.Play.PlayerHealth, 100f, "and its effect with it");
            Assert.IsNotNull(GameObject.Find("Zone_heat"));
            Play("{\"op\":\"remove\",\"id\":\"stove\"}");
            yield return Seconds(1.2f);
            float left = _world.Play.PlayerHealth;
            yield return Seconds(1.5f);
            Assert.AreEqual(left, _world.Play.PlayerHealth, "the thing gone, it does nothing again");
        }

        // ------------------------------------------------------------------ what it does to what is inside

        // `damage` and `heal` are so much a second. A wind in the same zone used to have them ten times as often.
        [UnityTest]
        public IEnumerator AZoneHurtsAndHealsByTheSecondWhetherOrNotItPushes()
        {
            Play("{\"op\":\"spawn\",\"id\":\"sentry\",\"asset\":\"knight\",\"behavior\":\"guard\",\"at\":[14,0,0],\"health\":1000}");
            foreach (int hertz in new[] { 72, 90 })
                foreach (string push in new[] { "", ",\"push\":[1,0,0]" })
                {
                    Time.captureDeltaTime = _frame = 1f / hertz;
                    string what = hertz + " Hz, " + (push.Length > 0 ? "windy: " : "still: ");
                    Creature sentry = Creature.All.Find(c => c != null && c.GroupId == "sentry");
                    Assert.IsNotNull(sentry);
                    Health hp = sentry.GetComponent<Health>();
                    Play("{\"op\":\"player\",\"health\":1000}");
                    float whole = hp.Hp;
                    Play("{\"op\":\"zone\",\"id\":\"fire\",\"at\":[0,1.6,0],\"radius\":2,\"effect\":{\"damage\":10" + push + "}}");
                    Play("{\"op\":\"zone\",\"id\":\"lava\",\"at\":[14,1,0],\"radius\":6,\"effect\":{\"damage\":10" + push + "}}");
                    yield return Seconds(4.5f);
                    // at once, and then every second
                    Assert.AreEqual(50f, 1000f - _world.Play.PlayerHealth, 0.01f, what + "the user");
                    Assert.AreEqual(50f, whole - hp.Hp, 0.01f, what + "a creature");
                    Play("{\"op\":\"remove\",\"id\":\"fire\"}");
                    Play("{\"op\":\"remove\",\"id\":\"lava\"}");
                    float low = _world.Play.PlayerHealth;
                    Play("{\"op\":\"zone\",\"id\":\"spring\",\"at\":[0,1.6,0],\"radius\":2,\"effect\":{\"heal\":4" + push + "}}");
                    yield return Seconds(4.5f);
                    Assert.AreEqual(20f, _world.Play.PlayerHealth - low, 0.01f, what + "healing");
                    Play("{\"op\":\"remove\",\"id\":\"spring\"}");
                }
        }

        // What is loose is pushed as hard at any frame rate, and evenly: no jerks.
        [UnityTest]
        public IEnumerator WindMovesLooseThingsAlikeAtAnyFrameRate()
        {
            var went = new List<float>();
            foreach (int hertz in new[] { 72, 90 })
                foreach (string hurt in new[] { "", ",\"damage\":1" })
                {
                    Time.captureDeltaTime = _frame = 1f / hertz;
                    string what = hertz + " Hz" + (hurt.Length > 0 ? ", and hurting" : "");
                    Play("{\"op\":\"zone\",\"id\":\"wind\",\"at\":[0,40,0],\"size\":[80,20,20],\"effect\":{\"gravity\":0,\"push\":[2,0,0]" + hurt + "}}");
                    Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"at\":[-10,40,0],\"scale\":0.4,\"physics\":true}");
                    Prop ball = Only("ball");
                    ball.Body.linearDamping = 0f;
                    yield return Seconds(0.5f);
                    float from = ball.transform.position.x, last = ball.Body.linearVelocity.x, jerk = 0f, start = last;
                    for (float t = 0f; t < 3f; t += _frame)
                    {
                        yield return null;
                        jerk = Mathf.Max(jerk, ball.Body.linearVelocity.x - last);
                        last = ball.Body.linearVelocity.x;
                    }
                    Assert.AreEqual(6f, last - start, 0.6f, what + ": two metres a second faster every second");
                    Assert.Less(jerk, 0.35f, what + ": in small steps");
                    went.Add(ball.transform.position.x - from);
                    Play("{\"op\":\"remove\",\"id\":\"ball\"}");
                    Play("{\"op\":\"remove\",\"id\":\"wind\"}");
                    yield return null;
                }
            foreach (float far in went) Assert.AreEqual(went[0], far, went[0] * 0.05f, "as far at 72 Hz as at 90: " + string.Join(", ", went));
        }
    }
}
