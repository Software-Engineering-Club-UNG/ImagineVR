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
    /// <summary>What has gone by in the terminal can be read again while more is printed (#206).</summary>
    public sealed class ReadBackTests : InApp
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const int Kept = 300;

        Gamepad _pad;
        InputAction _stick;
        int _lines;

        [SetUp]
        public void None() { _lines = 0; }

        [TearDown]
        public void PutAway()
        {
            _stick?.Dispose();
            if (_pad != null) InputSystem.RemoveDevice(_pad);
            _stick = null;
            _pad = null;
        }

        Terminal Terminal => _app.Terminal;

        void Print(int n) { for (int i = 0; i < n; i++) Terminal.Raw("line " + _lines++, 8, 4000f); }

        IEnumerator Printed(int n)
        {
            Print(n);
            yield return Settled();
        }

        IEnumerator Settled()
        {
            yield return Until(() => !Terminal.Printing, "the terminal");
            yield return Frames(30);     // the last of the scrolling
        }

        IEnumerator Press(Key key)
        {
            yield return Keys(key);
            yield return Keys();
        }

        bool Marked => Rows().Any(r => r.StartsWith("reading back"));
        /// <summary>The numbers of the lines in the rows from the top down; -1 for a row with none.</summary>
        List<int> Lines() => Rows().Select(r => r.StartsWith("line ") ? int.Parse(r.Substring(5)) : -1).ToList();
        int Bottom => Lines().Max();
        int Top => Lines().Where(n => n >= 0).DefaultIfEmpty(-1).Min();
        int Count => ((ICollection)typeof(Terminal).GetField("_lines", Hidden).GetValue(Terminal)).Count;

        [UnityTest]
        public IEnumerator WhatIsReadStaysWhereItIsWhileTheBuildingGoesOn()
        {
            yield return null;
            yield return Printed(60);
            Assert.AreEqual(59, Bottom);
            int top = Top;
            _app.Conductor.SubmitText("a city");
            yield return Until(() => Turns.Count == 1, "the city");
            yield return Settled();
            top = Top;
            StringAssert.Contains("PgUp: earlier", Plain(Named("Hint").text));

            yield return Press(Key.PageUp);
            Assert.IsTrue(Marked);
            Assert.AreEqual(top + 1, Bottom, "two lines are seen again");
            StringAssert.DoesNotContain("new below", string.Join(" ", Rows()));
            List<int> read = Lines();
            for (int i = 0; i < 20; i++)
            {
                Turns[0].Send("{\"op\":\"note\",\"text\":\"more " + i + "\"}\n{\"op\":\"spawn\",\"id\":\"rock" + i + "\",\"asset\":\"rock\",\"at\":[" + i + ",0,9]}\n");
                yield return null;
                CollectionAssert.AreEqual(read, Lines());
            }
            yield return Until(() => _app.World.Objects.Get("rock19") != null, "the city to be built");
            yield return Settled();
            CollectionAssert.AreEqual(read, Lines());
            Assert.AreEqual(40, Terminal.Unread, "a note and a tool each");
            Assert.IsTrue(Rows().Any(r => r.StartsWith("reading back") && r.Contains("40 new below")));
            Assert.LessOrEqual(Named("Status").GetPreferredValues(Named("Status").text).x + Named("Hint").GetPreferredValues(Named("Hint").text).x, 1.44f);

            // on, a page at a time, to where it follows again
            int unread = Terminal.Unread;
            for (int pages = 0; Terminal.Reading; pages++)
            {
                Assert.Less(pages, 10);
                yield return Press(Key.PageDown);
                Assert.LessOrEqual(Terminal.Unread, unread);
                unread = Terminal.Unread;
            }
            Assert.IsFalse(Marked);
            Assert.AreEqual(0, Terminal.Unread);
            StringAssert.Contains("more 19", string.Join(" ", Rows()));
            yield return Printed(1);
            Assert.AreEqual(60, Bottom, "and what is printed now is seen");
            Turns[0].Answer(200, Done);
            yield return Until(() => !_app.Conductor.Busy, "the city to finish");
        }

        [UnityTest]
        public IEnumerator TheLatestIsOneButtonAwayAndTheNextFoldsTheWindow([Values(Key.End, Key.C)] Key key)
        {
            yield return null;
            yield return Printed(90);
            yield return Press(Key.PageUp);
            yield return Press(Key.PageUp);
            yield return Printed(7);
            Assert.AreEqual(7, Terminal.Unread);
            yield return Press(key);
            Assert.IsFalse(Terminal.Reading);
            Assert.IsFalse(Terminal.Collapsed);
            Assert.AreEqual(0, Terminal.Unread);
            Assert.AreEqual(96, Bottom);
            yield return Press(Key.C);
            Assert.IsTrue(Terminal.Collapsed);

            // folded, it is no window to read in
            yield return Press(Key.PageUp);
            Assert.IsFalse(Terminal.Reading);
            Assert.IsTrue(Terminal.Collapsed);
            Terminal.SetCollapsed(false);
            yield return Press(Key.PageUp);
            Assert.IsTrue(Terminal.Reading);
            Terminal.SetCollapsed(true);
            Assert.IsFalse(Terminal.Reading, "folded away, it is done with");
        }

        [UnityTest]
        public IEnumerator LinesTooOldToKeepLeaveTheRestOfThePageWhereItIs()
        {
            yield return null;
            yield return Printed(290);
            for (int i = 0; i < 40; i++) Terminal.Page(true);
            yield return null;
            Assert.IsFalse(Terminal.Page(true), "nothing is earlier");
            List<int> read = Lines();
            Assert.AreEqual(Count - 290 > 0 ? -1 : 0, read[0]);
            int bottom = read.Max(), last = -1;
            while (last < bottom)
            {
                Print(1);
                yield return null;
                List<int> now = Lines();
                Assert.LessOrEqual(Count, Kept);
                int oldest = _lines - Kept;
                if (oldest > bottom) break;
                for (int row = 0; row < read.Count; row++)
                    Assert.AreEqual(read[row] >= Math.Max(0, oldest) ? read[row] : -1, now[row], "row " + row + " with " + _lines + " printed");
                last = oldest;
            }
            // all of it has gone: the oldest there is
            Print(1);
            yield return null;
            Assert.IsTrue(Terminal.Reading);
            Assert.AreEqual(_lines - Kept, Top);
            Assert.AreEqual(-1, Lines().Skip(1).SkipWhile(n => n >= 0).DefaultIfEmpty(-1).First());
            Assert.GreaterOrEqual(Lines()[0], 0, "a full page");
            yield return Press(Key.End);
            yield return Settled();
            Assert.AreEqual(_lines - 1, Bottom);
        }

        [UnityTest]
        public IEnumerator WordsThatAreFilledInMoveNothingThatIsRead([Values("above", "among", "below")] string where)
        {
            yield return null;
            yield return Printed(where == "above" ? 40 : 90);
            object said = Terminal.Prompt(Terminal.Ellipsis);
            yield return Printed(where == "above" ? 60 : where == "among" ? 22 : 8);
            Assert.IsTrue(Terminal.Page(true));
            if (where == "below") Assert.IsTrue(Terminal.Page(true));
            yield return null;
            List<int> read = Lines();
            int at = Rows().FindIndex(r => r.StartsWith(">"));
            Assert.AreEqual(where == "among", at >= 0, "precondition");
            string words = string.Join(" ", Enumerable.Repeat("a long wish", 30));
            Terminal.FillPrompt(said, words);
            yield return Settled();
            List<int> now = Lines();
            if (where != "among") CollectionAssert.AreEqual(read, now);
            else
            {
                CollectionAssert.AreEqual(read.Take(at), now.Take(at), "what is above it");
                Assert.IsTrue(Rows()[at].StartsWith("> a long wish a long wish"));
                Assert.Greater(Rows().Count(r => r.Contains("long wish")), 3);
                Assert.AreEqual(read[at + 1], now.Skip(at).First(n => n >= 0), "and then what followed");
            }

            // filled again with less, as when it is taken back
            Terminal.FillPrompt(said, "(taken back)");
            yield return Settled();
            CollectionAssert.AreEqual(read, Lines());
            StringAssert.DoesNotContain("long wish", string.Join(" ", Rows()));

            // no more is kept for it than for anything else
            Print(400);
            object late = Terminal.Prompt(Terminal.Ellipsis);
            Terminal.FillPrompt(late, words);
            Assert.LessOrEqual(Count, Kept);
            yield return Settled();
        }

        [UnityTest]
        public IEnumerator PagesTurnHoweverMuchWaitsBelowThem()
        {
            yield return null;
            yield return Printed(60);
            var waiting = new List<Terminal.Request>();
            for (int i = 1; i <= 12; i++) waiting.Add(new Terminal.Request { Number = i <= 9 ? i : 0, Text = "wish " + i });
            Terminal.SetRequests(waiting);
            yield return null;
            int bottom = Bottom;
            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(Terminal.Page(true));
                yield return null;
                Assert.Less(Bottom, bottom);
                bottom = Bottom;
            }
            for (int pages = 0; Terminal.Reading; pages++)
            {
                Assert.Less(pages, 10);
                Terminal.Page(false);
            }
            yield return null;
            Assert.AreEqual(59, Bottom);
        }

        [UnityTest]
        public IEnumerator StartingOverLeavesNothingToReadBackTo()
        {
            yield return null;
            System.IO.File.WriteAllText(System.IO.Path.Combine(ImagineApp.Data, "first-build.json"), "{}");      // nobody is shown a first build
            yield return Printed(90);
            yield return Press(Key.PageUp);
            Assert.IsTrue(Terminal.Reading);
            _app.ResetEverything("test");
            yield return Settled();
            Assert.IsFalse(Terminal.Reading);
            Assert.IsFalse(Marked);
            Assert.AreEqual(0, Terminal.Unread);
            Assert.AreEqual(-1, Bottom, "none of what was there");
            StringAssert.Contains("started over", string.Join(" ", Rows()));
            yield return Press(Key.PageUp);
            Assert.IsFalse(Terminal.Reading, "it all fits");
        }

        [UnityTest]
        public IEnumerator TheWindowIsNotFoldedAwayFromSomeoneReading()
        {
            yield return null;
            Play("{\"op\":\"sky\",\"preset\":\"noon\"}");
            yield return Printed(90);
            _app.Conductor.SubmitScript("{\"op\":\"spawn\",\"id\":\"a\",\"asset\":\"rock\",\"at\":[0,0,9]}", "a rock");
            yield return Until(() => !_app.Conductor.Busy, "the rock");
            yield return Press(Key.PageUp);
            _app.Rig.GetType().GetProperty("ActedAt").SetValue(_app.Rig, Time.time);
            for (float end = Time.time + 4.5f; Time.time < end;) yield return null;
            Assert.IsFalse(Terminal.Collapsed);
            Assert.IsTrue(Terminal.Reading);
            yield return Press(Key.End);
            yield return Frames(5);
            Assert.IsFalse(Terminal.Collapsed, "nor at once when they are back");
            yield return Until(() => Terminal.Collapsed, "it to fold in its time");
        }

        [UnityTest]
        public IEnumerator InAHeadsetTheRightStickTurnsThePagesAndNothingElse()
        {
            yield return null;
            Play("{\"op\":\"sky\",\"preset\":\"noon\"}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\"}");
            yield return Until(() => !_app.World.Terrain.Generating, "the ground");
            yield return Printed(200);
            Rig rig = _app.Rig;
            _pad = InputSystem.AddDevice<Gamepad>();
            _stick = new InputAction("TestStick", InputActionType.Value, "<Gamepad>/rightStick", expectedControlType: "Vector2");
            _stick.Enable();
            typeof(Rig).GetField("_stickR", Hidden).SetValue(rig, _stick);
            rig.enabled = false;
            typeof(Rig).GetField("<XrActive>k__BackingField", Hidden).SetValue(rig, true);
            yield return Frames(5);
            Vector3 stood = rig.transform.position;
            float yaw = rig.transform.eulerAngles.y;

            yield return Stick(0f, 1f);
            Assert.IsTrue(Terminal.Reading);
            int first = Bottom;
            yield return Until(() => Bottom < first, "the next page, as it is held");
            Assert.AreEqual(0f, Vector3.Distance(stood, rig.transform.position), 0.01f);
            Assert.AreEqual(yaw, rig.transform.eulerAngles.y, 0.01f);
            yield return Stick(0f, 0f);
            int here = Bottom;
            yield return Stick(1f, 0.4f);
            yield return Stick(0f, 0f);
            Assert.AreEqual(here, Bottom, "to the side it turns the user");
            Assert.AreEqual(45f, Mathf.Abs(Mathf.DeltaAngle(yaw, rig.transform.eulerAngles.y)), 1f);
            yield return Stick(0f, -1f);
            yield return Until(() => !Terminal.Reading, "the latest");
            yield return Stick(0f, 0f);

            // the button is named where there is room for it, whatever the line says beside it
            _app.Conductor.SubmitText("a city");
            yield return Until(() => Turns.Count == 1, "the city");
            yield return Frames(3);
            StringAssert.Contains("right stick up: earlier", Plain(Named("Hint").text));
            Assert.LessOrEqual(Named("Status").GetPreferredValues("\u25cf Envisioning\u2026 (120s)").x + Named("Hint").GetPreferredValues(Named("Hint").text).x, 1.44f);
            Turns[0].Answer(200, Done);
            yield return Until(() => !_app.Conductor.Busy, "the city to finish");

            // what flies climbs and dives by it
            Play("{\"op\":\"ride\",\"asset\":\"helicopter\",\"altitude\":12}");
            yield return Until(() => _app.World.Vehicle.Riding, "the ride");
            yield return Stick(0f, 1f);
            yield return Frames(5);
            Assert.IsFalse(Terminal.Reading);
            yield return Stick(0f, 0f);
        }

        IEnumerator Stick(float x, float y)
        {
            InputSystem.QueueDeltaStateEvent(_pad.rightStick, new Vector2(x, y));
            yield return Frames(3);
        }

        [UnityTest]
        public IEnumerator ReadingCostsNothingWhileNothingChanges()
        {
            yield return null;
            yield return Printed(200);
            Terminal.Page(true);
            Terminal.SetRequests(new List<Terminal.Request> { new Terminal.Request { Number = 1, Text = "a dragon" } });
            yield return Settled();
            var update = (Action)Delegate.CreateDelegate(typeof(Action), Terminal, typeof(Terminal).GetMethod("Update", Hidden));
            string cost = RuntimeCostTests.Cost(update, 500);
            Debug.Log("Runtime: a frame of the terminal, reading back: " + cost);
            StringAssert.Contains(" 0 bytes each", cost);
            var layout = (Action)Delegate.CreateDelegate(typeof(Action), Terminal, typeof(Terminal).GetMethod("Layout", Hidden));
            Debug.Log("Runtime: putting its rows where they are again: " + RuntimeCostTests.Cost(layout, 500));
        }
    }
}
