using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>A world that sounds like what it is made of: what things are, what they play, and where the user is.</summary>
    public sealed class SoundTests
    {
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _head = new GameObject("TestHead");
            _head.AddComponent<AudioListener>();
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string json)
        {
            Assert.IsTrue(Statement.TryParse(json, out Statement s), json);
            _world.Apply(s);
        }

        [Test]
        public void ThingsAreKnownByNameFinishAndKind()
        {
            Assert.AreEqual(Stuff.Wood, StuffSense.Of(Library.Asset("crate")));
            Assert.AreEqual(Stuff.Rubber, StuffSense.Of(Library.Asset("tire")));
            Assert.AreEqual(Stuff.Stone, StuffSense.Of(Library.Asset("bowling_ball")));
            Play("{\"op\":\"make\",\"name\":\"zorblatt\",\"parts\":[{\"shape\":\"cube\",\"finish\":\"metal\",\"position\":[0,0.5,0]}]}");
            Assert.AreEqual(Stuff.Metal, StuffSense.Of(Library.FindAsset("zorblatt")));
            Assert.AreEqual(Stuff.Soft, StuffSense.Rubbing(Stuff.Metal, Stuff.Soft));
        }

        [Test]
        public void EveryPairOfMaterialsHasItsOwnClip()
        {
            Soundscape.PrepareNow();
            Assert.IsTrue(Soundscape.Ready);
            var seen = new System.Collections.Generic.HashSet<int>();
            for (int a = 0; a < Clatter.Stuffs; a++)
                for (int b = a; b < Clatter.Stuffs; b++)
                {
                    Assert.AreEqual(Clatter.Pair((Stuff)a, (Stuff)b), Clatter.Pair((Stuff)b, (Stuff)a));
                    Assert.IsTrue(seen.Add(Clatter.Pair((Stuff)a, (Stuff)b)));
                }
            Assert.AreEqual(Clatter.Pairs, seen.Count);
            for (int i = 0; i < Clatter.Count; i++) Assert.IsNotNull(Soundscape.Clip(i), "clip " + i);
        }

        [Test]
        public void AHundredKnocksAtOnceAreAFew()
        {
            Soundscape.PrepareNow();
            int played = 0;
            for (int i = 0; i < 100; i++)
                if (_world.Ambience.Sound.Knock(Stuff.Wood, Stuff.Stone, Vector3.zero, 5f, 1f)) played++;
            Assert.Greater(played, 0);
            Assert.LessOrEqual(played, 4);
            Assert.LessOrEqual(_world.Ambience.Sound.Impacts.Busy(Time.time), Soundscape.ImpactVoices);
        }

        [Test]
        public void AWoodenFloorIndoorsSoundsAndEchoesLikeOne()
        {
            Acoustics air = _world.Ambience.Sound.Acoustics;
            Assert.AreEqual(Place.Outside, air.Sense(_head.transform.position, out _));
            Play("{\"op\":\"structure\",\"id\":\"home\",\"theme\":\"house\",\"entry\":\"a\",\"zones\":[{\"id\":\"a\",\"center\":[0,0,0],\"size\":[6,3,6]}]}");
            Physics.SyncTransforms();
            float floor = _world.Structures.FloorAt(Vector3.zero);
            Assert.AreEqual(Place.Indoors, air.Sense(new Vector3(0f, floor + 1.6f, 0f), out _));
            Assert.AreEqual(Tread.Wood, _world.Ambience.Sound.Ground(new Vector3(0f, floor, 0f)));
        }

        [UnityTest]
        public IEnumerator UnderWaterIsMuffledAndComingUpIsNot()
        {
            Play("{\"op\":\"zone\",\"id\":\"pool\",\"shape\":\"box\",\"size\":[6,6,6],\"at\":[0,1,0],\"effect\":{\"water\":true}}");
            for (int i = 0; i < 90; i++) yield return null;
            Acoustics air = _world.Ambience.Sound.Acoustics;
            Assert.AreEqual(Place.Underwater, air.Place);
            Assert.Less(air.Cutoff, 1500f);
            Assert.IsTrue(_head.GetComponent<AudioLowPassFilter>().enabled);
            _head.transform.position = new Vector3(20f, 1.6f, 0f);
            for (int i = 0; i < 200; i++) yield return null;
            Assert.IsFalse(_head.GetComponent<AudioLowPassFilter>().enabled);
        }
    }
}
