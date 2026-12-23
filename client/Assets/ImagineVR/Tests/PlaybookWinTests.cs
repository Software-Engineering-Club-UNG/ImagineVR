using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Worked examples played to their end, as the headset gets them: PlaybookRepaired.txt is what the server
    /// sends for them (test_playable.py holds it to that).
    /// </summary>
    public class PlaybookWinTests
    {
        const float Frame = 1f / 72f;
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        GameObject _root, _head, _rigObject, _pointer;
        World _world;
        Rig _rig;
        Vehicle _vehicle;
        Gamepad _pad;
        InputAction _left, _right;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _world.Head = _rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(null, _rig.Head);
            _vehicle.Init(_rig, _world, terminal);
            _world.Vehicle = _vehicle;
            _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = false;
            _pointer = new GameObject("Pointer");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _left?.Dispose();
            _right?.Dispose();
            if (_pad != null) InputSystem.RemoveDevice(_pad);
            _left = _right = null;
            _pad = null;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            Object.DestroyImmediate(_pointer);
            foreach (Creature c in Object.FindObjectsByType<Creature>(FindObjectsSortMode.None)) Object.DestroyImmediate(c.gameObject);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        static IEnumerator Until(Func<bool> done, float within)
        {
            for (float t = 0f; t < within && !done(); t += Frame) yield return null;
        }

        IEnumerator Build(string example)
        {
            string path = Path.Combine(Application.dataPath, "ImagineVR", "Tests", "PlaybookRepaired.txt");
            bool mine = false;
            foreach (string line in File.ReadAllLines(path))
            {
                if (line.StartsWith("#", StringComparison.Ordinal)) { mine = line == "# " + example; continue; }
                if (!mine || line.Length == 0) continue;
                Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
                _world.Apply(s);
            }
            // The ground is made on another thread, in real time. Frames here go by as fast as they can, each
            // a full one to the game: held back, or a busy machine lets the clock of the game run out meanwhile.
            for (float asked = Time.realtimeSinceStartup; Time.realtimeSinceStartup - asked < 20f && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f));)
            {
                System.Threading.Thread.Sleep((int)(Frame * 1000f) + 1);
                yield return null;
            }
            yield return Seconds(3f);
        }

        int Number(string name) => (int)Math.Round(_world.Play.Number(name));
        float Ask(string function, params string[] args) => (float)_world.Play.World(function, new List<string>(args));

        // ------------------------------------------------------------------ bowling

        Prop GivenBall()
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.Given && p.Def.Id == "bowling_ball") return p;
            return null;
        }

        /// <summary>
        /// The ball in reach rolled down the lane from `x`, then everything it sets off waited out: it is taken
        /// at the pit, counted, another given and the pins stood again. Says how many pins were down when it was counted.
        /// </summary>
        IEnumerator Bowl(float x, float speed, List<int> down)
        {
            Prop ball = null;
            yield return Until(() => (ball = GivenBall()) != null, 8f);
            Assert.IsNotNull(ball, "no ball was given back");
            int frame = Number("frame"), throws = Number("throws"), wins = Number("wins"), most = 0;
            ball.Drop();
            ball.Body.position = ball.transform.position = new Vector3(x, 0.19f, 2f);
            ball.Body.linearVelocity = new Vector3(0f, 0f, speed);
            bool counted = false;
            // a ball that stops among the pins creeps for a long while before it counts as at rest
            for (float t = 0f; t < 30f && !counted; t += Frame)
            {
                yield return null;
                counted = Number("throws") != throws || Number("frame") != frame || Number("wins") != wins;
                if (!counted) most = Mathf.Max(most, (int)Ask("tipped", "pins"));
            }
            Assert.IsTrue(counted, "the throw from x " + x + " was never counted");
            down?.Add(most);
            yield return Seconds(3f);
        }

        void Fell(string root)
        {
            int n = 0;
            foreach (Prop p in _world.Props.All)
            {
                if (p == null || !p.GroupId.StartsWith(root, StringComparison.Ordinal)) continue;
                // laid down off to the side, out of the ball's way
                p.Body.isKinematic = true;
                p.Body.rotation = p.transform.rotation = Quaternion.Euler(0f, 0f, 90f);
                p.Body.position = p.transform.position = new Vector3(3f + 0.6f * n++, 0.1f, 17f);
            }
            Assert.AreEqual(10, n, "ten pins");
        }

        [UnityTest]
        public IEnumerator BowlingIsWonAfterTenFramesEndingOnAStrikeAndOnlyOnce()
        {
            yield return Build("bowling");
            Assert.AreEqual(1, Number("frame"));
            Assert.AreEqual(0, Number("throws"));
            var down = new List<int>();
            int completed = 0;
            // ten goes and more, at pins that physics decides about
            float[] aim = { 0f, 0.08f, -0.08f, 0.16f, -0.16f };
            for (int go = 0; completed < 9 && go < 20; go++)
            {
                int frame = Number("frame");
                yield return Bowl(aim[go % aim.Length], 8f, down);
                Assert.AreEqual(0, Number("wins"), "won after only " + completed + " frames");
                if (Number("frame") != frame) { completed++; Assert.AreEqual(frame + 1, Number("frame")); }
            }
            Debug.Log("bowling: " + down.Count + " balls, pins down " + string.Join(",", down));
            Assert.AreEqual(9, completed);
            Assert.AreEqual(10, Number("frame"), "the tenth frame is the last the board shows");
            int before = Number("score");
            Fell("pins");
            yield return Seconds(0.5f);
            Assert.AreEqual(0, Number("wins"), "not until a ball of the tenth frame is in");
            Prop ball = null;
            yield return Until(() => (ball = GivenBall()) != null, 8f);
            ball.Drop();
            ball.Body.position = ball.transform.position = new Vector3(0f, 0.19f, 2f);
            ball.Body.linearVelocity = new Vector3(0f, 0f, 8f);
            yield return Until(() => Number("wins") > 0, 10f);
            Assert.AreEqual(1, Number("wins"), "a strike in the tenth ends the game");
            Assert.AreEqual(before + 20, Number("score"), "the last frame is in the score shown");
            Assert.AreEqual(1, Number("frame"), "a new game");
            yield return Seconds(6f);
            Assert.AreEqual(1, Number("wins"));
            Assert.AreEqual(0, Number("score"));
            yield return Bowl(0f, 8f, null);
            Assert.AreEqual(1, Number("wins"), "the next game is not won by its first ball");
        }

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

        Prop GolfBall()
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == "golf_ball") return p;
            return null;
        }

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

        /// <summary>
        /// The course as it is played: from the tee, under the windmill and into the cup, and where a putt
        /// stops short the next is from there. Harder the further it is, and always straight at the cup.
        /// </summary>
        [UnityTest]
        public IEnumerator MiniGolfIsPlayedFromTheTeeUnderTheWindmillToAWin()
        {
            yield return Build("mini_golf");
            var cup = new Vector3(0f, 0f, 12.4f);
            var played = new System.Text.StringBuilder();
            for (int go = 1; go <= 3; go++)
            {
                Prop ball = null;
                yield return Until(() => (ball = GolfBall()) != null && ball.transform.position.z < 2f, 6f);
                Assert.IsNotNull(ball, "no ball at the tee: " + played);
                played.Append("\nhole ").Append(go).Append(" from ").Append(ball.transform.position.ToString("0.00"));
                int strokes = 0, hole = Number("hole");
                for (; strokes < 6 && Number("hole") == hole; strokes++)
                {
                    Vector3 to = cup - ball.transform.position;
                    to.y = 0f;
                    _world.Rules.Fire("strike", Rules.Of(ball));
                    ball.Unpark();
                    ball.Body.linearVelocity = to.normalized * Mathf.Clamp(1f + to.magnitude * 0.55f, 1.2f, 8f);
                    // until it is in, or has as good as stopped
                    yield return Seconds(0.5f);
                    yield return Until(() => Number("hole") != hole || ball == null || ball.Body.linearVelocity.magnitude < 0.05f, 12f);
                    played.Append("; ").Append(Number("hole") != hole ? "in" : ball != null ? ball.transform.position.ToString("0.00") : "gone");
                }
                SessionLog.Write("played", "course", played.ToString());
                Assert.AreNotEqual(hole, Number("hole"), "never in the cup: " + played);
                Assert.AreEqual(go / 3, Number("wins"), "after hole " + go);
                yield return Seconds(1f);
            }
            Debug.Log("mini golf: " + played);
        }

        // ------------------------------------------------------------------ the escape room

        void Press(string id)
        {
            Vector3 at = _world.Rules.Nearest(id, out bool found).Position;
            Assert.IsTrue(found, id);
            Hittable hit = Array.Find(Hittable.All.ToArray(), h => h.Group == id);
            if (hit != null) at = hit.GetComponent<Collider>().bounds.center;
            _pointer.transform.position = at + new Vector3(0f, 0.6f, -1.2f);
            _pointer.transform.LookAt(at);
            Assert.IsTrue(_world.TryPress(_pointer.transform), "nothing answered at " + id);
        }

        /// <summary>On foot, straight on the way the head faces.</summary>
        IEnumerator Walk(Vector3 from, float yaw, float seconds)
        {
            _vehicle.PlaceAt(from, yaw);
            yield return Seconds(0.3f);
            _vehicle.Autopilot = Vector2.up;
            yield return Seconds(seconds);
            _vehicle.Autopilot = Vector2.zero;
            yield return Seconds(0.3f);
        }

        IEnumerator Solve()
        {
            Press("lever_raven");
            yield return Seconds(0.2f);
            Press("lever_rose");
            yield return Seconds(2f);
            Assert.AreEqual(2, Number("step"), "solved");
        }

        IEnumerator TakeKey()
        {
            Prop key = null;
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == "exit_key") key = p;
            Assert.IsNotNull(key);
            _vehicle.PlaceAt(new Vector3(0f, 0f, 6f), 0f);
            typeof(Grabber).GetMethod("Grab", Hidden).Invoke(_rig.RightGrabber, new object[] { key, "grip" });
            yield return Seconds(0.2f);
            _rig.RightGrabber.ForceRelease();
        }

        /// <summary>The front door opened by hand and walked through.</summary>
        IEnumerator LeaveByTheFront()
        {
            _vehicle.PlaceAt(new Vector3(0f, 0f, -7.5f), 180f);
            yield return Seconds(0.3f);
            _pointer.transform.position = new Vector3(0f, 1.2f, -7.5f);
            _pointer.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            Assert.IsTrue(_world.Structures.TryInteract(_pointer.transform, true), "the front door");
            yield return Seconds(1.5f);
            yield return Walk(new Vector3(0f, 0f, -7.5f), 180f, 2.5f);
        }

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
        public IEnumerator TheEscapeIsWonOnceByLeversKeyAndFrontDoor()
        {
            yield return Build("escape");
            yield return Solve();
            // once solved, the levers cannot take it back and lock them out of the key
            Press("lever_crown");
            Press("lever_raven");
            yield return Seconds(0.3f);
            Assert.AreEqual(2, Number("step"));
            yield return TakeKey();
            Assert.AreEqual(3, Number("step"));
            yield return LeaveByTheFront();
            Assert.Less(_rig.Head.position.z, -8.75f, "outside");
            Assert.AreEqual(1, Number("wins"));
            yield return Walk(_rigObject.transform.position, 0f, 3f);
            yield return Walk(_rigObject.transform.position, 180f, 3f);
            Assert.AreEqual(1, Number("wins"), "going out again is not escaping again");
            _world.Play.Set("clock", 0.2);
            yield return Seconds(1f);
            Assert.AreEqual(0, Number("losses"), "the clock cannot lose what is won");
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

        // ------------------------------------------------------------------ the rescue
        /// <summary>The real controls of a headset: left stick to go, right stick to rise and fall.</summary>
        void Sticks()
        {
            _pad = InputSystem.AddDevice<Gamepad>();
            _left = new InputAction("TestMove", InputActionType.Value, "<Gamepad>/leftStick");
            _right = new InputAction("TestTurn", InputActionType.Value, "<Gamepad>/rightStick");
            _left.Enable();
            _right.Enable();
            _rig.enabled = false;
            typeof(Rig).GetField("_stickL", Hidden).SetValue(_rig, _left);
            typeof(Rig).GetField("_stickR", Hidden).SetValue(_rig, _right);
            typeof(Rig).GetField("<XrActive>k__BackingField", Hidden).SetValue(_rig, true);
        }

        void Push(Vector2 go, Vector2 climb)
        {
            InputSystem.QueueDeltaStateEvent(_pad.leftStick, go);
            InputSystem.QueueDeltaStateEvent(_pad.rightStick, climb);
            InputSystem.Update();
        }

        Vector3 Climber(string id)
        {
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == id) return c.transform.position;
            Assert.Fail("no climber " + id);
            return default;
        }

        float Above(float x, float z, float y) => y - _world.SurfaceHeight(x, z) - Ask("height") + _vehicle.Model.Altitude;

        /// <summary>Set down still, `short_` metres south of a climber and level with them, nose towards them.</summary>
        IEnumerator LineUp(Vector3 at, float short_)
        {
            Push(Vector2.zero, Vector2.zero);
            yield return Seconds(5f);
            Vector3 from = at + new Vector3(0f, 0f, -short_);
            _vehicle.transform.SetPositionAndRotation(new Vector3(from.x, at.y + 4f, from.z), Quaternion.identity);
            _vehicle.Model.Altitude = Mathf.Max(0f, Above(from.x, from.z, at.y + 4f));
            yield return Seconds(1.5f);
        }

        /// <summary>Flies level with the climber until `done`, the height held by hand as the ground below changes.</summary>
        IEnumerator Level(Vector3 at, Vector2 stick, float seconds, Func<bool> done)
        {
            Push(stick, Vector2.zero);
            for (float t = 0f; t < seconds && !done(); t += Frame)
            {
                Vector3 p = _vehicle.transform.position;
                _vehicle.Model.Altitude = Mathf.Max(0f, Above(p.x, p.z, at.y + 4f));
                yield return null;
            }
        }

        /// <summary>Comes in fast, then lets go of the stick and hovers.</summary>
        IEnumerator Winch(string climber, string zone)
        {
            Vector3 at = Climber(climber);
            yield return LineUp(at, 11f);
            Assert.AreEqual(0f, Ask("inside", zone), "starts outside");
            yield return Level(at, Vector2.up, 5f, () => Ask("inside", zone) > 0f);
            Assert.AreEqual(1f, Ask("inside", zone), "reached " + zone);
            Assert.Greater(_vehicle.Speed, 5f, "too fast to be winched as they arrive");
            // the beam goes with the climber, once they are up
            yield return Level(at, Vector2.zero, 4f, () => false);
        }

        /// <summary>Down onto the pad from well above it, on the right stick alone.</summary>
        IEnumerator Land()
        {
            Push(Vector2.zero, Vector2.zero);
            yield return Seconds(5f);
            _vehicle.transform.SetPositionAndRotation(new Vector3(0f, _vehicle.transform.position.y, 6f), Quaternion.identity);
            _vehicle.Model.Altitude = 20f;
            yield return Seconds(2f);
            Assert.AreEqual(0f, Ask("inside", "helipad"), "starts above the zone");
            int saved = Number("saved");
            Push(Vector2.zero, Vector2.down);
            yield return Until(() => Ask("inside", "helipad") > 0f, 5f);
            yield return Seconds(0.1f);
            Assert.Greater(Ask("height"), 4f, "enters the zone still high");
            Assert.AreEqual(saved, Number("saved"), "nobody steps out up there");
            yield return Until(() => _vehicle.Model.Altitude <= 0f, 8f);
            Push(Vector2.zero, Vector2.zero);
            yield return Seconds(2f);
            Assert.Less(Ask("height"), 4f, "down");
        }

        [UnityTest]
        public IEnumerator BothClimbersAreWinchedByHoveringAndSetDownByLandingOnThePad()
        {
            yield return Build("rescue");
            Sticks();
            Assert.IsNotNull(_vehicle.Model, "flying the helicopter");

            // straight through without slowing: nobody comes up
            Vector3 dara = Climber("climber_a");
            yield return LineUp(dara, 30f);
            float fastest = 0f;
            bool wasIn = false;
            yield return Level(dara, Vector2.up, 8f, () =>
            {
                if (Ask("inside", "ledge_a") > 0f) { wasIn = true; fastest = Mathf.Max(fastest, _vehicle.Speed); }
                return _vehicle.transform.position.z > dara.z + 12f;
            });
            Assert.IsTrue(wasIn, "flew through the beam");
            Assert.Greater(fastest, 5f);
            Assert.AreEqual(0, Number("aboard"), "too fast");

            yield return Winch("climber_a", "ledge_a");
            Assert.AreEqual(1, Number("aboard"));
            yield return Seconds(1f);
            Assert.AreEqual(1, Number("aboard"), "once");
            yield return Land();
            Assert.AreEqual(1, Number("saved"));
            Assert.AreEqual(0, Number("aboard"));
            Assert.AreEqual(0, Number("wins"));
            yield return Land();
            Assert.AreEqual(1, Number("saved"), "an empty helicopter saves no one");

            yield return Winch("climber_b", "ledge_b");
            Assert.AreEqual(1, Number("aboard"));
            yield return Land();
            Assert.AreEqual(2, Number("saved"));
            Assert.AreEqual(1, Number("wins"));
            yield return Land();
            Assert.AreEqual(1, Number("wins"));
            Assert.AreEqual(0, Number("losses"));
        }
    }
}
