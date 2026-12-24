using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What a build came to is told from the place itself, and stays there to be read (#169).</summary>
    public sealed class RecapTests : InApp
    {
        const string Changed = "{\"op\":\"done\",\"outcome\":\"world_changed\"}\n";

        static string Spawn(string id, string asset, float x, float z = 8f) => "{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"" + asset + "\",\"at\":[" + x + ",0," + z + "]}\n";

        /// <summary>The line or two at the foot of the terminal; empty when there is none.</summary>
        string Told()
        {
            List<string> rows = Rows();
            int from = rows.FindLastIndex(r => r.StartsWith("last build: ") || r.StartsWith("last build, cut short: "));
            return from < 0 ? "" : string.Join("\n", rows.Skip(from).TakeWhile((r, i) => i == 0 || r.Trim().StartsWith("not as asked: ")).Select(r => r.Trim()));
        }

        IEnumerator Turned(string text, string reply)
        {
            yield return null;
            int before = Turns.Count;
            _app.Conductor.SubmitText(text);
            yield return Until(() => Turns.Count > before, "the turn");
            Turns[before].Answer(200, reply);
            yield return Until(() => !_app.Conductor.Busy, "all of " + text);
            yield return null;
        }

        int Standing(string id)
        {
            Group g = _app.World.Objects.Get(id);
            return g == null || g.Removing ? 0 : g.Items.Count;
        }

        [UnityTest]
        public IEnumerator AMixedTurnSaysWhatCameAndWhatDidNotWithTheNumbersOfTheScene()
        {
            yield return Turned("a start", "{\"op\":\"sky\",\"preset\":\"noon\"}\n" + Spawn("boulder", "rock", -6f) + Spawn("keg", "barrel", -3f) + "{\"op\":\"scatter\",\"id\":\"wood\",\"asset\":\"pine_tree\",\"count\":5,\"radius\":[40,60]}\n" + Changed);
            Assert.AreEqual("last build: built rock, barrel, pine tree ×5 · set sky", Told());

            yield return Turned("a town", "{\"op\":\"weather\",\"type\":\"rain\"}\n" + Spawn("hut", "house", 12f, 12f) +
                "{\"op\":\"scatter\",\"id\":\"town\",\"asset\":\"castle_wall\",\"count\":200,\"radius\":[15,35]}\n" + Spawn("thing", "gizmotron_nobody_has", 4f) +
                "{\"op\":\"remove\",\"id\":\"boulder\"}\n{\"op\":\"remove\",\"id\":\"ghost\"}\n{\"op\":\"modify\",\"id\":\"wood\",\"tint\":\"#FF0000\"}\n{\"op\":\"modify\",\"id\":\"dragon\",\"tint\":\"#FF0000\"}\n" + Changed);
            int walls = Standing("town");
            Assert.That(walls, Is.InRange(1, 170), "precondition: there was no room for all");
            Assert.AreEqual(5, Standing("wood"));
            Assert.AreEqual(0, Standing("boulder"));
            string told = Told();
            foreach (string line in told.Split('\n')) Assert.LessOrEqual(line.Length, _app.Terminal.Columns, line);

            yield return Keys(Key.I);
            yield return Keys();
            yield return Until(() => !_app.Terminal.Printing, "all of it");
            yield return null;
            string all = Printed();
            string shown = Regex.Match(all, "so it is shown as ([a-z ]+[a-z])").Groups[1].Value;
            Assert.IsNotEmpty(shown, all);
            StringAssert.Contains("built house, castle wall ×" + walls + " └", all);
            StringAssert.Contains("set weather", all);
            StringAssert.Contains("changed pine tree ×5", all);
            StringAssert.Contains("removed rock", all);
            StringAssert.DoesNotContain("barrel", Regex.Match(all, "the last build:.*").Value, "nobody touched that");
            StringAssert.DoesNotContain("ghost", Regex.Match(all, "the last build:.*").Value, "it is not there, and that is how they want it");
            StringAssert.Contains("only " + walls + " of the 200 castle wall found room", all);
            StringAssert.Contains("there is no gizmotron nobody has to be had", all);
            StringAssert.Contains("dragon was not changed: nothing by that name is here", all);
            StringAssert.Contains("not as asked: ", told);
            StringAssert.Contains(walls + " of 200 castle wall", told);
            Assert.AreEqual(told, Told(), "it is still there");

            yield return Turned("a gizmotron", Spawn("other", "gizmotron_nobody_has", 9f) + Changed);
            StringAssert.StartsWith("last build: nothing just as asked", Told(), "what stands for it is not what was built");
            StringAssert.Contains("not as asked: gizmotron nobody has shown as " + shown, Told());
        }

        [UnityTest]
        public IEnumerator OneThatIsStoppedOrFailsSaysOnlyWhatIsThereAndThatItIsNotAll()
        {
            yield return null;
            _app.Conductor.SubmitText("a city");
            yield return Until(() => Turns.Count == 1, "the turn");
            Turns[0].Send(Spawn("a", "rock", -3f) + Spawn("b", "barrel", 3f));
            yield return Until(() => Standing("b") == 1, "two of it");
            Assert.AreEqual("", Told(), "it is not over");
            Assert.IsTrue(_app.Halt.Stop());
            yield return null;
            Assert.AreEqual("last build, cut short: built rock, barrel", Told());

            yield return Turned("and more", Spawn("c", "crate", 6f) + "{\"op\":\"error\",\"message\":\"Something went wrong on my side.\"}\n{\"op\":\"done\",\"outcome\":\"failed\"}\n");
            Assert.AreEqual(1, Standing("c"));
            Assert.AreEqual("last build, cut short: built crate", Told());

            // nothing of these came: what is told is what did
            yield return Turned("and more", "{\"op\":\"error\",\"message\":\"Something went wrong on my side.\"}\n{\"op\":\"done\",\"outcome\":\"failed\"}\n");
            _app.Conductor.SubmitText("a castle");
            yield return Until(() => Turns.Count == 4, "the turn");
            Assert.IsTrue(_app.Halt.Stop());
            yield return null;
            Assert.AreEqual("last build, cut short: built crate", Told());
        }

        [UnityTest]
        public IEnumerator TalkLeavesItFoldedOrNotAndStartingOverOrUndoingDoesNot()
        {
            yield return Turned("a rock", Spawn("a", "rock", -3f) + Changed);
            const string told = "last build: built rock";
            Assert.AreEqual(told, Told());
            yield return Turned("what is a rock?", "{\"op\":\"say\",\"text\":\"A stone. I built a castle, too.\"}\n{\"op\":\"done\",\"outcome\":\"answered\"}\n");
            for (int i = 0; i < 30; i++) _app.Terminal.Note("line " + i);
            _app.Terminal.SetCollapsed(true);
            yield return new WaitForSecondsRealtime(0.6f);
            Assert.IsFalse(_app.Terminal.GetComponentsInChildren<TMPro.TextMeshPro>().Any(r => Plain(r.text).StartsWith("last build")), "folded");
            _app.Terminal.SetCollapsed(false);
            yield return new WaitForSecondsRealtime(0.6f);
            Assert.IsTrue(_app.Terminal.GetComponentsInChildren<TMPro.TextMeshPro>().Any(r => Plain(r.text).StartsWith("last build")), "and opened again");
            Assert.AreEqual(told, Told());

            // what the story does by itself is not what they asked for
            _app.Conductor.SubmitEvent("the wave is over");
            yield return Until(() => Turns.Count == 3, "the story's turn");
            Turns[2].Answer(200, Spawn("b", "barrel", 3f) + Changed);
            yield return Until(() => !_app.Conductor.Busy, "that");
            yield return null;
            Assert.AreEqual(1, Standing("b"));
            Assert.AreEqual(told, Told());

            // telling it asked nobody
            yield return Keys(Key.I);
            yield return Keys();
            yield return Frames(5);
            Assert.AreEqual(3, Turns.Count);

            Assert.IsTrue(_app.Halt.Undo());
            yield return Until(() => !_app.Saves.Loading, "the undoing");
            yield return null;
            Assert.AreEqual("", Told(), "that is not what is here");

            yield return Turned("a rock", Spawn("c", "rock", -3f) + Changed);
            Assert.AreEqual(told, Told());
            _app.World.ResetEverything(0f);
            yield return null;
            Assert.AreEqual("", Told(), "started over");
            yield return Keys(Key.I);
            yield return Keys();
            yield return Until(() => !_app.Terminal.Printing, "the answer");
            yield return null;
            StringAssert.Contains("nothing has been built", Printed());

            // and what one turn takes away altogether is told as that
            yield return Turned("a rock", Spawn("d", "rock", -3f) + Changed);
            yield return Turned("clear everything", "{\"op\":\"clear\",\"everything\":true}\n" + Changed);
            Assert.AreEqual("last build: removed rock", Told());
        }

        [UnityTest]
        public IEnumerator WhateverThereIsOfItTheLineIsNoLongerThanTheWindow()
        {
            string[] things = { "rock", "barrel", "crate", "lantern", "table", "chair", "house", "pine_tree", "oak_tree", "mushroom", "tent", "campfire", "bench", "fence", "bush", "cactus" };
            yield return Turned("everything", string.Concat(things.Select((t, i) => Spawn("t" + i, t, (i % 4 - 2) * 9f, 10f + i / 4 * 9f))) + Changed);
            string told = Told();
            StringAssert.StartsWith("last build: built rock, barrel, crate", told);
            StringAssert.IsMatch(@", \+\d+  ·  I: more$", told);
            Assert.LessOrEqual(told.Length, _app.Terminal.Columns);
            int named = told.Split(',').Length - 1, others = int.Parse(Regex.Match(told, @"\+(\d+)").Groups[1].Value);
            Assert.AreEqual(things.Length, named + others);
        }
    }
}
