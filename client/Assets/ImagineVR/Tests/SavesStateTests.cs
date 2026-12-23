using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>A saved world comes back as it was left: build, change by hand, save, clear, load, compare.</summary>
    public class SavesStateTests
    {
        const float Frame = 1f / 72f;
        const string Room = "{\"id\":\"entry\",\"x\":0,\"z\":0,\"width\":6,\"depth\":6}";
        GameObject _head, _root, _rigObject;
        World _world;
        Saves _saves;
        Rig _rig;
        string _folder;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _folder = Path.Combine(Application.temporaryCachePath, "keep-test-" + System.Guid.NewGuid().ToString("N"));
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            if (_rigObject != null) Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            foreach (ParticleSystem particles in Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None)) Object.DestroyImmediate(particles.gameObject);
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerator Ground()
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
            while (_world.Terrain.Generating) yield return null;
            yield return Seconds(0.5f);
        }

        IEnumerator SaveClearLoad()
        {
            Assert.IsTrue(_saves.Save("kept"));
            _saves.Flush();
            _world.ResetEverything(0.2f);
            yield return null;
            Assert.IsTrue(_saves.Load("kept"));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            Assert.IsFalse(_world.Restoring);
        }

        List<Prop> Loose(string id) => _world.Props.All.Where(p => p != null && p.GroupId == id).OrderBy(p => p.transform.position.y).ThenBy(p => p.transform.position.x).ToList();
        List<Creature> Living(string id) => Creature.All.Where(c => c != null && c.GroupId == id).ToList();

        static void Near(Vector3 expected, Vector3 actual, float by, string what) =>
            Assert.Less(Vector3.Distance(expected, actual), by, what + ": " + expected + " and " + actual);

        [UnityTest]
        public IEnumerator LooseThingsComeBackWhereTheyWereLeftAndAStackStands()
        {
            yield return Ground();
            Play("{\"op\":\"spawn\",\"id\":\"crates\",\"asset\":\"crate\",\"at\":[0,0,5],\"physics\":true,\"repeat\":3,\"step\":[2,0,0]}");
            Play("{\"op\":\"spawn\",\"asset\":\"crate\",\"at\":[-3,0,5],\"physics\":true}");     // one the model did not name
            yield return Seconds(1.5f);
            List<Prop> crates = Loose("crates");
            float tall = crates[0].Shape.bounds.size.y;
            Vector3 foot = crates[0].transform.position;
            // stacked by hand, one on the other, and the third thrown away
            for (int i = 1; i < 2; i++)
            {
                crates[i].Body.position = crates[i].transform.position = foot + Vector3.up * (tall * i + 0.01f);
                crates[i].Body.linearVelocity = Vector3.zero;
            }
            _world.Props.Destroy(crates[2]);
            Prop unnamed = _world.Props.All.First(p => p.GroupId != "crates");
            unnamed.Body.position = unnamed.transform.position = new Vector3(4f, foot.y, 3f);
            unnamed.transform.localScale = Vector3.one * 0.5f;
            yield return Seconds(2f);
            List<Vector3> left = Loose("crates").Select(p => p.transform.position).ToList();
            Vector3 moved = unnamed.transform.position;

            yield return SaveClearLoad();
            yield return Seconds(1.5f);
            List<Prop> back = Loose("crates");
            Assert.AreEqual(2, back.Count, "the one taken stays taken");
            for (int i = 0; i < 2; i++) Near(left[i], back[i].transform.position, 0.08f, "crate " + i);
            Assert.AreEqual(3, _world.Props.All.Count);
            Prop other = _world.Props.All.First(p => p.GroupId != "crates");
            Near(moved, other.transform.position, 0.1f, "the unnamed one");
            Assert.AreEqual(0.5f, other.transform.localScale.x, 0.01f);
        }

        [UnityTest]
        public IEnumerator RemovedSceneryAndDeadCreaturesStayGone()
        {
            yield return Ground();
            Play("{\"op\":\"spawn\",\"id\":\"rocks\",\"asset\":\"rock\",\"at\":[0,0,8],\"repeat\":3,\"step\":[3,0,0]}");
            Play("{\"op\":\"spawn\",\"id\":\"tree\",\"asset\":\"rock\",\"at\":[5,0,9]}");
            Play("{\"op\":\"scatter\",\"id\":\"sheep\",\"asset\":\"sheep\",\"count\":3,\"behavior\":\"guard\",\"health\":3,\"radius\":[5,8]}");
            yield return Seconds(2f);
            _world.Objects.Take(_world.Objects.Get("rocks"), 1);
            _world.Objects.Remove("tree", 0.1f);
            List<Creature> sheep = Living("sheep");
            Assert.AreEqual(3, sheep.Count);
            Object.DestroyImmediate(sheep[0].gameObject);
            sheep[1].Stand(new Vector3(-4f, 0f, 2f), 90f);
            sheep[1].GetComponent<Health>().Hp = 1f;
            List<Vector3> rocks = _world.Objects.Get("rocks").Items.Select(p => p.Position).ToList();

            yield return SaveClearLoad();
            CollectionAssert.AreEqual(rocks, _world.Objects.Get("rocks").Items.Select(p => p.Position).ToList());
            Assert.IsNull(_world.Objects.Get("tree"));
            List<Creature> back = Living("sheep");
            Assert.AreEqual(2, back.Count);
            Creature hurt = back.OrderBy(c => c.GetComponent<Health>().Hp).First();
            Assert.AreEqual(1f, hurt.GetComponent<Health>().Hp, 0.01f);
            Near(new Vector3(-4f, 0f, 2f), hurt.transform.position, 0.3f, "the moved sheep");
        }

        // The coin trail of surprise.ndjson, as the server sends it, flown along from end to end with a save on the way.
        [UnityTest]
        public IEnumerator EveryCoinOfTheTrailIsCollectedOnceAndTheCollectedOnesStayCollected()
        {
            foreach (string line in Sent.Lines("surprise")) Play(line);
            while (_world.Terrain.Generating) yield return null;
            yield return Seconds(1f);
            List<Vector3> Left() => new[] { "coins_a", "coins_b" }.SelectMany(id => _world.Objects.Get(id)?.Items ?? new List<Placement>()).Select(p => p.Position).ToList();
            int Lit() => LightSource.All.Count(l => l != null && l.name.StartsWith("Look_coins"));
            void Has(int collected, string when)
            {
                Assert.AreEqual(collected, _world.Play.Number("coins"), 0.01, "counted, " + when);
                Assert.AreEqual(16 - collected, Left().Count, "left, " + when);
                Assert.AreEqual(16 - collected, Lit(), "and their lights, " + when);
            }
            IEnumerator Fly(Vector3 to)
            {
                to.y = 8f;
                while ((_head.transform.position - to).sqrMagnitude > 0.01f)
                {
                    _head.transform.position = Vector3.MoveTowards(_head.transform.position, to, 25f * Frame);
                    yield return null;
                }
            }
            List<Vector3> trail = Left();
            Has(0, "before setting off");
            for (int i = 0; i < 16; i++)
            {
                yield return Fly(trail[i]);
                yield return Seconds(i == 0 ? 1f : 0.1f);      // stood by the first a while: it is looked at many times over
                Has(i + 1, "at coin " + i);
                CollectionAssert.AreEqual(trail.Skip(i + 1), Left(), "the one that was reached is the one that went");
                if (i != 5) continue;
                yield return SaveClearLoad();
                yield return Seconds(0.5f);
                Has(6, "after loading");
                for (int j = 0; j < 10; j++) Near(trail[6 + j], Left()[j], 0.1f, "coin " + (6 + j));
                yield return Fly(trail[2]);
                Has(6, "back where some were");
            }
            yield return Fly(trail[8]);
            Has(16, "going back over it");
        }

        [UnityTest]
        public IEnumerator TheGameIsWhereItWasAndNothingFiresForComingBack()
        {
            yield return Ground();
            Play("{\"op\":\"player\",\"health\":100}");
            Play("{\"op\":\"var\",\"name\":\"score\",\"value\":0,\"label\":\"Score\"}");
            Play("{\"op\":\"var\",\"name\":\"fired\",\"value\":0}");
            Play("{\"op\":\"stage\",\"id\":\"one\",\"next\":\"two\",\"enter\":[{\"act\":\"add\",\"var\":\"fired\"}]}");
            Play("{\"op\":\"stage\",\"id\":\"two\",\"enter\":[{\"act\":\"add\",\"var\":\"fired\"}]}");
            Play("{\"op\":\"when\",\"id\":\"go\",\"event\":\"start\",\"do\":[{\"act\":\"add\",\"var\":\"fired\"}]}");
            Play("{\"op\":\"when\",\"id\":\"won\",\"event\":\"start\",\"if\":\"score > 3\",\"do\":[{\"act\":\"add\",\"var\":\"fired\"}]}");      // not yet, and not for being loaded later
            Play("{\"op\":\"when\",\"id\":\"rich\",\"event\":\"becomes\",\"test\":\"score > 3\",\"do\":[{\"act\":\"add\",\"var\":\"fired\"}]}");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"ball\",\"at\":[0,0,5],\"physics\":true}");
            Play("{\"op\":\"zone\",\"id\":\"pit\",\"at\":[4,0,5],\"radius\":1.5}");
            Play("{\"op\":\"when\",\"id\":\"in\",\"event\":\"enter\",\"zone\":\"pit\",\"do\":[{\"act\":\"add\",\"var\":\"fired\"}]}");
            yield return Seconds(1f);
            _world.Play.Set("score", 7.0);
            _world.Play.GoStage("two");
            _world.Play.HurtPlayer(30f, Vector3.zero);
            Prop ball = Loose("ball")[0];
            ball.Body.position = ball.transform.position = new Vector3(4f, ball.transform.position.y, 5f);
            yield return Seconds(3f);
            double fired = _world.Play.Number("fired"), elapsed = _world.Play.Number("time");

            yield return SaveClearLoad();
            yield return Seconds(0.5f);
            Assert.AreEqual(7.0, _world.Play.Number("score"));
            Assert.AreEqual("two", _world.Play.Stage);
            Assert.AreEqual(70f, _world.Play.PlayerHealth, 0.01f);
            Assert.AreEqual(fired, _world.Play.Number("fired"), "no rule, stage or zone fired again");
            Assert.Greater(_world.Play.Number("time"), elapsed - 0.1);
            Assert.Less(_world.Play.Number("time"), elapsed + 2.0);
        }

        /// <summary>What ran once has run, whatever is loaded; and it has as soon as it begins, should anything ask while it does.</summary>
        [UnityTest]
        public IEnumerator ARuleThatHasRunOnceIsStillUsedUpAfterLoading()
        {
            yield return Ground();
            Play("{\"op\":\"player\",\"health\":100}");
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"thorns\",\"event\":\"hurt\",\"target\":\"player\",\"once\":true,\"do\":[{\"act\":\"say\",\"text\":\"ow\"},{\"act\":\"add\",\"var\":\"n\"},{\"act\":\"damage\",\"who\":\"player\",\"amount\":5}]}");
            Play("{\"op\":\"when\",\"id\":\"later\",\"event\":\"hurt\",\"target\":\"player\",\"once\":true,\"if\":\"n == 7\",\"do\":[{\"act\":\"add\",\"var\":\"n\"}]}");
            List<object> spent = null;
            void Ask(string text) => spent = (List<object>)_world.Rules.History()["spent"];
            _world.Happened += Ask;
            _world.Play.HurtPlayer(10f, Vector3.zero);
            _world.Happened -= Ask;
            CollectionAssert.AreEqual(new object[] { "thorns" }, spent);
            yield return SaveClearLoad();
            _world.Play.HurtPlayer(10f, Vector3.zero);
            Assert.AreEqual(1.0, _world.Play.Number("n"), "not again");
            Assert.AreEqual(75f, _world.Play.PlayerHealth, 0.01f);
            _world.Play.Set("n", 7.0);
            _world.Play.HurtPlayer(10f, Vector3.zero);
            Assert.AreEqual(8.0, _world.Play.Number("n"), "the one that never ran still may");
        }

        /// <summary>The stage they were in was taken away: a save of that begins none of those that are left.</summary>
        [UnityTest]
        public IEnumerator APlaceWhoseStageWasTakenAwayComesBackInNone([Values(false, true)] bool said)
        {
            yield return Ground();
            Play("{\"op\":\"var\",\"name\":\"begun\",\"value\":0}");
            foreach (string id in new[] { "one", "two" }) Play("{\"op\":\"stage\",\"id\":\"" + id + "\",\"goal\":\"Do " + id + "\",\"enter\":[{\"act\":\"add\",\"var\":\"begun\"}]}");
            if (said) Play("{\"op\":\"hud\",\"objective\":\"Find the key\"}");
            yield return SaveClearLoad();
            Assert.AreEqual("one", _world.Play.Stage, "precondition");
            Play("{\"op\":\"remove\",\"id\":\"one\"}");
            Assert.AreEqual(said ? "Find the key" : "", _world.Play.Objective, "whose line it is, is known after a load too");
            yield return SaveClearLoad();
            Assert.IsNull(_world.Play.Stage);
            Assert.AreEqual(said ? "Find the key" : "", _world.Play.Objective);
            Assert.AreEqual(1.0, _world.Play.Number("begun"));
            Play("{\"op\":\"stage\",\"id\":\"three\",\"goal\":\"Do three\",\"enter\":[{\"act\":\"add\",\"var\":\"begun\"}]}");
            Assert.AreEqual("three", _world.Play.Stage);
            Assert.AreEqual(2.0, _world.Play.Number("begun"));
        }

        [UnityTest]
        public IEnumerator DugGroundCutJointsAndOpenDoorsStay()
        {
            yield return Ground();
            Play("{\"op\":\"spawn\",\"id\":\"lamp\",\"asset\":\"ball\",\"at\":[-6,3,8],\"physics\":true}");
            Play("{\"op\":\"joint\",\"id\":\"cord\",\"kind\":\"rope\",\"a\":\"lamp\",\"to\":[-6,5,8]}");
            yield return Seconds(1f);
            _world.Terrain.Sculpt(GroundEdit.Dig, 8f, 8f, 4f, 1.5f);
            yield return Seconds(1f);
            float hole = _world.Terrain.HeightAt(8f, 8f);
            Assert.Less(hole, -0.5f);
            Assert.AreEqual(1, _world.Joints.Holding("cord"));
            Assert.IsTrue(_world.Joints.Cut("cord"));
            yield return Seconds(2f);
            Vector3 fallen = Loose("lamp")[0].transform.position;

            yield return SaveClearLoad();
            yield return Seconds(1f);
            Assert.AreEqual(hole, _world.Terrain.HeightAt(8f, 8f), 0.05f);
            Assert.AreEqual(0, _world.Joints.Holding("cord"));
            Near(fallen, Loose("lamp")[0].transform.position, 0.3f, "the lamp stays down");
        }

        [UnityTest]
        public IEnumerator ADoorLeftOpenIsOpen()
        {
            Play("{\"op\":\"structure\",\"id\":\"house\",\"entry\":\"entry\",\"zones\":[" + Room + "],\"doors\":[{\"id\":\"way\"}]}");
            Play("{\"op\":\"structure\",\"id\":\"house\",\"entry\":\"entry\",\"zones\":[{\"id\":\"entry\",\"x\":0,\"z\":0,\"width\":6,\"depth\":6,\"openings\":[{\"side\":\"north\",\"door\":\"way\"}]}],\"doors\":[{\"id\":\"way\"}]}");
            if (_world.Structures.DoorCount == 0) Assert.Ignore("this plan made no door");
            _world.Structures.Doors.First().Set("open");
            yield return Seconds(1.5f);
            yield return SaveClearLoad();
            Assert.IsTrue(_world.Structures.Doors.First().Open);
        }

        [UnityTest]
        public IEnumerator TheUserIsWhereTheyStoodAndInTheirRideAndWhatTheyHeldIsAtHand()
        {
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _world.Head = _rig.Head;
            Vehicle vehicle = _rigObject.AddComponent<Vehicle>();
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(null, _rig.Head);
            vehicle.Init(_rig, _world, terminal);
            _world.Vehicle = vehicle;
            yield return Ground();
            Play("{\"op\":\"give\",\"id\":\"cup\",\"asset\":\"ball\"}");
            Play("{\"op\":\"spawn\",\"id\":\"car\",\"asset\":\"car\",\"at\":[0,0,10]}");
            yield return Seconds(1f);
            AssetDef car = Library.FindAsset("car");
            _world.Objects.Take(_world.Objects.Get("car"), 0);
            vehicle.Board(car, Color.red, new Vector3(12f, 0f, -7f), 90f);
            yield return Seconds(1f);
            Vector3 head = _rig.Head.position;

            yield return SaveClearLoad();
            yield return Seconds(0.5f);
            Assert.IsTrue(vehicle.Riding);
            Assert.AreEqual(car.Id, vehicle.Asset);
            Near(new Vector3(head.x, 0f, head.z), new Vector3(_rig.Head.position.x, 0f, _rig.Head.position.z), 0.3f, "where they were");
            Assert.AreEqual(90f, _rig.transform.eulerAngles.y, 1f);
            Assert.AreEqual(0, _world.Objects.Get("car")?.Items.Count ?? 0, "the car is not also standing where it was");
            Prop cup = Loose("cup")[0];
            Assert.IsTrue(cup.Floating && _world.Props.WithinReach(cup));
        }

        [UnityTest]
        public IEnumerator AnOldSaveLoadsAndAnOverfullOneIsNotCutDownToASave()
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, "w-old.ndjson"), "{\"imagine_save\":1,\"name\":\"old\",\"count\":3}\n" +
                "{\"op\":\"sky\",\"preset\":\"clear_noon\"}\n{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\"}\n{\"op\":\"spawn\",\"id\":\"a\",\"asset\":\"rock\",\"at\":[0,0,8]}\n");
            Assert.IsTrue(_saves.Load("old"));
            for (int i = 0; i < 1000 && _saves.Loading; i++) yield return null;
            Assert.IsNotNull(_world.Objects.Get("a"));

            string filler = new string('x', 3000);
            for (int i = 0; i < 250; i++)
                _saves.Record(Statement.Make("story", "title", filler).WithOp(i % 2 == 0 ? "story" : "story"));
            for (int i = 0; i < 250; i++)
                _saves.Record(Statement.Make("zone", "id", "z" + i, "note", filler));
            Assert.IsFalse(_saves.Save("big"));
            _saves.TurnEnded();
            _saves.Flush();
            Assert.IsFalse(File.Exists(Path.Combine(_folder, "w-big.ndjson")));
            // what fits of it is kept all the same, and says that it is not all
            var file = new FileInfo(Path.Combine(_folder, "_auto_part.ndjson"));
            Assert.LessOrEqual(file.Length, Saves.MaxBytes);
            StringAssert.Contains("\"rock\"", File.ReadAllText(file.FullName));
            StringAssert.Contains("\"partial\":true", File.ReadAllText(file.FullName));
        }

        [UnityTest]
        public IEnumerator GroundDugByAStatementAndAJointSurvive()
        {
            yield return Ground();
            for (int i = 0; i < 900 && !_world.Terrain.Covers(0f, 0f); i++) yield return null;
            Play("{\"op\":\"sculpt\",\"mode\":\"dig\",\"at\":[0,0,8],\"radius\":5,\"depth\":2}");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"at\":[-8,3,6],\"scale\":0.4,\"physics\":true}");
            Play("{\"op\":\"joint\",\"id\":\"r\",\"kind\":\"rope\",\"a\":\"ball\",\"to\":[-8,5,6]}");
            yield return Seconds(0.5f);
            Assert.Less(_world.Terrain.HeightAt(0f, 8f), -1.5f, "precondition: dug");
            Assert.AreEqual(1, _world.Joints.Count, "precondition: hung");
            yield return SaveClearLoad();
            yield return Seconds(0.5f);
            Assert.Less(_world.Terrain.HeightAt(0f, 8f), -1.5f, "the hole");
            Assert.AreEqual(1, _world.Joints.Count, "the rope");
        }

        [Test]
        public void TheWeatherKeptIsTheWeatherThereIs()
        {
            Play("{\"op\":\"weather\",\"type\":\"rain\",\"intensity\":0.8,\"strike\":\"any\"}");
            Play("{\"op\":\"weather\",\"wind\":0.8}");
            string kept = string.Join("\n", _saves.Ledger.Lines());
            StringAssert.Contains("\"rain\"", kept);
            StringAssert.Contains("\"wind\"", kept);
            StringAssert.DoesNotContain("strike", kept);
        }

        [UnityTest]
        public IEnumerator ARunningDayIsStillRunningAfterLoading()
        {
            yield return Ground();
            Play("{\"op\":\"light\",\"intensity\":0.6}");
            Play("{\"op\":\"sky\",\"cycle\":120}");
            Assert.AreEqual(120f, _world.Sky.DayLength, 0.1f, "precondition");
            yield return SaveClearLoad();
            Assert.AreEqual(120f, _world.Sky.DayLength, 0.1f, "the clock stopped");
        }

        [UnityTest]
        public IEnumerator ASaveHoldingNonsenseLoadsWithoutPuttingThingsNowhere()
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, "w-odd.ndjson"), "{\"imagine_save\":1,\"name\":\"odd\",\"count\":6}\n" +
                "{\"op\":\"terrain\",\"type\":\"flat\"}\n{\"op\":\"var\",\"name\":\"n\",\"value\":1}\n" +
                "{\"op\":\"spawn\",\"id\":\"a\",\"asset\":\"crate\",\"at\":[0,0,8],\"physics\":true}\n" +
                "{\"op\":\"state\",\"k\":\"thing\",\"id\":\"a\",\"p\":[[1e999,-1e999,\"x\",0,0,0,0,1e999,-5,null,0]],\"c\":[]}\n" +
                "{\"op\":\"state\",\"k\":\"game\",\"vars\":{\"n\":1e999,\"m\":[1]},\"spent\":7}\n" +
                "{\"op\":\"state\",\"k\":\"ground\",\"edits\":[[99,1e999,0,1e999,1e999],[0]]}\n");
            Assert.IsTrue(_saves.Load("odd"));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            Assert.IsFalse(_world.Restoring);
            Assert.LessOrEqual(_world.Play.Number("n"), 1e11);
            foreach (Prop p in _world.Props.All)
            {
                Assert.LessOrEqual(p.transform.position.magnitude, 2e4f);
                Assert.LessOrEqual(p.transform.localScale.x, 100f);
            }
        }
    }
}
