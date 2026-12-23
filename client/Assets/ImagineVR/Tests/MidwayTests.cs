using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>A place left in the middle of something, by a save and a load or by undoing a change: a user who has fallen and is not up yet, and what rules have put off to later.</summary>
    public class MidwayTests : PlayedWorld
    {
        Saves _saves;
        string _folder;

        [SetUp]
        public void SetUp()
        {
            Bare();
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;
            _folder = Path.Combine(Application.temporaryCachePath, "midway-test-" + Guid.NewGuid().ToString("N"));
            _saves = _rigObject.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
        }

        [TearDown]
        public void TearDown()
        {
            Sweep();
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        void Counters(params string[] names) { foreach (string name in names) Play("{\"op\":\"var\",\"name\":\"" + name + "\",\"value\":0}"); }

        IEnumerator Field()
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");
            yield return Ground();
            yield return Seconds(0.5f);
        }

        IEnumerator Loaded()
        {
            for (int i = 0; i < 6000 && _saves.Loading; i++)
            {
                if (_world.Terrain.Generating) System.Threading.Thread.Sleep(2);
                yield return null;
            }
            Assert.IsFalse(_saves.Loading || _world.Restoring);
        }

        /// <summary>The place saved, left and loaded; or noted, changed by a turn that has nothing to do with it, `later` seconds spent there, and the turn undone.</summary>
        IEnumerator AwayAndBack(bool undone, float later = 0.3f)
        {
            if (undone)
            {
                _saves.BeginTurn("a rock");
                _saves.Mark();
                Play("{\"op\":\"spawn\",\"id\":\"edit\",\"asset\":\"rock\",\"at\":[9,0,9]}");
                yield return Seconds(later);
                Assert.IsTrue(_saves.Undo());
            }
            else
            {
                Assert.IsTrue(_saves.Save("kept"));
                _saves.Flush();
                _world.ResetEverything(0.2f);
                yield return Seconds(later);
                Assert.IsTrue(_saves.Load("kept"));
            }
            yield return Loaded();
            Assert.IsNull(_world.Objects.Get("edit"));
        }

        /// <summary>A save as a file of these lines.</summary>
        void Kept(string name, params string[] lines)
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, "w-" + name + ".ndjson"), "{\"imagine_save\":1,\"name\":\"" + name + "\",\"count\":" + lines.Length + "}\n" + string.Join("\n", lines) + "\n");
            Assert.IsTrue(_saves.Load(name));
        }

        /// <summary>How long until it is so.</summary>
        IEnumerator Took(Func<bool> so, float within, Action<float> seconds)
        {
            float from = Time.time;
            yield return Until(so, within);
            Assert.IsTrue(so(), "not within " + within + " s");
            seconds(Time.time - from);
        }

        // ------------------------------------------------------------------ where they wake

        /// <summary>The rule action `checkpoint`, from a rule written where this frame is.</summary>
        void Mark(Pose frame, params float[] at)
        {
            var action = new Dictionary<string, object> { ["act"] = "checkpoint" };
            if (at.Length == 3) action["at"] = new List<object> { (double)at[0], (double)at[1], (double)at[2] };
            _world.Rules.RunActions(new List<Dictionary<string, object>> { action }, frame);
        }

        /// <summary>Off somewhere else, killed, and looked at on the very frame they are up again, before anything has had time to drop or lift them.</summary>
        IEnumerator DiesAndWakesAt(Vector3 feet, string why)
        {
            _vehicle.PlaceAt(Away, 0f);
            yield return Seconds(0.5f);
            _vehicle.enabled = false;       // no walking or falling: they are where they are put
            _world.Play.HurtPlayer(1000f, Vector3.zero);
            yield return Until(() => _world.Play.PlayerHealth > 0f, 5f);
            Assert.Greater(_world.Play.PlayerHealth, 0f);
            Vector3 head = _rig.Head.position;
            Assert.Less(Vector2.Distance(new Vector2(feet.x, feet.z), new Vector2(head.x, head.z)), 0.1f, why + ": they stand at " + head.ToString("F2"));
            Assert.AreEqual(feet.y, _rigObject.transform.position.y, 0.05f, why + ": their feet");
            _vehicle.enabled = true;
        }

        IEnumerator Mortal(float eyes = 1.6f)
        {
            yield return Field();
            _rig.enabled = false;       // the desktop rig holds the camera at its own height
            _rig.Head.localPosition = new Vector3(0f, eyes, 0f);
            Play("{\"op\":\"player\",\"health\":100}");
        }

        [UnityTest]
        public IEnumerator ACheckpointWhereTheyStandIsWhereTheirFeetAre([Values(1.1f, 1.7f)] float eyes)
        {
            yield return Mortal(eyes);
            _vehicle.PlaceAt(Camp, 0f);
            yield return Seconds(0.5f);
            Mark(Pose.identity);
            yield return DiesAndWakesAt(Camp, "where it was noted");
        }

        [UnityTest]
        public IEnumerator ACheckpointNamedAtNoHeightIsOnTheGroundThere([Values("raise", "dig")] string ground)
        {
            yield return Mortal();
            _world.Terrain.Sculpt(TerrainSystem.ModeOf(ground), 8f, 8f, 5f, 2.5f);
            yield return Ground();
            yield return Seconds(1f);
            float high = _world.SurfaceHeight(8f, 8f);
            Assert.Greater(Mathf.Abs(high), 1f, "there is a hill, or a hollow");
            Mark(Pose.identity, 8f, 0f, 8f);
            Assert.AreEqual(high, _world.Play.Checkpoint.y, 0.05f);
            yield return DiesAndWakesAt(new Vector3(8f, high, 8f), ground);
        }

        [UnityTest]
        public IEnumerator ACheckpointIsSeenFromWhereItsRuleWasWrittenOnce()
        {
            yield return Mortal();
            _world.Terrain.Sculpt(TerrainSystem.ModeOf("raise"), 13f, 3f, 5f, 2f);
            yield return Ground();
            yield return Seconds(1f);
            Mark(new Pose(new Vector3(10f, 0f, 5f), Quaternion.Euler(0f, 90f, 0f)), 2f, 0.5f, 3f);
            yield return DiesAndWakesAt(new Vector3(13f, _world.SurfaceHeight(13f, 3f) + 0.5f, 3f), "two ahead and three to the right of a rule written facing east");
        }

        /// <summary>A block to stand on, and the height of its top.</summary>
        IEnumerator Platform(float[] top)
        {
            Play("{\"op\":\"spawn\",\"id\":\"plinth\",\"asset\":\"cube\",\"at\":[6,0,6],\"scale\":[4,1.2,4],\"solid\":true}");
            yield return Seconds(1.5f);
            Physics.SyncTransforms();
            Assert.IsTrue(Physics.Raycast(new Vector3(6f, 20f, 6f), Vector3.down, out RaycastHit hit, 30f));
            Assert.Greater(hit.point.y, 0.5f, "there is a block there");
            top[0] = hit.point.y;
        }

        [UnityTest]
        public IEnumerator ACheckpointOnAPlatformIsUpThereAlsoAfterALoad([Values(false, true)] bool loaded)
        {
            yield return Mortal();
            var top = new float[1];
            yield return Platform(top);
            _vehicle.PlaceAt(new Vector3(6f, top[0], 6f), 0f);
            yield return Seconds(0.5f);
            Mark(Pose.identity);
            if (loaded) yield return AwayAndBack(false);
            _rig.Head.localPosition = new Vector3(0f, 1.6f, 0f);
            yield return DiesAndWakesAt(new Vector3(6f, top[0], 6f), "on the block");
        }

        [UnityTest]
        public IEnumerator ACheckpointNotedInARideIsOnTheGroundUnderIt([Values("horse", "helicopter")] string ride)
        {
            yield return Mortal();
            _vehicle.PlaceAt(Camp, 0f);
            Play("{\"op\":\"ride\",\"asset\":\"" + ride + "\"" + (ride == "helicopter" ? ",\"altitude\":12" : "") + "}");
            yield return Seconds(2f);
            Assert.IsTrue(_vehicle.Riding);
            Vector3 head = _rig.Head.position;
            Assert.Greater(_rigObject.transform.position.y + _rig.Head.localPosition.y, 1f);
            Mark(Pose.identity);
            _vehicle.Dismount();
            yield return DiesAndWakesAt(new Vector3(head.x, 0f, head.z), "under where they were");
        }

        /// <summary>A save from before: the checkpoint it holds is as high as their eyes were, or as written with no regard to the ground.</summary>
        [UnityTest]
        public IEnumerator AnOldCheckpointPutsThemOnWhatIsThereNeitherAboveNorUnderIt([Values("eyes", "platform", "hill")] string where)
        {
            yield return Mortal();
            var top = new float[1];
            yield return Platform(top);
            _world.Terrain.Sculpt(TerrainSystem.ModeOf("raise"), -10f, -10f, 5f, 2.5f);
            yield return Ground();
            yield return Seconds(1f);
            Vector3 was = where == "eyes" ? new Vector3(6f, 1.6f, -5f) : where == "platform" ? new Vector3(6f, top[0] + 1.6f, 6f) : new Vector3(-10f, 0f, -10f);
            float feet = where == "eyes" ? 0f : where == "platform" ? top[0] : _world.SurfaceHeight(-10f, -10f);
            _world.Play.Resume(Parsed("{\"op\":\"state\",\"k\":\"game\",\"vars\":{},\"objective\":\"\",\"hp\":100,\"max\":100,\"checkpoint\":["
                + was.x + "," + was.y.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + was.z + "]}"));
            yield return DiesAndWakesAt(new Vector3(was.x, feet, was.z), where);
        }

        static Statement Parsed(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            return s;
        }

        // ------------------------------------------------------------------ fallen, and not up yet

        static readonly Vector3 Camp = new Vector3(6f, 0f, -5f), Away = new Vector3(-7f, 0f, 3f);

        void StandsAt(Vector3 at, string why)
        {
            Vector3 head = _rig.Head.position;
            Assert.Less(Vector2.Distance(new Vector2(at.x, at.z), new Vector2(head.x, head.z)), 0.3f, why + ": they stand at " + head.ToString("F1"));
        }

        void Fight(string die = "")
        {
            Counters("deaths", "blows");
            Play("{\"op\":\"player\",\"health\":100}");
            Play("{\"op\":\"when\",\"id\":\"ow\",\"event\":\"hurt\",\"target\":\"player\",\"do\":[{\"act\":\"add\",\"var\":\"blows\"}]}");
            Play("{\"op\":\"when\",\"id\":\"fell\",\"event\":\"die\",\"target\":\"player\",\"do\":[{\"act\":\"add\",\"var\":\"deaths\"}" + die + "]}");
            _world.Play.Checkpoint = Camp;
        }

        /// <summary>They are up, and stay where they go from there: nothing brings them back a second time.</summary>
        IEnumerator StaysUp(int deaths)
        {
            Assert.AreEqual(100f, _world.Play.PlayerHealth);
            _vehicle.PlaceAt(Away, 0f);
            yield return Seconds(3.5f);
            StandsAt(Away, "brought back once and no more");
            Assert.AreEqual(100f, _world.Play.PlayerHealth);
            Assert.AreEqual(deaths, Number("deaths"));
            _world.Play.HurtPlayer(10f, Vector3.zero);
            Assert.AreEqual(90f, _world.Play.PlayerHealth, 0.01f, "and they can be hurt again");
        }

        /// <summary>The quest's own rule heals them and sends them back to the start. That is all there is to it: they are not fetched a second time.</summary>
        [UnityTest]
        public IEnumerator TheQuestsKnightIsUpAtOnceAndIsNotFetchedAgain()
        {
            int told = 0;
            _world.Play.Spoke += (id, text, voice) => { if (text.StartsWith("Up, knight")) told++; };
            yield return Build(Sent.Lines("quest"), 2);
            Counters("deaths");
            _world.Play.Checkpoint = Camp;
            _vehicle.PlaceAt(new Vector3(2f, 0f, 7f), 0f);
            _world.Play.HurtPlayer(1000f, Vector3.zero);
            Assert.AreEqual(100f, _world.Play.PlayerHealth);
            StandsAt(Vector3.zero, "where the rule sends them");
            yield return StaysUp(0);
            Assert.AreEqual(1, told);
        }

        /// <summary>Nothing brings them back, or what should does not: they lie there, past hurting, and then wake at the checkpoint.</summary>
        [UnityTest]
        public IEnumerator WhoeverIsNotBroughtBackWakesAtTheCheckpointOnce([Values(
            "", ",{\"act\":\"heal\",\"who\":\"player\",\"amount\":100,\"if\":\"deaths > 5\"}", ",{\"act\":\"heal\",\"who\":\"player\",\"amount\":0}", ",{\"act\":\"heal\",\"who\":\"nobody\",\"amount\":50}")] string die)
        {
            yield return Field();
            Fight(die);
            // neither the healing that goes on round them nor the kind that comes by the clock is meant for the fallen
            Play("{\"op\":\"zone\",\"id\":\"spring\",\"at\":[0,0,0],\"radius\":30,\"heal\":1}");
            Play("{\"op\":\"when\",\"id\":\"mend\",\"event\":\"every\",\"seconds\":0.5,\"target\":\"player\",\"do\":[{\"act\":\"heal\",\"who\":\"player\",\"amount\":1}]}");
            yield return Seconds(1f);
            _world.Play.HurtPlayer(200f, Vector3.zero);
            Vector3 fell = _rig.Head.position;
            yield return Seconds(1.2f);
            _world.Play.HurtPlayer(10f, Vector3.zero);
            yield return Seconds(1f);
            Assert.AreEqual(0f, _world.Play.PlayerHealth);
            Assert.AreEqual(1, Number("blows"), "past hurting");
            StandsAt(fell, "not yet");
            yield return Seconds(0.5f);
            StandsAt(Camp, "the checkpoint");
            yield return StaysUp(1);
        }

        [UnityTest]
        public IEnumerator ARuleMayBringThemBackALittleLater()
        {
            yield return Field();
            Fight(",{\"act\":\"heal\",\"who\":\"player\",\"amount\":100,\"delay\":1}");
            Vector3 stood = _rig.Head.position;
            _world.Play.HurtPlayer(200f, Vector3.zero);
            yield return Seconds(0.8f);
            Assert.AreEqual(0f, _world.Play.PlayerHealth);
            yield return Seconds(0.4f);
            StandsAt(stood, "where they fell");
            yield return StaysUp(1);
        }

        /// <summary>A volley that kills them is all spent on that, though a rule has them up again before the last of it has landed.</summary>
        [UnityTest]
        public IEnumerator BroughtBackInTheMiddleOfAVolleyTheRestOfItIsNotForThem()
        {
            yield return Field();
            Fight(",{\"act\":\"heal\",\"who\":\"player\",\"amount\":100}");
            for (int i = 0; i < 3; i++)
            {
                _world.Props.Fire(_rig.Head.position, Vector3.forward, Color.red, null, null, 60f, true);
                Prop shot = _world.Props.All[_world.Props.All.Count - 1];
                shot.Body.isKinematic = true;
                shot.Body.position = shot.transform.position = _rig.Head.position + Vector3.up * (0.1f * i);
            }
            yield return Seconds(0.2f);
            Assert.AreEqual(1, Number("deaths"));
            Assert.AreEqual(100f, _world.Play.PlayerHealth);
        }

        /// <summary>The save, and the note that undo goes by, are taken while they lie there: they get up when what was left of it is over, and it has cost them no more.</summary>
        [UnityTest]
        public IEnumerator WhoeverHadFallenGetsUpAfterwardsAndPaysOnce([Values(false, true)] bool undone, [Values(0.3f, 4f)] float later)
        {
            yield return Field();
            Fight();
            Vector3 fell = _rig.Head.position;
            _world.Play.HurtPlayer(200f, Vector3.zero);
            yield return Seconds(1f);
            yield return AwayAndBack(undone, later);
            Assert.AreEqual(0f, _world.Play.PlayerHealth);
            StandsAt(fell, "as they were left");
            float took = 0f;
            yield return Took(() => _world.Play.PlayerHealth > 0f, 5f, t => took = t);
            Assert.AreEqual(1.5f, took, 0.1f, "what was left of it");
            StandsAt(Camp, "the checkpoint");
            yield return StaysUp(1);
        }

        [UnityTest]
        public IEnumerator ADeathThatIsUndoneNeverWas()
        {
            yield return Field();
            Fight();
            _world.Play.HurtPlayer(30f, Vector3.zero);
            Vector3 stood = _rig.Head.position;
            _saves.BeginTurn("a rock");
            _saves.Mark();
            Play("{\"op\":\"spawn\",\"id\":\"edit\",\"asset\":\"rock\",\"at\":[9,0,9]}");
            _world.Play.HurtPlayer(200f, Vector3.zero);
            Assert.AreEqual(1, Number("deaths"), "precondition");
            yield return Seconds(1f);
            Assert.IsTrue(_saves.Undo());
            yield return Loaded();
            yield return Seconds(4f);
            Assert.AreEqual(0, Number("deaths"));
            Assert.AreEqual(70f, _world.Play.PlayerHealth, 0.01f);
            StandsAt(stood, "and nobody fetches them");
        }

        /// <summary>A save from before what was left of it was written; and one of a place where nobody can be hurt.</summary>
        [UnityTest]
        public IEnumerator AnOldSaveOfTheFallenGetsThemUpOnce([Values(false, true)] bool hurtable)
        {
            Kept("old", "{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\"}", "{\"op\":\"var\",\"name\":\"deaths\",\"value\":0}",
                hurtable ? "{\"op\":\"player\",\"health\":100}" : "{\"op\":\"player\",\"health\":0}",
                "{\"op\":\"when\",\"id\":\"fell\",\"event\":\"die\",\"target\":\"player\",\"do\":[{\"act\":\"add\",\"var\":\"deaths\"}]}",
                "{\"op\":\"state\",\"k\":\"game\",\"vars\":{\"deaths\":1},\"objective\":\"\",\"hp\":0,\"max\":" + (hurtable ? 100 : 0) + ",\"checkpoint\":[6,0,-5],\"spent\":[],\"off\":[],\"fired\":{}}",
                "{\"op\":\"state\",\"k\":\"user\",\"at\":[2,0,2],\"yaw\":0}");
            yield return Loaded();
            StandsAt(new Vector3(2f, 0f, 2f), "as they were left");
            yield return Seconds(4f);
            if (hurtable)
            {
                StandsAt(Camp, "the checkpoint");
                yield return StaysUp(1);
                yield break;
            }
            StandsAt(new Vector3(2f, 0f, 2f), "nobody has fallen");
            Assert.AreEqual(0f, _world.Play.PlayerMax);
        }

        // ------------------------------------------------------------------ what was put off to later

        /// <summary>The ball is gone at once, the throw is counted 2.5 seconds later and the next ball given after 3.</summary>
        [UnityTest]
        public IEnumerator ABowlerWhoIsAwayWhileTheBallIsGetsItBackAndTheThrowIsCounted([Values(false, true)] bool undone, [Values(0.3f, 4f)] float later)
        {
            foreach (string line in Sent.Lines("bowling")) Play(line);
            yield return Ground();
            yield return Seconds(3f);
            Prop ball = GivenBall();
            Assert.IsNotNull(ball, "precondition");
            ball.Drop();
            ball.Body.position = ball.transform.position = new Vector3(0f, 0.6f, 19.9f);     // straight into the pit, past the pins
            yield return Until(() => GivenBall() == null, 1f);
            yield return Seconds(1f);
            Assert.AreEqual(0, Number("throws"), "precondition: not counted yet");
            yield return AwayAndBack(undone, later);
            Assert.IsNull(GivenBall(), "not given yet");
            Assert.AreEqual(0, Number("throws"));
            float counted = 0f, given = 0f;
            yield return Took(() => Number("throws") > 0, 4f, t => counted = t);
            yield return Took(() => GivenBall() != null, 2f, t => given = t);
            Assert.AreEqual(1.5f, counted, 0.15f, "what was left of it, and being away is no part of that");
            Assert.AreEqual(0.5f, given, 0.1f);
            yield return Seconds(4f);
            Assert.AreEqual(1, Number("throws"), "counted once");
            Assert.AreEqual(1, _world.Props.All.Count(p => p != null && p.Given && p.Def.Id == "bowling_ball"), "one ball");
            Assert.AreEqual(10, Count("pins"));
        }

        static string Letter(string letter, float delay) => "{\"act\":\"set\",\"var\":\"log\",\"text\":\"{log}" + letter + "\",\"delay\":" + delay.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "}";

        [UnityTest]
        public IEnumerator WhatWasPutOffIsDoneOnceAndInItsOrder([Values(false, true)] bool undone, [Values(0.3f, 4f)] float later)
        {
            yield return Field();
            Counters("n");
            Play("{\"op\":\"var\",\"name\":\"log\",\"text\":\"-\"}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"start\",\"do\":[" + Letter("a", 0.5f) + "," + Letter("e", 2.5f) + "," + Letter("b", 2f) + ",{\"act\":\"set\",\"var\":\"n\",\"to\":5,\"delay\":2},{\"act\":\"add\",\"var\":\"n\",\"delay\":2}," + Letter("c", 2f) + "," + Letter("d", 2f) + "]}");
            yield return Seconds(1f);
            Assert.AreEqual("-a", _world.Play.Var("log"), "precondition: some of it is done");
            for (int go = 0; go < 2; go++)
            {
                yield return AwayAndBack(undone, later);
                Assert.AreEqual("-a", _world.Play.Var("log"));
            }
            yield return Seconds(0.8f);
            Assert.AreEqual("-a", _world.Play.Var("log"), "a second was left, however often they were away");
            yield return Seconds(0.4f);
            Assert.AreEqual("-abcd", _world.Play.Var("log"));
            Assert.AreEqual(6, Number("n"), "set to five, and then one more");
            yield return Seconds(2f);
            Assert.AreEqual("-abcde", _world.Play.Var("log"));
            Assert.AreEqual(6, Number("n"));
        }

        /// <summary>The turn taken back is the one that made the rule, or that took it away: what waits is what waited before it.</summary>
        [UnityTest]
        public IEnumerator UndoingARuleTakesWhatItHadPutOffWithItAndBringsBackWhatWasWaitingBefore()
        {
            yield return Field();
            Play("{\"op\":\"var\",\"name\":\"log\",\"text\":\"-\"}");
            Play("{\"op\":\"when\",\"id\":\"old\",\"event\":\"start\",\"do\":[" + Letter("a", 2f) + "]}");
            yield return Seconds(0.5f);
            _saves.BeginTurn("another rule");
            _saves.Mark();
            Play("{\"op\":\"remove\",\"id\":\"old\"}");
            Play("{\"op\":\"when\",\"id\":\"new\",\"event\":\"start\",\"do\":[" + Letter("b", 1f) + "]}");
            yield return Seconds(0.5f);
            Assert.IsTrue(_saves.Undo());
            yield return Loaded();
            yield return Seconds(3f);
            Assert.AreEqual("-a", _world.Play.Var("log"));
        }

        // ---- whom it is done to

        /// <summary>Where the ones of a row still stand, from left to right.</summary>
        List<int> Row(string kind)
        {
            var at = new List<float>();
            if (kind == "loose") foreach (Prop p in Every("row")) at.Add(p.transform.position.x);
            else if (kind == "living") foreach (Creature c in Creature.All) { if (c != null && c.GroupId == "row") at.Add(c.transform.position.x); }
            else if (_world.Objects.Get("row") != null) foreach (Placement p in _world.Objects.Get("row").Items) at.Add(p.Position.x);
            return at.ConvertAll(x => Mathf.RoundToInt(x / 4f)).OrderBy(x => x).ToList();
        }

        /// <summary>
        /// One of three is to be taken away, shrunk and painted in a moment, and that one it is, though everything is made anew
        /// meanwhile. If it has gone by itself, nothing is done to its neighbours in its place.
        /// </summary>
        [UnityTest]
        public IEnumerator WhatIsPutOffIsDoneToTheOneItWasAboutOrToNone([Values("loose", "living", "still", "near")] string kind, [Values(0, 1, 2)] int away, [Values(false, true)] bool gone)
        {
            yield return Field();
            Counters("n");
            string asset = kind == "living" ? "sheep" : "crate", more = kind == "loose" ? ",\"physics\":true" : kind == "living" ? ",\"behavior\":\"guard\"" : "";
            Play("{\"op\":\"spawn\",\"id\":\"row\",\"asset\":\"" + asset + "\",\"at\":[-4,0,9],\"repeat\":3,\"step\":[4,0,0]" + more + "}");
            yield return Seconds(1f);
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"" + (kind == "near" ? "near" : "hit") + "\",\"target\":\"row\",\"radius\":2,\"do\":[{\"act\":\"add\",\"var\":\"n\",\"delay\":1},{\"act\":\"tint\",\"color\":\"#FF0000\",\"delay\":1.1},{\"act\":\"scale\",\"by\":2,\"delay\":1.2},{\"act\":\"remove\",\"delay\":1.3}]}");
            Group g = _world.Objects.Get("row");
            Hittable post = kind == "still" ? Hittable.All.Find(h => h.Group == "row" && Mathf.Abs(h.transform.position.x) < 1f) : null;
            Prop crate = kind == "loose" ? Every("row").Find(p => Mathf.Abs(p.transform.position.x) < 1f) : null;
            Creature sheep = kind == "living" ? Creature.All.Find(c => c.GroupId == "row" && Mathf.Abs(c.transform.position.x) < 1f) : null;
            if (kind == "near")
            {
                _vehicle.PlaceAt(new Vector3(0f, 0f, 7.5f), 0f);
                yield return Seconds(0.2f);
                _vehicle.PlaceAt(Vector3.zero, 0f);
            }
            else _world.Rules.Fire("hit", post != null ? Rules.Of(post) : crate != null ? Rules.Of(crate) : Rules.Of(sheep));
            yield return Seconds(0.3f);
            if (gone)
            {
                if (crate != null) _world.Props.Destroy(crate);
                else if (sheep != null) UnityEngine.Object.Destroy(sheep.gameObject);
                else _world.Objects.Take(g, g.Items.FindIndex(p => Mathf.Abs(p.Position.x) < 1f));
                yield return null;
            }
            CollectionAssert.AreEqual(gone ? new[] { -1, 1 } : new[] { -1, 0, 1 }, Row(kind), "precondition");
            if (away > 0) yield return AwayAndBack(away == 2);
            CollectionAssert.AreEqual(gone ? new[] { -1, 1 } : new[] { -1, 0, 1 }, Row(kind), "nothing yet");
            yield return Seconds(2f);
            CollectionAssert.AreEqual(new[] { -1, 1 }, Row(kind));
            Assert.AreEqual(1, Number("n"), "and what is about nobody is done all the same");
            foreach (Prop p in Every("row")) { Assert.AreEqual(Color.white, p.Tint); Assert.AreEqual(1f, p.transform.localScale.x, 0.01f); }
            if (kind == "living") foreach (Creature c in Creature.All) if (c != null && c.GroupId == "row") Assert.AreEqual(1f, c.transform.localScale.x, 0.01f);
            // (scenery is painted a row at a time, as one thing, while the one it is about is there)
            if (gone && _world.Objects.Get("row") != null) Assert.AreEqual(Color.white, _world.Objects.Get("row").Tint);
        }

        /// <summary>One of two has died and is to come back; the other is hurt, and is nobody's to mend.</summary>
        [UnityTest]
        public IEnumerator WhoeverIsToComeBackIsAwayUntilThenAndNobodyElseIsTouched([Values(0, 1, 2)] int away)
        {
            yield return Field();
            Counters("deaths");
            Play("{\"op\":\"spawn\",\"id\":\"flock\",\"asset\":\"sheep\",\"at\":[-3,0,9],\"repeat\":2,\"step\":[6,0,0],\"behavior\":\"guard\",\"health\":5}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"die\",\"target\":\"flock\",\"do\":[{\"act\":\"add\",\"var\":\"deaths\"},{\"act\":\"respawn\",\"delay\":5}]}");
            yield return Seconds(1f);
            List<Creature> flock = Creature.All.FindAll(c => c.GroupId == "flock");
            Rules.Subject blow = Rules.Of(flock[0]);
            blow.Amount = 5f;
            Health.Strike(_world, blow);
            blow = Rules.Of(flock[1]);
            blow.Amount = 2f;
            Health.Strike(_world, blow);
            yield return Seconds(3f);
            if (away > 0) yield return AwayAndBack(away == 2);
            yield return Seconds(1f);
            Assert.AreEqual(1, Ask("alive", "flock"), "not yet");
            Assert.AreEqual(1, Living("flock"));
            yield return Seconds(6f);
            Assert.AreEqual(2, Ask("alive", "flock"));
            Assert.AreEqual(2, Living("flock"));
            CollectionAssert.AreEquivalent(new[] { 5f, 3f }, Creature.All.FindAll(c => c.GroupId == "flock").ConvertAll(c => c.GetComponent<Health>().Hp));
            Assert.AreEqual(1, Number("deaths"));
        }

        /// <summary>Something loose is gone as it respawns, and stood up again a moment later.</summary>
        [UnityTest]
        public IEnumerator ALooseThingThatWasOnItsWayBackComesBackOnce([Values(false, true)] bool undone)
        {
            yield return Field();
            Play("{\"op\":\"spawn\",\"id\":\"box\",\"asset\":\"crate\",\"at\":[0,0,8],\"physics\":true}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"hit\",\"target\":\"crate\",\"do\":[{\"act\":\"respawn\"}]}");
            yield return Seconds(1f);
            int Crates() => _world.Props.All.Count(p => p != null && p.Def.Id == "crate");
            _world.Rules.Fire("hit", Rules.Of(Find(p => p.Def.Id == "crate")));
            yield return Seconds(0.5f);
            Assert.AreEqual(0, Crates(), "precondition");
            yield return AwayAndBack(undone);
            Assert.AreEqual(0, Crates());
            float took = 0f;
            yield return Took(() => Crates() > 0, 3f, t => took = t);
            Assert.AreEqual(1f, took, 0.1f);
            yield return Seconds(2f);
            Assert.AreEqual(1, Crates());
        }

        // ---- more of it than there is room for, and nonsense

        [UnityTest]
        public IEnumerator MoreThanASaveHasRoomForDoesNotKeepAPlaceFromBeingSaved()
        {
            yield return Field();
            Counters("n");
            var acts = new List<string>();
            for (int i = 0; i < 20; i++) acts.Add("{\"act\":\"add\",\"var\":\"n\",\"by\":\"n % 20 == " + i + "\",\"delay\":3,\"why\":\"" + new string('x', 3000) + "\"}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"lap\",\"do\":[" + string.Join(",", acts) + "]}");
            for (int i = 0; i < 12; i++) _world.Rules.Fire("lap", _world.Rules.OfPlayer());
            yield return AwayAndBack(false);
            Assert.LessOrEqual(new FileInfo(Path.Combine(_folder, "w-kept.ndjson")).Length, 200 * 1024);
            Assert.AreEqual(0, Number("n"));
            yield return Seconds(4f);
            Assert.Greater(Number("n"), 10, "the first of them, in their order");
        }

        [UnityTest]
        public IEnumerator NonsenseInWhatWasPutOffIsPassedOver()
        {
            string Later(string left, string act, string who = "{\"group\":\"posts\",\"asset\":\"rock\",\"at\":[0,0,9]}") => "{\"in\":" + left + ",\"do\":" + act + ",\"who\":" + who + "}";
            const string add = "{\"act\":\"add\",\"var\":\"n\",\"delay\":1}", take = "{\"act\":\"remove\",\"delay\":1}";
            var list = new List<string>
            {
                "7", "null", "[]", "{}", "\"x\"", Later("\"soon\"", add), Later("null", add), Later("1", "[1]"), Later("1", "{}"), Later("1", add, "3"), Later("1", add, "null"),
                Later("-5", add), Later("1e999", add),       // due at once, and in no more than the second that it was put off
                Later("1", "{\"act\":7,\"delay\":\"x\"}"), Later("1", "{\"act\":\"set\",\"var\":[1],\"to\":{},\"delay\":1}"), Later("0", "{\"act\":\"enable\"}"), Later("0", "{\"act\":\"spawn\",\"count\":-9,\"asset\":[],\"at\":\"nowhere\"}"),
                // about one that is not there: never about its neighbours
                Later("1", take, "{\"group\":\"posts\",\"at\":[0,0,9],\"gone\":true}"), Later("1", take, "{\"group\":\"posts\",\"at\":\"x\",\"h\":[99,99,0]}"), Later("1", take, "{\"group\":\"posts\",\"h\":\"x\"}"),
                Later("1", take, "{\"group\":\"posts\",\"i\":[50,0,50]}"), Later("1", take, "{\"group\":\"boxes\",\"p\":12}"), Later("1", take, "{\"group\":\"boxes\",\"p\":-1}"), Later("1", take, "{\"group\":\"boxes\",\"p\":\"x\"}"), Later("1", take, "{\"group\":\"boxes\",\"c\":0}"),
                Later("1", take, "{\"group\":7,\"p\":0}"), Later("1", take, "{\"p\":0,\"c\":0,\"h\":[],\"i\":[]}"),
            };
            for (int i = 0; i < 1000; i++) list.Add(Later("1", add));
            string[] place =
            {
                "{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\"}", "{\"op\":\"var\",\"name\":\"n\",\"value\":0}",
                "{\"op\":\"spawn\",\"id\":\"posts\",\"asset\":\"rock\",\"at\":[-4,0,9],\"repeat\":3,\"step\":[4,0,0],\"solid\":true}",
                "{\"op\":\"spawn\",\"id\":\"boxes\",\"asset\":\"crate\",\"at\":[-4,0,5],\"physics\":true,\"repeat\":2,\"step\":[8,0,0]}",
                "{\"op\":\"state\",\"k\":\"game\",\"vars\":{\"n\":0}}",
            };
            foreach (string later in new[] { "[" + string.Join(",", list) + "]", "7", "{\"in\":1}" })
            {
                Kept("odd", place.Append("{\"op\":\"state\",\"k\":\"later\",\"list\":" + later + "}").ToArray());
                yield return Loaded();
                yield return Seconds(2.5f);
                Assert.AreEqual(3, _world.Objects.Get("posts").Items.Count);
                Assert.AreEqual(2, Every("boxes").Count);
                if (later[0] != '[') { Assert.AreEqual(0, Number("n")); continue; }
                Assert.Greater(Number("n"), 200, "the sound ones are done");
                Assert.LessOrEqual(Number("n"), 256, "and no more of them than can wait at once");
            }
        }
    }
}
