using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>B while the menu button is held is to redo (HaltTests), and nothing that B does otherwise.</summary>
    public sealed class MenuHeldTests : PlayedWorld
    {
        [SetUp] public void SetUp() { Bare(); Controllers(); }
        [TearDown] public void TearDown() => Sweep();

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        [UnityTest]
        public IEnumerator TheGunOfWhatTheyDriveIsNotFiredByIt()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");
            Play("{\"op\":\"make\",\"name\":\"gun_car\",\"kind\":\"vehicle\",\"parts\":[{\"shape\":\"cube\",\"at\":[0,0.6,0],\"scale\":[1.8,0.8,3.6],\"color\":\"#406040\"}]," +
                 "\"fires\":{\"sound\":\"zap\",\"every\":0.1}}");
            Play("{\"op\":\"ride\",\"asset\":\"gun_car\",\"drive\":\"car\"}");
            yield return Seconds(1.5f);
            Assert.IsTrue(_vehicle.Riding, "precondition");
            float Fired() => (float)typeof(Vehicle).GetField("_gunAt", Hidden).GetValue(_vehicle);
            float before = Fired();
            Menu(true);
            yield return null;
            Assert.IsTrue(_rig.HaltHeld, "precondition");
            yield return PressB();
            yield return Seconds(0.2f);
            Assert.AreEqual(before, Fired(), "that was to redo");
            Menu(false);
            yield return null;
            yield return PressB();
            yield return Seconds(0.2f);
            Assert.Greater(Fired(), before, "and this to shoot");
        }
    }
}
