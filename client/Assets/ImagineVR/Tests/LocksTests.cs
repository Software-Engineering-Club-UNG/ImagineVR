using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What is locked stays as it is whatever a builder sends, also from a server that has never heard of locks; and the game goes on (#140).</summary>
    public sealed class LocksTests : InApp
    {
        const string Changed = "{\"op\":\"done\",\"outcome\":\"world_changed\"}\n";
        const string Tower = "{\"op\":\"make\",\"name\":\"stone_tower\",\"parts\":[{\"shape\":\"cylinder\",\"scale\":[2,6,2],\"color\":\"#888888\"}]}\n";
        const string Taller = "{\"op\":\"make\",\"name\":\"stone_tower\",\"parts\":[{\"shape\":\"cylinder\",\"scale\":[2,12,2],\"color\":\"#888888\"}]}\n";
        const string Gate = "{\"op\":\"make\",\"name\":\"gate\",\"parts\":[{\"shape\":\"asset\",\"asset\":\"stone_tower\",\"at\":[-3,0,0]},{\"shape\":\"asset\",\"asset\":\"stone_tower\",\"at\":[3,0,0]}]}\n";
        const string Lock = "{\"op\":\"modify\",\"id\":\"clock\",\"locked\":true}\n", Unlock = "{\"op\":\"modify\",\"id\":\"clock\",\"locked\":null}\n";
        const string Red = "{\"op\":\"modify\",\"id\":\"stone_tower\",\"tint\":\"#FF0000\"}\n";

        static string Spawn(string id, string asset, float x, float z = 14f) => "{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"" + asset + "\",\"at\":[" + x + ",0," + z + "]}\n";

        IEnumerator Turned(string text, string reply)
        {
            yield return null;
            int before = Turns.Count;
            _app.Conductor.SubmitText(text);
            yield return Until(() => Turns.Count > before, "the turn");
            Turns[before].Answer(200, reply);
            yield return Until(() => !_app.Conductor.Busy && !_app.Terminal.Printing, "all of " + text);
            yield return null;
        }

        IEnumerator Towers() => Turned("two towers", "{\"op\":\"sky\",\"preset\":\"noon\"}\n" + Tower + Gate + Spawn("clock", "stone_tower", -8f) + Spawn("bell", "stone_tower", 8f) + Changed);

        Group Of(string id) { Group g = _app.World.Objects.Get(id); return g == null || g.Removing ? null : g; }
        bool IsRed(string id) => Of(id).Items[0].Tint.g < 0.5f || Of(id).Tint.g < 0.5f;
        List<string> Held => _app.World.Locks.Held().ToList();
        int Told => _server.To("/v1/session/restore").Count;

        [UnityTest]
        public IEnumerator WhateverIsSentTheLockedOneIsAsItWasAndTheOtherIsChanged()
        {
            yield return Towers();
            yield return Turned("lock the clock tower", Lock + Changed);
            Assert.AreEqual(new List<string> { "clock" }, Held);
            Group clock = Of("clock");
            Vector3 at = clock.Items[0].Position;
            int told = Told;

            yield return Turned("make the towers red", Red + Changed);
            Assert.IsTrue(IsRed("bell"));
            Assert.IsFalse(IsRed("clock"));
            StringAssert.Contains("locked, and left as it was: clock", Printed());
            yield return Until(() => Told == told + 1, "the server to be told what is here");
            StringAssert.Contains("\"locked\":true", _server.To("/v1/session/restore").Last().Body);
            StringAssert.DoesNotContain("\"id\":\"stone_tower\"", _server.To("/v1/session/restore").Last().Body);

            // nothing at all comes of these, and undo is still about the towers that were made red
            string history = _app.Saves.History();
            string[] tries =
            {
                "{\"op\":\"remove\",\"id\":\"clock\"}\n", Spawn("clock", "barrel", 0f), "{\"op\":\"scatter\",\"id\":\"clock\",\"asset\":\"barrel\",\"count\":4,\"area\":\"around\"}\n", Taller,
                "{\"op\":\"modify\",\"id\":\"clock\",\"scale\":3}\n", "{\"op\":\"modify\",\"id\":\"clock\",\"move\":[0,0,5]}\n", "{\"op\":\"joint\",\"id\":\"rope\",\"kind\":\"rope\",\"a\":\"clock\",\"to\":\"bell\"}\n",
                Spawn("clock.flag", "cube", -8f), "{\"op\":\"arrange\",\"ids\":[\"clock\",\"bell\"],\"shape\":\"line\",\"at\":[0,0,20]}\n",
            };
            foreach (string line in tries)
            {
                yield return Turned("change it", line + Changed);
                Assert.AreSame(clock, Of("clock"), line);
                Assert.AreEqual(1, clock.Items.Count, line);
                Assert.AreEqual("stone_tower", clock.Asset, line);
                Assert.AreEqual(at, clock.Items[0].Position, line);
                Assert.AreEqual(Vector3.one, clock.Items[0].Scale, line);
                Assert.That(Library.Asset("stone_tower").Size, Is.EqualTo(6f).Within(0.2f), line);
                Assert.IsNull(Of("clock.flag"), line);
                Assert.AreEqual(history, _app.Saves.History(), line);
            }

            // the story is held to it as well
            int turns = Turns.Count;
            _app.Conductor.SubmitEvent("the wave is over");
            yield return Until(() => Turns.Count > turns, "the story's turn");
            Turns[turns].Answer(200, "{\"op\":\"remove\",\"id\":\"stone_tower\"}\n" + Changed);
            yield return Until(() => !_app.Conductor.Busy, "that");
            Assert.AreSame(clock, Of("clock"));
            Assert.IsNull(Of("bell"));
        }

        [UnityTest]
        public IEnumerator WhatItIsMadeOfIsNotMadeAnewEither()
        {
            yield return Towers();
            yield return Turned("a gate", Spawn("way_in", "gate", 0f, 25f) + "{\"op\":\"remove\",\"id\":\"clock\"}\n{\"op\":\"modify\",\"id\":\"way_in\",\"locked\":true}\n" + Changed);
            yield return Turned("taller towers", Taller + Changed);
            Assert.That(Library.Asset("stone_tower").Size, Is.EqualTo(6f).Within(0.2f), "it would be another gate when the place is next put up");
        }

        [UnityTest]
        public IEnumerator AClearDoesNotTakeItAndNothingIsBuiltAsIfItHad()
        {
            yield return Towers();
            yield return Turned("lock the clock tower", Lock + Changed);
            string history = _app.Saves.History();
            yield return Turned("start over with a beach", "{\"op\":\"clear\",\"everything\":true}\n" + Spawn("palm", "palm_tree", 3f) + Changed);
            Assert.IsNotNull(Of("clock"));
            Assert.IsNotNull(Of("bell"));
            Assert.IsNull(Of("palm"));
            Assert.AreEqual(history, _app.Saves.History());
            StringAssert.Contains("locked: clock. This would have taken that away", Printed());

            // the next one is played as ever, and with nothing locked so is a clear
            yield return Turned("a palm", Spawn("palm", "palm_tree", 3f) + Changed);
            Assert.IsNotNull(Of("palm"));
            yield return Turned("unlock it and start over", Unlock + "{\"op\":\"clear\",\"everything\":true}\n" + Changed);
            Assert.IsNull(Of("clock"));
            Assert.IsNull(Of("palm"));
        }

        [UnityTest]
        public IEnumerator ALockIsInTheSaveAndUndoneAndUnlockedLikeAnyChange()
        {
            yield return Towers();
            yield return Turned("lock the clock tower", Lock + Changed);
            Assert.IsTrue(_app.Halt.Undo(), "locking it is a change");
            yield return Until(() => !_app.Saves.Loading, "the undoing");
            Assert.IsEmpty(Held);
            Assert.IsNotNull(Of("clock"));

            yield return Turned("lock the clock tower", Lock + Changed);
            Assert.IsTrue(_app.Saves.Save("towers"));
            _app.Saves.Flush();
            _app.World.ResetEverything(0f);
            yield return Until(() => Of("clock") == null, "an empty place");
            Assert.IsEmpty(Held);
            Assert.IsTrue(_app.Saves.Load("towers"));
            yield return Until(() => !_app.Saves.Loading, "the load");
            Assert.AreEqual(new List<string> { "clock" }, Held);
            yield return Turned("make the towers red", Red + Changed);
            Assert.IsFalse(IsRed("clock"));
            Assert.IsTrue(IsRed("bell"));

            yield return Turned("unlock the clock tower", Unlock + Changed);
            Assert.IsEmpty(Held);
            yield return Turned("make the towers red", Red + Changed);
            Assert.IsTrue(IsRed("clock"));
        }

        [UnityTest]
        public IEnumerator TheGameGoesOnWithWhatIsLocked()
        {
            yield return Towers();
            yield return Turned("a house with a bell", "{\"op\":\"structure\",\"id\":\"house\",\"at\":[30,0,0],\"rooms\":[{\"id\":\"hall\",\"size\":[6,6]}]}\n" +
                "{\"op\":\"when\",\"id\":\"rung\",\"event\":\"signal\",\"target\":\"now\",\"do\":[{\"act\":\"modify\",\"target\":\"clock\",\"tint\":\"#FF0000\"}]}\n" +
                "{\"op\":\"when\",\"id\":\"fall\",\"event\":\"signal\",\"target\":\"later\",\"do\":[{\"act\":\"remove\",\"target\":\"clock\"}]}\n" + Lock + Changed);
            int told = Told;
            _app.World.Rules.Fire("signal", new Rules.Subject { Group = "now" });
            yield return Until(() => IsRed("clock"), "the rule to colour it");
            yield return Turned("open the door", "{\"op\":\"door\",\"id\":\"exit\",\"state\":\"open\"}\n" + Changed);
            Assert.AreEqual(told, Told, "nothing was left out");
            _app.World.Rules.Fire("signal", new Rules.Subject { Group = "later" });
            yield return Until(() => Of("clock") == null, "the rule to take it");
            Assert.IsEmpty(Held, "and the lock goes with it");
            yield return Turned("a new one", Spawn("clock", "stone_tower", -8f) + Red + Changed);
            Assert.IsTrue(IsRed("clock"));
        }
    }
}
