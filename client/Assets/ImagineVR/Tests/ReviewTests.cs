using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Where two features of PR #19 meet. Each test here failed when it was written: its comment says what is wrong.</summary>
    public class ReviewTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head;
        World _world;
        Saves _saves;
        string _folder;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _folder = Path.Combine(Application.temporaryCachePath, "review-" + System.Guid.NewGuid().ToString("N"));
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerator GroundMade()
        {
            for (int i = 0; i < 900 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
            yield return Seconds(0.5f);
        }

        IEnumerator SaveAndLoad()
        {
            Assert.IsTrue(_saves.Save("castle"));
            _world.ResetEverything(0.2f);
            yield return null;
            Assert.IsTrue(_saves.Load("castle"));
            for (int i = 0; i < 900 && _saves.Loading; i++) yield return null;
            yield return GroundMade();
        }

        // BUG: Ledger.Keeps (Saves.cs) has no "sculpt": holes, trenches and mounds are not in a save.
        [UnityTest]
        public IEnumerator ASavedWorldKeepsWhatWasDug()
        {
            yield return GroundMade();
            Play("{\"op\":\"sculpt\",\"mode\":\"dig\",\"at\":[0,0,8],\"radius\":5,\"depth\":2}");
            yield return Seconds(0.3f);
            Assert.Less(_world.Terrain.HeightAt(0f, 8f), -1.5f, "precondition: dug");
            yield return SaveAndLoad();
            Assert.Less(_world.Terrain.HeightAt(0f, 8f), -1.5f, "the hole is gone after loading");
        }

        // BUG: Ledger.Keeps (Saves.cs) has no "joint": ropes, hinges, springs, sliders and welds are not in a save.
        [UnityTest]
        public IEnumerator ASavedWorldKeepsItsJoints()
        {
            yield return GroundMade();
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"at\":[0,3,6],\"scale\":0.4,\"physics\":true}");
            Play("{\"op\":\"joint\",\"id\":\"r\",\"kind\":\"rope\",\"a\":\"ball\",\"to\":[0,5,6]}");
            yield return Seconds(0.5f);
            Assert.AreEqual(1, _world.Joints.Count, "precondition: hung");
            yield return SaveAndLoad();
            Assert.AreEqual(1, _world.Joints.Count, "the rope is gone after loading");
        }

        // BUG: Ledger.Record puts "weather" without merging, so `{"op":"weather","wind":0.8}` (which the world
        // and the server both treat as "the rain goes on") replaces the rain in the save.
        [Test]
        public void ChangingOnlyTheWindDoesNotTakeTheRainOutOfTheSave()
        {
            Play("{\"op\":\"weather\",\"type\":\"rain\",\"intensity\":0.8}");
            Play("{\"op\":\"weather\",\"wind\":0.8}");
            StringAssert.Contains("\"rain\"", string.Join("\n", _saves.Ledger.Lines()));
        }

        // BUG: the same Put keeps `strike`, a thing that happens once: loading calls lightning down again.
        [Test]
        public void AStrikeOfLightningIsNotSaved()
        {
            Play("{\"op\":\"weather\",\"type\":\"rain\",\"strike\":\"any\"}");
            StringAssert.DoesNotContain("strike", string.Join("\n", _saves.Ledger.Lines()));
        }

        // BUG: the merged sky keeps its first place in the ledger, so an earlier `light` is replayed after
        // the `cycle` that was said later, and ApplyLight stops the clock.
        [UnityTest]
        public IEnumerator ARunningDayIsStillRunningAfterLoading()
        {
            yield return GroundMade();
            Play("{\"op\":\"light\",\"intensity\":0.6}");
            Play("{\"op\":\"sky\",\"cycle\":120}");
            Assert.AreEqual(120f, _world.Sky.DayLength, 0.1f, "precondition");
            yield return SaveAndLoad();
            Assert.AreEqual(120f, _world.Sky.DayLength, 0.1f, "the clock stopped");
        }

        // BUG: Joints only drops a link whose `to` was a loose thing. A post of scenery removed by a rule
        // (or broken) leaves the rope holding on to the air where it stood.
        [UnityTest]
        public IEnumerator ARopeLetsGoWhenARuleRemovesItsPost()
        {
            yield return GroundMade();
            Play("{\"op\":\"spawn\",\"id\":\"post\",\"asset\":\"cube\",\"at\":[0,0,6],\"scale\":[0.3,5,0.3]}");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"sphere\",\"at\":[1,3,6],\"scale\":0.4,\"physics\":true}");
            Play("{\"op\":\"joint\",\"id\":\"r\",\"kind\":\"rope\",\"a\":\"ball\",\"to\":\"post\"}");
            yield return Seconds(0.5f);
            Assert.AreEqual(1, _world.Joints.Count, "precondition: hung");
            Play("{\"op\":\"when\",\"event\":\"start\",\"do\":[{\"act\":\"remove\",\"target\":\"post\"}]}");
            yield return Seconds(2f);
            Assert.IsNull(_world.Objects.Get("post"), "precondition: the post is gone");
            Assert.AreEqual(0, _world.Joints.Count, "the rope still hangs from nothing");
        }

        // BUG: a picture on still scenery is drawn by a PictureHang that follows group.Items. A joint takes
        // those items and makes props of them, which get no picture: welding a painting blanks it.
        [UnityTest]
        public IEnumerator APaintedWallKeepsItsPictureWhenJoined()
        {
            Assume.That(Pictures.Supported, "no graphics device");
            var server = Pictures.Server;
            Pictures.Server = null;
            yield return GroundMade();
            Play("{\"op\":\"spawn\",\"id\":\"art\",\"asset\":\"cube\",\"at\":[0,2,4],\"scale\":[1,1,0.1],\"image_url\":\"http://s/v1/gen/abc\"}");
            yield return Seconds(1f);
            Play("{\"op\":\"joint\",\"id\":\"w\",\"kind\":\"weld\",\"a\":\"art\"}");
            yield return Seconds(0.5f);
            int shown = 0;
            foreach (MeshRenderer r in _root.GetComponentsInChildren<MeshRenderer>())
                if (r.enabled && r.gameObject.name == "Picture") shown++;
            Pictures.Server = server;
            Assert.AreEqual(1, shown, "the painting is blank");
        }

        // BUG (VR comfort): nothing keeps `sculpt` away from the user. Ground raised where they stand moves
        // up in one frame, and Vehicle's walk puts the rig on top of it at once (a jump of metres).
        [UnityTest]
        public IEnumerator TheGroundUnderTheUserDoesNotJumpUpInOneFrame()
        {
            yield return GroundMade();
            float before = _world.SurfaceHeight(0f, 0f);
            Play("{\"op\":\"sculpt\",\"mode\":\"raise\",\"at\":[0,0,0],\"radius\":6,\"depth\":6}");
            yield return null;
            yield return null;
            Assert.Less(_world.SurfaceHeight(0f, 0f) - before, 0.5f);
        }
    }
}
