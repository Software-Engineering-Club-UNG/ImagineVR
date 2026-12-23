using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The corners of some of the worked examples, as the headset gets them: balls that stop short, frames that are not
    /// strikes, a way out that is not one. Each is played through to its end in PlaybookTests.
    /// </summary>
    public class PlaybookWinTests : PlayedWorld
    {
        [SetUp]
        public void SetUp()
        {
            Bare();
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;
        }

        [TearDown]
        public void TearDown() => Sweep();

        IEnumerator Build(string example) => Build(Sent.Lines(example));

        // ------------------------------------------------------------------ bowling

        /// <summary>The pins a second ball clears are down before it is counted: the frame waits for it, or it counts again in the next.</summary>
        [UnityTest]
        public IEnumerator ABowlingSpareIsCountedWithItsSecondBall()
        {
            yield return Build("bowling");
            yield return Bowl(-0.75f, 8f, null);
            Assert.AreEqual(1, Number("throws"));
            Prop ball = null;
            yield return Until(() => (ball = GivenBall()) != null, 8f);
            ball.Drop();
            ball.Body.position = ball.transform.position = new Vector3(-0.75f, 0.19f, 2f);
            ball.Body.linearVelocity = new Vector3(0f, 0f, 8f);
            Fell("pins");
            yield return Seconds(1f);
            Assert.AreEqual(1, Number("frame"), "the ball is still on the lane");
            yield return Until(() => Number("frame") > 1, 10f);
            Assert.AreEqual(2, Number("frame"));
            Assert.AreEqual(20, Number("score"));
            yield return Seconds(5f);
            Assert.AreEqual(2, Number("frame"));
            Assert.AreEqual(0, Number("throws"), "that ball is not also the next frame's first");
        }

        [UnityTest]
        public IEnumerator BowlingsTenthFrameWithoutAStrikeTakesBothBalls()
        {
            yield return Build("bowling");
            _world.Play.Set("frame", 10.0);
            yield return Bowl(-0.75f, 8f, null);
            Assert.AreEqual(0, Number("wins"), "one ball of the tenth frame is still to come");
            Assert.AreEqual(10, Number("frame"));
            yield return Bowl(-0.75f, 8f, null);
            Assert.AreEqual(1, Number("wins"));
            yield return Seconds(5f);
            Assert.AreEqual(1, Number("wins"));
            Assert.AreEqual(1, Number("frame"));
        }

        /// <summary>The spare balls lie on the rack beside the user: they must not make a ball far down the lane pass for one in reach.</summary>
        [UnityTest]
        public IEnumerator ABowlingBallThatStopsShortOfThePitIsStillCounted()
        {
            yield return Build("bowling");
            // in the gutter, too slow to get as far as the pit
            Prop slow = GivenBall();
            Assert.IsNotNull(slow);
            slow.Drop();
            slow.Body.position = slow.transform.position = new Vector3(0.75f, 0.17f, 14f);
            slow.Body.linearVelocity = new Vector3(0f, 0f, 0.4f);
            float reached = 14f;
            for (float t = 0f; t < 30f && Number("throws") == 0; t += Frame)
            {
                yield return null;
                if (slow != null) reached = slow.transform.position.z;
            }
            Assert.Less(reached, 19.2f, "it never got to the pit");
            Assert.AreEqual(1, Number("throws"));
            yield return Seconds(3f);
            Assert.IsNotNull(GivenBall(), "and another is given");
            // one only put down at the user's end is not a throw
            yield return Seconds(2f);
            Prop ball = GivenBall();
            ball.Drop();
            ball.Body.position = ball.transform.position = new Vector3(0f, 0.4f, 1f);
            yield return Seconds(6f);
            Assert.AreEqual(1, Number("throws"));
        }

        [UnityTest]
        public IEnumerator ABowlingBallThrownOverTheRailIsStillCounted()
        {
            yield return Build("bowling");
            Prop ball = GivenBall();
            Assert.IsNotNull(ball);
            ball.Drop();
            ball.Body.position = ball.transform.position = new Vector3(1.6f, 0.19f, 10f);
            ball.Body.linearVelocity = new Vector3(0f, 0f, 0.4f);
            yield return Until(() => Number("throws") > 0, 30f);
            Assert.AreEqual(1, Number("throws"));
            yield return Seconds(3f);
            Assert.IsNotNull(GivenBall(), "and another is given");
        }

        [UnityTest]
        public IEnumerator ABowlingBallSpinningWhereItStoppedIsCountedAsSoonAsOneThatIsNot()
        {
            yield return Build("bowling");
            Prop ball = GivenBall();
            Assert.IsNotNull(ball);
            ball.Drop();
            // on the wood of the lane, which hardly slows a spin
            ball.Body.position = ball.transform.position = new Vector3(0f, 0.19f, 8f);
            ball.Body.linearVelocity = new Vector3(0f, 0f, 0.4f);
            ball.Body.angularVelocity = new Vector3(0f, 6f, 0f);
            yield return Until(() => Number("throws") > 0, 28f);
            Assert.AreEqual(1, Number("throws"));
        }

        // ------------------------------------------------------------------ mini golf

        /// <summary>A putt from this side of the windmill (whether the ball gets under it is not the rules' business).</summary>
        IEnumerator Putt(float speed)
        {
            Prop ball = null;
            yield return Until(() => (ball = GolfBall()) != null, 5f);
            Assert.IsNotNull(ball, "no ball at the tee");
            _world.Rules.Fire("strike", Rules.Of(ball));
            Assert.AreEqual(1, Number("strokes"));
            ball.Unpark();
            ball.Body.position = ball.transform.position = new Vector3(0f, 0.11f, 11.4f);
            ball.Body.linearVelocity = new Vector3(0f, 0f, speed);
            // long enough for a hard one to come back off the far kerb
            yield return Seconds(5f);
        }

        [UnityTest]
        public IEnumerator MiniGolfIsWonOnTheThirdPuttInTheCupHoweverHard()
        {
            yield return Build("mini_golf");
            float[] speeds = { 2f, 2.5f, 3f, 3.5f, 4f, 4.5f, 5f, 6f, 7f, 8f };
            for (int go = 0; go < speeds.Length; go++)
            {
                yield return Putt(speeds[go]);
                Assert.AreEqual((go + 1) % 3 + 1, Number("hole"), "putt " + go + " at " + speeds[go] + " m/s counts once");
                Assert.AreEqual((go + 1) / 3, Number("wins"), "after putt " + go);
                Assert.AreEqual(0, Number("strokes"));
            }
        }

        // ------------------------------------------------------------------ the escape room

        [UnityTest]
        public IEnumerator TheLockedStudyCannotBeWonFromInside()
        {
            yield return Build("escape");
            for (float x = -3f; x <= 3f; x += 1.5f)
                for (float z = -8.2f; z <= -0.8f; z += 1.2f)
                {
                    _vehicle.PlaceAt(new Vector3(x, 0f, z), 0f);
                    yield return Seconds(0.1f);
                    Assert.AreEqual(0, Number("wins"), "won at " + x + ", " + z);
                }
            foreach (float yaw in new[] { 180f, 150f, 210f, 90f, 270f })
            {
                yield return Walk(new Vector3(0f, 0f, -6f), yaw, 4f);
                Assert.Greater(_rig.Head.position.z, -8.5f, "the walls hold");
            }
            _pointer.transform.position = new Vector3(0f, 1.2f, -7.5f);
            _pointer.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            Assert.IsTrue(_world.Structures.TryInteract(_pointer.transform, true));
            yield return Walk(new Vector3(0f, 0f, -6f), 180f, 3f);
            Assert.Greater(_rig.Head.position.z, -8.5f, "the front door is locked");
            Assert.AreEqual(0, Number("wins"));
        }

        [UnityTest]
        public IEnumerator TheEscapeIsLostWhenTimeRunsOutAndCannotThenBeWon()
        {
            yield return Build("escape");
            yield return Solve();
            yield return TakeKey();
            _world.Play.Set("clock", 0.2);
            yield return Seconds(1f);
            Assert.AreEqual(1, Number("losses"));
            yield return LeaveByTheFront();
            Assert.Less(_rig.Head.position.z, -8.75f, "outside");
            Assert.AreEqual(0, Number("wins"));
            Assert.AreEqual(1, Number("losses"));
        }
    }
}
