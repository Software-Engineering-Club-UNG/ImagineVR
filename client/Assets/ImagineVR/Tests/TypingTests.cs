using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>At a desktop the keys that work the hands also write: what is held stays held while the text box is open, and letters do nothing (#205).</summary>
    public sealed class TypingTests : InApp
    {
        int _released;

        Grabber Hand(bool right) => right ? _app.Rig.RightGrabber : _app.Rig.LeftGrabber;
        static Key GripOf(bool right) => right ? Key.E : Key.Q;
        double Dropped => _app.World.Play.Number("dropped");

        /// <summary>Something at the hand, which nothing has moved yet, and a rule that counts how often it is dropped.</summary>
        IEnumerator Given(string asset, bool right, System.Action<Prop> given)
        {
            yield return null;
            Play("{\"op\":\"give\",\"id\":\"thing\",\"asset\":\"" + asset + "\"}");
            Play("{\"op\":\"when\",\"id\":\"count\",\"event\":\"drop\",\"target\":\"thing\",\"do\":[{\"act\":\"add\",\"var\":\"dropped\"}]}");
            _released = 0;
            _app.Rig.Released += (p, r) => _released++;
            Prop prop = _app.World.Props.All.Last(p => p != null && p.Def.Id == asset);
            AtHand(prop, right);
            given(prop);
        }

        void AtHand(Prop prop, bool right)
        {
            prop.Floating = false;
            prop.Body.isKinematic = true;
            prop.Body.interpolation = RigidbodyInterpolation.None;
            prop.transform.position = Hand(right).transform.position - prop.transform.TransformVector(prop.Def.Bounds.center);
            prop.Body.position = prop.transform.position;
            Physics.SyncTransforms();
        }

        static bool Armed(Prop prop) => prop.TryGetComponent(out HeldItemRuntime item) && item.Armed;

        /// <summary>The box opens, as Enter opens it, and closes, as Enter or Escape closes it: the key of that is down meanwhile.</summary>
        IEnumerator Box(bool open, Key by, params Key[] held)
        {
            yield return Keys(held.Append(by).ToArray());
            ImagineApp.Typing = open;
            yield return Frames(2);
            yield return Keys(held);
        }

        [UnityTest]
        public IEnumerator WhatIsHeldStaysInTheHandWhileSomethingIsTyped([Values(false, true)] bool right, [Values("soda_can", "confetti_grenade")] string asset, [Values(Key.Enter, Key.Escape)] Key closes)
        {
            Prop prop = null;
            yield return Given(asset, right, p => prop = p);
            Key grip = GripOf(right), other = GripOf(!right);
            yield return Keys(grip);
            Assert.AreSame(prop, Hand(right).Held, "precondition");

            yield return Box(true, Key.Enter, grip);
            foreach (Key letter in new[] { other, Key.Z, Key.G })
            {
                yield return Keys(grip, letter);
                yield return Keys(grip);
            }
            Assert.AreSame(prop, Hand(right).Held, "while typing");
            yield return Box(false, closes, grip);
            Assert.AreSame(prop, Hand(right).Held, "and after");
            Assert.IsNull(Hand(!right).Held);
            Assert.AreEqual(0, _released);
            Assert.AreEqual(0, Dropped);
            Assert.IsFalse(Armed(prop));

            yield return Keys();
            Assert.IsNull(Hand(right).Held, "let go of on purpose");
            Assert.AreEqual(1, _released);
            Assert.AreEqual(1, Dropped);
            Assert.AreEqual(asset == "confetti_grenade", Armed(prop), "which is what starts a fuse");
        }

        [UnityTest]
        public IEnumerator WhatIsLetGoOfWhileTypingIsPutDownOnceAndNotSetOff([Values(false, true)] bool right, [Values(Key.Enter, Key.Escape)] Key closes, [Values(false, true)] bool typedLast)
        {
            Prop prop = null;
            yield return Given("confetti_grenade", right, p => prop = p);
            Key grip = GripOf(right);
            yield return Keys(grip);
            Assert.AreSame(prop, Hand(right).Held, "precondition: picked up");
            yield return Box(true, Key.Enter, grip);
            Assert.AreSame(prop, Hand(right).Held, "precondition: the box has opened");
            yield return Keys();
            yield return Keys(grip);    // the letter, not the hand
            if (!typedLast) yield return Keys();
            Assert.LessOrEqual(_released, 1);
            yield return Box(false, closes, typedLast ? new[] { grip } : new Key[0]);
            Assert.IsNull(Hand(right).Held);
            yield return Frames(10);
            yield return Keys();
            yield return Frames(10);
            Assert.IsNull(Hand(right).Held);
            Assert.AreEqual(1, _released, "once");
            Assert.AreEqual(1, Dropped);
            Assert.IsFalse(Armed(prop), "nobody threw it");

            // the hand works as it did
            AtHand(prop, right);
            yield return Keys(grip);
            Assert.AreSame(prop, Hand(right).Held);
            yield return Keys();
            Assert.IsNull(Hand(right).Held);
            Assert.AreEqual(2, _released);
            Assert.IsTrue(Armed(prop));
        }

        [UnityTest]
        public IEnumerator LettersPickNothingUp([Values(false, true)] bool right)
        {
            Prop prop = null;
            yield return Given("soda_can", right, p => prop = p);
            Key grip = GripOf(right);
            yield return Box(true, Key.Enter);
            yield return Keys(grip);
            Assert.IsNull(Hand(right).Held);
            // still down as the box closes: it was a letter
            yield return Box(false, Key.Enter, grip);
            yield return Frames(5);
            Assert.IsNull(Hand(right).Held);
            yield return Keys();
            yield return Keys(grip);
            Assert.AreSame(prop, Hand(right).Held, "pressed for it");
            yield return Keys();
        }

        [UnityTest]
        public IEnumerator LettersUseNoTool()
        {
            Prop prop = null;
            yield return Given("flashlight", false, p => prop = p);
            var item = prop.GetComponent<HeldItemRuntime>();
            yield return Keys(Key.Q);
            Assert.AreSame(prop, Hand(false).Held, "precondition");
            yield return Box(true, Key.Enter, Key.Q);
            yield return Keys(Key.Q, Key.Z);
            Assert.AreSame(prop, Hand(false).Held);
            Assert.IsFalse(item.LightOn);
            yield return Box(false, Key.Enter, Key.Q, Key.Z);
            yield return Frames(5);
            Assert.IsFalse(item.LightOn, "still down as the box closes: it was a letter");
            yield return Keys(Key.Q);
            yield return Keys(Key.Q, Key.Z);
            Assert.IsTrue(item.LightOn, "pressed for it");
            Assert.AreSame(prop, Hand(false).Held);
            yield return Keys();
        }
    }
}
