using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What the server sends for the worked examples, kept in PlaybooksSent.txt (test_playbooks.py holds it to what it sends today, and writes it).</summary>
    static class Sent
    {
        /// <summary>One example: the statements that build it, what the user says once it has been played, and the answer to that.</summary>
        public sealed class Answer
        {
            public string Title, Asks;
            public readonly List<string> First = new List<string>(), Next = new List<string>();
        }

        static List<Answer> _all;

        public static List<Answer> All
        {
            get
            {
                if (_all != null) return _all;
                var all = new List<Answer>();
                foreach (string line in File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "PlaybooksSent.txt")))
                {
                    if (line.Length == 0) continue;
                    if (line.StartsWith("# ", StringComparison.Ordinal)) all.Add(new Answer { Title = line.Substring(2) });
                    else if (line.StartsWith("> ", StringComparison.Ordinal)) all[all.Count - 1].Asks = line.Substring(2);
                    else (all[all.Count - 1].Asks == null ? all[all.Count - 1].First : all[all.Count - 1].Next).Add(line);
                }
                return _all = all;
            }
        }

        public static Answer Of(string title) => All.Find(a => a.Title == title);

        /// <summary>The lines that build an example.</summary>
        public static List<string> Lines(string title)
        {
            Answer answer = Of(title);
            Assert.IsNotNull(answer, title + " is not in PlaybooksSent.txt: python tests/test_playbooks.py writes it");
            return answer.First.FindAll(line => Statement.TryParse(line, out Statement s) && s.IsWorld);
        }
    }

    /// <summary>
    /// Where a controller is, laid on its hand each frame before anything asks, as the Rig does with what a headset
    /// tracks. A hand is also a body of its own: put somewhere only once, physics takes it back to where it last had it.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    sealed class Tracked : MonoBehaviour
    {
        /// <summary>Where it is, as the rig sees it: it goes where the rig goes.</summary>
        public Vector3 At;
        Quaternion _turned;

        public void Put(Vector3 at, Quaternion facing)
        {
            transform.SetPositionAndRotation(at, facing);
            At = transform.localPosition;
            _turned = transform.localRotation;
        }

        void Update()
        {
            transform.localPosition = At;
            transform.localRotation = _turned;
        }
    }

    /// <summary>How fast something goes, from where it was a third of a second ago: it moves in steps of its own, and from one frame to the next it stands or leaps.</summary>
    sealed class Pace
    {
        readonly Queue<Vector3> _was = new Queue<Vector3>();
        readonly float _leap;
        Vector3 _last;

        /// <summary>`leap`: further than this from one frame to the next, and it is another thing than before.</summary>
        public Pace(float leap = 1.5f) { _leap = leap; }

        public Vector3 Of(Vector3 now)
        {
            if (_was.Count > 0 && (now - _last).magnitude > _leap) _was.Clear();
            _last = now;
            _was.Enqueue(now);
            if (_was.Count > 25) _was.Dequeue();
            return _was.Count < 8 ? Vector3.zero : (now - _was.Peek()) / ((_was.Count - 1) * Time.deltaTime);
        }
    }

    /// <summary>A world with someone in it who plays: on foot, with their hands, and with the sticks and triggers of a headset's controllers.</summary>
    public abstract class PlayedWorld
    {
        protected const float Frame = 1f / 72f;
        protected const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        protected GameObject _rigObject, _pointer;
        protected World _world;
        protected Rig _rig;
        protected Vehicle _vehicle;
        GameObject _root, _head;
        Gamepad _pad;
        private protected Tracked _right, _left;
        readonly List<InputAction> _controls = new List<InputAction>();

        /// <summary>The world, the user and what they ride, without the app around them.</summary>
        protected void Bare()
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
            _pointer = new GameObject("Pointer");
        }

        /// <summary>Takes away what `Bare` and `Controllers` made, and what was played with.</summary>
        protected void Sweep()
        {
            Time.captureDeltaTime = 0f;
            foreach (InputAction action in _controls) action.Dispose();
            _controls.Clear();
            if (_pad != null) InputSystem.RemoveDevice(_pad);
            _pad = null;
            if (_world != null) _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            Object.DestroyImmediate(_pointer);
            foreach (Creature c in Object.FindObjectsByType<Creature>(FindObjectsSortMode.None)) Object.DestroyImmediate(c.gameObject);
        }

        protected static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        protected static IEnumerator Until(Func<bool> done, float within)
        {
            for (float t = 0f; t < within && !done(); t += Frame) yield return null;
        }

        /// <summary>
        /// The ground is made on another thread, in real time. Frames here go by as fast as they can, each
        /// a full one to the game: held back, or a busy machine lets the clock of the game run out meanwhile,
        /// and what is loose falls out of the world before there is ground to stand it on.
        /// </summary>
        protected IEnumerator Ground()
        {
            for (float asked = Time.realtimeSinceStartup; Time.realtimeSinceStartup - asked < 20f && Unsettled;)
            {
                System.Threading.Thread.Sleep((int)(Frame * 1000f) + 1);
                yield return null;
            }
        }

        /// <summary>Is there ground on its way under the user? A house, or space, has none and is not waited for; nor is it by who flies high over it.</summary>
        protected bool Unsettled
        {
            get
            {
                Vector3 at = _rigObject.transform.position;
                bool aloft = _vehicle.Model != null && _vehicle.Model.Altitude > 20f;
                return _world.Terrain.Generating || !aloft && _world.Terrain.HasGround && !_world.Terrain.Covers(at.x, at.z);
            }
        }

        /// <summary>Statements put straight into the world, as the headset gets them, and a moment for them to settle.</summary>
        protected IEnumerator Build(List<string> lines, int seed = 0)
        {
            foreach (string line in lines)
            {
                Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
                if (seed > 0 && s.Op == "terrain") s.Fields["seed"] = (double)seed;
                _world.Apply(s);
            }
            yield return Ground();
            yield return Seconds(3f);
        }

        // ------------------------------------------------------------------ what there is

        protected int Number(string name) => (int)Math.Round(_world.Play.Number(name));
        protected float Ask(string function, params string[] args) => (float)_world.Play.World(function, new List<string>(args));
        protected int Count(string name) => (int)Ask("count", name);
        protected int Tipped(string name) => (int)Ask("tipped", name);

        protected Prop Find(Predicate<Prop> which)
        {
            foreach (Prop p in _world.Props.All) if (p != null && which(p)) return p;
            return null;
        }

        protected List<Prop> Every(string group)
        {
            var all = new List<Prop>();
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == group) all.Add(p);
            return all;
        }

        protected Prop Only(string id)
        {
            Prop p = Find(q => q.GroupId == id);
            Assert.IsNotNull(p, "no prop " + id);
            return p;
        }

        protected Prop Given(string asset) => Find(p => p.Given && p.Def.Id == asset);

        protected static int Living(string group)
        {
            int n = 0;
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == group && c.Up && !Health.IsDead(c.gameObject)) n++;
            return n;
        }

        protected static Creature Who(string id)
        {
            foreach (Creature c in Creature.All) if (c != null && c.GroupId == id) return c;
            return null;
        }

        /// <summary>The middle of something to point at: its body, where it has one.</summary>
        protected Vector3 Middle(string id)
        {
            Vector3 at = _world.Rules.Nearest(id, out bool found).Position;
            Assert.IsTrue(found, id + " is not there");
            Hittable hit = Array.Find(Hittable.All.ToArray(), h => h.Group == id);
            return hit != null ? hit.GetComponent<Collider>().bounds.center : at;
        }

        // ------------------------------------------------------------------ on foot, and with an empty hand

        /// <summary>An empty hand pointed from the user's side at a thing, and the trigger pulled.</summary>
        protected void Press(string id)
        {
            Vector3 at = Middle(id);
            _pointer.transform.position = at + new Vector3(0f, 0.6f, -1.2f);
            _pointer.transform.LookAt(at);
            Assert.IsTrue(_world.TryPress(_pointer.transform), "nothing answered at " + id);
        }

        /// <summary>On foot, straight on the way the head faces.</summary>
        protected IEnumerator Walk(Vector3 from, float yaw, float seconds)
        {
            _vehicle.PlaceAt(from, yaw);
            yield return Seconds(0.3f);
            _vehicle.Autopilot = Vector2.up;
            yield return Seconds(seconds);
            _vehicle.Autopilot = Vector2.zero;
            yield return Seconds(0.3f);
        }

        // ------------------------------------------------------------------ the escape room

        protected IEnumerator Solve()
        {
            Press("lever_raven");
            yield return Seconds(0.2f);
            Press("lever_rose");
            yield return Seconds(2f);
            Assert.AreEqual(2, Number("step"), "solved");
        }

        protected IEnumerator TakeKey()
        {
            Prop key = Only("exit_key");
            _vehicle.PlaceAt(new Vector3(0f, 0f, 6f), 0f);
            typeof(Grabber).GetMethod("Grab", Hidden).Invoke(_rig.RightGrabber, new object[] { key, "grip" });
            yield return Seconds(0.2f);
            _rig.RightGrabber.ForceRelease();
        }

        /// <summary>A hand put to the front door from the side of it that `z` is on.</summary>
        protected void FrontDoor(float z, float yaw)
        {
            _pointer.transform.position = new Vector3(0f, 1.2f, z);
            _pointer.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            Assert.IsTrue(_world.Structures.TryInteract(_pointer.transform, true), "the front door");
        }

        /// <summary>The front door opened by hand and walked through.</summary>
        protected IEnumerator LeaveByTheFront()
        {
            _vehicle.PlaceAt(new Vector3(0f, 0f, -7.5f), 180f);
            yield return Seconds(0.3f);
            FrontDoor(-7.5f, 180f);
            yield return Seconds(1.5f);
            yield return Walk(new Vector3(0f, 0f, -7.5f), 180f, 2.5f);
        }

        // ------------------------------------------------------------------ balls

        protected Prop GivenBall() => Given("bowling_ball");
        protected Prop GolfBall() => Find(p => p.GroupId == "golf_ball");

        /// <summary>
        /// The ball in reach rolled down the lane from `x`, then everything it sets off waited out: it is taken
        /// at the pit, counted, another given and the pins stood again. Says how many pins were down when it was counted.
        /// </summary>
        protected IEnumerator Bowl(float x, float speed, List<int> down)
        {
            Prop ball = null;
            yield return Until(() => (ball = GivenBall()) != null, 8f);
            Assert.IsNotNull(ball, "no ball was given back");
            int frame = Number("frame"), throws = Number("throws"), wins = Number("wins"), most = 0;
            Roll(ball, x, speed);
            bool counted = false;
            // a ball that stops among the pins creeps for a long while before it counts as at rest
            for (float t = 0f; t < 30f && !counted; t += Frame)
            {
                yield return null;
                counted = Number("throws") != throws || Number("frame") != frame || Number("wins") != wins;
                if (!counted) most = Mathf.Max(most, Tipped("pins"));
            }
            Assert.IsTrue(counted, "the throw from x " + x + " was never counted");
            down?.Add(most);
            yield return Seconds(3f);
        }

        protected static void Roll(Prop ball, float x, float speed)
        {
            ball.Drop();
            ball.Body.position = ball.transform.position = new Vector3(x, 0.19f, 2f);
            ball.Body.linearVelocity = new Vector3(0f, 0f, speed);
        }

        protected void Fell(string root)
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

        // ------------------------------------------------------------------ the controllers of a headset

        /// <summary>
        /// From here the user has a headset on: both sticks, triggers and grips and the B button are a pad's, and the
        /// hands are where the test puts them.
        /// </summary>
        protected void Controllers()
        {
            _pad = InputSystem.AddDevice<Gamepad>();
            _gripped = _grippedLeft = _menu = _stick = false;
            _rig.enabled = false;
            // it would put the hands back where no controller says they are
            Application.onBeforeRender -= (UnityEngine.Events.UnityAction)Delegate.CreateDelegate(typeof(UnityEngine.Events.UnityAction), _rig, "UpdateHandPoses");
            void Is(string field, InputActionType type, string control)
            {
                var action = new InputAction("Test" + field, type, "<Gamepad>/" + control);
                action.Enable();
                _controls.Add(action);
                typeof(Rig).GetField(field, Hidden).SetValue(_rig, action);
            }
            Is("_stickL", InputActionType.Value, "leftStick");
            Is("_stickR", InputActionType.Value, "rightStick");
            Is("_triggerL", InputActionType.Value, "leftTrigger");
            Is("_triggerR", InputActionType.Value, "rightTrigger");
            Is("_gripL", InputActionType.Value, "leftShoulder");
            Is("_gripR", InputActionType.Value, "rightShoulder");
            Is("_alt", InputActionType.Button, "buttonEast");
            Is("_halt", InputActionType.Button, "start");
            Is("_help", InputActionType.Button, "leftStickPress");
            typeof(Rig).GetField("<XrActive>k__BackingField", Hidden).SetValue(_rig, true);
            _right = _rig.RightHand.gameObject.AddComponent<Tracked>();
            _left = _rig.LeftHand.gameObject.AddComponent<Tracked>();
            _right.Put(_rig.RightHand.position, _rig.RightHand.rotation);
            _left.Put(_rig.LeftHand.position, _rig.LeftHand.rotation);
        }

        /// <summary>Both sticks, from the next frame on.</summary>
        protected void Push(Vector2 left, Vector2 right)
        {
            InputSystem.QueueDeltaStateEvent(_pad.leftStick, left);
            InputSystem.QueueDeltaStateEvent(_pad.rightStick, right);
        }

        /// <summary>Both triggers, from the next frame on.</summary>
        protected void Pull(float right, float left = 0f)
        {
            InputSystem.QueueDeltaStateEvent(_pad.rightTrigger, right);
            InputSystem.QueueDeltaStateEvent(_pad.leftTrigger, left);
        }

        bool _gripped, _grippedLeft, _menu, _stick;

        void Buttons(bool b)
        {
            var state = new UnityEngine.InputSystem.LowLevel.GamepadState { leftStick = _pad.leftStick.ReadUnprocessedValue(), rightStick = _pad.rightStick.ReadUnprocessedValue(), leftTrigger = _pad.leftTrigger.ReadUnprocessedValue(), rightTrigger = _pad.rightTrigger.ReadUnprocessedValue() };
            if (_gripped) state = state.WithButton(UnityEngine.InputSystem.LowLevel.GamepadButton.RightShoulder);
            if (_grippedLeft) state = state.WithButton(UnityEngine.InputSystem.LowLevel.GamepadButton.LeftShoulder);
            if (_stick) state = state.WithButton(UnityEngine.InputSystem.LowLevel.GamepadButton.LeftStick);
            if (_menu) state = state.WithButton(UnityEngine.InputSystem.LowLevel.GamepadButton.Start);
            if (b) state = state.WithButton(UnityEngine.InputSystem.LowLevel.GamepadButton.East);
            InputSystem.QueueStateEvent(_pad, state);
        }

        protected void Grip(bool on, bool right = true)
        {
            if (right) _gripped = on; else _grippedLeft = on;
            Buttons(false);
        }

        /// <summary>The menu button of the left hand, held or let go of.</summary>
        protected void Menu(bool on)
        {
            _menu = on;
            Buttons(false);
        }

        /// <summary>The left stick, clicked and let go.</summary>
        protected IEnumerator ClickStick()
        {
            _stick = true;
            Buttons(false);
            yield return null;
            _stick = false;
            Buttons(false);
            yield return null;
        }

        /// <summary>B, pressed and let go.</summary>
        protected IEnumerator PressB()
        {
            Buttons(true);
            yield return null;
            Buttons(false);
            yield return null;
        }

        /// <summary>The right hand, and where it points.</summary>
        protected void Hand(Vector3 at, Vector3 towards) =>
            _right.Put(at, (towards - at).sqrMagnitude > 0.0001f ? Quaternion.LookRotation(towards - at) : Quaternion.identity);

        /// <summary>The right hand, and what is in it, brought somewhere at the pace of a hand, and held there a moment.</summary>
        protected IEnumerator Bring(Vector3 at, Quaternion facing)
        {
            Vector3 from = _rig.RightHand.position;
            Quaternion was = _rig.RightHand.rotation;
            float over = Mathf.Max(Vector3.Distance(from, at) / 3f, 0.1f);
            for (float t = Frame; t < over; t += Frame)
            {
                _right.Put(Vector3.Lerp(from, at, t / over), Quaternion.Slerp(was, facing, t / over));
                yield return null;
            }
            _right.Put(at, facing);
            yield return Seconds(0.25f);
        }

        protected IEnumerator Bring(Vector3 at, Vector3 towards) => Bring(at, Quaternion.LookRotation(towards - at));

        protected void Look(Vector3 at)
        {
            Vector3 to = at - _rig.Head.position;
            if (to.sqrMagnitude > 0.01f) _rig.Head.rotation = Quaternion.LookRotation(to);
        }

        /// <summary>The right hand put to something loose and closed on it.</summary>
        protected IEnumerator Take(Prop prop)
        {
            Assert.IsNotNull(prop, "nothing to take");
            Pull(0f);
            for (int go = 0; ; go++)
            {
                Grip(false);
                yield return null;
                Hand(prop.Shape.bounds.center + Vector3.up * (prop.Shape.bounds.extents.y + 0.09f), prop.Shape.bounds.center);
                Grip(true);
                yield return Until(() => _rig.RightGrabber.Held != null, 0.3f);
                Prop got = _rig.RightGrabber.Held;
                if (got == prop) break;
                Assert.IsTrue(got != null && go < 3, "a hand at " + prop.GroupId + " took " + (got != null ? got.GroupId : "nothing"));
                // what lay against it: put down out of the way
                yield return Bring(got.transform.position + _rig.Head.right * 0.6f + Vector3.up * 0.2f, _rig.RightHand.rotation);
            }
            yield return Seconds(0.3f);
        }

        /// <summary>The trigger pulled and let go.</summary>
        protected IEnumerator Click()
        {
            Pull(1f);
            yield return null;
            yield return null;
            Pull(0f);
            yield return null;
            yield return null;
        }

        /// <summary>To a place on foot, with the left stick, until it is `near`.</summary>
        protected IEnumerator WalkTo(Vector3 to, float near, float within = 60f)
        {
            float Off() { Vector3 d = to - _rig.Head.position; d.y = 0f; return d.magnitude; }
            for (float t = 0f; t < within && Off() > near; t += Frame)
            {
                Look(new Vector3(to.x, _rig.Head.position.y, to.z));
                Push(Vector2.up, Vector2.zero);
                yield return null;
            }
            Push(Vector2.zero, Vector2.zero);
            yield return Seconds(0.4f);
            Assert.Less(Off(), near + 0.5f, "could not walk to " + to.ToString("F1") + ", and stands at " + _rig.Head.position.ToString("F1"));
        }

        /// <summary>
        /// Up something at `x`, `z`, hand over hand: one closes on it above their head and is drawn down, then the
        /// other. Where there is nothing further up to take hold of they let go as they rise, and get up onto the top.
        /// </summary>
        protected IEnumerator ClimbUp(float x, float z)
        {
            bool Holdable(Vector3 at) => Climbable.All.Exists(c => c.Distance(at) <= 0.1f);
            bool right = true;
            for (int pull = 0; pull < 20; pull++)
            {
                Tracked hand = right ? _right : _left;
                var at = new Vector3(x + (right ? 0.1f : -0.1f), _rig.Head.position.y + 0.25f, z);
                while (!Holdable(at) && at.y > _rig.Head.position.y - 0.35f) at.y -= 0.05f;
                bool last = !Holdable(at + Vector3.up * 0.5f);
                hand.Put(at, Quaternion.identity);
                Grip(true, right);
                yield return null;
                yield return null;
                Assert.IsTrue(_vehicle.Climber.Holds(right), "no hold on it at " + at.ToString("F2"));
                Grip(false, !right);
                yield return null;
                Vector3 from = hand.At;
                float down = last ? 0.9f : 0.55f;
                for (float d = 0f; d < down; d += 1.5f * Frame) { hand.At = from + Vector3.down * d; yield return null; }
                if (last) { Grip(false, right); hand.At += Vector3.down * (1.5f * Frame); break; }
                right = !right;
            }
            yield return Seconds(2f);
        }

        // ------------------------------------------------------------------ the helicopter

        protected Vector3 Climber(string id)
        {
            Creature c = Who(id);
            Assert.IsNotNull(c, "no climber " + id);
            return c.transform.position;
        }

        float Above(float x, float z, float y) => y - _world.SurfaceHeight(x, z) - Ask("height") + _vehicle.Model.Altitude;

        /// <summary>Set down still, `short_` metres south of a climber and level with them, nose towards them.</summary>
        protected IEnumerator LineUp(Vector3 at, float short_)
        {
            Push(Vector2.zero, Vector2.zero);
            yield return Seconds(5f);
            Vector3 from = at + new Vector3(0f, 0f, -short_);
            _vehicle.transform.SetPositionAndRotation(new Vector3(from.x, at.y + 4f, from.z), Quaternion.identity);
            _vehicle.Model.Altitude = Mathf.Max(0f, Above(from.x, from.z, at.y + 4f));
            yield return Seconds(1.5f);
        }

        /// <summary>Flies level with the climber until `done`, the height held by hand as the ground below changes.</summary>
        protected IEnumerator Level(Vector3 at, Vector2 stick, float seconds, Func<bool> done)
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
        protected IEnumerator Winch(string climber, string zone)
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
        protected IEnumerator Land()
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
    }
}
