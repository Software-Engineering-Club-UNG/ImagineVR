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
    /// <summary>The same ground comes back under everything, and each of several things alike comes back as it was left.</summary>
    public class SavesPlaceTests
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
            _folder = Path.Combine(Application.temporaryCachePath, "place-test-" + System.Guid.NewGuid().ToString("N"));
            Start();
        }

        void Start()
        {
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
        }

        void Stop()
        {
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Stop();
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerator Made()
        {
            for (int i = 0; i < 3000 && _world.Terrain.Busy; i++) yield return null;
            Assert.IsFalse(_world.Terrain.Busy);
            yield return Seconds(0.3f);
        }

        /// <summary>The app started again, and the save loaded in it.</summary>
        IEnumerator Restart(string name)
        {
            _saves.Flush();
            Stop();
            yield return null;
            Start();
            yield return Load(name);
        }

        IEnumerator Load(string name)
        {
            Assert.IsTrue(_saves.Load(name));
            for (int i = 0; i < 4000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            yield return Made();
        }

        /// <summary>Copies of a file as it would be if an older version had written it.</summary>
        void Rewrite(string name, System.Func<string, string> change)
        {
            string path = Path.Combine(_folder, "w-" + name + ".ndjson"), was = Saved(name), now = change(was);
            Assert.AreNotEqual(was, now);
            File.WriteAllText(path, now);
        }

        // ------------------------------------------------------------------ #62: the ground

        static readonly Vector2[] Spots = { new Vector2(0f, 0f), new Vector2(17f, -9f), new Vector2(-31f, 22f), new Vector2(48f, 41f), new Vector2(-70f, -66f), new Vector2(5f, 96f) };

        float[] Heights()
        {
            var heights = new float[Spots.Length + 1];
            for (int i = 0; i < Spots.Length; i++) heights[i] = _world.Terrain.HeightAt(Spots[i].x, Spots[i].y);
            heights[Spots.Length] = float.IsNaN(_world.Terrain.WaterY) ? -999f : _world.Terrain.WaterY;
            return heights;
        }

        static void Same(float[] expected, float[] actual, string what)
        {
            for (int i = 0; i < expected.Length; i++) Assert.AreEqual(expected[i], actual[i], 0.01f, what + ", spot " + i);
        }

        [UnityTest]
        public IEnumerator HillsWithNoSeedAreTheSameHillsEveryTimeTheyAreLoaded()
        {
            Play("{\"op\":\"terrain\",\"type\":\"island\",\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"terrain\",\"material\":\"snow\",\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"spawn\",\"id\":\"mark\",\"asset\":\"cube\",\"at\":[6,0,9],\"solid\":true}");
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"crate\",\"at\":[-6,0,9],\"physics\":true}");
            _world.Terrain.Sculpt(GroundEdit.Raise, 14f, 14f, 4f, 2f);
            yield return Seconds(1.5f);
            float[] left = Heights();
            float mound = _world.Terrain.HeightAt(14f, 14f);
            Vector3 ball = _world.Props.All.First(p => p != null && p.GroupId == "ball").transform.position;
            Assert.IsTrue(_saves.Save("hills"));
            for (int time = 0; time < 2; time++)
            {
                yield return Restart("hills");
                yield return Seconds(1f);
                Same(left, Heights(), "load " + time);
                Assert.AreEqual(mound, _world.Terrain.HeightAt(14f, 14f), 0.05f, "the mound");
                Assert.Less(Vector3.Distance(ball, _world.Props.All.First(p => p != null && p.GroupId == "ball").transform.position), 0.15f, "what stood on it");
            }
        }

        string Saved(string name) { _saves.Flush(); return File.ReadAllText(Path.Combine(_folder, "w-" + name + ".ndjson")); }

        [UnityTest]
        public IEnumerator ASeedThatWasSaidIsKeptAsItWasSaid()
        {
            Play("{\"op\":\"terrain\",\"type\":\"hills\",\"seed\":4711,\"height\":0.7,\"features\":[\"river\"],\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"terrain\",\"material\":\"snow\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"hills\",\"tint\":\"#AABBCC\",\"t\":0.2}");      // the same hills, said again
            yield return Made();
            float[] left = Heights();
            Assert.IsTrue(_saves.Save("hills"));
            StringAssert.Contains("\"seed\":4711", Saved("hills"));
            yield return Restart("hills");
            Same(left, Heights(), "the hills");
            Assert.AreEqual("snow", _world.Terrain.MaterialId);
        }

        [UnityTest]
        public IEnumerator AnOldSaveWithNoSeedKeepsTheHillsItIsFirstGiven()
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, "w-old.ndjson"), "{\"imagine_save\":1,\"name\":\"old\",\"count\":2}\n" +
                "{\"op\":\"sky\",\"preset\":\"clear_noon\"}\n{\"op\":\"terrain\",\"type\":\"hills\",\"material\":\"grass\"}\n");
            yield return Load("old");
            float[] first = Heights();
            Assert.IsTrue(_saves.Save("old"));
            yield return Restart("old");
            Same(first, Heights(), "loaded again");
        }

        [UnityTest]
        public IEnumerator TheGroundLoadedDoesNotDependOnTheGroundThereWas()
        {
            Play("{\"op\":\"terrain\",\"type\":\"hills\",\"t\":0.2}");
            yield return Made();
            float[] left = Heights();
            Assert.IsTrue(_saves.Save("hills"));
            Play("{\"op\":\"terrain\",\"type\":\"mountains\",\"size\":\"vast\",\"height\":1,\"features\":[\"river\"],\"t\":0.2}");
            yield return Made();
            yield return Load("hills");
            Same(left, Heights(), "after somewhere else");
            Assert.AreEqual(120f, World.Radius, 0.01f);

            // and from a save made before the size was written down when nobody had said it
            Rewrite("hills", text => text.Replace("\"size\":\"normal\",", ""));
            Play("{\"op\":\"terrain\",\"type\":\"mountains\",\"size\":\"vast\",\"height\":1,\"t\":0.2}");
            yield return Made();
            yield return Load("hills");
            Same(left, Heights(), "the older save");
            Assert.AreEqual(120f, World.Radius, 0.01f);
        }

        [Test]
        public void RegionsAreKeptWhereTheyWereSaidWhateverIsSaidOfTheGroundAfter()
        {
            var ledger = new Ledger();
            void Say(string line) { Assert.IsTrue(Statement.TryParse(line, out Statement s), line); ledger.Record(s); }
            Say("{\"op\":\"terrain\",\"type\":\"hills\",\"regions\":[{\"at\":[0,0,5],\"radius\":4}],\"frame\":[10,20,90]}");
            Say("{\"op\":\"terrain\",\"type\":\"hills\",\"material\":\"snow\"}");
            string line = ledger.Lines().Single();
            StringAssert.Contains("\"regions\"", line);
            StringAssert.Contains("\"frame\":[10,20,90]", line);
            Say("{\"op\":\"terrain\",\"type\":\"hills\",\"regions\":[{\"at\":[0,0,9],\"radius\":4}]}");
            line = ledger.Lines().Single();
            StringAssert.Contains("[0,0,9]", line);
            StringAssert.DoesNotContain("frame", line);
        }

        [UnityTest]
        public IEnumerator WhatWasScatteredByTheWaterIsInTheSamePlacesWhenLoaded()
        {
            Play("{\"op\":\"terrain\",\"type\":\"hills\",\"features\":[\"river\",\"pond\"],\"seed\":4711,\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"scatter\",\"id\":\"trees\",\"asset\":\"pine_tree\",\"count\":80,\"radius\":60}");
            yield return Seconds(0.2f);
            float water = _world.Terrain.WaterY;
            Assert.IsFalse(float.IsNaN(water));
            Vector3[] left = _world.Objects.Get("trees").Items.Select(p => p.Position).ToArray();
            Assert.Greater(left.Length, 20);
            foreach (Vector3 at in left) Assert.Greater(_world.Terrain.HeightAt(at.x, at.z), water, "none of them in the water");
            Assert.IsTrue(_saves.Save("valley"));
            _saves.Flush();
            Stop();
            yield return null;
            Start();
            // the ground is still spreading out from the user when they are planted again
            Assert.IsTrue(_saves.Load("valley"));
            for (int i = 0; i < 4000 && (_world.Terrain.Generating || !_world.Terrain.HasGround); i++) yield return null;
            Assert.IsTrue(_world.Terrain.Busy);
            float spreading = _world.Terrain.WaterY;
            for (int i = 0; i < 4000 && _saves.Loading; i++) yield return null;
            Vector3[] back = _world.Objects.Get("trees").Items.Select(p => p.Position).ToArray();
            Assert.AreEqual(left.Length, back.Length);
            for (int i = 0; i < left.Length; i++) Assert.Less(Vector3.Distance(left[i], back[i]), 0.01f, "tree " + i);
            Assert.AreEqual(water, spreading, 0.01f, "there is water as soon as there are heights");
        }

        // ------------------------------------------------------------------ #63: which of them was hurt

        static List<Hittable> Bodies(string id) => Hittable.All.Where(h => h != null && h.Group == id).OrderBy(h => h.transform.position.y).ThenBy(h => h.transform.position.x).ToList();
        static float[] Hp(string id) => Bodies(id).Select(h => h.GetComponent<Health>().Hp).ToArray();

        void Hit(Hittable h, float amount)
        {
            Rules.Subject s = Rules.Of(h);
            s.Amount = amount;
            Assert.IsTrue(Health.Strike(_world, s));
        }

        [UnityTest]
        public IEnumerator OnlyTheBlockOfAStackThatWasHitComesBackHurt()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"spawn\",\"id\":\"tower\",\"asset\":\"cube\",\"at\":[0,0,8],\"solid\":true,\"health\":5,\"repeat\":3,\"step\":[0,2,0]}");
            yield return Seconds(0.3f);
            CollectionAssert.AreEqual(new[] { 5f, 5f, 5f }, Hp("tower"));
            Hit(Bodies("tower")[2], 3f);
            Hit(Bodies("tower")[1], 1f);
            Assert.IsTrue(_saves.Save("tower"));
            yield return Restart("tower");
            CollectionAssert.AreEqual(new[] { 5f, 4f, 2f }, Hp("tower"));
        }

        [UnityTest]
        public IEnumerator WhatWasBeatenIsNotBeatenAgain()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"var\",\"name\":\"beaten\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"count\",\"event\":\"die\",\"target\":\"tower\",\"do\":[{\"act\":\"add\",\"var\":\"beaten\"}]}");
            Play("{\"op\":\"when\",\"id\":\"crumble\",\"event\":\"die\",\"target\":\"wall\",\"do\":[{\"act\":\"add\",\"var\":\"beaten\"},{\"act\":\"remove\"}]}");
            Play("{\"op\":\"spawn\",\"id\":\"tower\",\"asset\":\"cube\",\"at\":[0,0,8],\"solid\":true,\"health\":5,\"repeat\":2,\"step\":[0,2,0]}");
            Play("{\"op\":\"spawn\",\"id\":\"wall\",\"asset\":\"cube\",\"at\":[6,0,8],\"solid\":true,\"health\":5,\"repeat\":3,\"step\":[0,1,0]}");
            yield return Seconds(0.3f);
            Hit(Bodies("tower")[1], 5f);        // it stays standing: no rule takes it away
            Hit(Bodies("wall")[1], 5f);         // the middle one goes
            yield return Seconds(0.3f);
            Assert.AreEqual(2.0, _world.Play.Number("beaten"));
            float[] left = Bodies("wall").Select(h => h.transform.position.y).ToArray();
            Assert.AreEqual(2, left.Length);

            Assert.IsTrue(_saves.Save("tower"));
            yield return Restart("tower");
            Assert.AreEqual(2.0, _world.Play.Number("beaten"), "nothing died of being put back");
            float[] back = Bodies("wall").Select(h => h.transform.position.y).ToArray();
            Assert.AreEqual(2, back.Length);
            for (int i = 0; i < 2; i++) Assert.AreEqual(left[i], back[i], 0.02f);
            CollectionAssert.AreEqual(new[] { 5f, 0f }, Hp("tower"));
            Rules.Subject again = Rules.Of(Bodies("tower")[1]);
            again.Amount = 5f;
            Health.Strike(_world, again);
            yield return Seconds(0.2f);
            Assert.AreEqual(2.0, _world.Play.Number("beaten"), "what was beaten already cannot be beaten for another point");
        }

        [UnityTest]
        public IEnumerator TargetsOnATrackKeepTheirOwnHurtsAndTheOnesShotDownStayDown()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"spawn\",\"id\":\"duck\",\"asset\":\"cube\",\"at\":[-8,1,8],\"path\":[[-8,1,8],[8,1,8]],\"speed\":2,\"loop\":true,\"health\":5,\"repeat\":3,\"step\":[0,0,3]}");
            yield return Seconds(1.2f);
            List<Hittable> ducks = Hittable.All.Where(h => h != null && h.Group == "duck").OrderBy(h => h.transform.position.z).ToList();
            Assert.AreEqual(3, ducks.Count);
            Hit(ducks[2], 3f);
            ducks[0].Remove();
            yield return null;
            Assert.IsTrue(_saves.Save("fair"));
            yield return Restart("fair");
            ducks = Hittable.All.Where(h => h != null && h.Group == "duck").OrderBy(h => h.transform.position.z).ToList();
            Assert.AreEqual(2, ducks.Count, "the one shot down");
            Assert.AreEqual(11f, ducks[0].transform.position.z, 0.1f);
            Assert.AreEqual(14f, ducks[1].transform.position.z, 0.1f);
            Assert.AreEqual(5f, ducks[0].GetComponent<Health>().Hp);
            Assert.AreEqual(2f, ducks[1].GetComponent<Health>().Hp);
        }

        [UnityTest]
        public IEnumerator SmallThingsSideBySideKeepTheirOwnHurtsOnDugGround()
        {
            Play("{\"op\":\"terrain\",\"type\":\"rolling\",\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"spawn\",\"id\":\"row\",\"asset\":\"cube\",\"at\":[0,0,8],\"scale\":0.1,\"solid\":true,\"health\":5,\"repeat\":4,\"step\":[0.12,0,0]}");
            _world.Terrain.Sculpt(GroundEdit.Raise, 0f, 14f, 5f, 2f);
            yield return Seconds(1.5f);
            Hittable[] row = Bodies("row").OrderBy(h => h.transform.position.x).ToArray();
            Hit(row[1], 1f);
            Hit(row[2], 2f);
            Assert.IsTrue(_saves.Save("row"));
            yield return Restart("row");
            CollectionAssert.AreEqual(new[] { 5f, 4f, 3f, 5f }, Bodies("row").OrderBy(h => h.transform.position.x).Select(h => h.GetComponent<Health>().Hp).ToArray());
        }

        [UnityTest]
        public IEnumerator AnOlderSavesHurtIsOneThingsAndNotTheWholeStacks()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"spawn\",\"id\":\"tower\",\"asset\":\"cube\",\"at\":[0,0,8],\"solid\":true,\"health\":5,\"repeat\":3,\"step\":[0,2,0]}");
            Play("{\"op\":\"spawn\",\"id\":\"post\",\"asset\":\"cube\",\"at\":[5,0,8],\"solid\":true,\"health\":5}");
            yield return Seconds(0.2f);
            Assert.IsTrue(_saves.Save("tower"));
            _saves.Flush();
            // as it was written before the height was: x, z, what is left, whose
            File.AppendAllText(Path.Combine(_folder, "w-tower.ndjson"), "{\"list\":[[0,8,2,\"tower\"],[5,8,1,\"post\"]],\"op\":\"state\",\"k\":\"hurt\"}\n");
            yield return Restart("tower");
            Assert.AreEqual(1, Hp("tower").Count(hp => hp == 2f), "one of them");
            Assert.AreEqual(2, Hp("tower").Count(hp => hp == 5f));
            CollectionAssert.AreEqual(new[] { 1f }, Hp("post"));
        }

        [UnityTest]
        public IEnumerator ALooseThingThatWasBeatenIsNotBeatenAgain()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"var\",\"name\":\"beaten\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"count\",\"event\":\"die\",\"target\":\"box\",\"do\":[{\"act\":\"add\",\"var\":\"beaten\"}]}");
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"crate\",\"at\":[0,0,5],\"physics\":true,\"health\":3}");
            yield return Seconds(1f);
            void Strike()
            {
                Rules.Subject s = Rules.Of(_world.Props.All.First(p => p != null && p.GroupId == "box"));
                s.Amount = 5f;
                Health.Strike(_world, s);
            }
            Strike();
            yield return Seconds(0.2f);
            Assert.AreEqual(1.0, _world.Play.Number("beaten"));
            Assert.IsTrue(_saves.Save("box"));
            yield return Restart("box");
            Strike();
            yield return Seconds(0.2f);
            Assert.AreEqual(1.0, _world.Play.Number("beaten"));
        }

        [UnityTest]
        public IEnumerator OfAThinStackTheOneTakenIsTheOneMissing()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.2}");
            yield return Made();
            Play("{\"op\":\"spawn\",\"id\":\"books\",\"asset\":\"cube\",\"at\":[0,0,8],\"scale\":[0.3,0.04,0.2],\"solid\":true,\"health\":5,\"repeat\":5,\"step\":[0,0.04,0]}");
            yield return Seconds(0.2f);
            _world.Objects.Take(_world.Objects.Get("books"), 1);
            _world.Objects.Take(_world.Objects.Get("books"), 2);
            float[] left = _world.Objects.Get("books").Items.Select(p => p.Position.y).OrderBy(y => y).ToArray();
            Assert.AreEqual(3, left.Length);
            Assert.IsTrue(_saves.Save("books"));
            yield return Restart("books");
            float[] back = _world.Objects.Get("books").Items.Select(p => p.Position.y).OrderBy(y => y).ToArray();
            Assert.AreEqual(3, back.Length);
            for (int i = 0; i < 3; i++) Assert.AreEqual(left[i], back[i], 0.002f);
        }
    }
}
