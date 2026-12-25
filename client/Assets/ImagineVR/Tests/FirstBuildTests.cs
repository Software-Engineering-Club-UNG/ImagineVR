using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>The first build of somebody who plays alone at a desk (#165). What it does in a headset, and in a Mac's world, is in HostedPlayTests.First.cs.</summary>
    public sealed class FirstBuildTests : InApp
    {
        const string Ball = "{\"op\":\"spawn\",\"id\":\"red_ball\",\"asset\":\"ball\",\"at\":[0.4,0,1.4],\"physics\":true}\n";

        IEnumerator Shows(FirstBuild.Step step, string what)
        {
            yield return Until(() => _app.First.Now == step, step + ", and it is at " + _app.First.Now);
            yield return Until(() => Printed().Contains(what), "\"" + what + "\" in: " + Printed());
        }

        IEnumerator Waits(float seconds) { for (float until = Time.unscaledTime + seconds; Time.unscaledTime < until;) yield return null; }

        /// <summary>They ask for something, and the server answers that.</summary>
        IEnumerator Asks(string answer)
        {
            int before = Turns.Count;
            _app.Conductor.SubmitText("something");
            yield return Until(() => Turns.Count == before + 1, "the turn");
            Turns[before].Answer(200, answer + "{\"op\":\"done\",\"outcome\":\"built\"}\n");
            yield return Until(() => !_app.Conductor.Busy, "its end");
        }

        IEnumerator InHand(Key key, bool right, float seconds)
        {
            Prop ball = _app.World.Props.All.Single(p => p.GroupId == "red_ball");
            Grabber hand = right ? _app.Rig.RightGrabber : _app.Rig.LeftGrabber;
            ball.Body.position = ball.transform.position = hand.transform.position;
            Physics.SyncTransforms();
            InputSystem.QueueStateEvent(_keys, new KeyboardState(key));
            yield return Until(() => hand.Held == ball, "the ball in the hand");
            yield return Waits(seconds);
            yield return Keys();
            yield return Until(() => hand.Held == null, "the ball out of the hand");
        }

        /// <summary>All that is kept, with what is in it, but for the log of the session and that they know the first build.</summary>
        static string[] Files() => Directory.GetFiles(ImagineApp.Data, "*", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(Path.GetDirectoryName(SessionLog.Path)) && Path.GetFileName(f) != "first-build.json").OrderBy(f => f).Select(f => f + "\n" + File.ReadAllText(f)).ToArray();

        [UnityTest]
        public IEnumerator WhoPlaysAloneIsLedThroughItWithEitherHand([Values(false, true)] bool right)
        {
            _app.ResetEverything("test");
            yield return Shows(FirstBuild.Step.Say, "1 of 3 Say something small Press Enter and type \"a red ball\", or hold Space and say it. B skips this.");
            Assert.AreEqual("try \"a red ball\"", _app.Voice.HintText());
            yield return Asks("{\"op\":\"error\",\"message\":\"The AI can't be reached.\"}\n");
            yield return Shows(FirstBuild.Step.Say, "Nothing is lost. Press Enter and type \"a red ball\"");
            yield return Asks("{\"op\":\"say\",\"text\":\"Hello.\"}\n");
            yield return Shows(FirstBuild.Step.Say, "Nothing was built by that. Say what you want to see: \"a red ball\".");
            yield return Asks("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.1}\n{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.1}\n" + Ball);
            yield return Shows(FirstBuild.Step.Take, "2 of 3 Pick it up Look at it and hold E for your right hand, or Q for your left. It drops when you let go. What can be used: E and click, or Q and Z. B skips this.");

            Key key = right ? Key.E : Key.Q;
            yield return InHand(key, right, 0.1f);
            yield return Shows(FirstBuild.Step.Take, "Keep holding: it drops when you let go.");
            yield return InHand(key, right, 1f);
            yield return Shows(FirstBuild.Step.Change, "3 of 3 Change it Press Enter and type \"make it blue\", or hold Space and say it.");
            yield return Asks("{\"op\":\"modify\",\"id\":\"red_ball\",\"tint\":\"#2050FF\"}\n");
            yield return Shows(FirstBuild.Step.Off, "That is how everything here is made: say it, take it, change it.");
            yield return Shows(FirstBuild.Step.Off, "To see it again: press H with empty hands, and then B.");
            yield return Waits(0.5f);
            Assert.AreEqual(4, Turns.Count, "it asks for nothing by itself");
            Assert.IsTrue(FirstBuild.Known);

            // and whoever starts over knows it
            _app.ResetEverything("test");
            yield return Frames(5);
            Assert.IsFalse(_app.First.On);
        }

        [UnityTest]
        public IEnumerator ItIsLeftWithAButtonAndSeenAgainFromHelpAndNothingOfTheirsChanges()
        {
            var ear = (FakeEar)Ear.Here;
            yield return Asks("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.1}\n{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.1}\n" + Ball);
            Assert.IsFalse(_app.First.On);
            yield return Waits(1f);
            string[] files = Files();
            Assert.IsNotEmpty(files, "nothing is kept of the place that they made");
            int things = _app.World.Props.All.Count;
            IEnumerator Help()
            {
                yield return Keys(Key.H);
                yield return Keys();
                for (float until = Time.unscaledTime + 4f; Time.unscaledTime < until && !Printed().Contains("B shows you a first build, step by step.");) { ear.Hears(0.05f, FakeEar.Speech()); yield return null; }
                StringAssert.Contains("B shows you a first build, step by step.", Printed());
                yield return Keys(Key.B);
                yield return Keys();
            }
            yield return Help();
            yield return Shows(FirstBuild.Step.Say, "1 of 3");
            yield return Waits(2.5f);
            Assert.AreEqual(FirstBuild.Step.Say, _app.First.Now, "what was there before they began is not what they have made");
            yield return Keys(Key.B);
            yield return Keys();
            yield return Shows(FirstBuild.Step.Off, "Skipped. To see it again: press H with empty hands, and then B.");
            _app.Terminal.Clear();
            yield return Help();
            yield return Shows(FirstBuild.Step.Say, "1 of 3");
            yield return Keys(Key.B);
            yield return Keys();
            Assert.IsFalse(_app.First.On);
            Assert.AreEqual((1, things), (Turns.Count, _app.World.Props.All.Count));
            CollectionAssert.AreEqual(files, Files(), "a save was made or changed");
        }
    }
}
