using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// What they asked to do works while the scenery is still to come (#226): the server holds the rest back here, as long as the
    /// test likes. They are told so when it stands and not when it is sent, and what they have begun goes on when the rest arrives.
    /// </summary>
    public sealed class ReadyTests : PlayedWorld
    {
        const string Done = "{\"op\":\"done\",\"outcome\":\"world_changed\"}\n", Ground0 = "{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}\n";
        const string Beater = "{\"op\":\"make\",\"name\":\"beater\",\"kind\":\"tool\",\"parts\":[{\"shape\":\"cylinder\",\"scale\":[0.03,0.2,0.03],\"rotation\":[90,0,0]}";
        const string Drums = Beater + "]}\n{\"op\":\"spawn\",\"id\":\"snare\",\"asset\":\"drum\",\"at\":[0,0,1.2]}\n{\"op\":\"give\",\"id\":\"stick\",\"asset\":\"beater\"}\n" +
            "{\"op\":\"var\",\"name\":\"beats\",\"value\":0,\"label\":\"Beats\"}\n{\"op\":\"when\",\"id\":\"boom\",\"event\":\"strike\",\"target\":\"snare\",\"do\":[{\"act\":\"add\",\"var\":\"beats\"}]}\n";
        const string Lever = "{\"op\":\"spawn\",\"id\":\"lever\",\"asset\":\"lever\",\"at\":[0,0,2]}\n{\"op\":\"spawn\",\"id\":\"vault\",\"asset\":\"chest\",\"at\":[2,0,4]}\n{\"op\":\"var\",\"name\":\"opened\",\"value\":0}\n" +
            "{\"op\":\"when\",\"id\":\"opens\",\"event\":\"press\",\"target\":\"lever\",\"once\":true,\"do\":[{\"act\":\"remove\",\"target\":\"vault\"},{\"act\":\"add\",\"var\":\"opened\"}]}\n";
        const string Targets = "{\"op\":\"give\",\"id\":\"gun\",\"asset\":\"blaster\"}\n{\"op\":\"spawn\",\"id\":\"mark\",\"asset\":\"target\",\"at\":[0,0,7]}\n{\"op\":\"var\",\"name\":\"score\",\"value\":0,\"label\":\"Score\"}\n" +
            "{\"op\":\"when\",\"id\":\"bullseye\",\"event\":\"hit\",\"target\":\"mark\",\"do\":[{\"act\":\"add\",\"var\":\"score\"}]}\n";
        const string Scenery = "{\"op\":\"spawn\",\"id\":\"d_lamp\",\"asset\":\"street_lamp\",\"at\":[8,0,12]}\n{\"op\":\"spawn\",\"id\":\"d_bench\",\"asset\":\"bench\",\"at\":[-8,0,12]}\n{\"op\":\"scatter\",\"id\":\"d_trees\",\"asset\":\"oak_tree\",\"count\":6,\"radius\":[20,35]}\n";
        const string Can = "You can begin already, while the rest is being built.";

        static string Cue(params string[] needs) => "{\"op\":\"ready\",\"needs\":[\"" + string.Join("\",\"", needs) + "\"],\"text\":\"" + Can + "\"}\n";

        GameObject _app;
        FakeServer _server;
        Conductor _conductor;
        Terminal _terminal;

        [SetUp]
        public void SetUp()
        {
            Bare();
            Controllers();
            _server = new FakeServer { Auto = r => { if (r.Path != "/v1/turn") r.Answer(204); } };
            _terminal = _rigObject.GetComponentInChildren<Terminal>();
            _app = new GameObject("TestApp");
            TurnClient client = _app.AddComponent<TurnClient>();
            client.Settings = ScriptableObject.CreateInstance<ImagineSettings>();
            client.Settings.ServerUrl = _server.Url;
            _conductor = _app.AddComponent<Conductor>();
            _conductor.World = _world;
            _conductor.Terminal = _terminal;
            _conductor.Client = client;
            _conductor.Pace = 0f;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_app);
            _server.Dispose();
            Sweep();
        }

        string Printed()
        {
            var all = new StringBuilder();
            foreach (var row in _terminal.GetComponentsInChildren<TMPro.TextMeshPro>(true)) if (row.name.StartsWith("Row")) all.Insert(0, row.text + " ");
            return Regex.Replace(Regex.Replace(all.ToString(), "<[^>]*>", ""), "\\s+", " ");
        }

        float At(string field) => (float)typeof(Conductor).GetField(field, Hidden).GetValue(_conductor);

        /// <summary>Until something has come over the wire, which takes real time.</summary>
        IEnumerator Come(Func<bool> met, string what)
        {
            for (float end = Time.realtimeSinceStartup + 15f; !met();)
            {
                Assert.Less(Time.realtimeSinceStartup, end, "waited too long for " + what);
                System.Threading.Thread.Sleep(5);
                yield return null;
            }
        }

        FakeServer.Request _turn;

        IEnumerator Asked(string sent)
        {
            _conductor.SubmitText("something to do");
            yield return Come(() => _server.To("/v1/turn").Count == 1, "the turn");
            _turn = _server.To("/v1/turn")[0];
            _turn.Send(sent);
        }

        /// <summary>What they came for, done as it is done with a headset on.</summary>
        IEnumerator Do(string what)
        {
            if (what == "lever") { Press("lever"); yield return Seconds(0.5f); yield break; }
            if (_rig.RightGrabber.Held == null) yield return Take(Only(what == "drums" ? "stick" : "gun"));
            Vector3 at = Middle(what == "drums" ? "snare" : "mark");
            if (what == "drums")
            {
                Bounds drum = Hittable.All.Find(h => h.Group == "snare").GetComponent<Collider>().bounds;        // it stands fixed
                Vector3 over = new Vector3(drum.center.x, drum.max.y + 0.35f, drum.center.z - 0.05f);
                yield return Bring(over, over + Vector3.forward);
                for (float down = 0f; down < 0.45f; down += 2.5f * Frame) { Hand(over + Vector3.down * down, over + Vector3.down * down + Vector3.forward); yield return null; }
                yield return Bring(over, over + Vector3.forward);
                yield break;
            }
            Look(at);
            Vector3 hand = _rig.Head.position + Vector3.down * 0.2f + _rig.Head.forward * 0.4f;
            int before = Number("score");
            for (float t = 0f; t < 8f && Number("score") == before; t += 0.6f)
            {
                yield return Bring(hand, at + Vector3.up * 0.1f);
                Pull(1f);
                yield return Seconds(0.1f);
                Pull(0f);
                yield return Seconds(0.5f);
            }
        }

        [UnityTest]
        public IEnumerator ItWorksWhileTheRestIsHeldBackAndGoesOnWhenThatComes([Values("drums", "lever", "targets")] string what)
        {
            string counter = what == "drums" ? "beats" : what == "lever" ? "opened" : "score", rule = what == "drums" ? "boom" : what == "lever" ? "opens" : "bullseye";
            string[] needs = what == "drums" ? new[] { "when:boom", "thing:snare", "thing:stick", "made:beater", "var:beats" } : what == "lever" ? new[] { "when:opens", "thing:lever", "var:opened" } : new[] { "when:bullseye", "thing:mark", "thing:gun", "var:score" };
            yield return Asked(Ground0 + (what == "drums" ? Drums : what == "lever" ? Lever : Targets) + Cue(needs));
            yield return Come(() => At("_usableAt") >= 0f, "it to stand");
            yield return Ground();
            yield return Seconds(2f);
            yield return Come(() => Printed().Contains(Can), "them to be told");
            Assert.IsTrue(_conductor.Busy, "the rest is still to come");

            yield return Do(what);
            int done = Number(counter);
            Assert.GreaterOrEqual(done, 1, "it works");
            if (what == "lever") Assert.IsNull(_world.Objects.Get("vault"), "opened");
            Prop held = _rig.RightGrabber.Held;
            Assert.AreEqual(what != "lever", held != null, "in the hand");
            Assert.IsNull(_world.Objects.Get("d_lamp"));
            int rough = what == "drums" ? held.Def.Mesh.vertexCount : 0;

            // the dressing, the stick modelled finer, and the counter and the rule put right by who looked it over
            string put = what == "drums" ? Drums : what == "lever" ? Lever : Targets;
            string again = "";
            foreach (string line in put.Split('\n')) if (line.Contains("\"op\":\"var\"") || line.Contains("\"id\":\"" + rule + "\"")) again += line.Substring(0, line.Length - 1) + ",\"keep\":true}\n";
            _turn.Answer(200, Scenery + (what == "drums" ? Beater + ",{\"shape\":\"sphere\",\"position\":[0,0,0.2],\"scale\":[0.05,0.05,0.05]}]}\n" : "") + again + Done);
            yield return Come(() => !_conductor.Busy, "the rest");
            yield return Seconds(0.5f);
            Assert.IsNotNull(_world.Objects.Get("d_lamp"));
            Assert.AreSame(held, _rig.RightGrabber.Held, "what they hold they still hold");
            if (what == "drums") Assert.Greater(held.Def.Mesh.vertexCount, rough, "and it is the finer one");
            Assert.AreEqual(done, Number(counter), "nothing is counted from the beginning");

            if (what == "lever")
            {
                Vector3 at = Middle("lever");
                _pointer.transform.position = at + new Vector3(0f, 0.6f, -1.2f);
                _pointer.transform.LookAt(at);
                Assert.AreEqual(Rules.Press.Used, _world.Press(_pointer.transform), "it went off once, and that was it");
            }
            else yield return Do(what);
            Assert.AreEqual(what == "lever", done == Number(counter), "and it goes on");
        }

        [UnityTest]
        public IEnumerator OfWhatDoesNotStandNothingIsSaid([Values("never sent", "skipped", "failed", "comes later")] string how)
        {
            string lever = Lever.Substring(0, Lever.IndexOf('\n') + 1), others = Lever.Substring(lever.Length);
            if (how == "failed")
            {
                Library.Register(new AssetDef { Id = "cursed_thing", Made = true, Recipe = _ => throw new InvalidOperationException("it cannot be built") });
                LogAssert.Expect(LogType.Exception, new Regex("cannot"));
            }
            string first = how == "failed" ? lever.Replace("\"asset\":\"lever\"", "\"asset\":\"cursed_thing\"") : how == "skipped" ? lever + "{\"op\":\"ride\",\"asset\":\"zzzqqq\"}\n" : "";
            yield return Asked(Ground0 + first + others + Cue("when:opens", "thing:lever", how == "skipped" ? "ride" : "thing:vault") + Scenery.Substring(0, Scenery.IndexOf('\n') + 1));
            yield return Come(() => _world.Objects.Get("d_lamp") != null, "the first of the rest");
            Assert.AreEqual(-1f, At("_usableAt"));
            if (how == "comes later")
            {
                _turn.Send(lever);
                yield return Come(() => At("_usableAt") >= 0f, "the lever");
            }
            yield return Seconds(1f);
            yield return Come(() => !_terminal.Printing, "the terminal");
            Assert.AreEqual(how == "comes later", Printed().Contains(Can));
            _turn.Answer(200, Done);
            yield return Come(() => !_conductor.Busy, "the end");
        }

        [UnityTest]
        public IEnumerator WhenItIsTheLastThingThereIsNoNeedToSaySo()
        {
            _conductor.Pace = 0.34f;
            _conductor.SubmitText("a lever");
            yield return Come(() => _server.To("/v1/turn").Count == 1, "the turn");
            _server.To("/v1/turn")[0].Answer(200, Ground0 + Lever + Cue("when:opens", "thing:lever") + "{\"op\":\"say\",\"text\":\"Pull it.\"}\n" + Done);
            yield return Come(() => !_conductor.Busy, "the end");
            yield return Come(() => !_terminal.Printing, "the terminal");
            StringAssert.Contains("Pull it.", Printed());
            StringAssert.DoesNotContain(Can, Printed());
            Assert.Greater(At("_usableAt"), At("_builtAt"), "but it is known when it was");
            Assert.GreaterOrEqual(At("_builtAt"), At("_firstAt"));
        }

        [UnityTest]
        public IEnumerator WhenItIsStoppedNothingMoreIsSaidOfIt()
        {
            string lever = Lever.Substring(0, Lever.IndexOf('\n') + 1);
            yield return Asked(Ground0 + Lever.Substring(lever.Length) + Cue("when:opens", "thing:lever") + Scenery.Substring(0, Scenery.IndexOf('\n') + 1));
            yield return Come(() => _world.Objects.Get("d_lamp") != null, "the first of the rest");
            Assert.IsTrue(_conductor.Stop());
            Assert.IsNull(typeof(Conductor).GetField("_ready", Hidden).GetValue(_conductor));
            _conductor.SubmitText("put a lever there");
            yield return Come(() => _server.To("/v1/turn").Count == 2, "the next");
            _server.To("/v1/turn")[1].Send(lever);
            yield return Come(() => _world.Objects.Get("lever") != null, "the lever");
            yield return Seconds(0.5f);
            yield return Come(() => !_terminal.Printing, "the terminal");
            StringAssert.DoesNotContain(Can, Printed());
        }

        [Test]
        public void OnlyWhatIsPutRightGoesOnAsItWas([Values(true, false)] bool keep)
        {
            string more = keep ? ",\"keep\":true}" : "}";
            void Play(string line) { Assert.IsTrue(Statement.TryParse(line, out Statement s), line); _world.Apply(s); }
            Play("{\"op\":\"var\",\"name\":\"score\",\"value\":0,\"max\":3" + more);
            Play("{\"op\":\"when\",\"id\":\"first\",\"event\":\"becomes\",\"test\":\"score > 5\",\"once\":true,\"do\":[{\"act\":\"add\",\"var\":\"wins\"}]" + more);
            Play("{\"op\":\"when\",\"id\":\"ding\",\"event\":\"press\",\"target\":\"bell\",\"times\":2,\"do\":[{\"act\":\"add\",\"var\":\"score\"}]" + more);
            var bell = new Rules.Subject { Asset = "bell", Group = "bell" };
            _world.Rules.Fire("press", bell);
            _world.Rules.Fire("press", bell);
            Assert.AreEqual(2, Number("score"));
            Play("{\"op\":\"var\",\"name\":\"score\",\"value\":0,\"max\":9" + more);
            Play("{\"op\":\"when\",\"id\":\"ding\",\"event\":\"press\",\"target\":\"bell\",\"times\":2,\"do\":[{\"act\":\"add\",\"var\":\"score\"}]" + more);
            Assert.AreEqual(keep ? 2 : 0, Number("score"));
            Assert.AreEqual(!keep, _world.Rules.Handles("press", bell) && Pressed(bell), "it has gone off as often as it may");
        }

        bool Pressed(Rules.Subject bell)
        {
            int before = Number("score");
            _world.Rules.Fire("press", bell);
            return Number("score") > before;
        }
    }
}
