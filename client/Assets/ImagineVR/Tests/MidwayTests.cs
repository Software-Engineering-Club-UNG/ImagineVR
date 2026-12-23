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
    }
}
