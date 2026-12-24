using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// What a held thing says it does when asked (HeldHelp): in a headset, menu held and the trigger of its hand pulled,
    /// which uses nothing. The label follows the thing and its state, and goes when it leaves the hand.
    /// </summary>
    public sealed class HelpTests : PlayedWorld
    {
        const string Scan = "Pull the trigger to scan what it points at, within 20 metres.\nRelease to drop or throw it.";
        const string On = "Pull the trigger to turn it on.\nRelease to drop or throw it.";
        const string Off = "Pull the trigger to turn it off.\nRelease to drop or throw it.";
        HeldHelp _help;

        [SetUp] public void SetUp()
        {
            Bare(); Controllers();
            if (_world.Font == null) _world.Font = TMP_Settings.defaultFontAsset;   // labels are made with a font, as in the app
            _help = _rigObject.AddComponent<HeldHelp>();
            _help.Init(_rig);
        }
        [TearDown] public void TearDown() => Sweep();

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        void Floor() => Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");

        int Uses(string id) => (int)Math.Round(_world.Play.Number("uses_" + id));

        /// <summary>A thing given, and taken into a hand. Its uses are counted in `uses_` + id, unless `counted` is false.</summary>
        IEnumerator Holding(string asset, string id = "thing", bool counted = true, bool left = false)
        {
            Play("{\"op\":\"give\",\"id\":\"" + id + "\",\"asset\":\"" + asset + "\"}");
            if (counted)
            {
                Play("{\"op\":\"var\",\"name\":\"uses_" + id + "\",\"value\":0}");
                Play("{\"op\":\"when\",\"id\":\"count_" + id + "\",\"event\":\"use\",\"target\":\"" + id + "\",\"do\":[{\"act\":\"add\",\"var\":\"uses_" + id + "\"}]}");
            }
            yield return Ground();
            yield return Seconds(1f);
            yield return left ? TakeLeft(Only(id)) : Take(Only(id));
        }

        /// <summary>The left hand put to something loose and closed on it (Take does the same for the right).</summary>
        IEnumerator TakeLeft(Prop prop)
        {
            Assert.IsNotNull(prop, "nothing to take");
            for (int go = 0; go < 4; go++)
            {
                Grip(false, false);
                yield return null;
                Vector3 at = prop.Shape.bounds.center + Vector3.up * (prop.Shape.bounds.extents.y + 0.09f);
                _left.Put(at, Quaternion.LookRotation(prop.Shape.bounds.center - at));
                Grip(true, false);
                yield return Until(() => _rig.LeftGrabber.Held != null, 0.3f);
                if (_rig.LeftGrabber.Held == prop) break;
                Assert.IsTrue(_rig.LeftGrabber.Held != null && go < 3, "the left hand took " + (_rig.LeftGrabber.Held != null ? _rig.LeftGrabber.Held.GroupId : "nothing") + ", not " + prop.GroupId);
                yield return Seconds(0.3f);
            }
            yield return Seconds(0.3f);
        }

        /// <summary>Asked about what is in the hands.</summary>
        IEnumerator Ask() => ClickStick();

        [UnityTest]
        public IEnumerator TheScannerSaysItsRangeAndAskingScansNothing()
        {
            Floor();
            yield return Holding("scanner", "scope");
            yield return Ask();
            Assert.AreEqual(Scan, _help.Shown(true));
            Assert.AreEqual(0, Uses("scope"), "asking is not using");
        }

        [UnityTest]
        public IEnumerator TheWelderSaysItIsContinuousAndAskingWeldsNothing()
        {
            Floor();
            yield return Holding("welding_torch", "torch");
            yield return Ask();
            Assert.AreEqual("Hold the trigger to weld continuously.\nIt strikes what is within 1.6 metres while held.", _help.Shown(true));
            Assert.AreEqual(0, Uses("torch"));
        }

        [UnityTest]
        public IEnumerator ALightSaysWhatItsNextPullDoesAndTheLabelChangesWithIt()
        {
            Floor();
            yield return Holding("tactical_flashlight", "lamp");
            yield return Ask();
            Assert.AreEqual(On, _help.Shown(true), "before the toggle");
            yield return Click();
            Assert.AreEqual(1, Uses("lamp"), "the pull turned it on");
            Assert.AreEqual(Off, _help.Shown(true), "after the toggle, the same label says the next pull turns it off");
            yield return Seconds(0.4f);
            yield return Ask();
            Assert.IsNull(_help.Shown(true), "asked again, it is put away");
            Assert.AreEqual(1, Uses("lamp"));
        }

        [UnityTest]
        public IEnumerator ADrinkSaysHowManyServingsAreLeft()
        {
            Floor();
            yield return Holding("soda_can", "can");
            yield return Ask();
            Assert.AreEqual("Pull the trigger to take a sip: 3 servings left.\nRelease to drop or throw it.", _help.Shown(true));
            for (int sip = 0; sip < 3; sip++) { yield return Seconds(0.4f); yield return Click(); }
            Assert.AreEqual(3, Uses("can"));
            Assert.AreEqual("It is empty.\nRelease to drop or throw it.", _help.Shown(true));
        }

        [UnityTest]
        public IEnumerator AnUnknownMadeThingGetsATruthfulLine()
        {
            Play("{\"op\":\"make\",\"name\":\"bent_pipe\",\"kind\":\"thing\",\"parts\":[{\"shape\":\"cube\",\"at\":[0,0.3,0],\"scale\":[0.1,0.6,0.1],\"color\":\"#886644\"}]}");
            Floor();
            yield return Holding("bent_pipe", "pipe", false);
            yield return Ask();
            Assert.AreEqual("Release to put it down, or throw it.", _help.Shown(true));
        }

        [UnityTest]
        public IEnumerator AMadeThingWithAUseRuleSaysTheTriggerUsesIt()
        {
            Play("{\"op\":\"make\",\"name\":\"bell_block\",\"kind\":\"thing\",\"parts\":[{\"shape\":\"cube\",\"at\":[0,0.3,0],\"scale\":[0.4,0.6,0.4],\"color\":\"#667788\"}]}");
            Floor();
            yield return Holding("bell_block", "block");
            yield return Ask();
            Assert.AreEqual("Pull the trigger to use it.\nRelease to drop or throw it.", _help.Shown(true));
            Assert.AreEqual(0, Uses("block"), "asking is not using");
        }

        [UnityTest]
        public IEnumerator AMadeWeaponSaysItFiresAsItsFireEveryWorks([Values(false, true)] bool auto)
        {
            Play("{\"op\":\"make\",\"name\":\"pop_gun\",\"kind\":\"tool\",\"parts\":[{\"shape\":\"cube\",\"at\":[0,0,0],\"scale\":[0.1,0.1,0.6],\"color\":\"#334455\"}]," +
                 "\"fires\":{\"sound\":\"zap\",\"every\":0.25,\"auto\":" + (auto ? "true" : "false") + "}}");
            Floor();
            yield return Holding("pop_gun", "pop", false);
            int shots = Every("shot").Count;
            yield return Ask();
            Assert.AreEqual(auto ? "Hold the trigger to keep firing, one shot every 0.25 seconds.\nRelease to drop or throw it."
                                 : "Pull the trigger to fire one shot.\nEach new pull fires, no faster than every 0.25 seconds.", _help.Shown(true));
            Assert.AreEqual(shots, Every("shot").Count, "asking fires nothing");
            Pull(1f);
            yield return Seconds(0.6f);
            Pull(0f);
            yield return Seconds(0.2f);
            Assert.Greater(Every("shot").Count, shots, "and the trigger does fire it");
        }

        [UnityTest]
        public IEnumerator AskingWhileTheGunIsFiredNeitherFiresNorHoldsItUp()
        {
            Floor();
            yield return Holding("compact_pistol", "pistol");
            int shots = Every("shot").Count;
            yield return Ask();
            yield return Seconds(0.2f);
            Assert.IsNotNull(_help.Shown(true), "asked");
            Assert.AreEqual(shots, Every("shot").Count, "no shot");
            Assert.AreEqual(0, Uses("pistol"));
            yield return Click();
            Assert.AreEqual(shots + 1, Every("shot").Count, "and it still fires when it is pulled");
        }

        [UnityTest]
        public IEnumerator WhatIsForSwingingSaysSo([Values("sword", "own")] string which)
        {
            if (which == "own") Play("{\"op\":\"make\",\"name\":\"own\",\"kind\":\"tool\",\"parts\":[{\"shape\":\"cube\",\"at\":[0,0.4,0],\"scale\":[0.05,0.8,0.05],\"color\":\"#99AABB\"}]}");
            Floor();
            yield return Holding(which, "blade", false);
            yield return Ask();
            Assert.AreEqual("Swing it to knock someone down or strike things.\nRelease to drop or throw it.", _help.Shown(true));
        }

        [UnityTest]
        public IEnumerator TwoThingsHeldAtOnceGetOneLabelEach()
        {
            Floor();
            yield return Holding("scanner", "scope");
            yield return Holding("tactical_flashlight", "lamp", true, true);
            Assert.IsNull(_help.Shown(true) ?? _help.Shown(false), "precondition");
            yield return Ask();
            Assert.AreEqual(Scan, _help.Shown(true));
            Assert.AreEqual(On, _help.Shown(false));
            yield return Ask();
            Assert.IsNull(_help.Shown(true) ?? _help.Shown(false), "put away by asking again");
        }

        [UnityTest]
        public IEnumerator TheLabelGoesWhenItIsDropped()
        {
            Floor();
            yield return Holding("scanner", "scope");
            yield return Ask();
            Assert.IsNotNull(_help.Shown(true), "precondition");
            Grip(false);
            yield return Seconds(0.2f);
            Assert.IsNull(_rig.RightGrabber.Held, "precondition: let go");
            Assert.IsNull(_help.Shown(true));
        }

        [UnityTest]
        public IEnumerator TheLabelGoesWhenItIsThrown()
        {
            Floor();
            yield return Holding("scanner", "scope");
            yield return Ask();
            Assert.IsNotNull(_help.Shown(true), "precondition");
            Vector3 from = _rig.RightHand.position;
            for (int i = 0; i < 12; i++)
            {
                Hand(from + Vector3.forward * (0.06f * i), from + Vector3.forward * (0.06f * i + 1f));
                yield return null;
            }
            Grip(false);
            yield return Seconds(0.2f);
            Assert.IsTrue(Only("scope").Thrown, "precondition: it was thrown");
            Assert.IsNull(_help.Shown(true));
        }

        [UnityTest]
        public IEnumerator TheLabelGoesWhenTheOtherHandTakesIt()
        {
            Floor();
            yield return Holding("scanner", "scope");
            yield return Ask();
            Assert.IsNotNull(_help.Shown(true), "precondition");
            Grip(false);
            yield return Seconds(0.2f);
            yield return TakeLeft(Only("scope"));
            Assert.IsNull(_help.Shown(true), "the right hand's label went with it");
            Assert.IsNull(_help.Shown(false), "and the left has none yet");
            yield return Ask();
            Assert.AreEqual(Scan, _help.Shown(false), "asked of the left hand, it says the same of the same thing");
        }

        [UnityTest]
        public IEnumerator TheLabelGoesWhenItIsTakenAway()
        {
            Floor();
            yield return Holding("scanner", "scope");
            yield return Ask();
            Assert.IsNotNull(_help.Shown(true), "precondition");
            _world.Props.Destroy(Only("scope"));
            yield return null;
            yield return null;
            Assert.IsNull(_help.Shown(true));
        }
    }

    /// <summary>
    /// The same in the whole app at a desktop, where H asks about what each hand holds.
    /// </summary>
    public sealed class HelpAppTests : InApp
    {
        Prop Item(string id)
        {
            foreach (Prop p in _app.World.Props.All) if (p != null && p.GroupId == id) return p;
            Assert.Fail("no " + id);
            return null;
        }

        int Uses(string id) => (int)Math.Round(_app.World.Play.Number("uses_" + id));

        static void Grab(Grabber hand, Prop prop) =>
            typeof(Grabber).GetMethod("Grab", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(hand, new object[] { prop, "test" });

        [UnityTest]
        public IEnumerator HAsksAboutEachHandAndAskingAgainPutsItAway()
        {
            Play("{\"op\":\"give\",\"id\":\"scope\",\"asset\":\"scanner\"}");
            Play("{\"op\":\"give\",\"id\":\"lamp\",\"asset\":\"tactical_flashlight\"}");
            yield return Frames(5);
            yield return Keys(Key.E, Key.Q);
            Grab(_app.Rig.RightGrabber, Item("scope"));
            Grab(_app.Rig.LeftGrabber, Item("lamp"));
            yield return Keys(Key.E, Key.Q);
            Assert.IsNotNull(_app.Rig.RightGrabber.Held, "precondition");
            Assert.IsNotNull(_app.Rig.LeftGrabber.Held, "precondition");

            yield return Keys(Key.E, Key.Q, Key.H);
            Assert.AreEqual("Click to scan what it points at, within 20 metres.\nRelease to drop or throw it.", _app.Help.Shown(true));
            Assert.AreEqual("Press Z to turn it on.\nRelease to drop or throw it.", _app.Help.Shown(false), "a click is the right hand's");
            Assert.AreEqual(0, Uses("scope"), "H is not a use");
            yield return Keys(Key.E, Key.Q);
            yield return Keys(Key.E, Key.Q, Key.H);
            Assert.IsNull(_app.Help.Shown(true), "H again puts it away");
            Assert.IsNull(_app.Help.Shown(false));

            yield return Keys(Key.E, Key.Q);
            yield return Keys(Key.E, Key.Q, Key.H);
            Assert.IsNotNull(_app.Help.Shown(true), "shown again");
            yield return Keys(Key.Q);       // the right hand lets go: its label goes, and the other stays
            Assert.IsNull(_app.Help.Shown(true), "dropped");
            Assert.IsNotNull(_app.Help.Shown(false));
            yield return Keys();
        }

        [UnityTest]
        public IEnumerator WhatIsTakenUpAfterwardsIsToldTooAndTheFirstLabelStays()
        {
            Play("{\"op\":\"give\",\"id\":\"scope\",\"asset\":\"scanner\"}");
            yield return Frames(5);
            yield return Keys(Key.E);
            if (_app.Rig.RightGrabber.Held == null) Grab(_app.Rig.RightGrabber, Item("scope"));
            yield return Keys(Key.E, Key.H);
            Assert.IsNotNull(_app.Help.Shown(true));
            Assert.IsNull(_app.Rig.LeftGrabber.Held, "precondition");
            Play("{\"op\":\"give\",\"id\":\"lamp\",\"asset\":\"tactical_flashlight\"}");
            yield return Frames(5);
            yield return Keys(Key.E, Key.Q);
            if (_app.Rig.LeftGrabber.Held == null) Grab(_app.Rig.LeftGrabber, Item("lamp"));
            yield return Keys(Key.E, Key.Q, Key.H);
            Assert.IsNotNull(_app.Help.Shown(true), "it is not put away for the other to come");
            Assert.IsNotNull(_app.Help.Shown(false));
            yield return Keys();
        }

        [UnityTest]
        public IEnumerator AskingLongAfterTheFirstHintsHaveGoneStillWorks()
        {
            for (int i = 0; i < 4; i++)
            {
                Play("{\"op\":\"give\",\"id\":\"cup" + i + "\",\"asset\":\"soda_can\"}");
                yield return Frames(3);
                yield return Keys(Key.E);
                Grab(_app.Rig.RightGrabber, Item("cup" + i));
                yield return Frames(2);
                yield return Keys();
                yield return Frames(2);
            }
            Play("{\"op\":\"give\",\"id\":\"scope\",\"asset\":\"scanner\"}");
            yield return Frames(3);
            yield return Keys(Key.E);
            Grab(_app.Rig.RightGrabber, Item("scope"));
            yield return Frames(2);
            yield return Keys(Key.E, Key.H);
            Assert.AreEqual("Click to scan what it points at, within 20 metres.\nRelease to drop or throw it.", _app.Help.Shown(true));
            yield return Keys();
        }
    }
}
