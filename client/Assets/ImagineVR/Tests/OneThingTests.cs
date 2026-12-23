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
    /// <summary>One id is one thing, or one asked-for group of copies, whether it is scenery, loose, alive or given to hold.</summary>
    public sealed class OneThingTests
    {
        const float Frame = 1f / 72f;
        GameObject _head, _root;
        World _world;
        Saves _saves;
        string _folder;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _folder = Path.Combine(Application.temporaryCachePath, "one-test-" + System.Guid.NewGuid().ToString("N"));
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
            Library.ForgetMade();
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
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");
            while (_world.Terrain.Generating) yield return null;
            yield return Seconds(0.5f);
        }

        IEnumerator SaveClearLoad()
        {
            Assert.IsTrue(_saves.Save("kept"));
            _saves.Flush();
            _world.ResetEverything(0.2f);
            yield return null;
            yield return Load("kept");
        }

        IEnumerator Load(string name)
        {
            Assert.IsTrue(_saves.Load(name));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            yield return null;
        }

        /// <summary>What there is of an id now: scenery still standing (not fading away), loose things, creatures.</summary>
        void Is(string id, int still, int loose, int alive, string when)
        {
            Group g = _world.Objects.Get(id);
            Assert.AreEqual(still, g != null ? g.Items.Count : 0, when + ": scenery");
            Assert.AreEqual(loose, _world.Props.All.Count(p => p != null && p.GroupId == id), when + ": loose");
            Assert.AreEqual(alive, Creature.All.Count(c => c != null && c.GroupId == id), when + ": alive");
            Assert.LessOrEqual(_world.Objects.Groups.Count(o => o.Id == id), 1, when + ": groups");
            Assert.AreEqual(still, Hittable.All.Count(h => h != null && h.Group == id), when + ": bodies of scenery");
            if (_world.Objects.Get(id + ".base") == null) Assert.AreEqual(still + loose + alive, (int)_world.Play.World("count", new List<string> { id }), when + ": counted");
        }

        /// <summary>How many solid things are within reach of a point, but for the ground.</summary>
        static int Solid(Vector3 at)
        {
            Physics.SyncTransforms();
            return Physics.OverlapSphere(at + Vector3.up * 0.4f, 0.3f, ~0, QueryTriggerInteraction.Ignore).Count(c => !(c is MeshCollider));
        }

        const string Still = "{\"op\":\"spawn\",\"id\":\"one\",\"asset\":\"cube\",\"at\":[-3,0,6],\"solid\":true}";
        const string Loose = "{\"op\":\"spawn\",\"id\":\"one\",\"asset\":\"cube\",\"at\":[3,0,6],\"physics\":true}";

        [UnityTest]
        public IEnumerator AnIdIsOneThingHoweverItIsMade()
        {
            yield return Ground();
            Vector3 left = new Vector3(-3f, 0f, 6f), right = new Vector3(3f, 0f, 6f);
            Play(Still);
            yield return Seconds(1f);
            Is("one", 1, 0, 0, "still");
            Play(Loose);
            yield return Seconds(1f);
            Is("one", 0, 1, 0, "made loose");
            Assert.AreEqual(0, Solid(left), "where it stood is empty");
            Play(Still);
            yield return Seconds(1f);
            Is("one", 1, 0, 0, "made still again");
            Assert.AreEqual(0, Solid(right), "where it lay is empty");
            // a run of copies is one asked-for group, and is replaced whole
            Play("{\"op\":\"spawn\",\"id\":\"one\",\"asset\":\"cube\",\"at\":[3,0,6],\"physics\":true,\"repeat\":3,\"step\":[2,0,0]}");
            yield return Seconds(1f);
            Is("one", 0, 3, 0, "three loose");
            Play("{\"op\":\"spawn\",\"id\":\"one\",\"asset\":\"cube\",\"at\":[-3,0,6],\"solid\":true,\"repeat\":2,\"step\":[-2,0,0]}");
            yield return Seconds(1f);
            Is("one", 2, 0, 0, "two still");
            Play("{\"op\":\"give\",\"id\":\"one\",\"asset\":\"cube\"}");
            yield return Seconds(1f);
            Is("one", 0, 1, 0, "given");
            _world.Play.Reset("one", 0f);     // what it once was does not come back
            yield return Seconds(1f);
            Is("one", 0, 1, 0, "given, and reset");
            Play("{\"op\":\"spawn\",\"id\":\"one\",\"asset\":\"sheep\",\"at\":[0,0,6],\"behavior\":\"guard\"}");
            yield return Seconds(1f);
            Is("one", 0, 0, 1, "alive");
            Play(Loose);
            yield return Seconds(1f);
            Is("one", 0, 1, 0, "loose again");
        }

        [UnityTest]
        public IEnumerator AScatterIsReplacedWholeAndAPieceOfASculptureIsAThingOfItsOwn()
        {
            yield return Ground();
            const string scatter = "{\"op\":\"scatter\",\"id\":\"one\",\"asset\":\"cube\",\"count\":6,\"radius\":[6,12],\"seed\":3,\"solid\":true";
            Play(scatter + "}");
            yield return Seconds(1f);
            int still = _world.Objects.Get("one").Items.Count;
            Assert.Greater(still, 3, "precondition");
            Play(scatter + ",\"physics\":true}");
            yield return Seconds(1f);
            Is("one", 0, 6, 0, "a scatter made loose");
            Play(scatter + "}");
            yield return Seconds(1f);
            Is("one", still, 0, 0, "and still again");
            Play(Loose);
            yield return Seconds(1f);
            Is("one", 0, 1, 0, "one loose thing in place of many still ones");

            // "one.lid" is another id: replacing the thing it goes with leaves it be, loose or still
            Play("{\"op\":\"spawn\",\"id\":\"one.lid\",\"asset\":\"cube\",\"at\":[8,0,6],\"physics\":true}");
            Play("{\"op\":\"spawn\",\"id\":\"one.base\",\"asset\":\"cube\",\"at\":[8,0,9],\"solid\":true}");
            Play(Loose);
            yield return Seconds(1f);
            Is("one", 0, 1, 0, "respawned");
            Is("one.lid", 0, 1, 0, "its loose piece");
            Is("one.base", 1, 0, 0, "its still piece");
        }

        [UnityTest]
        public IEnumerator WhatIsChangedOrRemovedIsWhatIsThereNow()
        {
            yield return Ground();
            Play(Still);
            yield return Seconds(0.2f);
            Play(Loose);
            Play("{\"op\":\"modify\",\"id\":\"one\",\"tint\":\"#0000FF\",\"scale\":0.5}");
            yield return Seconds(1f);
            Prop p = _world.Props.All.Single(q => q.GroupId == "one");
            Assert.AreEqual(Color.blue, p.Tint);
            Assert.AreEqual(0.5f, p.transform.localScale.x, 0.001f);
            Play(Still);
            Play("{\"op\":\"modify\",\"id\":\"one\",\"tint\":\"#FF0000\"}");
            yield return Seconds(1f);
            Is("one", 1, 0, 0, "changed");
            Assert.AreEqual(Color.red, _world.Objects.Get("one").Tint);
            Assert.AreEqual(1f, _world.Objects.Get("one").Items[0].Scale.x, 0.001f, "the size of the loose one was not its own");
            Play("{\"op\":\"remove\",\"id\":\"one\"}");
            yield return Seconds(1.2f);
            Is("one", 0, 0, 0, "removed");
            Assert.IsNull(_world.transform.Find("Scenery/Group_one"), "nothing is left fading");
        }

        [UnityTest]
        public IEnumerator ASavedWorldHoldsOnlyTheLastOfThem()
        {
            yield return Ground();
            Play(Still);
            yield return Seconds(0.5f);
            Play(Loose);
            Play(Loose.Replace("\"one\"", "\"two\"").Replace("[3,", "[7,"));
            yield return Seconds(0.5f);
            Play(Still.Replace("\"one\"", "\"two\"").Replace("[-3,", "[-7,"));
            yield return Seconds(1f);
            yield return SaveClearLoad();
            yield return Seconds(1f);
            Is("one", 0, 1, 0, "loaded loose");
            Is("two", 1, 0, 0, "loaded still");
            Assert.AreEqual(3f, _world.Props.All.Single(p => p.GroupId == "one").transform.position.x, 0.2f);
        }

        [UnityTest]
        public IEnumerator WhatARulePutInItsPlaceIsWhatIsSaved()
        {
            yield return Ground();
            Play(Still);
            Play(Loose.Replace("\"one\"", "\"two\"").Replace("[3,", "[7,"));
            yield return Seconds(0.5f);
            // not said by the model, so not in the list of statements a save replays
            foreach (string line in new[] { Loose, Still.Replace("\"one\"", "\"two\"").Replace("[-3,", "[-7,") })
            {
                Assert.IsTrue(Statement.TryParse(line, out Statement s));
                _world.Apply(s);
            }
            yield return Seconds(1f);
            Is("one", 0, 1, 0, "precondition");
            Is("two", 1, 0, 0, "precondition");
            yield return SaveClearLoad();
            yield return Seconds(1f);
            Is("one", 0, 1, 0, "loaded loose");
            Is("two", 1, 0, 0, "loaded still");

            // the same thing, but somewhere else
            Assert.IsTrue(Statement.TryParse(Still.Replace("[-3,", "[-5,"), out Statement moved));
            _world.Apply(moved);
            yield return Seconds(0.5f);
            yield return SaveClearLoad();
            Is("one", 1, 0, 0, "loaded where the rule put it");
            Assert.AreEqual(-5f, _world.Objects.Get("one").Items[0].Position.x, 0.01f);
        }

        /// <summary>Saves written while an id could be two things hold both: only the one last said comes back.</summary>
        [UnityTest]
        public IEnumerator AnOldSaveWithBothBringsBackOne()
        {
            Directory.CreateDirectory(_folder);
            const string at = "[3,0.5,6,0,0,0,1,1,1,1,0,null,null,null,\"cube\"]";
            File.WriteAllText(Path.Combine(_folder, "w-old.ndjson"), "{\"imagine_save\":1,\"name\":\"old\",\"count\":7}\n" +
                "{\"op\":\"sky\",\"preset\":\"clear_noon\"}\n{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\"}\n" + Still + "\n" +
                Loose.Replace("\"one\"", "\"two\"") + "\n" +
                "{\"op\":\"state\",\"k\":\"thing\",\"id\":\"one\",\"p\":[" + at + "],\"c\":[]}\n" +
                "{\"op\":\"state\",\"k\":\"thing\",\"id\":\"two\",\"p\":[" + at + "],\"c\":[[0,0,8,0,1,null,null,\"guard\",\"sheep\"]]}\n");
            yield return Load("old");
            yield return Seconds(1f);
            Is("one", 1, 0, 0, "still");
            Is("two", 0, 1, 0, "loose");
        }
    }
}
