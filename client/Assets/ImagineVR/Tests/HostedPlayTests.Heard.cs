using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What was heard is before them, and nothing is built of it before they say so (#185): the card, and what each button is for while it is there.</summary>
    public sealed partial class HostedPlayTests
    {
        Mouse _mouse;
        HostedDraft _draft;
        List<string> _did;
        List<HostedAct> _acts;

        [TearDown]
        public void NoMouse()
        {
            if (_mouse != null) InputSystem.RemoveDevice(_mouse);
            _mouse = null;
        }

        /// <summary>They wear a headset, both hands are seen, and what they choose is written down.</summary>
        void Wears()
        {
            _rig.enabled = false;       // it would find that there is no headset
            typeof(Rig).GetField("<XrActive>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_rig, true);
            foreach (Transform hand in new[] { _rig.LeftHand, _rig.RightHand }) hand.GetComponent<Rigidbody>().interpolation = RigidbodyInterpolation.None;     // it is where it is put
            _mouse = InputSystem.AddDevice<Mouse>();
            _play.Wearing(true, true, true, true, true);
            (_draft, _did, _acts) = (null, new List<string>(), new List<HostedAct>());
            _play.Draft = () => _draft;
            _play.Builds = draft => { _did.Add("build " + draft.Text); _draft = null; return Second; };
            _play.LetsGo = draft => { _did.Add("no"); _draft = null; };
            _play.Speaks = (wav, _) => { _did.Add("say"); return First; };
            _play.Acts = (what, fields) => { _acts.Add(new HostedAct { Do = what, G = 1, Number = _acts.Count + 1 }); return _acts.Last(); };
            Points(null, true);
            Points(null, false);
        }

        /// <summary>What they said comes back in words, and waits.</summary>
        void Heard(string words, bool unsure = false)
        {
            _play.Say(new byte[44]);
            _did.Clear();
            _play.Hears(Tells(First, "transcript", words));
            _play.Hears(Is(First, "stopped", unsure ? "unsure" : "check", false));
            _draft = new HostedDraft { Request = First, Text = words, Unsure = unsure, Message = "I'm not sure that I heard that right." };
        }

        IEnumerator Waits(float seconds) { for (float until = Time.unscaledTime + seconds; Time.unscaledTime < until;) yield return Frames(1); }

        /// <summary>Until all is there that has been told so far.</summary>
        IEnumerator Printing() => PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return !_play.Terminal.Printing; }, "all is printed");

        Transform Card => _play.Terminal.transform.Find("What was heard");
        bool Asked => Card.gameObject.activeInHierarchy;
        string OnCard(string name) => Card.GetComponentsInChildren<TextMeshProUGUI>(true).First(each => each.name == name).text;

        /// <summary>That hand points at what has that name on the card, or, with none, at the ground before them.</summary>
        void Points(string at, bool right = true)
        {
            Transform hand = right ? _rig.RightHand : _rig.LeftHand, head = _rig.Head;
            hand.position = head.position + head.right * (right ? 0.25f : -0.25f) - Vector3.up * 0.4f + head.forward * 0.3f;
            var there = at != null ? (RectTransform)Card.Find(at) : null;
            hand.rotation = Quaternion.LookRotation(there != null ? there.TransformPoint(there.rect.center) - hand.position : head.forward - Vector3.up * 2f);
        }

        IEnumerator Pulls(bool on)
        {
            InputSystem.QueueStateEvent(_mouse, new MouseState().WithButton(MouseButton.Left, on));
            yield return Frames(3);
        }

        IEnumerator Pull() { yield return Pulls(true); yield return Pulls(false); }

        /// <summary>That is in the right hand, as the Mac says, and stays there as long as E is down.</summary>
        IEnumerator Holds(string id)
        {
            Prop thing = _play.Follower.World.Props.All.Single(p => p.GroupId == id);
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.E));
            yield return Frames(3);
            Commit("c", "set", "i", (double)thing.Number, "held", "r");
            yield return PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return _rig.RightGrabber.Held == thing; }, id + " is in the hand");
            yield return Frames(2);
            _acts.Clear();
        }

        const string Place = "{'op':'sky','preset':'clear_noon','t':0.1}", Ground = "{'op':'terrain','type':'flat','material':'grass','t':0.1}";

        [UnityTest]
        public IEnumerator WhatWasHeardIsBuiltWhenTheySaySoAndOnce()
        {
            yield return Enters(Place, Ground);
            Wears();
            yield return Waits(0.5f);
            Assert.IsFalse(Asked);

            // where it will be; and a trigger that is held as it comes
            Heard("put fifteen trees by the door");
            yield return Frames(2);
            Assert.IsTrue(Asked);
            Assert.AreEqual(("I heard", "put fifteen trees by the door"), (OnCard("Title"), OnCard("Words")));
            Points("Build it");
            _draft = null;
            yield return Frames(2);
            Assert.IsFalse(Asked);
            yield return Pulls(true);
            Heard("put fifteen trees by the door");
            yield return Waits(0.8f);
            Assert.IsTrue(Asked);
            yield return Pulls(false);
            Assert.IsEmpty(_did, "that pull was for something else");
            Assert.AreEqual(TerminalState.Ready, _play.Terminal.State, "nothing is going on");
            yield return Printing();
            StringAssert.DoesNotContain("Stopped", Printed());
            StringAssert.DoesNotContain("billed", Printed());

            // as soon as it came nothing is chosen either
            _draft = null;
            yield return Frames(2);
            Heard("put fifteen trees by the door");
            yield return Frames(1);
            Assert.IsTrue(Asked);
            yield return Pull();
            Assert.IsEmpty(_did, "nobody has read it yet");
            yield return Waits(0.5f);
            Assert.IsTrue(Asked);

            yield return Pull();
            CollectionAssert.AreEqual(new[] { "build put fifteen trees by the door" }, _did);
            Assert.IsFalse(Asked);
            Assert.AreEqual(TerminalState.Thinking, _play.Terminal.State);
            yield return Pull();
            Assert.AreEqual((1, 0), (_did.Count, _acts.Count), "pressed twice is once");
            _play.Hears(Is(Second, "building"));
            yield return Frames(2);
            Assert.AreEqual(TerminalState.Building, _play.Terminal.State);
            _play.Hears(Is(Second, "done"));
            yield return Frames(2);
            Assert.AreEqual(TerminalState.Ready, _play.Terminal.State);

            // it can't be sent just now: it is still there, and they are told
            Heard("a red boat");
            _play.Builds = draft => null;
            yield return Waits(0.5f);
            yield return Pull();
            Assert.IsTrue(Asked);
            yield return Reads("That could not be sent just now. Try again in a moment.");

            // and the two other choices are one: it is not built
            foreach (string choice in new[] { "Say it again", "Never mind" })
            {
                Heard("a red boat");
                yield return Waits(0.5f);
                Points(choice, false);
                Points(choice);
                yield return Frames(2);
                yield return Pull();
                CollectionAssert.AreEqual(new[] { "no" }, _did, choice);
                Assert.IsFalse(Asked);
                Assert.IsTrue(_play.Voice.enabled);
            }
            yield return Reads("Not built.");
        }

        [UnityTest]
        public IEnumerator WhileItIsThereTheButtonIsForItAndForNothingElse([Values("ducks", "a brush", "a ride")] string and)
        {
            yield return Enters(Place, Ground, and == "a ride" ? "{'op':'ride','asset':'golf_cart'}" : "{'op':'give','id':'brush','asset':'paintbrush'}");
            Wears();
            yield return Frames(3);
            Key[] held = and == "a brush" ? new[] { Key.E } : new Key[0];
            int away = 0;
            _play.SendsAway = () => away++;
            _play.WatchLabel = "MAC WATCH + MISCHIEF";
            string Badge() => _rig.Head.GetComponentsInChildren<TextMeshPro>().Single(each => each.name == "Watch indicator").text;
            if (and == "ducks") _play.Sees(Sent(Effect.Ducks, 0, new Vector3(-1.4f, 0f, 3.4f), new Vector3(2.6f, 0f, 3.4f)), 0f, null);
            if (and == "a brush") yield return Holds("brush");
            if (and == "a ride") Assert.IsTrue(_play.Follower.Riding.HasValue, "precondition");
            IEnumerator PressesB()
            {
                InputSystem.QueueStateEvent(_keys, new KeyboardState(held.Append(Key.B).ToArray()));
                yield return Frames(2);
                InputSystem.QueueStateEvent(_keys, new KeyboardState(held));
                yield return Frames(2);
            }
            if (and == "ducks")
            {
                // what was pressed as the card came was meant for them
                Heard("a red boat");
                yield return Frames(1);
                Assert.IsTrue(Asked);
                yield return PressesB();
                Assert.AreEqual((true, 0, 1, 0), (Asked, _did.Count, away, _play.Along.Count));
                _draft = null;
                away = 0;
                yield return Frames(2);
                _play.Sees(Sent(Effect.Ducks, 0, new Vector3(-1.4f, 0f, 3.4f), new Vector3(2.6f, 0f, 3.4f)), 0f, null);
            }
            Heard("put fifteen trees by the door");
            yield return Waits(0.6f);
            Assert.IsTrue(Asked);
            if (and == "ducks") Assert.AreEqual("Ducks from the Mac\nMAC WATCH + MISCHIEF", Badge(), "it says of the button what is not so");
            yield return PressesB();
            Assert.IsFalse(Asked);
            CollectionAssert.AreEqual(new[] { "no" }, _did);
            Assert.AreEqual((0, 0), (away, _acts.Count), "it did something else as well");
            Assert.AreEqual(and == "ducks" ? 1 : 0, _play.Along.Count);
            Assert.AreEqual(and == "a ride", _play.Follower.Riding.HasValue);

            // and then it is again for what it was
            if (and == "ducks") Assert.AreEqual("Ducks from the Mac · B sends that away\nMAC WATCH + MISCHIEF", Badge());
            yield return PressesB();
            Assert.AreEqual((1, and == "ducks" ? 1 : 0, and == "a brush" ? 1 : 0), (_did.Count, away, _acts.Count(each => each.Do == "colour")));
        }

        [UnityTest]
        public IEnumerator AToolGoesOnAsAlwaysUnlessItPointsAtTheCard()
        {
            yield return Enters(Place, Ground, "{'op':'give','id':'brush','asset':'paintbrush'}");
            Wears();
            yield return Frames(3);
            yield return Holds("brush");
            Heard("put fifteen trees by the door");
            yield return Waits(0.6f);
            yield return Pull();
            CollectionAssert.AreEqual(new[] { "use", "use" }, _acts.Select(each => each.Do), "it paints, whatever is before them");
            Assert.AreEqual(0, _did.Count);

            // at the words, where there is nothing to choose, and at a choice
            _acts.Clear();
            foreach (string at in new[] { "Words", "Build it" })
            {
                Points(at);
                yield return Frames(2);
                yield return Pulls(true);
                Assert.AreEqual(0f, _play.Wearing(true, true, true, true, true).Right.Trigger, "the Mac's world has it as pulled");
                yield return Pulls(false);
                Assert.AreEqual((0, at == "Words" ? 0 : 1), (_acts.Count, _did.Count), at);
            }
            Assert.AreEqual("build put fifteen trees by the door", _did[0]);
            Points(null);
            yield return Pulls(true);
            Assert.AreEqual(1f, _play.Wearing(true, true, true, true, true).Right.Trigger);
            yield return Pulls(false);
            CollectionAssert.AreEqual(new[] { "use", "use" }, _acts.Select(each => each.Do), "and afterwards it is a brush again");
        }

        [UnityTest]
        public IEnumerator WhoJustSpeaksSaysItAgain()
        {
            var ear = (FakeEar)Ear.Here;
            yield return Enters(Place, Ground);
            Wears();
            yield return Waits(0.3f);
            bool Rings() => Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None).Any(each => each.isPlaying && each.clip == Sfx.Get("blip"));
            Heard("put fifty trees by the door");
            yield return Frames(2);
            Assert.IsTrue(Asked && Rings());
            yield return PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return !Rings(); }, "it is quiet");
            IEnumerator Speaks(float seconds)
            {
                InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.Space));
                yield return Frames(2);
                Assert.IsTrue(_play.Voice.Recording);
                Assert.IsFalse(Asked, "it is in the way of who speaks");
                for (float until = Time.time + seconds; Time.time < until;) { ear.Hears(0.05f, FakeEar.Speech()); yield return Frames(1); }
                InputSystem.QueueStateEvent(_keys, new KeyboardState());
                yield return Frames(2);
            }
            yield return Speaks(0.05f);
            Assert.IsTrue(Asked, "a button that was only touched is no answer");
            Assert.IsFalse(Rings(), "it rings once");
            Assert.IsEmpty(_did);
            yield return Speaks(0.6f);
            CollectionAssert.AreEqual(new[] { "no", "say" }, _did);
            Assert.IsFalse(Asked);
            yield return Reads("Not built.");

            // one that comes while they speak of something else is not what they say again
            _did.Clear();
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.Space));
            yield return Frames(2);
            _draft = new HostedDraft { Request = Second, Text = "a red boat" };
            for (float until = Time.time + 0.6f; Time.time < until;) { ear.Hears(0.05f, FakeEar.Speech()); yield return Frames(1); }
            InputSystem.QueueStateEvent(_keys, new KeyboardState());
            yield return Frames(3);
            CollectionAssert.AreEqual(new[] { "say" }, _did);
            Assert.IsTrue(Asked);
        }

        [UnityTest]
        public IEnumerator WhatIsVoidGoesWithOneSentence()
        {
            yield return Enters(Place, Ground);
            Wears();
            Heard("put fifteen trees by the door");
            yield return Waits(1f);
            Assert.IsTrue(Asked, "it waits as long as it may");
            _draft = null;
            _play.Hears(new WishNotice { Request = First, State = "failed", Code = "stale", Message = HostedWishes.Stale, MayHaveCost = false });
            yield return Frames(2);
            Assert.IsFalse(Asked);
            yield return Reads("That was not built: too much has happened since. Say it again.");
            yield return Printing();
            StringAssert.DoesNotContain("billed", Printed());

            // nor is it before them while the panel is
            Heard("a red boat");
            yield return Frames(3);
            Assert.IsTrue(Asked);
            yield return Frames(3, false);
            Assert.IsFalse(Asked);
            yield return Frames(3);
            Assert.IsTrue(Asked, "it has waited");
            _play.Forget();
            Assert.IsFalse(Asked, "another place, and nothing of the last");
        }

        [UnityTest]
        public IEnumerator AllOfItCanBeRead()
        {
            yield return Enters(Place, Ground, "{'op':'spawn','id':'man','asset':'snowman','at':[-1.6,0,5]}", "{'op':'spawn','id':'dog','asset':'dog','at':[2,0,5]}");
            Wears();
            yield return Waits(0.6f);
            void Fits()
            {
                Canvas.ForceUpdateCanvases();
                foreach (TextMeshProUGUI each in Card.GetComponentsInChildren<TextMeshProUGUI>())
                {
                    each.ForceMeshUpdate();
                    Assert.IsFalse(each.isTextTruncated, each.name + " is cut off: " + each.text);
                    Assert.LessOrEqual(each.name == "Words" ? 1 : each.textInfo.lineCount, 1, each.name + " is more than one line");
                }
            }
            Heard("put fifteen trees by the door");
            yield return Waits(1.2f);
            Points("Build it");
            yield return Frames(3);
            Fits();
            Photo("1-open", "heard");
            _play.Terminal.SetCollapsed(true);
            Points(null);
            yield return Waits(1.5f);
            Fits();
            Photo("2-tucked-away", "heard");
            _draft = null;
            yield return Frames(2);
            Heard("a <b>tall</b> lighthouse with a red door, and a little boat beside it that I can sail to the island", true);
            yield return Waits(0.6f);
            Points("Never mind");
            yield return Waits(0.6f);
            Fits();
            Photo("3-unsure", "heard");
            _draft = null;
            yield return Frames(2);
            string words = "";
            while (words.Length < HostedWishes.Letters) words += "and then a garden with an apple tree and a bench, ";
            Heard(words.Substring(0, HostedWishes.Letters));
            yield return Waits(0.6f);
            Fits();
            Photo("4-longest", "heard");
        }
    }
}
