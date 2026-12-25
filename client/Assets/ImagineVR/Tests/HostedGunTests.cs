using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The guns of what somebody in a headset rides: the Mac's world fires them, once for each press, and the headset sees, hears and feels that once.</summary>
    public sealed class HostedGunTests
    {
        static readonly Dictionary<string, object> Exchange = Hosted.Shared("hosted-wire").Under("ride_fire");

        Followed _pair;
        Wearer _wearer;
        long _t, _a;
        int _heard;

        [TearDown]
        public void TearDown()
        {
            _pair?.Dispose();
            _pair = null;
            Library.ForgetMade();
        }

        IEnumerator Until(Func<bool> done, string why) => PlayedService.Until(() =>
        {
            _pair.Frame(Time.deltaTime);
            return done();
        }, why);

        IEnumerator For(float seconds)
        {
            float until = Time.time + seconds;
            yield return Until(() => Time.time > until, "time stands");
        }

        IEnumerator Rides(string make, string asset)
        {
            (_t, _a, _heard) = (100000, 0, 0);
            _pair = new Followed();
            _pair.Mac.Play("{'op':'terrain','type':'flat','t':0.1}");
            yield return PlayedService.Until(() => _pair.Mac.Authority.Stands, "waiting for the Mac's ground");
            _pair.Mac.Play(make);
            _pair.Mac.Play("{'op':'ride','asset':'" + asset + "'}");
            _pair.Enters();
            yield return Until(() => _pair.InStep && _pair.Headset.Riding.HasValue, "the headset did not enter");
            _pair.Headset.World.Once += each => { if (each.Text("act") == "sound" && each.Text("name") == "boom") _heard++; };
            _wearer = Hosted.Wearing();
            _wearer.In = _pair.Headset.Riding.Value.I;
            _wearer.Rig = _pair.Headset.Riding.Value.Seat;
            _wearer.Jump++;
            _pair.Mac.Authority.Posed(_wearer, _t);
        }

        Dictionary<string, object> Fires(long at, long? i = null, long? a = null) => _pair.Mac.Authority.Acted(
            new Dictionary<string, object>(Exchange.Under("act")) { ["a"] = (double)(a ?? ++_a), ["i"] = (double)(i ?? _wearer.In), ["t"] = (double)at });

        /// <summary>How many of that there were in the headset.</summary>
        int Felt() => _pair.Happened.Count(each => each.Text("act") == "haptic" && each.Text("hand") == "r");
        static int Shots(World world) => world.Props.All.Count(p => p != null && p.GroupId == "shot");

        [UnityTest]
        public IEnumerator EachPressIsOneShotInBothWorldsAndNoneThatTheGunCannotFire()
        {
            yield return Rides(HostedPlayTests.Armour, "test_tank");
            yield return For(0.3f);
            _pair.Happened.Clear();
            Assert.AreEqual(Exchange.Under("ride").Text("guns"), _pair.Headset.Guns);
            Assert.AreEqual(Exchange.Under("outcome").Text("code"), Fires(_t).Text("code"));
            Assert.AreEqual(1, Shots(_pair.Mac.World));
            yield return Until(() => Shots(_pair.Headset.World) == 1, "the headset sees nothing of it");
            yield return Until(() => Felt() == 1 && _heard == 1, "they have not heard and felt the shot");

            // said again as after a break, and faster than it can: nothing more
            Assert.IsTrue(Fires(_t, a: _a).Yes("again"));
            Assert.AreEqual("done", Fires(_t + 300).Text("code"));
            Assert.AreEqual(1, Shots(_pair.Mac.World));

            // two that were half a second apart, and come together
            Fires(_t + 600);
            Assert.AreEqual(2, Shots(_pair.Mac.World));
            Fires(_t + 1200);
            Assert.AreEqual(3, Shots(_pair.Mac.World));
            Fires(_t + 1800);
            Assert.AreEqual(3, Shots(_pair.Mac.World), "its three are gone, and it is being loaded");
            yield return Until(() => Shots(_pair.Headset.World) == 3 && Felt() == 3, "the headset has not seen and felt all three");
            yield return For(0.5f);
            Assert.AreEqual((3, 3), (Felt(), _heard), "each shot is heard and felt just once");

            // it goes by the ride they were in as they pressed
            Assert.AreEqual("no_such", Fires(_t + 9000, _wearer.In + 1).Text("code"));
            _pair.Mac.World.Vehicle.Dismount(true);
            Assert.AreEqual("no_such", Fires(_t + 9600).Text("code"));
            Assert.AreEqual(3, Shots(_pair.Mac.World));
        }

        [UnityTest]
        public IEnumerator APlaneFiresWhileItsTriggerIsHeldAndNotByThePress()
        {
            yield return Rides(HostedPlayTests.Fighter, "test_plane");
            int most = 0;
            Assert.AreEqual("no_such", Fires(_t).Text("code"));
            _wearer.Right.Trigger = 1f;
            float until = Time.time + 0.75f;
            yield return Until(() =>
            {
                _pair.Mac.Authority.Posed(_wearer, _t += 16);
                most = Mathf.Max(most, Shots(_pair.Mac.World));
                return Time.time > until;
            }, "time stands");
            Assert.AreEqual(3, most, "one at once, and one more in each 0.3 s");
            _wearer.Right.Trigger = 0f;
            _pair.Mac.Authority.Posed(_wearer, _t += 16);
            yield return For(0.5f);
            Assert.AreEqual(3, Shots(_pair.Mac.World));

            // made into something that drives while they sit in it: the headset hears that B is for its guns now
            Assert.AreEqual("trigger", _pair.Headset.Guns);
            _pair.Mac.Play("{'op':'modify','id':'ride','drive':'car'}");
            yield return Until(() => _pair.Headset.Guns == "b", "the headset doesn't know what fires them");
            Assert.AreEqual("done", Fires(_t + 1000).Text("code"));
            Assert.AreEqual(4, Shots(_pair.Mac.World));
        }

        [UnityTest]
        public IEnumerator ATurretOnTheMacGoesWhereTheirHandPoints()
        {
            yield return Rides(HostedPlayTests.Armour, "test_tank");
            _wearer.Right.Turn = _wearer.Right.Points = Quaternion.Euler(4f, 60f, 0f);
            float until = Time.time + 3f;
            yield return Until(() => { _pair.Mac.Authority.Posed(_wearer, _t += 16); return Time.time > until; }, "time stands");
            TurretRig gun = _pair.Mac.World.Vehicle.GetComponentInChildren<Articulated>().Turrets[0];
            Assert.AreEqual(60f, gun.Heading, 4f);
            Fires(_t);
            Prop shot = _pair.Mac.World.Props.All.Single(p => p.GroupId == "shot");
            Vector3 way = shot.Body.linearVelocity.normalized;
            Assert.Greater(Vector3.Dot(way, _pair.Mac.World.Vehicle.transform.rotation * Quaternion.Euler(0f, 60f, 0f) * Vector3.forward), 0.97f);
        }
    }
}
