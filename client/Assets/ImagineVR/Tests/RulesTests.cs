using System.Collections;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>When a rule runs, in what order its actions do, and which thing an action is done to.</summary>
    public class RulesTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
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

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        double Number(string name) => _world.Play.Number(name);

        // ------------------------------------------------------------------ whom a rule is about

        /// <summary>Any target is called a bullseye, but "bullseye_far" is one of them, and what is hit is the other.</summary>
        [Test]
        public void ARuleAboutOneThingIsNotAboutAnotherThatItsNameSoundsLike()
        {
            Play("{\"op\":\"var\",\"name\":\"near\",\"value\":0}");
            Play("{\"op\":\"var\",\"name\":\"far\",\"value\":0}");
            Play("{\"op\":\"spawn\",\"id\":\"row_near\",\"asset\":\"target\",\"at\":[0,0,4]}");
            Play("{\"op\":\"spawn\",\"id\":\"bullseye_far\",\"asset\":\"target\",\"at\":[3,0,9]}");
            Play("{\"op\":\"when\",\"id\":\"a\",\"event\":\"hit\",\"target\":\"row_near\",\"do\":[{\"act\":\"add\",\"var\":\"near\"}]}");
            Play("{\"op\":\"when\",\"id\":\"b\",\"event\":\"hit\",\"target\":\"bullseye_far\",\"do\":[{\"act\":\"add\",\"var\":\"far\"}]}");
            _world.Rules.Fire("hit", new Rules.Subject { Asset = "target", Group = "row_near" });
            Assert.AreEqual(1.0, Number("near"));
            Assert.AreEqual(0.0, Number("far"), "the near one was hit");
            _world.Rules.Fire("hit", new Rules.Subject { Asset = "target", Group = "bullseye_far" });
            Assert.AreEqual(1.0, Number("near"));
            Assert.AreEqual(1.0, Number("far"));
        }

        /// <summary>What a rule has made has no name of its own, and one of its kind is meant by the kind.</summary>
        [Test]
        public void ARuleAboutAKindIsAboutAllOfItAndAboutWhatRulesHaveMadeOfIt()
        {
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"scatter\",\"id\":\"zombies\",\"asset\":\"zombie\",\"count\":2,\"behavior\":\"still\"}");
            Play("{\"op\":\"spawn\",\"id\":\"boss\",\"asset\":\"zombie\",\"at\":[0,0,6]}");
            Play("{\"op\":\"when\",\"id\":\"a\",\"event\":\"die\",\"target\":\"zombies\",\"do\":[{\"act\":\"add\",\"var\":\"n\"}]}");
            _world.Rules.Fire("die", new Rules.Subject { Asset = "zombie", Group = "rule_spawn7" });
            Assert.AreEqual(1.0, Number("n"), "one of a wave");
            Play("{\"op\":\"when\",\"id\":\"a\",\"event\":\"die\",\"target\":\"zombie\",\"do\":[{\"act\":\"add\",\"var\":\"n\"}]}");
            _world.Rules.Fire("die", new Rules.Subject { Asset = "zombie", Group = "boss" });
            Assert.AreEqual(2.0, Number("n"), "a zombie, whatever it is called");
        }

        // ------------------------------------------------------------------ `start` (once, now), if it may

        // As the model writes a rule, and as the server repairs it.
        [TestCase("\"do\":[{\"act\":\"add\",\"var\":\"n\"}]")]
        [TestCase("\"target\":\"any\",\"do\":[{\"act\":\"add\",\"var\":\"n\",\"by\":1.0}]")]
        public void AStartRuleRunsOnceAndOnlyWhenItsConditionAndItsStageAllow(string rest)
        {
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"stage\",\"id\":\"one\",\"first\":true,\"next\":\"two\"}");
            Play("{\"op\":\"stage\",\"id\":\"two\"}");
            Play("{\"op\":\"when\",\"id\":\"never\",\"event\":\"start\",\"if\":\"1 == 0\"," + rest + "}");
            Assert.AreEqual(0.0, Number("n"), "its condition is false");
            Play("{\"op\":\"when\",\"id\":\"later\",\"event\":\"start\",\"stage\":\"two\"," + rest + "}");
            Assert.AreEqual(0.0, Number("n"), "it belongs to another stage");
            Play("{\"op\":\"when\",\"id\":\"now\",\"event\":\"start\",\"stage\":\"one\",\"if\":\"n == 0\"," + rest + "}");
            Assert.AreEqual(1.0, Number("n"));
            _world.Play.Set("n", 0.0);
            _world.Play.GoStage("two");
            _world.Rules.Fire("start", _world.Rules.OfPlayer());
            Assert.AreEqual(0.0, Number("n"), "`start` is when a rule arrives, and is not come back to");
            _world.Restoring = true;
            Play("{\"op\":\"when\",\"id\":\"saved\",\"event\":\"start\"," + rest + "}");
            _world.Restoring = false;
            Assert.AreEqual(0.0, Number("n"), "nor does it run for being put back");
        }

        // ------------------------------------------------------------------ `once`

        const string Extra = "{\"act\":\"damage\",\"who\":\"player\",\"amount\":5}";

        /// <summary>A rule that runs once is used up as it starts: what it does may be the very thing it waited for.</summary>
        [UnityTest]
        public IEnumerator ARuleThatRunsOnceDoesNotSetItselfOffAgain()
        {
            foreach (string name in new[] { "n", "every", "few" }) Play("{\"op\":\"var\",\"name\":\"" + name + "\",\"value\":0}");
            Play("{\"op\":\"player\",\"health\":100}");
            Play("{\"op\":\"when\",\"id\":\"thorns\",\"event\":\"hurt\",\"target\":\"player\",\"once\":true,\"do\":[{\"act\":\"add\",\"var\":\"n\"}," + Extra + "]}");
            Play("{\"op\":\"when\",\"id\":\"all\",\"event\":\"hurt\",\"target\":\"player\",\"do\":[{\"act\":\"add\",\"var\":\"every\"}]}");
            Play("{\"op\":\"when\",\"id\":\"two\",\"event\":\"hurt\",\"target\":\"player\",\"times\":2,\"do\":[{\"act\":\"add\",\"var\":\"few\"}]}");
            _world.Play.HurtPlayer(10f, Vector3.zero);
            for (int look = 0; look < 2; look++)
            {
                Assert.AreEqual(1.0, Number("n"));
                Assert.AreEqual(85f, _world.Play.PlayerHealth, 0.01f, "ten, and five more once");
                Assert.AreEqual(2.0, Number("every"), "the blow it dealt is seen by the others");
                yield return Seconds(0.3f);     // and nothing was put off to later
            }
            _world.Play.HurtPlayer(10f, Vector3.zero);
            Assert.AreEqual(1.0, Number("n"));
            Assert.AreEqual(75f, _world.Play.PlayerHealth, 0.01f);
            Assert.AreEqual(3.0, Number("every"));
            Assert.AreEqual(2.0, Number("few"), "twice, as it says");
        }

        [UnityTest]
        public IEnumerator TwoRulesThatSetEachOtherOffRunOnceEach()
        {
            Play("{\"op\":\"var\",\"name\":\"log\",\"text\":\"-\"}");
            Play("{\"op\":\"player\",\"health\":100}");
            Play("{\"op\":\"when\",\"id\":\"a\",\"event\":\"hurt\",\"target\":\"player\",\"once\":true,\"do\":[" + Note("a", null) + "," + Extra + "]}");
            Play("{\"op\":\"when\",\"id\":\"b\",\"event\":\"hurt\",\"target\":\"player\",\"once\":true,\"do\":[" + Note("b", null) + "," + Extra + "]}");
            _world.Play.HurtPlayer(10f, Vector3.zero);
            for (int look = 0; look < 2; look++)
            {
                Assert.AreEqual("-ab", _world.Play.Var("log"));
                Assert.AreEqual(80f, _world.Play.PlayerHealth, 0.01f);
                yield return Seconds(0.3f);
            }
        }

        [Test]
        public void ARuleThatRunsOnceIsNotUsedUpByWhatItMayNotAnswerYet()
        {
            foreach (string name in new[] { "n", "m", "open" }) Play("{\"op\":\"var\",\"name\":\"" + name + "\",\"value\":0}");
            Play("{\"op\":\"stage\",\"id\":\"one\",\"first\":true}");
            Play("{\"op\":\"stage\",\"id\":\"two\"}");
            Play("{\"op\":\"when\",\"id\":\"a\",\"event\":\"lap\",\"once\":true,\"if\":\"open == 1\",\"do\":[{\"act\":\"add\",\"var\":\"n\"}]}");
            Play("{\"op\":\"when\",\"id\":\"b\",\"event\":\"lap\",\"once\":true,\"stage\":\"two\",\"do\":[{\"act\":\"add\",\"var\":\"m\"}]}");
            void Lap() => _world.Rules.Fire("lap", _world.Rules.OfPlayer());
            Lap();
            Assert.AreEqual(0.0, Number("n") + Number("m"), "its condition is false, and the other's stage has not come");
            _world.Play.Set("open", 1.0);
            _world.Play.GoStage("two");
            for (int lap = 0; lap < 2; lap++)
            {
                Lap();
                Assert.AreEqual(1.0, Number("n"));
                Assert.AreEqual(1.0, Number("m"));
            }
        }

        // ------------------------------------------------------------------ `delay`

        [UnityTest]
        public IEnumerator ActionsWithTheSameDelayRunInTheOrderWritten()
        {
            foreach (string actions in new[]
            {
                "{\"act\":\"set\",\"var\":\"n\",\"to\":5,\"delay\":0.2},{\"act\":\"add\",\"var\":\"n\",\"by\":1,\"delay\":0.2}",
                "{\"act\":\"set\",\"delay\":0.2,\"var\":\"n\",\"to\":5.0},{\"act\":\"add\",\"delay\":0.2,\"var\":\"n\",\"by\":1.0}",      // as the server repairs it
            })
            {
                Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
                Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"start\",\"do\":[" + actions + "]}");
                yield return Seconds(0.1f);
                Assert.AreEqual(0.0, Number("n"), "not yet");
                yield return Seconds(0.2f);
                Assert.AreEqual(6.0, Number("n"), "set to five, and then one more");
            }
        }

        static string Note(string letter, string delay) => "{\"act\":\"set\",\"var\":\"log\",\"text\":\"{log}" + letter + "\"" + (delay != null ? ",\"delay\":" + delay : "") + "}";

        /// <summary>One frame as long as the game lets a frame be: everything below falls due within it.</summary>
        static IEnumerator LongFrame()
        {
            Time.captureDeltaTime = 0.3f;
            float from = Time.time;
            yield return null;
            Time.captureDeltaTime = Frame;
            Assert.Greater(Time.time - from, 0.25f, "precondition: a long frame");
        }

        [UnityTest]
        public IEnumerator AfterALongFrameWhatFellDueRunsByItsTimeAndWhatThatStartsComesAfter()
        {
            Play("{\"op\":\"var\",\"name\":\"log\",\"text\":\"-\"}");
            Play("{\"op\":\"stage\",\"id\":\"one\",\"first\":true}");
            Play("{\"op\":\"stage\",\"id\":\"two\",\"enter\":[" + Note("n", "0.05") + "," + Note("i", null) + "]}");
            yield return null;
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"start\",\"do\":[" + Note("d", "0.2") + "," + Note("a", "0.05") + ",{\"act\":\"stage\",\"go\":\"two\",\"delay\":0.1}," + Note("c", "0.15") + "," + Note("e", "0.2") + "," + Note("b", "0.05") + "]}");
            yield return LongFrame();
            Assert.AreEqual("-abicde", _world.Play.Var("log"), "by the time each was due, and as written where that was the same");
            yield return Seconds(0.1f);
            Assert.AreEqual("-abicden", _world.Play.Var("log"), "what was put off on the way is not lost");
        }

        [UnityTest]
        public IEnumerator ABurstOfDelayedActionsIsSpreadOverFramesAndStaysInOrder()
        {
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            // each counts one on only if it comes next
            var burst = new StringBuilder();
            for (int i = 0; i < 240; i++) burst.Append(i > 0 ? "," : "").Append("{\"act\":\"add\",\"var\":\"n\",\"by\":\"n == ").Append(i).Append("\",\"delay\":0.1}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"start\",\"do\":[" + burst + "]}");
            for (int i = 0; i < 40 && Number("n") == 0.0; i++) yield return null;
            Assert.AreEqual(200.0, Number("n"), "no more in a frame than actions that were not delayed");
            yield return null;
            Assert.AreEqual(240.0, Number("n"), "and the next frame goes on where it stopped");
        }

        // The place is cleared by something an action sets off: nothing of the old rules is done to the new place.
        [UnityTest]
        public IEnumerator ClearingWhileActionsRunDropsTheRestAndKeepsWhatIsNew()
        {
            foreach (string delay in new[] { "", ",\"delay\":0.1" })
            {
                Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
                Play("{\"op\":\"var\",\"name\":\"m\",\"value\":0}");
                bool cleared = false;
                void Clear(string text)
                {
                    cleared = true;
                    _world.Rules.Clear(true);
                    Play("{\"op\":\"when\",\"id\":\"new\",\"event\":\"start\",\"do\":[{\"act\":\"add\",\"var\":\"m\"},{\"act\":\"add\",\"var\":\"m\",\"delay\":0.1}]}");
                }
                _world.Happened += Clear;
                Play("{\"op\":\"when\",\"id\":\"old\",\"event\":\"start\",\"do\":[{\"act\":\"add\",\"var\":\"n\"" + delay + "},{\"act\":\"say\",\"text\":\"clear\"" + delay + "},{\"act\":\"add\",\"var\":\"n\",\"by\":10" + delay + "},{\"act\":\"add\",\"var\":\"n\",\"by\":10,\"delay\":0.15}]}");
                yield return Seconds(0.4f);
                _world.Happened -= Clear;
                Assert.IsTrue(cleared);
                Assert.AreEqual(1.0, Number("n"), "delay" + delay);
                Assert.AreEqual(2.0, Number("m"), "delay" + delay);
            }
        }

        // ------------------------------------------------------------------ which thing is meant

        // `gate` is the thing called gate, not the gate_key nearer by; `pins` is still every pins_1, pins_2.
        [UnityTest]
        public IEnumerator AnActionOnOneThingIsDoneToTheOneOfThatName()
        {
            Play("{\"op\":\"spawn\",\"id\":\"gate_key\",\"asset\":\"key\",\"at\":[0,1,1],\"physics\":true}");
            Play("{\"op\":\"spawn\",\"id\":\"gate_post\",\"asset\":\"cube\",\"at\":[1,0,2]}");
            Play("{\"op\":\"spawn\",\"id\":\"gate\",\"asset\":\"castle_gate\",\"at\":[0,0,20],\"solid\":true}");
            Play("{\"op\":\"zone\",\"id\":\"mouth\",\"on\":\"gate\",\"radius\":2}");
            Play("{\"op\":\"zone\",\"id\":\"gate\",\"at\":[0,0,3],\"radius\":1}");
            yield return Seconds(0.1f);
            Assert.AreEqual("gate", _world.Rules.Nearest("gate", out bool found).Group);
            Assert.IsTrue(found);
            Assert.AreEqual(20f, _world.Rules.Nearest("gate").Position.z, 0.1f, "the thing, before a zone that shares its name");
            Assert.IsTrue(_world.Play.ZoneCentre("mouth", out Vector3 mouth));
            Assert.AreEqual(20f, mouth.z, 0.1f, "and what is fixed to it is fixed to that one");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"start\",\"do\":[{\"act\":\"remove\",\"target\":\"gate\"}]}");
            yield return Seconds(0.1f);
            Group gate = _world.Objects.Get("gate");
            Assert.IsTrue(gate == null || gate.Items.Count == 0, "the gate is gone");
            Assert.IsNotNull(_world.Objects.Get("gate_post"));
            Assert.AreEqual(1, _world.Play.World("count", new System.Collections.Generic.List<string> { "gate_key" }), "and the key is not");

            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"spawn\",\"id\":\"pins_1\",\"asset\":\"cube\",\"at\":[0,0,6],\"physics\":true,\"scale\":0.3}");
            Play("{\"op\":\"spawn\",\"id\":\"pins_2\",\"asset\":\"cube\",\"at\":[0,0,4],\"physics\":true,\"scale\":0.3}");
            Play("{\"op\":\"when\",\"id\":\"h\",\"event\":\"hit\",\"target\":\"pins\",\"do\":[{\"act\":\"add\",\"var\":\"n\"}]}");
            Assert.AreEqual("pins_2", _world.Rules.Nearest("pins").Group, "with none of just that name, the nearest it covers");
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId.StartsWith("pins")) _world.Rules.Fire("hit", Rules.Of(p));
            Assert.AreEqual(2.0, Number("n"), "a rule about a group is about all of it");
        }

        // ------------------------------------------------------------------ `near`, and what is come near

        IEnumerator Ground()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
            while (_world.Terrain.Generating) yield return null;
            yield return Seconds(0.3f);
        }

        int Count(string name) => (int)_world.Play.World("count", new System.Collections.Generic.List<string> { name });

        [UnityTest]
        public IEnumerator EachOfARowInReachIsCollectedOnceAndTheRestStay([Values("", ",\"physics\":true")] string loose, [Values("", ",\"delay\":0.15")] string delay)
        {
            yield return Ground();
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"spawn\",\"id\":\"row\",\"asset\":\"cube\",\"scale\":0.3,\"at\":[0,0,1],\"repeat\":4,\"step\":[1,0,0]" + loose + "}");
            yield return Seconds(0.2f);
            Assert.AreEqual(4, Count("row"), "precondition");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"near\",\"target\":\"row\",\"radius\":2.6,\"do\":[{\"act\":\"add\",\"var\":\"n\"},{\"act\":\"remove\"" + delay + "}]}");
            yield return Seconds(1.5f);
            Assert.AreEqual(3.0, Number("n"), "the three in reach, one after the other");
            Assert.AreEqual(1, Count("row"), "and not the one beyond");
            _head.transform.position = new Vector3(3f, 1.6f, 0f);
            yield return Seconds(1f);
            Assert.AreEqual(4.0, Number("n"));
            Assert.AreEqual(0, Count("row"));
        }

        [UnityTest]
        public IEnumerator WhatStaysIsComeNearOnceAndANamedTargetGoesWhole()
        {
            yield return Ground();
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"spawn\",\"id\":\"row\",\"asset\":\"cube\",\"scale\":0.3,\"at\":[0,0,1],\"repeat\":4,\"step\":[1,0,0]}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"near\",\"target\":\"row\",\"radius\":2.6,\"do\":[{\"act\":\"add\",\"var\":\"n\"}]}");
            yield return Seconds(0.5f);
            _head.transform.position = new Vector3(2f, 1.6f, 0f);
            yield return Seconds(0.5f);
            Assert.AreEqual(1.0, Number("n"), "from one to the next of a row that stays is not coming near it again");
            _world.Objects.Take(_world.Objects.Get("row"), 1);
            yield return Seconds(0.3f);
            Assert.AreEqual(1.0, Number("n"), "nor is another of them being taken");
            _world.Objects.Take(_world.Objects.Get("row"), 0);
            yield return Seconds(0.3f);
            Assert.AreEqual(2.0, Number("n"), "but with the one they came near gone, whatever took it, they are near the next");
            Play("{\"op\":\"when\",\"id\":\"all\",\"event\":\"near\",\"target\":\"row\",\"radius\":2.6,\"do\":[{\"act\":\"remove\",\"target\":\"row\"}]}");
            yield return Seconds(0.3f);
            Assert.AreEqual(0, Count("row"), "asked for by name, all of it goes");
        }

        [UnityTest]
        public IEnumerator WhicheverOfANameIsNearestIsComeNear()
        {
            yield return Ground();
            Play("{\"op\":\"spawn\",\"id\":\"gem\",\"asset\":\"crystal\",\"at\":[0,0,30]}");
            Play("{\"op\":\"spawn\",\"id\":\"gem_2\",\"asset\":\"crystal\",\"at\":[0,0,2]}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"near\",\"target\":\"gem\",\"radius\":3,\"do\":[{\"act\":\"remove\"}]}");
            yield return Seconds(0.5f);
            Assert.AreEqual(0, _world.Objects.Get("gem_2")?.Items.Count ?? 0, "the one they stand by, though another has just that name");
            Assert.AreEqual(1, _world.Objects.Get("gem").Items.Count);
        }

        // What is put in the place of what was come near was not there to be come near: or it would be swapped for ever.
        [UnityTest]
        public IEnumerator ARuleThatPutsAnotherInItsPlaceDoesSoOnce([Values("", ",\"physics\":true")] string loose, [Values("", ",\"delay\":0.2")] string delay)
        {
            yield return Ground();
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"crate\",\"at\":[0,0,1.5]" + loose + "}");
            yield return Seconds(0.2f);
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"near\",\"target\":\"box\",\"radius\":3,\"do\":[{\"act\":\"add\",\"var\":\"n\"},{\"act\":\"spawn\",\"asset\":\"crate\",\"id\":\"box_open\",\"tint\":\"#FF0000\"" + loose + "},{\"act\":\"remove\"" + delay + "}]}");
            yield return Seconds(1f);
            Assert.AreEqual(1.0, Number("n"));
            Assert.AreEqual(1, Count("box"), "the new one, and only that");
        }
    }

    /// <summary>Where what a rule makes is put, and how many of a thing it finds there to be.</summary>
    public class RulePlacesTests : PlayedWorld
    {
        [SetUp]
        public void SetUp()
        {
            Bare();
            _world.Font = Resources.Load<TMPro.TMP_FontAsset>("Fonts/ImagineMono");
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;
        }

        [TearDown]
        public void TearDown() => Sweep();

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line.Replace('\'', '"'), out Statement s), line);
            _world.Apply(s);
        }

        IEnumerator Land(bool hills)
        {
            Play("{'op':'terrain','type':'flat','material':'grass','t':0.2}");
            yield return Ground();
            if (hills)
            {
                _world.Terrain.Sculpt(TerrainSystem.ModeOf("raise"), 8f, 12f, 6f, 2.5f);
                yield return Ground();
            }
            yield return Seconds(1f);
        }

        // ------------------------------------------------------------------ how high

        /// <summary>A rule's own action, done as from a rule written where this frame is.</summary>
        void Do(string action, Pose frame)
        {
            _world.Rules.RunActions(new List<Dictionary<string, object>> { MiniJson.ParseObject(action.Replace('\'', '"')) }, frame);
        }

        /// <summary>Where the things of a group, standing or loose, really are.</summary>
        List<Vector3> Where(string id)
        {
            var all = new List<Vector3>();
            foreach (Group g in _world.Objects.Groups)
                if (g.Id == id || g.Id.StartsWith(id + "_", System.StringComparison.Ordinal))
                    foreach (Placement p in g.Items) all.Add(_world.Objects.Foot(p.Position, false));
            foreach (Prop p in _world.Props.All)
                if (p != null && (p.GroupId == id || p.GroupId.StartsWith(id + "_", System.StringComparison.Ordinal))) all.Add(p.transform.position);
            return all;
        }

        static void Same(Vector3 wanted, List<Vector3> got, string why)
        {
            Assert.AreEqual(1, got.Count, why);
            Assert.Less(Vector3.Distance(wanted, got[0]), 0.05f, why + ": at " + got[0].ToString("F2") + ", not " + wanted.ToString("F2"));
        }

        [UnityTest]
        public IEnumerator ARuleSpawnsAsHighAsASpawnDoes([Values(false, true)] bool hills)
        {
            yield return Land(hills);
            Play("{'op':'spawn','id':'direct','asset':'target','at':[7,3,11]}");
            Do("{'act':'spawn','id':'ruled','asset':'target','at':[7,3,11]}", Pose.identity);
            yield return Seconds(0.2f);
            Same(Where("direct")[0], Where("ruled"), "three metres over the ground");
            Assert.AreEqual(_world.SurfaceHeight(7f, 11f) + 3f, Where("ruled")[0].y, 0.05f);
        }

        [UnityTest]
        public IEnumerator WhatIsSpawnedAtAPlaceUpInTheAirIsAtItsMiddle()
        {
            yield return Land(true);
            const string frame = ",'frame':[3,2,90]}";
            Play("{'op':'zone','id':'perch','at':[-9,3,4],'radius':1" + frame);
            Assert.IsTrue(_world.Play.ZoneCentre("perch", out Vector3 centre));
            Do("{'act':'spawn','id':'ruled','asset':'target','at':'perch'}", new Pose(new Vector3(3f, 0f, 2f), Quaternion.Euler(0f, 90f, 0f)));
            yield return Seconds(0.2f);
            Same(centre, Where("ruled"), "in the middle of the zone");
        }

        [UnityTest]
        public IEnumerator ASpawnAtSomethingThatHasGoneMakesNothingAndSaysSo([Values("zone", "thing")] string anchor)
        {
            string before = ImagineApp.DataFolder, folder = System.IO.Path.Combine(Application.temporaryCachePath, "rule-places-" + System.Guid.NewGuid().ToString("N"));
            SessionLog.Close();
            ImagineApp.DataFolder = folder;
            SessionLog.Open();
            try
            {
                yield return Land(false);
                if (anchor == "zone") Play("{'op':'zone','id':'perch','at':[2,4,9],'radius':1}");
                else Play("{'op':'spawn','id':'perch','asset':'crate','at':[2,0,9]}");
                Do("{'act':'spawn','id':'ruled','asset':'target','at':'perch','delay':0.3}", Pose.identity);
                Play("{'op':'remove','id':'perch','t':0.2}");
                yield return Seconds(1f);
                Assert.AreEqual(0, Where("ruled").Count);
                Assert.AreEqual(0, Count("target"));
                string log = SessionLog.Path;
                SessionLog.Close();
                StringAssert.Contains("\"spawn_skipped\"", System.IO.File.ReadAllText(log));
            }
            finally
            {
                SessionLog.Close();
                ImagineApp.DataFolder = before;
                if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true);
            }
        }

        [UnityTest]
        public IEnumerator AWaveRoundTheUserIsOnTheGroundAndWhatIsLooseIsClearOfIt()
        {
            yield return Land(true);
            _vehicle.PlaceAt(new Vector3(8f, _world.SurfaceHeight(8f, 12f), 12f), 0f);
            yield return Seconds(0.3f);
            Do("{'act':'spawn','id':'wave','asset':'target','near':'player','radius':3,'count':4,'at':[0,5,0]}", Pose.identity);
            Do("{'act':'spawn','id':'low','asset':'ball','at':[-6,0,6],'physics':true}", Pose.identity);
            yield return null;
            List<Vector3> wave = Where("wave");
            Assert.AreEqual(4, wave.Count);
            foreach (Vector3 at in wave) Assert.AreEqual(_world.SurfaceHeight(at.x, at.z), at.y, 0.05f);
            Prop ball = Only("low");
            Assert.Greater(ball.transform.position.y - _world.SurfaceHeight(-6f, 6f), 0.15f);
        }

        // ------------------------------------------------------------------ how many

        IEnumerator Lanterns()
        {
            yield return Land(false);
            Play("{'op':'scatter','id':'lanterns','asset':'barrel','count':3,'area':'front','t':0.2}");
            Play("{'op':'var','name':'gone','value':0}");
            yield return Seconds(0.5f);
            Assert.AreEqual(3, Count("lanterns"), "by id, undecorated");
        }

        void Three(string why)
        {
            Assert.AreEqual(3, Count("lanterns"), why + ", by id");
            Assert.AreEqual(3, Count("barrel"), why + ", by what they are");
        }

        [UnityTest]
        public IEnumerator DecorationDoesNotChangeHowManyThereAreOrEmptyThem([Values("'light':'#ffaa00'", "'label':'Lantern'", "'sign':'Lantern'", "'solid':true", "'health':3")] string decoration)
        {
            yield return Lanterns();
            Play("{'op':'when','id':'empty','event':'becomes','test':'count(lanterns) == 0','do':[{'act':'add','var':'gone'}]}");
            yield return Seconds(0.5f);
            Play("{'op':'modify','id':'lanterns'," + decoration + "}");
            yield return Seconds(0.5f);
            Three("with " + decoration);
            Assert.AreEqual(0, Number("gone"), "nothing has gone");
            _world.Objects.Take(_world.Objects.Get("lanterns"), 0);
            yield return Seconds(0.3f);
            Assert.AreEqual(2, Count("lanterns"), "one taken");
            _world.Play.Reset("lanterns");
            yield return Seconds(1.5f);
            Three("stood up again");
            _world.Objects.Remove("lanterns", 0.2f);
            yield return Seconds(0.6f);
            Assert.AreEqual(0, Count("lanterns"));
            Assert.AreEqual(1, Number("gone"), "emptied once, for good");
        }

        [UnityTest]
        public IEnumerator WhatTurnsOrTravelsCountsOnceAlsoOnceItCanBeHit([Values("sails", "path")] string what)
        {
            yield return Land(false);
            if (what == "sails")
            {
                Play("{'op':'make','name':'whirligig','parts':[{'shape':'cube','size':[0.4,2,0.4],'position':[0,1,0]},{'shape':'cube','size':[2,0.2,0.1],'position':[0,2,0.3],'anim':{'spin':[0,0,90]}}]}");
                Play("{'op':'spawn','id':'mills','asset':'whirligig','at':[0,0,20]}");
                Assert.IsTrue(Library.FindAsset("whirligig").Animated, "something on it turns");
            }
            else Play("{'op':'spawn','id':'mills','asset':'car','at':[0,0,20],'path':[[0,0,20],[10,0,20]]}");
            yield return Seconds(0.5f);
            string kind = what == "sails" ? "whirligig" : "car";
            Assert.AreEqual(1, Count("mills"), "by id");
            Assert.AreEqual(1, Count(kind), "by what it is");
            Play("{'op':'when','id':'a','event':'hit','target':'mills','do':[{'act':'add','var':'blows'}]}");
            yield return Seconds(0.5f);
            Assert.IsNotEmpty(Hittable.All);
            Assert.AreEqual(1, Count("mills"), "and it can be hit");
            Assert.AreEqual(1, Count(kind));
        }
    }
}
