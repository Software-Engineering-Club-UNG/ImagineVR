using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Who hears what is said: someone in plain sight, and nobody through a wall or a closed door (#182).</summary>
    public sealed class AddressedTests : InApp
    {
        // the user stands in the first room and faces the door to the second, two metres off
        internal const string Rooms = "{\"op\":\"structure\",\"id\":\"inn\",\"entry\":\"hall\",\"enter\":true,\"zones\":[" +
            "{\"id\":\"hall\",\"center\":[0,0,0],\"size\":[6,3,4],\"openings\":[{\"side\":\"north\",\"door\":\"way\"}]}," +
            "{\"id\":\"wall\",\"center\":[0,0,2.2],\"size\":[2,3,0.4],\"openings\":[{\"side\":\"north\"},{\"side\":\"south\"}]}," +
            "{\"id\":\"shop\",\"center\":[0,0,5.4],\"size\":[6,3,6],\"openings\":[{\"side\":\"south\"}]}],\"doors\":[{\"id\":\"way\"}]}";

        GameObject _between;

        [TearDown]
        public void ClearTheWay() { if (_between != null) Object.DestroyImmediate(_between); }

        StructureDoor Door => _app.World.Structures.Doors.Single();
        string Hears => _app.Client.TalkTo();

        IEnumerator Inn()
        {
            yield return null;
            Play(Rooms);
            yield return Frames(3);
            Assert.AreEqual("hall", _app.World.Structures.CurrentRoom(_app.Rig.Head.position), "precondition");
            Look(0f);
        }

        void Look(float yaw) => _app.Rig.DesktopLookAt(yaw, 0f);

        IEnumerator Someone(string id, float x, float z)
        {
            Play("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"knight\",\"name\":\"" + id + "\",\"behavior\":\"still\",\"at\":[" + x + ",0," + z + "]}");
            yield return Frames(3);
            Vector3 at = Creature.All.Single(c => c.GroupId == id).transform.position;
            Assert.Less(Vector2.Distance(new Vector2(at.x, at.z), new Vector2(x, z)), 0.3f, "precondition: " + id + " is where it was put, not at " + at);
        }

        [UnityTest]
        public IEnumerator SomeoneBehindAClosedDoorHearsNothingUntilItIsOpened()
        {
            yield return Inn();
            yield return Someone("ann", 0f, 4.6f);
            Assert.IsNull(Hears, "through a closed door");
            Door.Snap(true);
            Assert.AreEqual("ann", Hears, "through an open one");
            Look(-14f);
            Assert.AreEqual("ann", Hears, "and not only straight ahead");
            Door.Snap(false);
            Assert.IsNull(Hears);
        }

        [UnityTest]
        public IEnumerator SomeoneInSightIsSpokenToBeforeSomeoneNearerBehindTheWall()
        {
            yield return Inn();
            yield return Someone("ann", 0f, 4.6f);
            yield return Someone("shopkeeper", 2.25f, 3.8f);
            Door.Snap(true);
            foreach (float yaw in new[] { 0f, 16f, 24f })
            {
                Look(yaw);
                Assert.AreEqual("ann", Hears, "facing " + yaw);
            }
            Play("{\"op\":\"remove\",\"id\":\"ann\"}");
            yield return Until(() => !Creature.All.Any(c => c != null && c.GroupId == "ann" && c.Up), "ann to go");
            Look(30f);
            Assert.IsNull(Hears, "with nobody in sight it is for the builder");
        }

        [UnityTest]
        public IEnumerator NothingThatDoesNotBlockTheViewIsInTheWay()
        {
            yield return Inn();
            yield return Someone("ann", 0f, 4.6f);
            Door.Snap(true);

            _between = new GameObject("Trigger volume");
            _between.transform.position = _app.Rig.Head.position + Vector3.forward * 1.5f;
            var box = _between.AddComponent<BoxCollider>();
            box.size = new Vector3(3f, 3f, 0.5f);
            box.isTrigger = true;
            Assert.AreEqual("ann", Hears, "a zone");
            box.isTrigger = false;
            Assert.IsNull(Hears, "precondition: the same box, solid");
            // the counter she stands behind hides all but her head
            box.size = new Vector3(3f, 1f, 0.5f);
            _between.transform.position = new Vector3(0f, _app.World.Structures.FloorAt(Vector3.zero) + 0.5f, 3f);
            Assert.AreEqual("ann", Hears, "a counter");
            box.enabled = false;

            Play("{\"op\":\"spawn\",\"id\":\"crate\",\"asset\":\"crate\",\"physics\":true,\"at\":[0,1,1.5]}");
            yield return null;
            Prop crate = _app.World.Props.All.Last(p => p != null);
            crate.Body.isKinematic = true;
            crate.transform.position = _app.Rig.Head.position + Vector3.forward * 1.5f + Vector3.down * 0.4f;
            Assert.AreEqual("ann", Hears, "something loose");
        }

        [UnityTest]
        public IEnumerator WhatWaitsGoesToWhomTheUserSawWhenTheySaidIt()
        {
            yield return Inn();
            yield return Someone("ann", 0f, 4.6f);
            Door.Snap(true);
            Look(180f);
            _app.Conductor.SubmitText("a long build");
            yield return Until(() => Turns.Count == 1, "the long build");
            Look(0f);
            _app.Conductor.SubmitText("hello ann");
            Door.Snap(false);
            _app.Conductor.SubmitText("is anyone there");
            Door.Snap(true);
            Look(180f);
            yield return Frames(3);
            Assert.AreEqual(1, Turns.Count, "they wait their turn");
            Turns[0].Answer(200, Done);
            yield return Until(() => Turns.Count == 2, "the first that waited");
            StringAssert.Contains("hello ann", Turns[1].Body);
            Assert.AreEqual("ann", Turns[1].Header("X-Talk-To"));
            Turns[1].Answer(200, Done);
            yield return Until(() => Turns.Count == 3, "the second");
            StringAssert.Contains("is anyone there", Turns[2].Body);
            Assert.IsNull(Turns[2].Header("X-Talk-To"), "said to a closed door");
            Turns[2].Answer(200, Done);
            yield return Until(() => !_app.Conductor.Busy, "everything to finish");
        }
    }
}
