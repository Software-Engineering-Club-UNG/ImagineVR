using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What they ride in the Mac's world has guns; and what the Mac's world lets them do on foot.</summary>
    public sealed partial class HostedPlayTests
    {
        internal const string Armour = "{'op':'make','name':'test_tank','kind':'vehicle','drive':'tank','fires':{'sound':'boom','speed':60,'every':0.5,'ammo':3},'parts':[" +
            "{'shape':'cube','position':[0,0.8,0],'scale':[3,0.8,6]}," +
            "{'shape':'cube','role':'turret','turret':'main','position':[0,1.5,-0.5],'scale':[2,0.6,2]}," +
            "{'shape':'cylinder','role':'gun','turret':'main','position':[0,1.5,2],'rotation':[90,0,0],'scale':[0.2,3,0.2]}]}";
        internal const string Fighter = "{'op':'make','name':'test_plane','kind':'vehicle','drive':'plane','fires':{'sound':'zap','speed':60,'every':0.3,'muzzle':[0,1,3]},'parts':[" +
            "{'shape':'cube','position':[0,1,0],'scale':[1,1,6]},{'shape':'cube','position':[0,1,0],'scale':[8,0.1,1.5]}]}";

        IEnumerator PressesB(params Key[] held)
        {
            InputSystem.QueueStateEvent(_keys, new KeyboardState(held.Append(Key.B).ToArray()));
            yield return Frames(2);
            InputSystem.QueueStateEvent(_keys, new KeyboardState(held));
            yield return Frames(2);
        }

        [UnityTest]
        public IEnumerator WhatDrivesAndHasGunsFiresThemWithBAndOnePressDoesOneThing()
        {
            yield return Enters(Place, Ground, Armour, "{'op':'give','id':'brush','asset':'paintbrush'}", "{'op':'ride','asset':'test_tank'}");
            Wears();
            var did = new List<string>();
            _play.Acts = (what, fields) => { did.Add(what + " " + fields.Number("i")); return new HostedAct { Do = what, G = 1, Number = did.Count }; };
            _play.SendsAway = () => did.Add("sends away");
            _play.WatchLabel = "MAC WATCH + MISCHIEF";
            string Badge() => _rig.Head.GetComponentsInChildren<TextMeshPro>().Single(each => each.name == "Watch indicator").text;
            yield return Frames(3);
            Assert.IsTrue(_play.Follower.Riding.HasValue, "precondition");
            string fires = "fire " + _play.Follower.Riding.Value.I;
            yield return PressesB();
            CollectionAssert.AreEqual(new[] { fires }, did);

            // what the friend sent stays, and nobody is told that B would send it away
            _play.Sees(Sent(Effect.Ducks, 0, new Vector3(-1.4f, 0f, 3.4f), new Vector3(2.6f, 0f, 3.4f)), 0f, null);
            yield return Frames(2);
            Assert.AreEqual("Ducks from the Mac\nMAC WATCH + MISCHIEF", Badge());
            yield return PressesB();
            CollectionAssert.AreEqual(new[] { fires, fires }, did);
            Assert.AreEqual(1, _play.Along.Count);

            // the card comes first
            Heard("put fifteen trees by the door");
            yield return Frames(1);
            Assert.IsTrue(Asked);
            yield return PressesB();
            Assert.IsTrue(Asked, "the card is still settling");
            CollectionAssert.AreEqual(new[] { fires, fires }, did, "the visible card owns B while it settles");
            yield return Waits(0.6f);
            Assert.IsTrue(Asked);
            yield return PressesB();
            Assert.IsFalse(Asked);
            CollectionAssert.AreEqual(new[] { "no" }, _did);
            CollectionAssert.AreEqual(new[] { fires, fires }, did);

            // a brush in the hand keeps its paint
            yield return Holds("brush");
            did.Clear();
            yield return PressesB(Key.E);
            CollectionAssert.AreEqual(new[] { fires }, did);
        }

        [UnityTest]
        public IEnumerator WhatHasNoGunsForBLeavesItForWhatWasSent([Values("golf_cart", "test_plane")] string on)
        {
            yield return Enters(Place, Ground, Fighter, "{'op':'ride','asset':'" + on + "'}");
            Wears();
            int away = 0;
            _play.SendsAway = () => away++;
            yield return Frames(3);
            Assert.IsTrue(_play.Follower.Riding.HasValue, "precondition");
            _play.Sees(Sent(Effect.Ducks, 0, new Vector3(-1.4f, 0f, 3.4f), new Vector3(2.6f, 0f, 3.4f)), 0f, null);
            yield return Frames(2);
            _acts.Clear();
            yield return PressesB();
            Assert.AreEqual((1, 0, 0), (away, _play.Along.Count, _acts.Count));
        }

        [UnityTest]
        public IEnumerator TheTurretIsSeenToTurnAndWhereItsShotWouldLand()
        {
            yield return Enters(Place, Ground, Armour, "{'op':'spawn','id':'house','asset':'house','at':[14,0,14]}", "{'op':'ride','asset':'test_tank'}");
            Wears();
            Transform ring() => _play.Follower.World.transform.Find("Reticle");
            yield return Frames(3);
            Assert.IsNotNull(ring(), "nothing says where they aim");
            TurretRig gun = _play.Follower.Riding.Value.Frame.GetComponent<Articulated>().Turrets[0];
            _rig.RightHand.rotation = Quaternion.Euler(4f, 45f, 0f) * Quaternion.Inverse(_rig.AimOffset(true));
            yield return Waits(2.5f);
            Assert.AreEqual(45f, gun.Heading, 3f, "it points elsewhere than their hand");
            Assert.Greater(Vector3.Dot((ring().position - _rig.Head.position).normalized, new Vector3(1f, 0f, 1f).normalized), 0.95f);
            _rig.Head.localRotation = Quaternion.Euler(0f, 30f, 0f);
            yield return Frames(2);
            Photo("aims", "guns");
            Transform marker = ring();
            float radius = marker.GetComponent<MeshFilter>().sharedMesh.bounds.extents.y;
            Vector3 rim = marker.TransformPoint(Vector3.down * radius);
            Assert.Greater(rim.y, _play.Follower.World.Terrain.HeightAt(rim.x, rim.z), "the whole ring is above the ground");

            // on foot there is none
            Commit("c", "ride", "i", null, "seat", null);
            yield return Frames(3);
            Assert.IsNull(ring());
        }

        [UnityTest]
        public IEnumerator WhoeverMayJumpInAWorldOnTheMacJumpsAndNotInTheNext()
        {
            float Highest = 0f;
            IEnumerator Jumps()
            {
                float ground = _rig.transform.position.y;
                Highest = 0f;
                InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.J));
                yield return Frames(2);
                InputSystem.QueueStateEvent(_keys, new KeyboardState());
                for (float until = Time.time + 0.7f; Time.time < until;) { yield return Frames(1); Highest = Mathf.Max(Highest, _rig.transform.position.y - ground); }
                yield return Waits(1f);
            }
            yield return Enters(Place, Ground, "{'op':'player','jump':true,'speed':2}");
            yield return Waits(0.5f);
            yield return Jumps();
            Assert.Greater(Highest, 0.3f, "what was said of them before they came is lost");

            yield return Enters(Place, Ground);
            yield return Waits(0.5f);
            yield return Jumps();
            Assert.Less(Highest, 0.05f, "it was the last world that let them");
        }

        [UnityTest]
        public IEnumerator WhoIsAGiantInOneWorldIsNotOneInTheNext()
        {
            yield return Enters(Place, Ground, "{'op':'player','scale':5}");
            yield return Frames(3);
            Assert.AreEqual(8f, _rig.Head.position.y, 1f, "they are as small as ever");
            yield return Enters(Place, Ground);
            yield return Frames(3);
            Assert.AreEqual(1.6f, _rig.Head.position.y, 0.2f, "they are as big as in the last");
        }
    }
}
