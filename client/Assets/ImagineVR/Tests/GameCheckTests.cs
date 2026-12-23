using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// A game the server found could not be won, played as it was written and as it was sent after all: GameChecked.txt
    /// has both (test_game_check.py holds it to what the server does). Three holes, and a win that waited for a fourth
    /// on a counter that stopped at three.
    /// </summary>
    public class GameCheckTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head, _rigObject;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _rigObject = new GameObject("Rig");
            Rig rig = _rigObject.AddComponent<Rig>();
            rig.Build();
            _world.Head = rig.Head;
            Vehicle vehicle = _rigObject.AddComponent<Vehicle>();
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(null, rig.Head);
            vehicle.Init(rig, _world, terminal);
            _world.Vehicle = vehicle;
            rig.LeftGrabber.enabled = rig.RightGrabber.enabled = false;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerator Build(string section)
        {
            bool mine = false;
            int played = 0;
            foreach (string line in File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "GameChecked.txt")))
            {
                if (line.StartsWith("#", StringComparison.Ordinal)) { mine = line == "# " + section; continue; }
                if (!mine) continue;
                Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
                _world.Apply(s);
                played++;
            }
            Assert.Greater(played, 10, section);
            for (int i = 0; i < 900 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
            yield return Seconds(3f);
        }

        int Number(string name) => (int)Math.Round(_world.Play.Number(name));

        Prop Ball()
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == "golf_ball") return p;
            return null;
        }

        /// <summary>A gentle putt from this side of the windmill, and time for the ball to be put back on the tee.</summary>
        IEnumerator Putt()
        {
            Prop ball = Ball();
            Assert.IsNotNull(ball, "no ball at the tee");
            _world.Rules.Fire("strike", Rules.Of(ball));
            Assert.AreEqual(1, Number("strokes"));
            ball.Unpark();
            ball.Body.position = ball.transform.position = new Vector3(0f, 0.11f, 11.4f);
            ball.Body.linearVelocity = new Vector3(0f, 0f, 2.5f);
            yield return Seconds(5f);
            Assert.AreEqual(0, Number("strokes"), "it went in");
        }

        [UnityTest]
        public IEnumerator AGamePutRightByTheServerIsWonOnce()
        {
            yield return Build("as sent");
            Assert.AreEqual(1, Number("hole"));
            for (int hole = 1; hole <= 3; hole++)
            {
                Assert.AreEqual(0, Number("wins"), "not before the third is in");
                yield return Putt();
                Assert.AreEqual(hole + 1, Number("hole"));
            }
            Assert.AreEqual(1, Number("wins"), "the course is complete");
            yield return Putt();
            yield return Seconds(5f);
            Assert.AreEqual(1, Number("wins"), "and complete only once");
            Assert.AreEqual(0, Number("losses"));
        }

        [UnityTest]
        public IEnumerator AsItWasWrittenNobodyCouldWinIt()
        {
            yield return Build("as written");
            for (int putt = 0; putt < 4; putt++) yield return Putt();
            Assert.AreEqual(3, Number("hole"), "the counter stops at its max");
            Assert.AreEqual(0, Number("wins"));
        }
    }
}
