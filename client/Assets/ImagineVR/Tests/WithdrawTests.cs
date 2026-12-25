using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>One request that waits is taken back, and nothing else: not what is being built, not what else waits (#207).</summary>
    public sealed class WithdrawTests : InApp
    {
        InputAction _trigger;

        [TearDown]
        public void LetGo() { _trigger?.Dispose(); _trigger = null; }

        /// <summary>What stands at the foot of the terminal, from the top down, without the line that says how it is taken back.</summary>
        List<string> Foot()
        {
            List<string> rows = Rows();
            int from = rows.FindLastIndex(r => r.StartsWith("waiting"));
            return from < 0 ? new List<string>() : rows.Skip(from + 1).Select(r => r.Trim()).ToList();
        }

        string Asked(int i) => (string)MiniJson.ParseObject(Turns[i].Body)["text"];
        IEnumerable<string> Asked() => Enumerable.Range(0, Turns.Count).Select(Asked);

        /// <summary>A long build that has begun, and what is asked for meanwhile.</summary>
        IEnumerator Building(params string[] waiting)
        {
            yield return null;
            _app.Conductor.SubmitText("a city");
            yield return Until(() => Turns.Count == 1, "the city");
            foreach (string text in waiting) _app.Conductor.SubmitText(text);
            yield return Frames(3);
        }

        IEnumerator Press(int number)
        {
            yield return Keys(Key.Digit1 + (number - 1));
            yield return Keys();
        }

        IEnumerator Answered(int turn)
        {
            Turns[turn].Answer(200, Done);
            yield return Frames(3);
        }

        [UnityTest]
        public IEnumerator OneThatWaitsIsTakenBackAndTheRestGoOn([Values(1, 2, 3)] int number)
        {
            string[] waiting = { "make it blue", "add a dragon", "make it night" };
            yield return Building(waiting);
            CollectionAssert.AreEqual(new[] { "#1 make it blue", "#2 add a dragon", "#3 make it night" }, Foot());
            StringAssert.Contains("press its number to take it back", Printed());

            yield return Press(number);
            string gone = waiting[number - 1];
            List<string> left = waiting.Where(w => w != gone).ToList();
            CollectionAssert.AreEqual(left, Foot().Select(r => r.Substring(3)));
            yield return Until(() => !_app.Terminal.Printing, "the terminal");
            yield return null;
            StringAssert.Contains("#" + number + " taken back: it was never sent", Printed());
            StringAssert.DoesNotContain("#" + number + " waiting its turn", Printed());
            StringAssert.Contains("Took back #" + number, Plain(Named("Status").text));
            Assert.IsTrue(_app.Conductor.Busy);
            Assert.IsFalse(Turns[0].HungUp, "the city is still being built");

            for (int i = 0; i < 3; i++)
            {
                yield return Until(() => Turns.Count == i + 1, "turn " + i);
                yield return Answered(i);
            }
            yield return Until(() => !_app.Conductor.Busy, "everything to finish");
            yield return Frames(20);
            CollectionAssert.AreEqual(new[] { "a city" }.Concat(left), Asked(), "in order, and without the one taken back");
            Assert.IsEmpty(Foot());
        }

        [UnityTest]
        public IEnumerator AnOldNumberTakesNothingElseBack()
        {
            yield return Building("make it blue", "add a dragon");
            yield return Press(1);
            yield return Press(1);
            Assert.IsFalse(_app.Halt.Withdraw(1));
            CollectionAssert.AreEqual(new[] { "#2 add a dragon" }, Foot());
            _app.Conductor.SubmitText("make it night");
            yield return Frames(3);
            yield return Press(1);
            CollectionAssert.AreEqual(new[] { "#2 add a dragon", "#3 make it night" }, Foot(), "the number is not given out again at once");

            // a story's own turn has none, and nor has what never had to wait
            _app.Conductor.SubmitEvent("the wolf comes");
            yield return Frames(3);
            Assert.AreEqual(2, Foot().Count);
            for (int n = 4; n <= 9; n++) yield return Press(n);
            Assert.IsFalse(_app.Halt.Withdraw(0));
            Assert.IsFalse(Turns[0].HungUp);
            for (int i = 0; i < 4; i++)
            {
                yield return Until(() => Turns.Count == i + 1, "turn " + i);
                yield return Answered(i);
            }
            StringAssert.Contains("the wolf comes", Turns[3].Body);
            CollectionAssert.AreEqual(new[] { "a city", "add a dragon", "make it night" }, Asked().Take(3));
        }

        [UnityTest]
        public IEnumerator OneThatHasJustStartedIsNotTakenBackAndTheUserIsTold()
        {
            yield return Building("make it blue", "add a dragon");
            Turns[0].Answer(200, Done);
            yield return Until(() => _app.Conductor.HasStarted(1), "its turn");
            // now, before anything of it has reached the server
            Assert.IsFalse(_app.Halt.Withdraw(1));
            yield return Until(() => Turns.Count == 2, "it to be sent");
            Assert.AreEqual("make it blue", Asked(1));
            StringAssert.Contains("#1 has already started", Plain(Named("Status").text));
            yield return Until(() => !_app.Terminal.Printing, "the terminal");
            yield return null;
            StringAssert.Contains("#1 has already started, so it is not taken back: Esc stops it", Printed());
            CollectionAssert.AreEqual(new[] { "#2 add a dragon" }, Foot());
            Assert.IsFalse(Turns[1].HungUp);

            yield return Answered(1);
            yield return Until(() => Turns.Count == 3, "the last");
            yield return Press(1);
            yield return Frames(5);
            Assert.IsFalse(Turns[2].HungUp, "one that is long over");
            yield return Answered(2);
            yield return Until(() => !_app.Conductor.Busy, "everything to finish");
        }

        [UnityTest]
        public IEnumerator StoppingStillEndsAllOfIt()
        {
            yield return Building("make it blue", "add a dragon");
            yield return Keys(Key.Escape);
            yield return Keys();
            Assert.IsFalse(_app.Conductor.Busy);
            Assert.IsEmpty(Foot());
            yield return Until(() => Turns[0].HungUp, "the city to be given up");
            yield return Frames(20);
            Assert.AreEqual(1, Turns.Count);
        }

        [UnityTest]
        public IEnumerator WhatWasSaidAloudIsTakenBackTooAndMoreThanThereAreNumbersFits()
        {
            yield return Building();
            _app.Conductor.SubmitAudio(new byte[64]);
            yield return Frames(2);
            CollectionAssert.AreEqual(new[] { "#1 (spoken)" }, Foot());
            Assert.IsTrue(_app.Halt.Withdraw(1));
            yield return Until(() => !_app.Terminal.Printing, "the terminal");
            yield return null;
            StringAssert.Contains("> (taken back)", Printed());

            for (int i = 0; i < 11; i++) _app.Conductor.SubmitText("wish " + i + " " + new string('x', 200));
            yield return Frames(3);
            List<string> foot = Foot();
            Assert.AreEqual(11, foot.Count);
            Assert.AreEqual(9, foot.Count(r => r.StartsWith("#")));
            Assert.AreEqual(9, foot.Select(r => r.Substring(0, 2)).Distinct().Count(r => r.StartsWith("#")), "no two alike");
            foreach (TextMeshPro row in _app.Terminal.GetComponentsInChildren<TextMeshPro>())
                if (row.name.StartsWith("Row")) Assert.LessOrEqual(row.GetPreferredValues(row.text).x, 1.44f, row.text);
        }

        // ------------------------------------------------------------------ in a headset

        /// <summary>As with a headset on: hands that are where the test puts them, and M for the right one's trigger.</summary>
        void Headset()
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            Rig rig = _app.Rig;
            rig.enabled = false;
            Application.onBeforeRender -= (UnityEngine.Events.UnityAction)Delegate.CreateDelegate(typeof(UnityEngine.Events.UnityAction), rig, "UpdateHandPoses");
            _trigger = new InputAction("TestTrigger", InputActionType.Value, "<Keyboard>/m", expectedControlType: "Axis");
            _trigger.Enable();
            typeof(Rig).GetField("_triggerR", hidden).SetValue(rig, _trigger);
            typeof(Rig).GetField("<XrActive>k__BackingField", hidden).SetValue(rig, true);
            rig.LeftHand.SetPositionAndRotation(Vector3.up * 1.2f, Quaternion.LookRotation(Vector3.down));
            rig.RightHand.SetPositionAndRotation(Vector3.up * 1.2f, Quaternion.LookRotation(Vector3.down));
        }

        void PointAt(string request)
        {
            TextMeshPro row = _app.Terminal.GetComponentsInChildren<TextMeshPro>().Last(r => r.name.StartsWith("Row") && Plain(r.text).Trim().StartsWith(request));
            Vector3 from = _app.Rig.Head.position + Vector3.down * 0.4f;
            _app.Rig.RightHand.SetPositionAndRotation(from, Quaternion.LookRotation(row.transform.position + row.transform.right * 0.4f - from));
        }

        IEnumerator Wait(float seconds) { for (float end = Time.unscaledTime + seconds; Time.unscaledTime < end;) yield return null; }

        [UnityTest]
        public IEnumerator PointedAtInAHeadsetItIsTakenBackWithTheTrigger()
        {
            yield return Building("make it blue", "add a dragon");
            Headset();
            yield return Wait(1f);      // the terminal comes to rest
            StringAssert.Contains("point at one and pull the trigger", Printed());
            PointAt("#2");
            yield return Wait(Halt.Steady + 0.05f);
            StringAssert.Contains(Terminal.Accent + ">add a dragon", string.Join(" ", _app.Terminal.GetComponentsInChildren<TextMeshPro>().Select(t => t.text)), "lit up");
            yield return Keys(Key.M);
            yield return Keys();
            CollectionAssert.AreEqual(new[] { "#1 make it blue" }, Foot());
            Assert.IsFalse(Turns[0].HungUp);
        }

        [UnityTest]
        public IEnumerator WhatTheLastBuildCameToIsToldInFullWhenItIsPointedAt()
        {
            yield return null;
            _app.Conductor.SubmitScript("{\"op\":\"spawn\",\"id\":\"a\",\"asset\":\"gizmotron_nobody_has\",\"at\":[3,0,8]}", "a gizmotron");
            yield return Until(() => !_app.Conductor.Busy, "that");
            yield return Building("make it blue");
            Headset();
            yield return Wait(1f);
            StringAssert.Contains("trigger: more", Printed());
            StringAssert.DoesNotContain("to be had", Printed());
            PointAt("last build");
            yield return Wait(Halt.Steady + 0.05f);
            yield return Keys(Key.M);
            yield return Keys();
            yield return Until(() => !_app.Terminal.Printing, "it to be told");
            yield return null;
            StringAssert.Contains("there is no gizmotron nobody has to be had", Printed());
            CollectionAssert.AreEqual(new[] { "#1 make it blue" }, Foot());
        }

        [UnityTest]
        public IEnumerator TheListMovingUnderTheHandTakesBackNothing()
        {
            yield return Building("make it blue", "add a dragon", "make it night");
            Headset();
            yield return Wait(1f);
            // the one in the middle: when the first is sent it is where it was, and when that one is, another is
            PointAt("#1");
            yield return Wait(Halt.Steady + 0.05f);
            Turns[0].Answer(200, Done);
            yield return Until(() => _app.Conductor.HasStarted(1), "the first to be sent");
            yield return Keys(Key.M);
            yield return Keys();
            CollectionAssert.AreEqual(new[] { "#2 add a dragon", "#3 make it night" }, Foot());
            StringAssert.Contains("#1 has already started", Plain(Named("Status").text));
            PointAt("#2");
            yield return Frames(2);
            yield return Keys(Key.M);
            yield return Keys();
            Assert.AreEqual(2, Foot().Count, "it had only just come under the hand");
        }

        [UnityTest]
        public IEnumerator TheBuildersPoseFollowsAWorldMoveWhileTheRequestWaits()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\"}");
            yield return Until(() => !_app.World.Terrain.Settling, "the ground");
            _app.World.Play.MovePlayer(new Vector3(7f, 0f, 7f), 0f);
            _app.Conductor.SubmitText("the first request");
            yield return Until(() => Turns.Count == 1, "the first request");
            _app.Conductor.SubmitText("put a pine tree in front of me");
            _app.World.Play.MovePlayer(new Vector3(12f, 0f, 15f), 0f);
            Turns[0].Answer(200, Done + "\n");
            yield return Until(() => Turns.Count == 2, "the queued request");
            StringAssert.StartsWith("12.00,15.00,", Turns[1].Header("X-User-Pose"));
            Turns[1].Answer(200, Done + "\n");
        }
    }
}
