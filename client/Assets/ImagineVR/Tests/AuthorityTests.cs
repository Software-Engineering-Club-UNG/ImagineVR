using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The one world there is, on the Mac: when it goes on, and what it tells of itself (#280).</summary>
    public sealed class AuthorityTests
    {
        OwnWorld _mac;
        GameObject _camera;

        [SetUp]
        public void SetUp() { _mac = new OwnWorld(); }

        [TearDown]
        public void TearDown()
        {
            _mac.Dispose();
            if (_camera != null) Object.DestroyImmediate(_camera);
        }

        IEnumerator Until(System.Func<bool> so, string what, float most = 20f)
        {
            var watch = Stopwatch.StartNew();
            while (!so())
            {
                if (watch.Elapsed.TotalSeconds > most) Assert.Fail("never: " + what);
                yield return null;
            }
        }

        IEnumerator Build(params string[] lines)
        {
            foreach (string line in lines)
            {
                yield return Until(() => _mac.Authority.Stands, "the ground");
                _mac.Play(line);
            }
            yield return Until(() => _mac.Authority.Stands && !_mac.World.Terrain.Settling, "the ground");
        }

        [UnityTest]
        public IEnumerator ABlockedClearLeavesTheLockedWorldAndDropsTheRestOfThatAnswer()
        {
            yield return Build("{'op':'terrain','type':'flat'}", "{'op':'spawn','id':'old_tree','asset':'pine_tree','at':[0,0,8],'locked':true}");
            _mac.Authority.Ends();
            Assert.IsTrue(_mac.World.Locks.Held().Contains("old_tree"));
            yield return Build("{'op':'clear'}", "{'op':'spawn','id':'new_tree','asset':'pine_tree','at':[0,0,15]}");
            Assert.IsNotNull(_mac.World.Objects.Get("old_tree"));
            Assert.IsNull(_mac.World.Objects.Get("new_tree"), "the answer after the clear was written for the world it would have made");
            _mac.Authority.Ends();
            yield return Build("{'op':'spawn','id':'next_tree','asset':'pine_tree','at':[0,0,15]}");
            Assert.IsNotNull(_mac.World.Objects.Get("next_tree"), "a later wish can still build in this world");
        }

        [UnityTest]
        public IEnumerator ItTakes90StepsASecondWhateverTheFramesAreAndNoneWithoutLeave()
        {
            yield return Build("{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'ball','asset':'ball','at':[0,9,4],'physics':true}");
            Prop ball = _mac.Only("ball");
            Vector3 began = ball.Body.position;
            for (int i = 0; i < 60; i++) yield return null;
            Assert.AreEqual(0, _mac.Authority.Tick, "it went on without leave");
            Assert.AreEqual(began, ball.Body.position);

            // frames as they come, slow ones, and slower than the clock would let through; with something to draw it, and without
            foreach ((int sleep, bool drawn) in new[] { (0, false), (0, true), (30, true), (120, false) })
            {
                if (drawn) (_camera = _camera != null ? _camera : new GameObject("Camera", typeof(Camera))).SetActive(true);
                else if (_camera != null) _camera.SetActive(false);
                _mac.HasLease = true;
                yield return null;
                yield return null;
                long tick = _mac.Authority.Tick;
                var watch = Stopwatch.StartNew();
                while (watch.Elapsed.TotalSeconds < 1.5) { if (sleep > 0) Thread.Sleep(sleep); yield return null; }
                double rate = (_mac.Authority.Tick - tick) / watch.Elapsed.TotalSeconds;
                Assert.AreEqual(90.0, rate, 9.0, "with " + sleep + " ms more to a frame, " + (drawn ? "drawn" : "not drawn"));

                // the world stands, however long, and nothing of it is made up for
                _mac.HasLease = false;
                yield return null;
                tick = _mac.Authority.Tick;
                Thread.Sleep(400);
                for (int i = 0; i < 5; i++) yield return null;
                Assert.AreEqual(tick, _mac.Authority.Tick, "it went on without leave");
                Thread.Sleep(400);
                _mac.HasLease = true;
                yield return null;
                Assert.LessOrEqual(_mac.Authority.Tick - tick, 2, "what it had stood for was made up");
                _mac.HasLease = false;
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator WhoStandsOnTheirFeetIsLeftWhereTheyAre()
        {
            yield return Build("{'op':'terrain','type':'flat','t':0.1}");
            int before = _mac.Commits.Count;
            _mac.HasLease = true;
            yield return Until(() => _mac.Authority.Tick > 120, "a second and a half");
            _mac.HasLease = false;
            Assert.IsEmpty(_mac.Changes("ride"), "they have got off nothing");
            Assert.IsEmpty(_mac.Changes("player", before), "and nobody puts them anywhere, so what they say is still about the place where they said it");
        }

        [UnityTest]
        public IEnumerator SlowMotionIsTheWorldsAndStandsWithIt()
        {
            yield return Build("{'op':'terrain','type':'flat','t':0.1}");
            _mac.HasLease = true;
            yield return null;
            _mac.World.Play.SlowMotion(0.3f, 1f);
            yield return null;
            yield return null;
            Assert.AreEqual(0.3f, Time.timeScale, 1e-4f);
            _mac.HasLease = false;
            yield return null;
            Assert.AreEqual(0f, Time.timeScale);
            for (int i = 0; i < 200; i++) { Thread.Sleep(8); yield return null; }
            Assert.AreEqual(0.3f, _mac.World.Play.Rate, 1e-4f, "it ran out while the world stood");
            _mac.HasLease = true;
            yield return Until(() => _mac.World.Play.Rate == 1f, "it is over", 5f);
            yield return null;
            Assert.AreEqual(1f, Time.timeScale);
            _mac.HasLease = false;
            yield return null;
            Assert.AreEqual(0f, Time.timeScale);
            Object.DestroyImmediate(_mac.Authority);
            Assert.AreEqual(1f, Time.timeScale, "the engine is not left as it was");
        }

        [UnityTest]
        public IEnumerator AStatementIsACommitWithTheThingsThatItMadeAsTheyAre()
        {
            yield return Build("{'op':'sky','preset':'morning'}", "{'op':'terrain','type':'flat','t':0.1}");
            int before = _mac.Commits.Count;
            WorldWishQueue.Applied done = _mac.Play("{'op':'spawn','asset':'ball','at':[2,1,4],'physics':true,'repeat':3,'step':[1,0,0],'tint':'#FF0000'}");
            Assert.IsTrue(done.Landed);
            Assert.AreEqual((1L, (long)_mac.Commits.Count), (done.Generation, done.Revision), "it speaks of what it changed");
            List<Dictionary<string, object>> changes = _mac.Changes(null, before);
            Assert.AreEqual("put", changes[0].Text("c"));
            CollectionAssert.AreEqual(new object[] { OwnWorld.Wish, 3.0 }, (List<object>)changes[0]["by"]);
            string id = changes[0].Under("s").Text("_id");
            Assert.IsNotNull(id, "the name that the world gave it");
            List<Dictionary<string, object>> made = changes.Where(each => each.Text("c") == "made").SelectMany(each => each.Each("list")).ToList();
            CollectionAssert.AreEquivalent(_mac.World.Props.All.Select(p => (double)p.Number), made.Select(each => each.Number("i").Value));
            foreach (Dictionary<string, object> each in made) Hosted.Has(each, "as", "prop", "of", id, "asset", _mac.World.Props.All[0].Def.Id, "tint", "#FF0000");
            before = _mac.Commits.Count;
            _mac.Play("{'op':'spawn','id':'tough','asset':'crate','at':[-2,0,4],'physics':true,'health':4}");
            CollectionAssert.AreEqual(new object[] { 4.0, 4.0 }, (List<object>)_mac.Changes("made", before).Single().Each("list").Single()["hp"]);

            // a line that is said changes nothing, and one that finds nothing does not land
            before = _mac.Commits.Count;
            Assert.IsFalse(_mac.Play("{'op':'say','text':'There.'}").Landed);
            Assert.AreEqual(before, _mac.Commits.Count);
            Assert.IsFalse(_mac.Play("{'op':'remove','id':'nothing'}").Landed);

            _mac.Play("{'op':'ready','needs':['thing:lamp']}");
            Assert.IsFalse(_mac.Play("{'op':'spawn','id':'chair','asset':'chair','at':[5,0,5]}").Usable);
            Assert.IsTrue(_mac.Play("{'op':'spawn','id':'lamp','asset':'street_lamp','at':[6,0,5]}").Usable);
            Assert.IsNotNull(_mac.Changes("scenery").Single(each => each.Text("of") == "lamp"));
            before = _mac.Commits.Count;
            Placement lamp = _mac.World.Objects.Get("lamp").Items[0];
            _mac.Play("{'op':'remove','id':'lamp'}");
            CollectionAssert.Contains(_mac.Changes("gone", before).SelectMany(each => (List<object>)each["list"]), (double)lamp.Number);
        }

        [UnityTest]
        public IEnumerator WhereSomethingComesToRestIsACommitAndTheWayThereIsNot()
        {
            yield return Build("{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'box','asset':'crate','at':[0,3,6],'physics':true}");
            Prop box = _mac.Only("box");
            _mac.HasLease = true;
            yield return Until(() => _mac.Changes("set").Any(each => each.ContainsKey("at")), "it is told where it lies");
            _mac.HasLease = false;
            yield return null;
            Dictionary<string, object> set = _mac.Changes("set").Single(each => each.ContainsKey("at"));
            List<object> at = (List<object>)set["at"];
            Assert.AreEqual((double)box.Number, set["i"]);
            Assert.Less((new Vector3((float)(double)at[0], (float)(double)at[1], (float)(double)at[2]) - box.Body.position).magnitude, 0.005f);
            var moves = new HostedMotion();
            float last = float.MaxValue;
            int falls = 0;
            long tick = -1;
            foreach (byte[] data in _mac.Motions)
            {
                Wire.Motion(data, data.Length, moves);
                Assert.Greater(moves.Tick, tick);
                tick = moves.Tick;
                for (int i = 0; i < moves.Count; i++)
                    if (moves.Things[i].I == box.Number && moves.Things[i].At.y < last) { last = moves.Things[i].At.y; falls++; }
            }
            Assert.Greater(falls, 10, "the way down is seen");
        }

        [UnityTest]
        public IEnumerator ABallThroughTheGoalCountsOnceWithSomebodyLookingAndWithout([Values(false, true)] bool drawn)
        {
            if (drawn) _camera = new GameObject("Camera", typeof(Camera));
            yield return Build(OwnWorld.Goal);
            int before = _mac.Commits.Count;
            _mac.HasLease = true;
            yield return null;
            _mac.Kick("ball", new Vector3(0f, 1f, -9f));
            yield return Until(() => _mac.Changes("game", before).Any(each => each.Under("vars") != null), "the goal");
            // it stands between the goal and the door, as when a connection is lost
            _mac.HasLease = false;
            Thread.Sleep(1200);
            for (int i = 0; i < 10; i++) yield return null;
            Assert.AreEqual(0, _mac.Changes("door", before).Count, "the second went by while the world stood");
            _mac.HasLease = true;
            yield return Until(() => _mac.Changes("door", before).Count > 0, "the door");
            Assert.AreEqual(1.0, _mac.Changes("game", before).Single(each => each.Under("vars") != null).Under("vars")["score"]);
            Hosted.Has(_mac.Changes("door", before).Single(), "id", "way", "open", true);
            Hosted.Has(_mac.Events("banner", before).Single(), "text", "Goal!");
            Dictionary<string, object> cup = _mac.Changes("put", before).Single();
            Assert.IsNull(cup["by"], "a rule did it");
            Assert.AreEqual(1, _mac.Changes("made", before).SelectMany(each => each.Each("list")).Count() + _mac.Changes("scenery", before).Count);

            // once more through it: it counts again, and there is no second cup
            Prop ball = _mac.Only("ball");
            ball.Unpark();
            ball.Body.position = new Vector3(-6f, 0.3f, -4f);
            yield return Until(() => ball.Body.position.z > -5f, "it is back");
            yield return null;
            _mac.Kick("ball", new Vector3(0f, 1f, -9f));
            yield return Until(() => _mac.Changes("game", before).Count(each => each.Under("vars") != null) == 2, "the second goal");
            Assert.AreEqual(1, _mac.Changes("put", before).Count);
        }

        [UnityTest]
        public IEnumerator AWoodIsSeveralCommitsOfOneStepAndEachFitsIntoAMessage()
        {
            yield return Build("{'op':'terrain','type':'hills','t':0.1}");
            int before = _mac.Commits.Count;
            // eight of them in one step, as rules may put them there
            string Wood(int i) => "{'op':'scatter','id':'wood" + i + "','asset':'pine_tree','count':300,'radius':[10,90],'seed':" + i + "}";
            for (int i = 0; i < 7; i++)
            {
                Assert.IsTrue(Statement.TryParse(Wood(i).Replace('\'', '"'), out Statement s));
                _mac.World.Apply(s);
            }
            _mac.Play(Wood(7));
            Assert.Greater(_mac.Commits.Count, before + 1);
            Assert.AreEqual(1, _mac.Commits.Skip(before).Select(each => MiniJson.ParseObject(each).Number("tick")).Distinct().Count());
            foreach (string each in _mac.Commits)
            {
                Assert.LessOrEqual(Encoding.UTF8.GetByteCount(each), Wire.Longest - 64);
                Wire.Read(each);
            }
            var rows = _mac.Changes("scenery", before);
            int stand = Enumerable.Range(0, 8).Sum(i => _mac.World.Objects.Get("wood" + i).Items.Count);
            Assert.Greater(stand, 1000);
            Assert.AreEqual(stand, rows.Sum(each => ((List<object>)each["list"]).Count));
            Placement last = _mac.World.Objects.Get("wood7").Items.Last();
            var run = rows.Last();
            Assert.AreEqual((double)last.Number, run.Number("first") + ((List<object>)run["list"]).Count - 1);

            byte[] all = _mac.Authority.Snapshot();
            string[] lines = Encoding.UTF8.GetString(all).Split(new[] { '\n' }, System.StringSplitOptions.RemoveEmptyEntries);
            Dictionary<string, object> head = MiniJson.ParseObject(lines[0]);
            Hosted.Has(head, "op", "snapshot", "v", 1.0, "g", 1.0, "rev", (double)_mac.Commits.Count, "lines", (double)(lines.Length - 1));
            HeadsetSelf self = HeadsetSelf.Here(null);
            Assert.Greater(self.Catalog.Length, 0);
            Hosted.Has(head, "catalog", self.Catalog, "language", (double)self.Language);       // as the headset says them, for a save to come back by
            Assert.AreEqual(stand, lines.Select(MiniJson.ParseObject).Where(each => each.Text("k") == "scenery").Sum(each => ((List<object>)each["list"]).Count));
        }

        [UnityTest]
        public IEnumerator AClockThatRunsIsToldOnceAndAgainOnlyWhenItIsNotWhereItWouldBe()
        {
            yield return Build("{'op':'terrain','type':'flat','t':0.1}", "{'op':'var','name':'left','value':60,'rate':-1,'as':'time','label':'Left'}");
            _mac.HasLease = true;
            yield return Until(() => _mac.Authority.Tick > 90, "a second");
            Assert.AreEqual(1, _mac.Changes("game").Count(each => each.Under("vars") != null), "a clock was told although it only ran");
            _mac.World.Play.Set("left", 90.0);
            yield return Until(() => _mac.Changes("game").Count(each => each.Under("vars") != null) == 2, "it was set");
        }
    }
}
