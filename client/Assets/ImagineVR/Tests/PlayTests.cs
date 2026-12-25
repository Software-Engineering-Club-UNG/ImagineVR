using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>The third version of the language in the headset: expressions, counters, rules, stages, zones, parts that move, drive models.</summary>
    public sealed class PlayTests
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
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        static IEnumerator Settle() { for (int i = 0; i < 12; i++) yield return null; }
        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        sealed class Table : IExprHost
        {
            public Dictionary<string, object> Vars = new Dictionary<string, object>();
            public Dictionary<string, object> Answers = new Dictionary<string, object>();
            public object Var(string name) => Vars.TryGetValue(name, out object v) ? v : 0.0;
            double IExprHost.World(string function, IReadOnlyList<string> args) => Answers.TryGetValue(function + "(" + string.Join(",", args) + ")", out object v) ? (double)v : 0.0;
        }

        /// <summary>shared/expr-cases.json: the same answers the server's expr.py gives.</summary>
        [Test]
        public void ExpressionsAgreeWithTheServer()
        {
            string path = Path.Combine(Application.dataPath, "..", "..", "shared", "expr-cases.json");
            var root = MiniJson.ParseObject(File.ReadAllText(path));
            foreach (object item in (List<object>)root["cases"])
            {
                var c = (Dictionary<string, object>)item;
                string text = (string)c["expr"];
                Expr e = Expr.Of(text);
                if (c["want"] == null) { Assert.IsFalse(e.Valid, text); continue; }
                Assert.IsTrue(e.Valid, text);
                var host = new Table();
                if (c.TryGetValue("vars", out object vars)) host.Vars = (Dictionary<string, object>)vars;
                if (c.TryGetValue("world", out object world)) host.Answers = (Dictionary<string, object>)world;
                Assert.AreEqual((double)c["want"], e.Number(host), 1e-6, text);
            }
        }

        /// <summary>Whether something can be true is known before the dice are thrown, as far as it doesn't hang on them.</summary>
        [Test]
        public void WhatIsLeftToChanceIsOpenAndNothingElseIs()
        {
            var host = new Table { Vars = new Dictionary<string, object> { ["coins"] = 2.0 } };
            foreach ((string text, bool chance, bool may) in new[]
                {
                    ("coins >= 3", false, false), ("coins >= 2", false, true), ("rand(0,1) < 0", true, true), ("not rand(0,1) >= 0", true, true), ("coins >= 3 and rand() < 0.5", true, false),
                    ("coins >= 2 and (rand() < 0.5 or coins > 9)", true, true), ("coins >= 3 or rand() < 0.5", true, true), ("coins >= 3 or rand() < 0.5 and coins > 5", true, false),
                    ("max(1, floor(rand(0, 6))) == 7", true, true), ("coins >= 3 +", false, false)
                })
            {
                Expr e = Expr.Of(text);
                Assert.AreEqual((chance, may), (e.Chance, e.May(host)), text);
            }
        }

        [Test]
        public void CountersRulesAndBanners()
        {
            Play("{\"op\":\"var\",\"name\":\"score\",\"value\":0,\"label\":\"Score\"}");
            Play("{\"op\":\"var\",\"name\":\"throws\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"r\",\"event\":\"start\",\"do\":[{\"act\":\"add\",\"var\":\"score\",\"by\":\"2 + 3\"},{\"act\":\"set\",\"var\":\"throws\",\"to\":4}]}");
            Assert.AreEqual(5.0, _world.Play.Number("score"));
            Assert.AreEqual(4.0, _world.Play.Number("throws"));
            Assert.AreEqual(5, _world.Rules.Score, "the old score is the counter `score`");
            StringAssert.Contains("score 5", _world.Play.Header());
        }

        [UnityTest]
        public IEnumerator BecomesFiresOnTheRisingEdgeOnly()
        {
            Play("{\"op\":\"var\",\"name\":\"n\",\"value\":0}");
            Play("{\"op\":\"var\",\"name\":\"hits\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"b\",\"event\":\"becomes\",\"test\":\"n >= 2\",\"do\":[{\"act\":\"add\",\"var\":\"hits\"}]}");
            _world.Play.Set("n", 2.0);
            yield return Settle();
            _world.Play.Set("n", 3.0);
            yield return Settle();
            Assert.AreEqual(1.0, _world.Play.Number("hits"), "still true is not turning true again");
            _world.Play.Set("n", 0.0);
            yield return Settle();
            _world.Play.Set("n", 5.0);
            yield return Settle();
            Assert.AreEqual(2.0, _world.Play.Number("hits"));
        }

        [Test]
        public void StagesRunTheirEnterActionsAndScopeRules()
        {
            Play("{\"op\":\"var\",\"name\":\"x\",\"value\":0}");
            Play("{\"op\":\"stage\",\"id\":\"one\",\"goal\":\"First\",\"first\":true,\"next\":\"two\",\"enter\":[{\"act\":\"set\",\"var\":\"x\",\"to\":1}]}");
            Play("{\"op\":\"stage\",\"id\":\"two\",\"goal\":\"Second\",\"enter\":[{\"act\":\"set\",\"var\":\"x\",\"to\":2}]}");
            Assert.AreEqual("one", _world.Play.Stage);
            Assert.AreEqual(1.0, _world.Play.Number("x"));
            Assert.AreEqual("First", _world.Play.Objective);
            _world.Play.GoStage("next");
            Assert.AreEqual("two", _world.Play.Stage);
            Assert.AreEqual(2.0, _world.Play.Number("x"));
        }

        /// <summary>The stage they are in is taken away: nothing of it goes on, nothing is begun in its place, and what was counted stays.</summary>
        [UnityTest]
        public IEnumerator AStageThatIsTakenAwayNoLongerRunsTheGame()
        {
            Play("{\"op\":\"var\",\"name\":\"begun\",\"value\":0}");
            Play("{\"op\":\"var\",\"name\":\"points\",\"value\":0}");
            Play("{\"op\":\"stage\",\"id\":\"hold\",\"goal\":\"Hold the gate\",\"first\":true,\"timeout\":1,\"fail\":\"lost\",\"enter\":[{\"act\":\"add\",\"var\":\"begun\"}]}");
            Play("{\"op\":\"stage\",\"id\":\"lost\",\"goal\":\"Lost\",\"enter\":[{\"act\":\"add\",\"var\":\"begun\",\"by\":10}]}");
            Play("{\"op\":\"when\",\"id\":\"point\",\"event\":\"lap\",\"stage\":\"hold\",\"do\":[{\"act\":\"add\",\"var\":\"points\"}]}");
            void Lap() => _world.Rules.Fire("lap", _world.Rules.OfPlayer());
            yield return Seconds(0.5f);
            Lap();
            Assert.AreEqual(1.0, _world.Play.Number("points"), "precondition");
            Play("{\"op\":\"remove\",\"id\":\"hold\"}");
            Assert.IsNull(_world.Play.Stage);
            Assert.AreEqual("", _world.Play.Objective);
            StringAssert.DoesNotContain("stage", _world.Play.Header());
            Assert.Less(_world.Play.Number("time"), 0.1, "its clock is not the next one's");
            Lap();
            Assert.AreEqual(1.0, _world.Play.Number("points"), "a rule of that stage, and nothing lost of what it gave");
            yield return Seconds(1.5f);
            Assert.IsNull(_world.Play.Stage, "its time does not run out");
            Assert.AreEqual(1.0, _world.Play.Number("begun"));

            Play("{\"op\":\"stage\",\"id\":\"run\",\"goal\":\"Run\",\"enter\":[{\"act\":\"add\",\"var\":\"begun\",\"by\":100}]}");
            Play("{\"op\":\"stage\",\"id\":\"rest\",\"goal\":\"Rest\",\"enter\":[{\"act\":\"add\",\"var\":\"begun\",\"by\":1000}]}");
            Assert.AreEqual("run", _world.Play.Stage, "the next one that is made begins, and no other after it");
            Assert.AreEqual("Run", _world.Play.Objective);
            Assert.AreEqual(101.0, _world.Play.Number("begun"));
        }

        [UnityTest]
        public IEnumerator WhatElseIsSaidToBeDoneAndTheStageTheyAreInAreNotTakenWithAnother()
        {
            Play("{\"op\":\"stage\",\"id\":\"one\",\"goal\":\"First\",\"first\":true}");
            Play("{\"op\":\"stage\",\"id\":\"two\",\"goal\":\"Second\"}");
            yield return Seconds(0.5f);
            Play("{\"op\":\"remove\",\"id\":\"two\"}");
            Assert.AreEqual("one", _world.Play.Stage, "another was taken away");
            Assert.AreEqual("First", _world.Play.Objective);
            Assert.Greater(_world.Play.Number("time"), 0.4);
            Play("{\"op\":\"hud\",\"objective\":\"Find the key\"}");
            Play("{\"op\":\"remove\",\"id\":\"one\"}");
            Assert.IsNull(_world.Play.Stage);
            Assert.AreEqual("Find the key", _world.Play.Objective, "said since, and not by the stage");
        }

        [UnityTest]
        public IEnumerator ZonesNoticeWhatEntersThem()
        {
            Play("{\"op\":\"var\",\"name\":\"in\",\"value\":0}");
            Play("{\"op\":\"zone\",\"id\":\"cup\",\"at\":[0,0,3],\"radius\":1}");
            Play("{\"op\":\"when\",\"id\":\"z\",\"event\":\"enter\",\"zone\":\"cup\",\"target\":\"player\",\"do\":[{\"act\":\"add\",\"var\":\"in\"}]}");
            yield return Settle();
            Assert.AreEqual(0.0, _world.Play.Number("in"));
            _head.transform.position = new Vector3(0f, 0.5f, 3f);
            yield return Settle();
            Assert.AreEqual(1.0, _world.Play.Number("in"));
        }

        // ------------------------------------------------------------------ shots at the user

        /// <summary>A shot that hangs in the air this far from the user's head.</summary>
        Prop Shot(Vector3 off, float damage, bool hostile = true)
        {
            _world.Props.Fire(_head.transform.position + off, Vector3.forward, Color.red, null, null, damage, hostile);
            Prop shot = _world.Props.All[_world.Props.All.Count - 1];
            shot.Body.isKinematic = true;
            shot.Body.position = shot.transform.position = _head.transform.position + off;
            return shot;
        }

        /// <summary>The same shots, whichever was fired first.</summary>
        List<Prop> Volley(bool reversed, params (Vector3 off, float damage)[] shots)
        {
            var made = new Prop[shots.Length];
            for (int n = 0; n < shots.Length; n++)
            {
                int i = reversed ? shots.Length - 1 - n : n;
                made[i] = Shot(shots[i].off, shots[i].damage);
            }
            return new List<Prop>(made);
        }

        void CountBlows(int health)
        {
            foreach (string name in new[] { "blows", "deaths" }) Play("{\"op\":\"var\",\"name\":\"" + name + "\",\"value\":0}");
            Play("{\"op\":\"player\",\"health\":" + health + "}");
            Play("{\"op\":\"when\",\"id\":\"blow\",\"event\":\"hurt\",\"target\":\"player\",\"do\":[{\"act\":\"add\",\"var\":\"blows\"},{\"act\":\"say\",\"text\":\"ow\"}]}");
            Play("{\"op\":\"when\",\"id\":\"death\",\"event\":\"die\",\"target\":\"player\",\"do\":[{\"act\":\"add\",\"var\":\"deaths\"}]}");
        }

        [UnityTest]
        public IEnumerator EveryShotThatReachesTheUserInAFrameHurtsThemOnce([Values(false, true)] bool reversed)
        {
            CountBlows(100);
            Prop theirs = Shot(new Vector3(0f, 0.1f, 0.1f), 50f, false), wide = Shot(new Vector3(0f, 0f, 1f), 50f);
            List<Prop> shots = Volley(reversed, (new Vector3(0.2f, 0f, 0f), 10f), (new Vector3(-0.1f, 0f, 0.25f), 25f));
            yield return null;
            yield return null;
            for (int look = 0; look < 2; look++)
            {
                Assert.AreEqual(65f, _world.Play.PlayerHealth, 0.01f);
                Assert.AreEqual(2.0, _world.Play.Number("blows"));
                Assert.IsTrue(shots.TrueForAll(shot => shot == null), "both are spent");
                Assert.IsTrue(theirs != null && wide != null, "one was their own, and one has not reached them");
                yield return Seconds(0.3f);
            }
        }

        [UnityTest]
        public IEnumerator AVolleyKillsTheUserOnceAndIsSpent([Values(false, true)] bool reversed)
        {
            CountBlows(30);
            List<Prop> shots = Volley(reversed, (new Vector3(0.4f, 0f, 0f), 40f), (new Vector3(0f, 0f, 0.3f), 25f), (new Vector3(0f, 0.1f, 0f), 20f));
            yield return null;
            yield return null;
            Assert.AreEqual(0f, _world.Play.PlayerHealth);
            Assert.AreEqual(1.0, _world.Play.Number("deaths"));
            Assert.AreEqual(2.0, _world.Play.Number("blows"), "the nearest first: the second was the last they felt, whichever was fired first");
            Assert.IsTrue(shots.TrueForAll(shot => shot == null));
            yield return Seconds(3f);
            Assert.AreEqual(30f, _world.Play.PlayerHealth, 0.01f, "up again, and nothing left to hit them");
            Assert.AreEqual(1.0, _world.Play.Number("deaths"));
        }

        /// <summary>A blow whose rule deals another is one death, and not one for each.</summary>
        [Test]
        public void ABlowThatBringsOnTheLastIsOneDeath()
        {
            CountBlows(30);
            Play("{\"op\":\"when\",\"id\":\"more\",\"event\":\"hurt\",\"target\":\"player\",\"times\":1,\"do\":[{\"act\":\"damage\",\"who\":\"player\",\"amount\":50}]}");
            _world.Play.HurtPlayer(10f, Vector3.zero);
            Assert.AreEqual(1.0, _world.Play.Number("deaths"));
        }

        /// <summary>What a blow sets off may take the other shots away, or the whole place.</summary>
        [UnityTest]
        public IEnumerator AShotTakenAwayByWhatAnotherSetOffDoesNotHit([Values(false, true)] bool reversed, [Values(false, true)] bool everything)
        {
            CountBlows(100);
            List<Prop> shots = Volley(reversed, (new Vector3(0f, 0f, 0.1f), 10f), (new Vector3(0.3f, 0f, 0f), 25f));
            Prop wide = Shot(new Vector3(0f, 0f, 1f), 50f);
            int said = 0;
            void Take(string text)
            {
                said++;
                if (!everything) { _world.Props.Destroy(shots[1]); return; }
                _world.ResetEverything(0.1f);
                Play("{\"op\":\"when\",\"id\":\"death\",\"event\":\"die\",\"target\":\"player\",\"do\":[{\"act\":\"add\",\"var\":\"deaths\"}]}");
            }
            _world.Happened += Take;
            yield return null;
            yield return Seconds(0.3f);
            _world.Happened -= Take;
            Assert.AreEqual(1, said);
            Assert.IsTrue(shots.TrueForAll(shot => shot == null));
            Assert.AreEqual(0.0, _world.Play.Number("deaths"));
            if (everything) { Assert.AreEqual(0f, _world.Play.PlayerMax, "the new place has no health in it"); yield break; }
            Assert.AreEqual(90f, _world.Play.PlayerHealth, 0.01f, "the nearer, and not the other");
            Assert.IsTrue(wide != null);
        }

        [Test]
        public void MovingPartsAreCapturedAroundTheirPivots()
        {
            Play("{\"op\":\"make\",\"name\":\"cart\",\"kind\":\"vehicle\",\"parts\":[{\"shape\":\"cube\",\"position\":[0,0.6,0],\"scale\":[1.6,0.6,3]},{\"shape\":\"cylinder\",\"position\":[0.8,0.3,1],\"rotation\":[0,0,90],\"scale\":[0.6,0.2,0.6],\"role\":\"wheel\",\"mirror\":\"x\"}]}");
            AssetDef cart = Library.Asset("cart");
            Assert.IsNotNull(cart);
            Mesh full = cart.Mesh;
            Assert.AreEqual(2, cart.Parts.Count, "each wheel of a mirrored pair is its own piece");
            Assert.AreEqual(0.8f, Mathf.Abs(cart.Parts[0].Pivot.x), 0.01f);
            Assert.Less(cart.BodyMesh.vertexCount, full.vertexCount, "the body is everything but the wheels");
            Assert.AreEqual("car", DriveModel.KindFor(cart));
        }

        [Test]
        public void ACarAcceleratesTurnsAndBrakes()
        {
            Play("{\"op\":\"make\",\"name\":\"box_car\",\"kind\":\"vehicle\",\"parts\":[{\"shape\":\"cube\",\"position\":[0,0.6,0],\"scale\":[1.8,1,4.2]}]}");
            var model = new DriveModel("car", Library.Asset("box_car"), 1f);
            var gas = new DriveInput { Throttle = 1f };
            for (int i = 0; i < 120; i++) model.Step(1f / 60f, gas, Vector3.forward, 1f, 0f, out _, out _);
            Assert.Greater(model.Speed, 5f, "two seconds of throttle");
            var turnRight = new DriveInput { Throttle = 0.5f, Steer = 1f };
            float turned = 0f;
            for (int i = 0; i < 60; i++) { model.Step(1f / 60f, turnRight, Vector3.forward, 1f, 0f, out float t, out _); turned += t; }
            Assert.Greater(turned, 10f, "steering right turns it right");
            var brake = new DriveInput { Brake = 1f };
            for (int i = 0; i < 180; i++) model.Step(1f / 60f, brake, Vector3.forward, 1f, 0f, out _, out _);
            Assert.LessOrEqual(model.Speed, 0.5f, "and it stops, then backs up slowly");
        }

        [Test]
        public void APlaneNeedsSpeedToFly()
        {
            Play("{\"op\":\"make\",\"name\":\"box_plane\",\"kind\":\"flyer\",\"parts\":[{\"shape\":\"cube\",\"position\":[0,1,0],\"scale\":[8,0.3,6]}]}");
            var model = new DriveModel("plane", Library.Asset("box_plane"), 1f);
            var pull = new DriveInput { Pitch = -1f, ThrottleAxis = 1f };
            model.Step(0.1f, pull, Vector3.forward, 1f, 0f, out _, out _);
            Assert.IsFalse(model.Airborne, "not from a standstill");
            for (int i = 0; i < 1200 && !model.Airborne; i++) model.Step(1f / 60f, pull, Vector3.forward, 1f, 0f, out _, out _);
            Assert.IsTrue(model.Airborne, "but once fast enough, pulling back lifts it");
        }
    }
}
