using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    public sealed class HostedRideTests
    {
        [UnityTest]
        public IEnumerator TheSameVehicleBoardsDrivesAndParksOnce([Values(0, 17)] int delay)
        {
            using var pair = new Followed(delay);
            pair.Mac.Play("{'op':'terrain','type':'flat','t':0.1}");
            yield return PlayedService.Until(() => pair.Mac.Authority.Stands, "waiting for the Mac's ground");
            pair.Mac.Play("{'op':'spawn','id':'cart','asset':'golf_cart','at':[0,0,5]}");
            Placement parked = pair.Mac.World.Objects.Get("cart").Items.Single();
            Vehicle vehicle = pair.Mac.World.Vehicle;
            pair.Enters();

            IEnumerator Until(System.Func<bool> done, string why) => PlayedService.Until(() =>
            {
                pair.Frame(Time.deltaTime);
                return done();
            }, why);

            yield return Until(() => pair.InStep, "the headset did not enter");
            Wearer wearer = Hosted.Wearing();
            wearer.Left = wearer.Right;
            Vector3 reach = parked.Position + Vector3.up * 0.65f - Vector3.forward * 2f;
            wearer.Rig = new Vector3(reach.x, 0f, reach.z - 0.3f);
            wearer.Right.At = reach - wearer.Rig;
            long t = 1000;
            pair.Mac.Authority.Posed(wearer, t);
            Dictionary<string, object> board = Hosted.Said("k", "act", "g", 1, "a", 1, "do", "board", "hand", "r", "in", 0, "jump", 0,
                "i", parked.Number, "at", HostedState.Numbers(reach.x, reach.y, reach.z, 0, 0, 0, 1));
            Dictionary<string, object> took = pair.Mac.Authority.Acted(board);
            Assert.AreEqual("done", took.Text("code"));
            Assert.AreEqual(took["rev"], pair.Mac.Authority.Acted(board)["rev"]);
            yield return Until(() => pair.Headset.Riding?.I == parked.Number, "the headset did not see the boarding");
            Assert.AreEqual(0, pair.Mac.World.Objects.Get("cart").Items.Count);

            Vector3 start = vehicle.transform.position;
            wearer.In = parked.Number;
            wearer.Rig = pair.Headset.Riding.Value.Seat;
            wearer.Right.At = new Vector3(0.25f, 1.1f, 0.3f);
            wearer.Right.Trigger = 1f;
            wearer.Jump++;
            yield return Until(() =>
            {
                pair.Mac.Authority.Posed(wearer, t += 16);
                return Vector3.Distance(start, vehicle.transform.position) > 1f;
            }, "the Mac did not drive from the headset's throttle");
            yield return Until(() => (pair.Headset.Riding.Value.Frame.TransformPoint(pair.Headset.Riding.Value.Seat) - start).sqrMagnitude > 0.5f,
                "the headset did not see the vehicle move");
            yield return Until(() =>
            {
                pair.Mac.Authority.Posed(wearer, t += 16);
                return pair.Headset.Gauge.Contains("km/h");
            }, "the Mac did not tell the dashboard");

            Vector3 relativeHand = wearer.Rig + wearer.Right.At;
            Dictionary<string, object> off = Hosted.Said("k", "act", "g", 1, "a", 2, "do", "board", "hand", "r", "in", parked.Number, "jump", wearer.Jump,
                "i", null, "at", HostedState.Numbers(relativeHand.x, relativeHand.y, relativeHand.z, 0, 0, 0, 1));
            Assert.AreEqual("done", pair.Mac.Authority.Acted(off).Text("code"));
            Assert.IsTrue(pair.Mac.Authority.Acted(off).Yes("again"));
            yield return Until(() => pair.Headset.Riding == null && pair.InStep, "the headset did not see the same parked vehicle");
            Assert.IsFalse(vehicle.Riding);
            foreach (World world in new[] { pair.Mac.World, pair.Headset.World })
                Assert.AreEqual(1, world.Objects.Groups.SelectMany(group => group.Items).Count(item => item.Number == parked.Number));
        }

        [Test]
        public void AMovingVehicleKeepsTheTrackingFrameRelativeToItsSeat()
        {
            var rig = new GameObject("Worn rig").AddComponent<Rig>();
            var ride = new GameObject("Ride frame").transform;
            try
            {
                rig.Build();
                var worn = new Worn();
                Vector3 seat = new Vector3(0f, 0.5f, 0.2f);
                rig.transform.position = ride.TransformPoint(seat);
                Wearer before = worn.Of(rig, true, true, true, true, true, 1f / 90f, ride, 1001);
                ride.SetPositionAndRotation(Vector3.forward * 10f, Quaternion.Euler(0f, 90f, 0f));
                rig.transform.SetPositionAndRotation(ride.TransformPoint(seat), ride.rotation);
                Wearer after = worn.Of(rig, true, true, true, true, true, 1f / 90f, ride, 1001);
                Assert.AreEqual(1001, after.In);
                Assert.AreEqual(before.Jump, after.Jump);
                Assert.Less(Vector3.Distance(seat, after.Rig), 0.001f);
                Assert.Less(Vector3.Distance(before.Head, after.Head), 0.001f);
                Assert.Less(Vector3.Distance(before.Right.At, after.Right.At), 0.001f);
            }
            finally
            {
                Object.DestroyImmediate(rig.gameObject);
                Object.DestroyImmediate(ride.gameObject);
            }
        }
    }
}
