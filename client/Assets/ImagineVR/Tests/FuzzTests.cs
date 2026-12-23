using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;
using Random = System.Random;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Nothing that can be written breaks the world: thousands of statements, as the server sends
    /// them and as they were before it mended them, with time passing between. No fault, nothing
    /// that is nowhere, no pile of objects without end, no frame that takes a second.
    /// </summary>
    public class FuzzTests
    {
        const float Frame = 1f / 72f;
        const int PerFrame = 6, MostObjects = 9000;
        GameObject _root, _head;
        World _world;
        readonly List<string> _faults = new List<string>();
        readonly HashSet<string> _seen = new HashSet<string>();
        string _last = "";
        Random _rng;

        /// <summary>A number too big or not a number, however it arrives, is no number.</summary>
        [Test]
        public void ReadingStopsWhatIsNotANumberOrNestsForEver()
        {
            Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"scale\":1e999,\"t\":\"NaN\",\"at\":[1e999,\"Infinity\",-1e308]}", out Statement s));
            Assert.AreEqual(2f, s.Num("t", 2f));
            Assert.IsTrue(s.TryVec3("at", out Vector3 at) && Finite(at) && at.magnitude < 2e4f, at.ToString());
            Assert.IsTrue(float.IsFinite(s.Num("scale", 1f)));
            Assert.IsFalse(Statement.TryParse("{\"op\":\"say\",\"text\":" + new string('[', 200000) + "}", out _));
        }

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            LogAssert.ignoreFailingMessages = true;     // every fault is gathered, and all are reported at the end
            _faults.Clear();
            _seen.Clear();
            _rng = new Random(1909);
            UnityEngine.Random.InitState(1909);
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            Application.logMessageReceived += OnLog;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            _world.ResetEverything(0.2f);
            Time.captureDeltaTime = 0f;
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            LogAssert.ignoreFailingMessages = false;
        }

        void OnLog(string message, string stack, LogType type)
        {
            if (type != LogType.Exception && type != LogType.Error && type != LogType.Assert) return;
            string where = stack != null && stack.Length > 500 ? stack.Substring(0, 500) : stack;
            if (_seen.Add(message) && _faults.Count < 25) _faults.Add(message + "\n  after: " + _last + "\n" + where);
        }

        void Fault(string what) { if (_seen.Add(what) && _faults.Count < 25) _faults.Add(what + "\n  after: " + _last); }

        static List<Dictionary<string, object>> Lines(string path)
        {
            var found = new List<Dictionary<string, object>>();
            foreach (string line in File.ReadAllLines(path))
                if (Statement.TryParse(line, out Statement s)) found.Add(s.Fields);
            return found;
        }

        static string Fixture => Path.Combine(Application.dataPath, "ImagineVR/Tests/FuzzRepaired.txt");

        void Give(Statement s)
        {
            _last = MiniJson.Serialize(s.Fields);
            if (_last.Length > 600) _last = _last.Substring(0, 600);
            var clock = Stopwatch.StartNew();
            _world.Apply(s);
            if (clock.ElapsedMilliseconds > 1000) Fault("a statement took " + clock.ElapsedMilliseconds + " ms");
        }

        void Line(string line) { Assert.IsTrue(Statement.TryParse(line, out Statement s), line); Give(s); }

        static bool Finite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

        void Look(int frame)
        {
            Transform[] all = Object.FindObjectsByType<Transform>(FindObjectsSortMode.None);
            if (all.Length > MostObjects) Fault("runaway: " + all.Length + " objects at frame " + frame);
            foreach (Transform t in all)
                if (!Finite(t.position) || !Finite(t.localScale)) { Fault("nowhere: " + t.name + " at " + t.position + " scale " + t.localScale); break; }
            if (!Finite(Physics.gravity)) Fault("gravity " + Physics.gravity);
        }

        /// <summary>Lets frames pass, timing each and looking over the world now and then.</summary>
        IEnumerator Pass(int frames)
        {
            var clock = new Stopwatch();
            for (int f = 0; f < frames; f++)
            {
                clock.Restart();
                yield return null;
                if (clock.ElapsedMilliseconds > 1000) Fault("a frame took " + clock.ElapsedMilliseconds + " ms");
                if (f % 20 == 0 || f == frames - 1) Look(f);
            }
        }

        void Verdict() => Assert.IsTrue(_faults.Count == 0, _faults.Count + " faults\n" + string.Join("\n----\n", _faults));

        IEnumerator Feed(Func<int, Statement> next, int count)
        {
            var clock = new Stopwatch();
            for (int i = 0, frame = 0; i < count; frame++)
            {
                clock.Restart();
                for (int n = 0; n < PerFrame && i < count; n++, i++) Give(next(i));
                if (frame % 40 == 39) _world.EndTurn();
                yield return null;
                if (clock.ElapsedMilliseconds > 1500) Fault("a frame of " + PerFrame + " statements took " + clock.ElapsedMilliseconds + " ms");
                if (frame % 20 == 0) Look(frame);
            }
            yield return Pass(120);
        }

        [UnityTest]
        public IEnumerator WhatTheServerSendsNeverBreaksTheWorld()
        {
            LogAssert.ignoreFailingMessages = true;
            var lines = Lines(Fixture);
            Assert.Greater(lines.Count, 1000);
            yield return Feed(i =>
            {
                Statement.TryParse(MiniJson.Serialize(lines[i % lines.Count]), out Statement s);      // fresh: the world writes into what it is given
                return s;
            }, 3600);
            Verdict();
        }

        [UnityTest]
        public IEnumerator WhatWasNeverMendedDoesNotBreakItEither()
        {
            var seeds = Lines(Fixture);
            string playbook = Path.Combine(Application.dataPath, "../../shared/playbook");
            foreach (string path in Directory.GetFiles(playbook, "*.ndjson")) seeds.AddRange(Lines(path));
            seeds.RemoveAll(s => !s.ContainsKey("op"));
            LogAssert.ignoreFailingMessages = true;
            yield return Feed(_ =>
            {
                var from = seeds[_rng.Next(seeds.Count)];
                var fields = (Dictionary<string, object>)Mutate(from, 0);
                if (!fields.TryGetValue("op", out object op) || !(op is string)) fields["op"] = from["op"];
                var s = Statement.Make((string)fields["op"]);
                s.Fields = fields;
                return s;
            }, 3600);
            Verdict();
        }

        /// <summary>Points that are no numbers are left out, and what is left is still a thing of a size.</summary>
        [Test]
        public void AShapeWithAPointThatIsNoNumberIsMadeOfTheOthers()
        {
            List<object> P(params double[] n) { var l = new List<object>(); foreach (double d in n) l.Add(d); return l; }
            double no = double.NaN, ever = double.PositiveInfinity;
            var parts = new List<object>
            {
                new Dictionary<string, object> { ["shape"] = "lathe", ["profile"] = new List<object> { P(0.2, 0), P(1, no), P(0.4, 0.5), P(ever, 1), P(0.1, 1) } },
                new Dictionary<string, object> { ["shape"] = "tube", ["points"] = new List<object> { P(0, 0, 0), P(no, 1, 1), P(1, 1, 1), P(1, ever, 2) } },
                new Dictionary<string, object> { ["shape"] = "slab", ["outline"] = new List<object> { P(0, 0), P(1, 0), P(no, no), P(1, 1) } },
                new Dictionary<string, object> { ["shape"] = "cone", ["taper"] = P(no, ever) },
            };
            foreach (object part in parts)
            {
                var s = Statement.Make("make");
                s.Fields = new Dictionary<string, object> { ["op"] = "make", ["name"] = "odd_vase", ["parts"] = new List<object> { part } };
                _world.Apply(s);
                Bounds size = Library.Asset("odd_vase").Bounds;
                string what = (string)((Dictionary<string, object>)part)["shape"];
                Assert.IsTrue(Finite(size.center) && Finite(size.size), what + ": " + size);
                Assert.Greater(size.size.magnitude, 0.1f, what);
                Assert.Less(size.size.magnitude, 10f, what);
            }
            Verdict();
        }

        static readonly object[] Nasty =
        {
            null, true, false, 0.0, -1.0, 1.0, 1e30, -1e30, 1e308, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e-30,
            "", "NaN", "Infinity", "1e999", "-7", "12", "ball", "any", "player", "self", "none", "next", "\ud800", "İ", "count(((", "a/0",
        };

        static readonly string[] Keys =
        {
            "id", "a", "to", "at", "on", "kind", "type", "name", "asset", "count", "scale", "size", "radius", "length", "do", "enter",
            "event", "test", "if", "parts", "room", "rooms", "regions", "effect", "strike", "wind", "path", "points", "seconds", "depth",
            "mode", "act", "state", "board", "show", "traffic", "walkers", "buildings", "layers", "fires", "chords", "says", "light",
            "parent", "role", "turret", "anim", "repeat", "step", "limits", "motor", "t", "ring", "health", "speed", "frame", "value",
        };

        object Junk(int depth)
        {
            double roll = _rng.NextDouble();
            if (depth < 3 && roll < 0.08) return new Dictionary<string, object> { [Keys[_rng.Next(Keys.Length)]] = Junk(depth + 1) };
            if (depth < 3 && roll < 0.3)
            {
                var list = new List<object>();
                object same = _rng.NextDouble() < 0.5 ? Nasty[_rng.Next(Nasty.Length)] : null;
                for (int i = _rng.Next(5); i > 0; i--) list.Add(same ?? Junk(depth + 1));
                return list;
            }
            return Nasty[_rng.Next(Nasty.Length)];
        }

        object Mutate(object value, int depth)
        {
            if (value is Dictionary<string, object> d)
            {
                var copy = new Dictionary<string, object>(d);
                int changes = depth == 0 ? _rng.Next(0, 4) : 1;
                for (int n = 0; n < changes; n++)
                {
                    var keys = new List<string>(copy.Keys);
                    double roll = _rng.NextDouble();
                    string key = keys.Count > 0 ? keys[_rng.Next(keys.Count)] : "id";
                    if (roll < 0.45 && keys.Count > 0) copy[key] = Mutate(copy[key], depth + 1);
                    else if (roll < 0.55) copy.Remove(key);
                    else if (roll < 0.9) copy[Keys[_rng.Next(Keys.Length)]] = Junk(0);
                    else if (copy.TryGetValue("id", out object id)) copy[Keys[_rng.Next(Keys.Length)]] = id;      // itself, by name
                }
                return copy;
            }
            if (value is List<object> list && list.Count > 0 && depth < 6 && _rng.NextDouble() < 0.7)
            {
                var copy = new List<object>(list);
                if (_rng.NextDouble() < 0.1) for (int i = 0; i < 4; i++) copy.AddRange(list);
                int at = _rng.Next(copy.Count);
                copy[at] = Mutate(copy[at], depth + 1);
                return copy;
            }
            return Junk(0);
        }

        /// <summary>What hangs from what is part of a place. (The holes in its ground are kept too: see SavesStateTests.)</summary>
        [Test]
        public void JointsAreKeptWithAPlace()
        {
            var ledger = new Ledger();
            void Keep(string line) { Assert.IsTrue(Statement.TryParse(line, out Statement s), line); ledger.Record(s); }
            Keep("{\"op\":\"terrain\",\"type\":\"flat\"}");
            Keep("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\"}");
            Keep("{\"op\":\"joint\",\"id\":\"r\",\"kind\":\"rope\",\"a\":\"ball\",\"to\":[0,5,5]}");
            string kept = string.Join("\n", ledger.Lines());
            StringAssert.Contains("rope", kept);
            Keep("{\"op\":\"remove\",\"id\":\"ball\"}");
            kept = string.Join("\n", ledger.Lines());
            StringAssert.DoesNotContain("rope", kept);
        }

        /// <summary>Rules and stages that set themselves off: each would recurse or grow for ever if nothing stopped it.</summary>
        [UnityTest]
        public IEnumerator WhatSetsItselfOffIsHeldBack()
        {
            LogAssert.ignoreFailingMessages = true;
            Line("{\"op\":\"player\",\"health\":100000}");
            Line("{\"op\":\"stage\",\"id\":\"self\",\"enter\":[{\"act\":\"stage\",\"go\":\"self\"},{\"act\":\"stage\",\"go\":\"self\"},{\"act\":\"add\",\"var\":\"n\"}]}");
            yield return Pass(10);
            Line("{\"op\":\"stage\",\"id\":\"ping\",\"first\":true,\"enter\":[{\"act\":\"stage\",\"go\":\"pong\"}]}");
            Line("{\"op\":\"stage\",\"id\":\"pong\",\"enter\":[{\"act\":\"stage\",\"go\":\"ping\"}]}");
            Line("{\"op\":\"when\",\"id\":\"ouch\",\"event\":\"hurt\",\"target\":\"player\",\"do\":[{\"act\":\"heal\",\"who\":\"player\",\"amount\":1},{\"act\":\"damage\",\"who\":\"player\",\"amount\":1},{\"act\":\"damage\",\"who\":\"player\",\"amount\":1}]}");
            Line("{\"op\":\"when\",\"id\":\"go\",\"event\":\"start\",\"do\":[{\"act\":\"damage\",\"who\":\"player\",\"amount\":1},{\"act\":\"stage\",\"go\":\"ping\"}]}");
            Line("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"cube\",\"at\":[0,1,5],\"physics\":true,\"health\":1000000}");
            Line("{\"op\":\"when\",\"id\":\"boom\",\"event\":\"hurt\",\"target\":\"box\",\"do\":[{\"act\":\"damage\",\"who\":\"box\"},{\"act\":\"explode\",\"target\":\"box\",\"damage\":1},{\"act\":\"damage\",\"who\":\"box\",\"radius\":5}]}");
            Line("{\"op\":\"when\",\"id\":\"kick\",\"event\":\"every\",\"seconds\":0.2,\"do\":[{\"act\":\"damage\",\"who\":\"box\"}]}");
            yield return Pass(150);
            Verdict();
        }

        [UnityTest]
        public IEnumerator JointsOfAThingThatGoesOrIsItsOwnEndHoldNothingBroken()
        {
            LogAssert.ignoreFailingMessages = true;
            Line("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.2}");
            Line("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"at\":[0,3,6],\"physics\":true,\"repeat\":4,\"step\":[1,0,0]}");
            Line("{\"op\":\"joint\",\"id\":\"self\",\"kind\":\"rope\",\"a\":\"ball\",\"to\":\"ball\"}");
            Line("{\"op\":\"joint\",\"id\":\"ball\",\"kind\":\"weld\",\"a\":\"ball\",\"to\":\"self\"}");
            Line("{\"op\":\"joint\",\"id\":\"j\",\"kind\":\"spring\",\"a\":\"ball\",\"to\":[0,6,6],\"strength\":5}");
            Line("{\"op\":\"spawn\",\"id\":\"car\",\"asset\":\"cube\",\"at\":[3,1,6],\"physics\":true}");
            Line("{\"op\":\"spawn\",\"id\":\"car.door\",\"asset\":\"cube\",\"at\":[4,1,6],\"physics\":true}");
            Line("{\"op\":\"joint\",\"id\":\"hinge\",\"kind\":\"hinge\",\"a\":\"car.door\",\"to\":\"car\"}");
            Line("{\"op\":\"joint\",\"id\":\"other\",\"kind\":\"weld\",\"a\":\"car\",\"to\":\"car.door\"}");
            foreach (Joint joint in Object.FindObjectsByType<Joint>(FindObjectsSortMode.None))
                Assert.AreNotEqual(joint.GetComponent<Rigidbody>(), joint.connectedBody, "joined to itself");
            yield return Pass(30);
            Line("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"at\":[0,3,6],\"physics\":true}");
            yield return Pass(20);
            Line("{\"op\":\"when\",\"id\":\"cut\",\"event\":\"snap\",\"do\":[{\"act\":\"reset\",\"target\":\"j\"},{\"act\":\"remove\",\"target\":\"ball\"}]}");
            Line("{\"op\":\"remove\",\"id\":\"ball\"}");
            yield return Pass(30);
            Verdict();
        }
    }
}
