using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What is in the hand strikes what stands fixed: a drum, a gong, a door to be broken in.</summary>
    public sealed class BlowTests : PlayedWorld
    {
        [SetUp] public void SetUp() { Bare(); Controllers(); }
        [TearDown] public void TearDown() => Sweep();

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        IEnumerator Drum(string held, string more = "")
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");
            Play("{\"op\":\"spawn\",\"id\":\"snare\",\"asset\":\"drum\",\"at\":[0,0,1.2]" + more + "}");
            foreach (string ev in new[] { "hit", "strike" })
            {
                Play("{\"op\":\"var\",\"name\":\"" + ev + "s\",\"value\":0}");
                Play("{\"op\":\"when\",\"id\":\"" + ev + "\",\"event\":\"" + ev + "\",\"target\":\"snare\",\"do\":[{\"act\":\"add\",\"var\":\"" + ev + "s\"}]}");
            }
            Play("{\"op\":\"give\",\"id\":\"stick\",\"asset\":\"" + held + "\"}");
            yield return Ground();
            yield return Seconds(2f);
            yield return Take(Only("stick"));
        }

        /// <summary>From over it down onto it and a little into it, at so many metres a second, and held there.</summary>
        IEnumerator Down(float speed)
        {
            Bounds drum = Hittable.All.Find(h => h.Group == "snare").GetComponent<Collider>().bounds;
            Vector3 over = new Vector3(drum.center.x, drum.max.y + 0.4f, drum.center.z - 0.1f);
            yield return Bring(over, over + Vector3.forward);
            for (float down = 0f; down < 0.42f; down += speed * Frame) { Hand(over + Vector3.down * down, over + Vector3.down * down + Vector3.forward); yield return null; }
            yield return Seconds(1f);
        }

        [UnityTest]
        public IEnumerator OneThatIsFixedIsStruckOnceABlow([Values("drumstick", "baseball_bat", "mug")] string held)
        {
            yield return Drum(held);
            Assert.AreEqual(0, Number("strikes") + Number("hits"), "precondition");
            for (int blow = 1; blow <= 2; blow++)
            {
                yield return Down(2.5f);
                Assert.AreEqual(blow, Number("strikes"), held + ", and it lay there a second");
                Assert.AreEqual(blow, Number("hits"));
            }
        }

        [UnityTest]
        public IEnumerator ToTouchItIsNoBlow()
        {
            yield return Drum("drumstick");
            yield return Down(0.4f);
            Assert.AreEqual(0, Number("strikes") + Number("hits"));
        }

        [UnityTest]
        public IEnumerator SomethingThinIsNotGoneThrough([Values(9f, 18f, 30f)] float speed)
        {
            yield return Drum("drumstick", ",\"scale\":[1,1,0.05]");
            Bounds drum = Hittable.All.Find(h => h.Group == "snare").GetComponent<Collider>().bounds;
            Assert.Less(drum.size.z, 0.1f, "precondition");
            Vector3 before = drum.center + new Vector3(0f, -0.1f, -1f);
            yield return Bring(before, before + Vector3.forward);
            for (float on = 0f; on < 2f; on += speed * Frame) { Hand(before + Vector3.forward * on, before + Vector3.forward * (on + 1f)); yield return null; }
            yield return Seconds(0.3f);
            Assert.AreEqual(1, Number("strikes"));
        }

        /// <summary>They walk or are driven past it with something in the hand, which they hold still: the hand goes through the drum and strikes nothing.</summary>
        [UnityTest]
        public IEnumerator WhatIsOnlyCarriedPastStrikesNothing([Values(2f, 5f, 15f)] float speed)
        {
            yield return Drum("drumstick");
            Vector3 drum = Hittable.All.Find(h => h.Group == "snare").GetComponent<Collider>().bounds.center;
            yield return Bring(drum + Vector3.left * 1.2f, drum + new Vector3(-1.2f, 0f, 1f));
            for (float on = 0f; on < 2.4f; on += speed * Frame) { _rigObject.transform.position += Vector3.right * (speed * Frame); yield return null; }
            yield return Seconds(0.3f);
            Assert.Greater(_rig.RightHand.position.x, drum.x + 0.8f, "precondition: it went right through");
            Assert.AreEqual(0, Number("strikes") + Number("hits"));
        }

        /// <summary>Nor is somebody knocked down by what they carry past at a walk; and by a swing they are.</summary>
        [UnityTest]
        public IEnumerator NobodyIsKnockedDownByWhatIsOnlyCarriedPast([Values(false, true)] bool swung)
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");
            Play("{\"op\":\"spawn\",\"id\":\"bob\",\"asset\":\"zombie\",\"speed\":0.1,\"health\":50,\"at\":[0,0,4]}");
            Play("{\"op\":\"var\",\"name\":\"hits\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"hit\",\"event\":\"hit\",\"target\":\"bob\",\"do\":[{\"act\":\"add\",\"var\":\"hits\"}]}");
            Play("{\"op\":\"give\",\"id\":\"stick\",\"asset\":\"baseball_bat\"}");
            yield return Ground();
            yield return Seconds(3f);
            yield return Take(Only("stick"));
            Creature bob = Creature.All.Find(c => c != null && c.GroupId == "bob");
            Vector3 at = bob.transform.position + Vector3.up * 0.9f;
            yield return Bring(at + Vector3.left * 1.2f, at + new Vector3(-1.2f, 0f, 1f));
            Assert.AreEqual(0, Number("hits"), "precondition");
            Assert.Less(Vector3.Distance(bob.transform.position + Vector3.up * 0.9f, at), 0.3f, "precondition: he has hardly moved");
            for (float on = 0f; on < 2.4f; on += 3f * Frame)
            {
                if (swung) Hand(at + Vector3.right * (on - 1.2f), at + new Vector3(on - 1.2f, 0f, 1f));
                else _rigObject.transform.position += Vector3.right * (3f * Frame);
                yield return null;
            }
            yield return Seconds(0.2f);
            Assert.Greater(_rig.RightHand.position.x, at.x + 0.8f, "precondition: it went right through");
            Assert.AreEqual(swung ? 1 : 0, Number("hits"), "one swing is one blow, however long it takes to go through him");
        }

        /// <summary>Somebody big is never got clear of: there a blow is each time the arm comes round again.</summary>
        [UnityTest]
        public IEnumerator ToAndFroInsideSomebodyBigIsABlowEachWay()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");
            Play("{\"op\":\"spawn\",\"id\":\"bob\",\"asset\":\"zombie\",\"scale\":4,\"speed\":0.1,\"health\":500,\"at\":[0,0,5]}");
            Play("{\"op\":\"var\",\"name\":\"hits\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"hit\",\"event\":\"hit\",\"target\":\"bob\",\"do\":[{\"act\":\"add\",\"var\":\"hits\"}]}");
            Play("{\"op\":\"give\",\"id\":\"stick\",\"asset\":\"sword\"}");
            yield return Ground();
            yield return Seconds(3f);
            yield return Take(Only("stick"));
            Vector3 at = Creature.All.Find(c => c != null && c.GroupId == "bob").transform.position + Vector3.up * 1.4f;
            yield return Bring(at + Vector3.left * 0.3f, at + new Vector3(-0.3f, 0f, 1f));
            yield return Seconds(0.3f);
            double before = Number("hits");
            // there and back twice, without a stop: four times the arm sets out
            for (float t = 0f; t < 1.2f; t += Frame)
            {
                float x = -0.3f * Mathf.Cos(t / 0.6f * 2f * Mathf.PI);
                Hand(at + Vector3.right * x, at + new Vector3(x, 0f, 1f));
                yield return null;
            }
            yield return Seconds(0.3f);
            Assert.AreEqual(4, Number("hits") - before);
        }

        /// <summary>Nor does the stick turn that swings the whole of them round, hand and all, in one frame.</summary>
        [UnityTest]
        public IEnumerator ATurnOnTheSpotStrikesNothing([Values(30f, 45f)] float angle)
        {
            yield return Drum("drumstick");
            Vector3 drum = Hittable.All.Find(h => h.Group == "snare").GetComponent<Collider>().bounds.center, head = _rig.Head.position;
            Quaternion back = Quaternion.Euler(0f, -angle, 0f);
            yield return Bring(head + back * (drum - head), head + back * (drum + Vector3.forward - head));
            Assert.AreEqual(0, Number("strikes") + Number("hits"), "precondition");
            _rigObject.transform.RotateAround(head, Vector3.up, angle);
            yield return Seconds(0.5f);
            Assert.Less(Vector3.Distance(_rig.RightHand.position, drum), 0.2f, "precondition: it is in the drum now");
            Assert.AreEqual(0, Number("strikes") + Number("hits"));
        }

        [UnityTest]
        public IEnumerator ABlowOnTheMoveIsOne()
        {
            yield return Drum("drumstick");
            Bounds drum = Hittable.All.Find(h => h.Group == "snare").GetComponent<Collider>().bounds;
            Vector3 over = new Vector3(drum.center.x - 0.2f, drum.max.y + 0.4f, drum.center.z - 0.1f);
            yield return Bring(over, over + Vector3.forward);
            for (float down = 0f; down < 0.42f; down += 2.5f * Frame)
            {
                _rigObject.transform.position += Vector3.right * Frame;
                over += Vector3.right * Frame;
                Hand(over + Vector3.down * down, over + Vector3.down * down + Vector3.forward);
                yield return null;
            }
            yield return Seconds(0.5f);
            Assert.AreEqual(1, Number("strikes"));
        }

        [UnityTest]
        public IEnumerator WhatIsPutSomewhereElseStrikesNothingOnTheWay()
        {
            yield return Drum("drumstick");
            Bounds drum = Hittable.All.Find(h => h.Group == "snare").GetComponent<Collider>().bounds;
            Vector3 before = drum.center + Vector3.left * 2f, beyond = drum.center + Vector3.right * 2f;
            yield return Bring(before, before + Vector3.right);
            Hand(beyond, beyond + Vector3.right);
            yield return Seconds(0.5f);
            Assert.AreEqual(0, Number("strikes") + Number("hits"));
        }
    }
}
