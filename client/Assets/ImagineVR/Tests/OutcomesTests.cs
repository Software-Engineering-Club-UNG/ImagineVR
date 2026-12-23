using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What became here of what the server sent is said with the next request, all of it and no more than is so (#81).</summary>
    public sealed class OutcomesTests
    {
        GameObject _head, _root, _app;
        World _world;
        TurnClient _client;
        Conductor _conductor;
        FakeServer _server;
        readonly Dictionary<int, string> _replies = new Dictionary<int, string>();     // by which request it is; on the server's thread
        int _asked;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _replies.Clear();
            _asked = 0;
            _server = new FakeServer { Auto = Answer };
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_root.transform, false);
            terminal.Build(null, _head.transform);
            _app = new GameObject("TestApp");
            _client = _app.AddComponent<TurnClient>();
            _client.Settings = ScriptableObject.CreateInstance<ImagineSettings>();
            _client.Settings.ServerUrl = _server.Url;
            _client.Outcomes = _world.Outcomes.Header;     // as ImagineApp does
            _world.Outcomes.Header(1, "a");     // the conversation that Said() goes on with; nothing is sent before a first request
            _conductor = _app.AddComponent<Conductor>();
            _conductor.World = _world;
            _conductor.Terminal = terminal;
            _conductor.Client = _client;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_app);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            _server.Dispose();
        }

        void Answer(FakeServer.Request r)
        {
            if (r.Path != "/v1/turn") { r.Answer(204); return; }
            lock (_replies) r.Answer(200, _replies.TryGetValue(++_asked, out string reply) ? reply : "{\"op\":\"done\",\"outcome\":\"answered\"}\n");
        }

        List<FakeServer.Request> Turns => _server.To("/v1/turn");

        /// <summary>One turn, and what was said with it of the ones before.</summary>
        IEnumerator Ask(string text, Action<string> said = null)
        {
            int before = Turns.Count;
            _conductor.SubmitText(text);
            float end = Time.realtimeSinceStartup + 10f;
            while (Turns.Count == before || _conductor.Busy)
            {
                Assert.Less(Time.realtimeSinceStartup, end, "waited too long for the turn");
                yield return null;
            }
            Assert.AreEqual(before + 1, Turns.Count);
            said?.Invoke(Turns[before].Header("X-Outcomes"));
        }

        /// <summary>As if it were that line of the reply to that request; 0 and 0 is what a load puts there.</summary>
        void Play(int turn, int line, string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            s.Turn = turn;
            s.Line = line;
            _world.Apply(s);
        }

        static string Spawn(string id, string asset = "rock", string more = ",\"at\":[0,0,9]") => "{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"" + asset + "\"" + more + "}";

        /// <summary>What is said now, by the key of what it is said of.</summary>
        Dictionary<string, Dictionary<string, object>> Said(int turn = 9, string session = "a", int most = Outcomes.MostLetters)
        {
            var all = new Dictionary<string, Dictionary<string, object>>();
            foreach (object one in (List<object>)Read(_world.Outcomes.Header(turn, session, most))["of"])
            {
                var o = (Dictionary<string, object>)one;
                all.Add((string)o["k"], o);
            }
            return all;
        }

        static Dictionary<string, object> Read(string header)
        {
            foreach (char c in header) Assert.IsTrue(c >= 32 && c < 127, "it goes in a header: " + header);
            return (Dictionary<string, object>)MiniJson.Parse(header);
        }

        static string By(Dictionary<string, object> o)
        {
            var by = (List<object>)o["by"];
            return Convert.ToInt32(by[0]) + "," + Convert.ToInt32(by[1]);
        }

        /// <summary>An asset that cannot be built, whatever the library says.</summary>
        static void Cursed()
        {
            Library.Register(new AssetDef { Id = "cursed_thing", Made = true, Recipe = _ => throw new InvalidOperationException("it \"cannot\" be built") });
        }

        static void ExpectFault() { LogAssert.Expect(LogType.Exception, new Regex("cannot")); }

        [UnityTest]
        public IEnumerator EachOutcomeGoesWithTheNextRequest()
        {
            Cursed();
            ExpectFault();
            _replies[1] = "{\"op\":\"status\",\"text\":\"thinking\"}\n{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}\n\n{\"op\":\"status\",\"text\":\"building\"}\n" +
                Spawn("light", "lighthouse", ",\"at\":[0,0,20]") + "\n" + Spawn("odd", "gizmotron_nobody_has") + "\n" + Spawn("keep", "castle_wall", ",\"place\":\"front\"") + "\n" +
                Spawn("cursed", "cursed_thing") + "\n" + Spawn("last") + "\n{\"op\":\"modify\",\"id\":\"gulls\",\"tint\":\"#FF0000\"}\n{\"op\":\"done\",\"outcome\":\"world_changed\"}\n";
            string first = null, second = null, third = null;
            yield return Ask("a harbour", h => first = h);
            yield return Ask("I can't see the boat", h => second = h);
            yield return Ask("and now?", h => third = h);

            Assert.AreEqual("{\"turn\":1,\"played\":[0,0],\"of\":[]}", first);
            // the server's tests are given the same line (test_feedback.py)
            Assert.AreEqual(File.ReadAllText(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "OutcomesSent.txt")).Trim(), second);
            Assert.AreEqual(second.Replace("\"turn\":2", "\"turn\":3"), third, "all that is so, each time, and not only what is new");
            Assert.IsNotNull(_world.Objects.Get("last"), "and one that failed did not cost them the rest");
        }

        /// <summary>The server knows its way, as written. Where it would have stood without one is nowhere it ever is.</summary>
        [UnityTest]
        public IEnumerator WhatGoesAlongAPathIsNotSaidToStandAnywhereElse()
        {
            yield return null;
            Play(1, 1, Spawn("bandit", "fighter_jet", ",\"path\":[[0,200,300],[200,220,500],[-200,210,400]],\"speed\":36"));
            Play(1, 2, Spawn("parked", "fighter_jet", ""));
            Dictionary<string, Dictionary<string, object>> said = Said();
            Assert.IsFalse(said.ContainsKey("thing:bandit"), "it flies at two hundred metres");
            Assert.IsTrue(said.ContainsKey("thing:parked"), "one with no path is stood further off than was asked");
        }

        [UnityTest]
        public IEnumerator NothingWaitsForItAndNothingNeedsIt()
        {
            _client.Outcomes = null;
            _replies[1] = Spawn("rock") + "\n{\"op\":\"done\",\"outcome\":\"world_changed\"}\n";
            string said = "";
            yield return Ask("a rock", h => said = h);
            Assert.IsNull(said);
            Assert.IsNotNull(_world.Objects.Get("rock"));
        }

        [Test]
        public void WhatWasPutRightIsNoLongerSaidToBeWrong()
        {
            Cursed();
            ExpectFault();
            Play(1, 4, Spawn("boat", "cursed_thing"));
            Play(1, 5, "{\"op\":\"modify\",\"id\":\"boat\",\"tint\":\"#FF0000\"}");
            Assert.AreEqual("failed", Said()["thing:boat"]["did"]);
            Assert.AreEqual("skipped", Said()["modify:boat"]["did"]);
            Play(2, 3, Spawn("boat"));
            Assert.IsEmpty(Said());
            Assert.AreEqual(1, _world.Objects.Matching("boat").Count);
        }

        [Test]
        public void InAnotherConversationNoLineOfTheLastOneCounts()
        {
            Play(1, 4, Spawn("boat", "gizmotron_nobody_has"));
            Assert.AreEqual("1,4", By(Said(2, "a")["thing:boat"]));
            Assert.AreEqual("1,4", By(Said(3, "a")["thing:boat"]));
            // a stop, or a server that had forgotten: it is told of what stands, by another name
            Assert.AreEqual("0,0", By(Said(4, "b")["thing:boat"]));
            Play(4, 2, Spawn("ship", "gizmotron_nobody_has"));
            Assert.AreEqual("0,0", By(Said(5, "b")["thing:boat"]));
            Assert.AreEqual("4,2", By(Said(5, "b")["thing:ship"]));
        }

        [Test]
        public void ALoadSaysWhatBecameOfWhatItPutBack()
        {
            Play(1, 4, Spawn("boat", "gizmotron_nobody_has"));
            _world.ResetEverything(0f);
            Assert.IsEmpty(Said(2, "a"), "it went with everything else");
            Play(0, 0, Spawn("ship", "gizmotron_nobody_has"));
            Assert.AreEqual("instead", Said(3, "b")["thing:ship"]["did"]);
            Assert.AreEqual("0,0", By(Said(3, "b")["thing:ship"]));
        }

        [UnityTest]
        public IEnumerator WhatIsStoodBackIsStillThereByTheLineThatPutItThere()
        {
            Play(1, 6, Spawn("keep", "castle_wall", ",\"place\":\"front\""));
            yield return null;
            _world.Play.Reset("keep");
            yield return null;
            Assert.AreEqual("placed", Said()["thing:keep"]["did"]);
            Assert.AreEqual("1,6", By(Said()["thing:keep"]));
        }

        [Test]
        public void WhatARuleDoesIsNotSaid()
        {
            void Own(string json) { Assert.IsTrue(Statement.TryParse(json, out Statement s), json); _world.ApplyOwn(s); }
            Own(Spawn("rule_spawn_1", "gizmotron_nobody_has"));
            Own("{\"op\":\"modify\",\"id\":\"nobody\",\"tint\":\"#FF0000\"}");
            Assert.IsEmpty(Said());
            Cursed();
            ExpectFault();
            Play(1, 4, Spawn("boat", "cursed_thing"));
            Own("{\"op\":\"modify\",\"id\":\"boat\",\"tint\":\"#FF0000\"}");
            Assert.AreEqual("failed", Said()["thing:boat"]["did"], "it still is not there");
            Own(Spawn("boat"));
            Assert.IsEmpty(Said(), "and now it is");
        }

        [Test]
        public void AScatterThatFoundNoRoomSaysHowManyStand()
        {
            Play(1, 2, "{\"op\":\"scatter\",\"id\":\"town\",\"asset\":\"castle_wall\",\"count\":200,\"radius\":[15,35]}");
            Play(1, 3, "{\"op\":\"scatter\",\"id\":\"grass\",\"asset\":\"fern\",\"count\":20,\"radius\":[5,60]}");
            int stand = _world.Objects.Get("town").Items.Count + _world.Objects.Get("town").Extras.Count;
            Assert.That(stand, Is.InRange(1, 170));
            Assert.AreEqual("placed", Said()["thing:town"]["did"]);
            Assert.AreEqual(stand, Convert.ToInt32(Said()["thing:town"]["stand"]));
            Assert.IsFalse(Said().ContainsKey("thing:grass"));
        }

        [TestCase(10, 9, true)]
        [TestCase(10, 10, false)]
        [TestCase(40, 38, false)]      // a wood is a wood
        [TestCase(40, 30, true)]
        public void OfAFewEachOneThatIsNotThereIsMissed(int count, int stand, bool said)
        {
            Statement s = Statement.Make("scatter", "id", "lights", "asset", "lantern", "count", (double)count);
            object outer = _world.Outcomes.Begin(s);
            _world.Outcomes.Placed(s, "lantern", Library.Asset("lantern"), false, Vector3.zero, null, stand);
            _world.Outcomes.End(outer);
            Assert.AreEqual(said, Said().ContainsKey("thing:lights"));
            if (said) Assert.AreEqual(stand, Convert.ToInt32(Said()["thing:lights"]["stand"]));
        }

        [Test]
        public void ANewLookForWhatStandsIsNoSecondThing()
        {
            Play(1, 2, "{\"op\":\"make\",\"name\":\"skiff_x\",\"parts\":[{\"shape\":\"cube\",\"scale\":[1,1,1]}]}");
            Play(1, 3, Spawn("a", "skiff_x"));
            Play(1, 5, "{\"op\":\"make\",\"name\":\"skiff_x\",\"parts\":[{\"shape\":\"cube\",\"scale\":[1,1,1]},{\"shape\":\"sphere\",\"pos\":[0,1,0],\"scale\":[1,1,1]}]}");
            Assert.IsEmpty(Said());
            Assert.AreEqual(1, _world.Objects.Matching("a").Count);
            Assert.AreEqual("{\"turn\":2,\"played\":[1,5],\"of\":[]}", _world.Outcomes.Header(2, "a"));
        }

        [Test]
        public void HoweverMuchWentWrongItFitsInAHeader()
        {
            Play(1, 1, Spawn("keep", "castle_wall", ",\"place\":\"front\""));
            for (int i = 0; i < 90; i++) Play(1, 2 + i, "{\"op\":\"modify\",\"id\":\"nobody_with_quite_a_long_name_" + i + "\",\"tint\":\"#FF0000\"}");
            string header = _world.Outcomes.Header(2, "a");
            Assert.LessOrEqual(header.Length, Outcomes.MostLetters);
            Assert.AreEqual(1, Convert.ToInt32(Read(header)["more"]), "and it says that there is more");
            Dictionary<string, Dictionary<string, object>> said = Said();
            Assert.Greater(said.Count, 8);
            Assert.IsTrue(said.ContainsKey("modify:nobody_with_quite_a_long_name_89"), "the last first");
            Assert.IsFalse(said.ContainsKey("thing:keep"), "trouble before what only stands elsewhere");
            foreach (int most in new[] { 400, 60, 0, -3000 })
            {
                header = _world.Outcomes.Header(2, "a", most);
                Assert.LessOrEqual(header.Length, Mathf.Max(most, 80));
                Assert.AreEqual(1, Convert.ToInt32(Read(header)["more"]));
            }
        }

        [Test]
        public void AFullWorldSaysSo()
        {
            for (int i = 0; i < ObjectSystem.MaxSpawned; i++) Play(1, 1 + i, Spawn("cube_" + i, "cube", ",\"at\":[" + i % 12 * 2 + ",0," + (6 + i / 12 * 2) + "]"));
            Play(2, 1, Spawn("boat"));
            Assert.AreEqual("skipped", Said()["thing:boat"]["did"]);
            StringAssert.Contains("as many things", (string)Said()["thing:boat"]["why"]);
            Assert.IsNull(_world.Objects.Get("boat"));
        }
    }
}
