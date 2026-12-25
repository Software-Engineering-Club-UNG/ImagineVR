using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What a switch says before it is pressed, and that it clicks only when it has worked (#261).</summary>
    public sealed class PressTests : PlayedWorld
    {
        // a gate that needs three coins, a bell that rings once in two seconds, and a lever for two pulls
        static readonly string[] Three =
        {
            "{'op':'terrain','type':'flat','material':'concrete','t':0.2}",
            "{'op':'var','name':'coins','value':0}", "{'op':'var','name':'opened','value':0}", "{'op':'var','name':'rung','value':0}", "{'op':'var','name':'pulled','value':0}",
            "{'op':'spawn','id':'gate','asset':'push_button','at':[-3,0,2]}", "{'op':'spawn','id':'bell','asset':'push_button','at':[0,0,2]}", "{'op':'spawn','id':'lever','asset':'lever','at':[3,0,2]}",
            "{'op':'spawn','id':'stone','asset':'rock','at':[6,0,2],'solid':true}",
            "{'op':'when','id':'opens','event':'press','target':'gate','if':'coins >= 3','do':[{'act':'add','var':'opened'}]}",
            "{'op':'when','id':'rings','event':'press','target':'bell','cooldown':2,'do':[{'act':'add','var':'rung'}]}",
            "{'op':'when','id':'pulls','event':'press','target':'lever','times':2,'do':[{'act':'add','var':'pulled'}]}"
        };

        PressHint _hint;
        readonly List<string> _heard = new List<string>();

        [SetUp]
        public void SetUp()
        {
            Bare();
            Controllers();
            if (_world.Font == null) _world.Font = TMP_Settings.defaultFontAsset;
            _hint = _rigObject.AddComponent<PressHint>();
            _hint.Init(_rig, right => right);
            _heard.Clear();
            _world.Once += said => { if (said.Text("act") == "sound") _heard.Add(said.Text("name")); };
        }

        [TearDown] public void TearDown() => Sweep();

        void Play(params string[] lines)
        {
            foreach (string line in lines)
            {
                Assert.IsTrue(Statement.TryParse(line.Replace('\'', '"'), out Statement s), line);
                _world.Apply(s);
            }
        }

        IEnumerator Built()
        {
            Play(Three);
            yield return Ground();
            yield return Seconds(0.3f);
            _heard.Clear();
        }

        /// <summary>The right hand, from the user's side, at that thing.</summary>
        IEnumerator Aim(string id, float back = 1.2f)
        {
            Vector3 at = Middle(id), from = at + new Vector3(0f, 0.6f, -back);
            _right.Put(from, Quaternion.LookRotation(at - from));
            yield return Seconds(0.6f);
        }

        IEnumerator Pulls()
        {
            Pull(1f);
            yield return Seconds(0.1f);
            Pull(0f);
            yield return Seconds(0.1f);
        }

        int Count(string counter) => (int)_world.Play.Number(counter);
        string Says => _hint.Shown == null ? null : Regex.Replace(_hint.Shown, "<[^>]*>", "");
        int Clicks => _heard.Count(name => name == "click");
        int Dull => _heard.Count(name => name == "thud");

        [UnityTest]
        public IEnumerator EachSaysWhatAPressWouldComeToAndClicksOnlyWhenItHasWorked()
        {
            yield return Built();

            yield return Aim("gate");
            Assert.AreEqual("Locked", Says);
            StringAssert.DoesNotContain("coin", _hint.Shown, "what is missing is for them to find out");
            yield return Pulls();
            Assert.AreEqual((0, 0, 1), (Count("opened"), Clicks, Dull));
            _world.Play.Set("coins", 3.0);
            yield return Seconds(0.6f);
            Assert.AreEqual("Pull the trigger", Says);
            yield return Pulls();
            Assert.AreEqual((1, 1, 1), (Count("opened"), Clicks, Dull));

            yield return Aim("bell");
            Assert.AreEqual("Pull the trigger", Says);
            yield return Pulls();
            yield return Seconds(0.5f);
            Assert.AreEqual("Not yet", Says);
            yield return Pulls();
            Assert.AreEqual((1, 2, 2), (Count("rung"), Clicks, Dull));
            yield return Seconds(2f);
            Assert.AreEqual("Pull the trigger", Says);
            yield return Pulls();
            Assert.AreEqual((2, 3, 2), (Count("rung"), Clicks, Dull));

            yield return Aim("lever");
            yield return Pulls();
            Assert.AreEqual("Pull the trigger", Says, "it may be pulled once more");
            yield return Pulls();
            yield return Seconds(0.5f);
            Assert.AreEqual("Used up", Says);
            yield return Pulls();
            Assert.AreEqual((2, 5, 3), (Count("pulled"), Clicks, Dull));
        }

        [UnityTest]
        public IEnumerator ToLookAtItUsesNothingUpAndTheWordsGoWithTheHand()
        {
            yield return Built();
            yield return Aim("lever");
            yield return Seconds(3f);
            Assert.AreEqual("Pull the trigger", Says);
            Assert.AreEqual(0, Count("pulled"));
            Assert.IsEmpty(_heard);
            CollectionAssert.IsEmpty((List<object>)_world.Rules.History()["spent"]);
            CollectionAssert.IsEmpty((Dictionary<string, object>)_world.Rules.History()["fired"]);

            yield return Aim("stone");
            Assert.IsNull(Says, "nothing is a switch only because it is there");
            yield return Aim("lever");
            Assert.IsNotNull(Says);
            _right.Put(_right.transform.position, Quaternion.LookRotation(Vector3.up));
            yield return Seconds(0.5f);
            Assert.IsNull(Says, "the hand points elsewhere");
            yield return Aim("lever", 5f);
            Assert.IsNull(Says, "it is out of reach");

            yield return Aim("lever", 2.5f);
            Assert.IsNotNull(Says);
            Vector3 lever = Middle("lever");
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.position = lever + new Vector3(0f, 0.3f, -1.2f);
            wall.transform.localScale = new Vector3(3f, 3f, 0.1f);
            try
            {
                yield return Seconds(0.6f);
                Assert.IsNull(Says, "there is a wall before it");
                yield return Pulls();
                Assert.AreEqual((0, 0, 0), (Count("pulled"), Clicks, Dull));
            }
            finally { UnityEngine.Object.DestroyImmediate(wall); }
        }

        [UnityTest]
        public IEnumerator OneOfSeveralRulesIsEnoughAndOneThatWouldDoNothingIsLocked()
        {
            yield return Built();
            Play("{'op':'when','id':'knocks','event':'press','target':'gate','do':[{'act':'add','var':'rung'}]}");
            yield return Aim("gate");
            Assert.AreEqual("Pull the trigger", Says);
            yield return Pulls();
            Assert.AreEqual((0, 1, 1), (Count("opened"), Count("rung"), Clicks));

            // everything that it would do has a condition of its own, and none of them is met
            Play("{'op':'when','id':'knocks','event':'press','target':'gate','once':true,'do':[{'act':'add','var':'rung','if':'coins >= 1'},{'act':'add','var':'opened','if':'coins >= 2'}]}");
            yield return Seconds(0.6f);
            Assert.AreEqual("Locked", Says);
            yield return Pulls();
            Assert.AreEqual((0, 1, 1, 1), (Count("opened"), Count("rung"), Clicks, Dull));
            _world.Play.Set("coins", 1.0);
            yield return Pulls();
            Assert.AreEqual((0, 2, 2, 1), (Count("opened"), Count("rung"), Clicks, Dull), "it wasn't used up by a press that came to nothing");

            // one that is for another stage, or is switched off, isn't there
            Play("{'op':'when','id':'knocks','event':'press','target':'stone','stage':'later','do':[{'act':'add','var':'rung'}]}");
            yield return Aim("stone");
            Assert.IsNull(Says);
            yield return Aim("bell");
            Assert.IsNotNull(Says);
            _world.Rules.Enable("rings", false);
            yield return Seconds(0.6f);
            Assert.IsNull(Says);
            // a rule about everything makes a switch of nothing, though each can be pressed
            Play("{'op':'when','id':'all','event':'press','target':'any','do':[{'act':'add','var':'pulled'}]}");
            yield return Aim("stone");
            Assert.IsNull(Says);
            yield return Pulls();
            Assert.AreEqual(1, Count("pulled"));
        }

        /// <summary>A wheel of fortune: one in ten wins. It is rolled once for each press, and never for a look.</summary>
        [UnityTest]
        public IEnumerator ChanceHasOneSayAndOnlyWhenItIsPressed()
        {
            yield return Built();
            Play("{'op':'when','id':'opens','event':'press','target':'gate','if':'rand(0,1) < 0.1','do':[{'act':'add','var':'opened'}]}",
                "{'op':'when','id':'rings','event':'press','target':'bell','do':[{'act':'add','var':'rung','if':'rand(0,1) < 0.1'}]}",
                "{'op':'when','id':'pulls','event':'press','target':'lever','if':'coins >= 1 and rand(0,1) < 0.5','do':[{'act':'add','var':'pulled'}]}");
            UnityEngine.Random.InitState(261);
            foreach ((string id, string counter) in new[] { ("gate", "opened"), ("bell", "rung") })
            {
                yield return Aim(id);
                for (int k = 0; k < 72; k++)
                {
                    Assert.AreEqual("Pull the trigger", Says, id + ": what chance will say isn't known before");
                    yield return null;
                }
                Assert.AreEqual(0, Count(counter));
                int dull = 0;
                for (int k = 0; k < 2000; k++)
                {
                    if (_world.Press(_right.transform) != Rules.Press.Works) dull++;
                    if (k % 40 == 39) yield return null;
                }
                Assert.AreEqual(0, dull, id + ": a press that wins nothing is a press");
                Assert.AreEqual(200f, Count(counter), 65f, id + ": of 2000 one in ten");
            }

            // what isn't left to chance is said
            yield return Aim("lever");
            Assert.AreEqual("Locked", Says);
            Assert.AreEqual(Rules.Press.Locked, _world.Press(_right.transform));
            _world.Play.Set("coins", 1.0);
            yield return Seconds(0.6f);
            Assert.AreEqual("Pull the trigger", Says);
        }

        [UnityTest]
        public IEnumerator WhatCanBeRiddenIsGotIntoWhenItsRuleDoesNotFire()
        {
            yield return Built();
            Play("{'op':'spawn','id':'cart','asset':'golf_cart','at':[0,0,8]}", "{'op':'when','id':'honks','event':'press','target':'cart','if':'coins >= 1','do':[{'act':'add','var':'rung'}]}");
            yield return Seconds(0.5f);
            _world.Play.Set("coins", 1.0);
            yield return Aim("cart", 2f);
            Assert.AreEqual("Pull the trigger", Says);
            yield return Pulls();
            Assert.AreEqual((1, 1, false), (Count("rung"), Clicks, _vehicle.Riding), "a rule about it comes first");
            _world.Play.Set("coins", 0.0);
            yield return Seconds(0.6f);
            Assert.IsNull(Says, "it isn't locked: they can get in");
            yield return Pulls();
            Assert.AreEqual((1, 1, 0, true), (Count("rung"), Clicks, Dull, _vehicle.Riding));
        }

        /// <summary>How it looks to whoever stands there: left in $CHECK_OUT/press, to be looked at. The words are over the switch, are seen whole, and cover nothing of it.</summary>
        [UnityTest]
        public IEnumerator TheWordsStandOverTheSwitch()
        {
            Play("{'op':'sky','preset':'morning','t':0.1}");
            yield return Built();
            _rigObject.GetComponentInChildren<Terminal>().gameObject.SetActive(false);      // (it would stand before the bell)
            foreach (string id in new[] { "gate", "bell", "lever" })
            {
                Vector3 at = Middle(id), eyes = new Vector3(at.x + 0.3f, 1.65f, at.z - 1.9f);
                _rig.transform.position = new Vector3(eyes.x, 0f, eyes.z);
                yield return Aim(id);
                _rig.Head.position = eyes;
                yield return null;
                Callout label = UnityEngine.Object.FindObjectsByType<Callout>(FindObjectsSortMode.None).Single();
                Bounds words = label.GetComponentInChildren<TextMeshPro>().GetComponent<Renderer>().bounds, thing = Hittable.All.Single(each => each.Group == id).GetComponent<Collider>().bounds;
                Assert.Greater(words.min.y, thing.max.y, "it is over the " + id);
                Assert.Less(words.max.y - thing.max.y, 0.35f, "and beside it");
                PlayAlongTests.Photo(id, _world, eyes, at + Vector3.up * 0.2f, 70f, folder: "press");
            }
        }
    }
}
