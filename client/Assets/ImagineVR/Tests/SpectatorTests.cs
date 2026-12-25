using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Verifies #286 #287 #315:
    /// - Watch/Help/Mischief permissions default to Host only and revoke independently or atomically on world replacement
    /// - SpectatorCamera carries zero colliders, rigidbodies, audio listeners or gameplay tags
    /// - Hiding/revoking releases the RenderTexture immediately
    /// - Follow/Free/Tabletop/Pause/ReturnToPlayer handle missing wearer without altering World or Authority state
    /// </summary>
    public sealed class SpectatorTests
    {
        [Test]
        public void SeatTracksWatchConsentAndRevokesOnWorldChange()
        {
            var seat = new Seat();
            seat.Admitted(new Dictionary<string, object>
            {
                ["participant"] = "p1", ["instance"] = "cccccccccccccccc", ["state"] = "active",
                ["pass"] = "pass1", ["trace"] = "5e551000000000a1", ["e"] = 1.0
            }, 1.0);

            Assert.IsFalse(seat.WatchEnabled);
            Assert.IsFalse(seat.HelpEnabled);
            Assert.IsFalse(seat.MischiefEnabled);

            seat.Hears(new Dictionary<string, object>
            {
                ["k"] = "watch_state", ["e"] = 1.0, ["n"] = 1.0, ["watch"] = true, ["help"] = true, ["mischief"] = false, ["version"] = 2.0, ["g"] = 1.0
            }, 80, 1.1);
            Assert.IsTrue(seat.WatchEnabled);
            Assert.IsTrue(seat.HelpEnabled);
            Assert.IsFalse(seat.MischiefEnabled);
            Assert.AreEqual(2L, seat.WatchVersion);

            // Setting watch:false clears help and mischief locally as well.
            seat.Hears(new Dictionary<string, object>
            {
                ["k"] = "watch_state", ["e"] = 1.0, ["n"] = 2.0, ["watch"] = false, ["help"] = true, ["mischief"] = true, ["version"] = 3.0, ["g"] = 1.0
            }, 80, 1.2);
            Assert.IsFalse(seat.WatchEnabled);
            Assert.IsFalse(seat.HelpEnabled);
            Assert.IsFalse(seat.MischiefEnabled);

            // Re-enable, then replace world -> immediately clears Watch flags.
            seat.Hears(new Dictionary<string, object>
            {
                ["k"] = "watch_state", ["e"] = 1.0, ["n"] = 3.0, ["watch"] = true, ["help"] = false, ["mischief"] = true, ["version"] = 4.0, ["g"] = 1.0
            }, 80, 1.3);
            Assert.IsTrue(seat.WatchEnabled);
            seat.Hears(new Dictionary<string, object>
            {
                ["k"] = "world", ["e"] = 1.0, ["n"] = 4.0, ["g"] = 2.0, ["why"] = "reset"
            }, 50, 1.4);
            Assert.IsFalse(seat.WatchEnabled);
            Assert.IsFalse(seat.HelpEnabled);
            Assert.IsFalse(seat.MischiefEnabled);
        }

        [Test]
        public void SpectatorCameraIsStrictlyReadOnlyAndReleasesTextureWhenHidden()
        {
            var root = new GameObject("SpecTestRoot");
            try
            {
                World world = new GameObject("World").AddComponent<World>();
                world.transform.SetParent(root.transform, false);
                world.Init(null, null);
                world.Roads = new RoadSystem(world);
                Authority auth = Authority.Of(world, new Ledger());
                long revBefore = auth.Revision;
                long tickBefore = auth.Tick;

                SpectatorCamera spec = SpectatorCamera.Of(root.transform, world, auth.Wearer);
                Assert.IsNull(spec.GetComponentInChildren<Collider>(true));
                Assert.IsNull(spec.GetComponentInChildren<Rigidbody>(true));
                Assert.IsNull(spec.GetComponentInChildren<AudioListener>(true));
                Assert.AreNotEqual("MainCamera", spec.gameObject.tag);
                Assert.AreNotEqual("Player", spec.gameObject.tag);
                Assert.IsFalse(spec.Visible);
                Assert.IsNull(spec.Texture);

                spec.SetVisible(true);
                Assert.IsTrue(spec.Visible);
                Assert.IsNotNull(spec.Texture);

                spec.SetMode(SpectatorCamera.ViewMode.Free);
                spec.Pan(new Vector2(2f, -1f));
                spec.Orbit(new Vector2(30f, -10f));
                spec.Zoom(1f);
                spec.SetMode(SpectatorCamera.ViewMode.Tabletop);
                spec.Zoom(-2f);
                spec.SetPaused(true);
                Vector3 pausedPos = spec.transform.position;
                spec.Pan(new Vector2(10f, 10f));
                Assert.AreEqual(pausedPos, spec.transform.position);
                spec.SetPaused(false);
                spec.ReturnToPlayer();

                // Hiding releases the RenderTexture so no last-frame buffer remains.
                spec.SetVisible(false);
                Assert.IsFalse(spec.Visible);
                Assert.IsNull(spec.Texture);
                Assert.IsFalse(spec.Camera.enabled);

                // Authoritative state is untouched by spectator camera activity.
                Assert.AreEqual(revBefore, auth.Revision);
                Assert.AreEqual(tickBefore, auth.Tick);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        // Move the camera on a fixed clock so the smoothing assertions do not depend on editor frame times.
        static void Step(SpectatorCamera camera, float seconds)
        {
            typeof(SpectatorCamera).GetMethod("StepPose", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(camera, new object[] { seconds });
        }

        [Test]
        public void TheEyesFilterShakesAndFollowATurnWithoutRollingOrOvershooting()
        {
            using var mac = new OwnWorld();
            Proxy proxy = mac.Authority.Wearer;
            SpectatorCamera camera = SpectatorCamera.Of(mac.World.transform, mac.World, proxy);
            Wearer pose = Hosted.Wearing();
            pose.Rig = new Vector3(2f, 0f, 5f);
            proxy.Posed(pose, 1);
            camera.SetMode(SpectatorCamera.ViewMode.Eyes);
            camera.SetVisible(true);
            Assert.That(Vector3.Distance(camera.transform.position, proxy.Head.position), Is.LessThan(0.001f));
            Assert.That(camera.Camera.fieldOfView, Is.GreaterThan(70f));

            float furthest = 0f, swing = 0f;
            for (int i = 0; i < 20; i++)
            {
                float side = i % 2 == 0 ? 1f : -1f;
                pose.Head.x = 0.025f * side;
                pose.Turn = Quaternion.Euler(0f, 3f * side, 12f * side);
                proxy.Posed(pose, 1);
                Step(camera, 1f / 60f);
                furthest = Mathf.Max(furthest, Mathf.Abs(camera.transform.position.x - pose.Rig.x));
                swing = Mathf.Max(swing, Vector3.Angle(Vector3.forward, camera.transform.forward));
                Assert.That(Mathf.Abs(camera.transform.right.y), Is.LessThan(0.001f), "the horizon rolled");
            }
            Assert.That(furthest, Is.LessThan(0.01f));
            Assert.That(swing, Is.LessThan(1.2f));

            pose.Turn = Quaternion.Euler(16f, 65f, 25f);
            proxy.Posed(pose, 1);
            float left = 65f;
            for (int i = 0; i < 18; i++)
            {
                Step(camera, 1f / 60f);
                float remains = Mathf.DeltaAngle(camera.transform.eulerAngles.y, 65f);
                Assert.That(remains, Is.InRange(0f, left), "the turn overshot or went the wrong way");
                left = remains;
            }
            Assert.That(left, Is.LessThan(2.5f), "it took too long to follow a turn");
            Assert.That(Vector3.Angle(camera.transform.forward, proxy.Head.forward), Is.LessThan(2.5f));
            Assert.That(Mathf.Abs(camera.transform.right.y), Is.LessThan(0.001f));
        }

        [Test]
        public void TheEyesCutAcrossJumpsAndRideFramesAndWaitForTracking()
        {
            using var mac = new OwnWorld();
            Proxy proxy = mac.Authority.Wearer;
            SpectatorCamera camera = SpectatorCamera.Of(mac.World.transform, mac.World, proxy);
            Wearer pose = Hosted.Wearing();
            proxy.Posed(pose, 1);
            camera.SetMode(SpectatorCamera.ViewMode.Eyes);
            camera.SetVisible(true);

            pose.Jump++;
            pose.Rig = new Vector3(12f, 0f, -8f);
            pose.Yaw = 90f;
            proxy.Posed(pose, 2);
            Step(camera, 1f / 60f);
            AtHead("snap turn and relocation");

            proxy.Goes(new Vector3(-3f, 0f, 5f), 15f);
            Step(camera, 1f / 60f);
            AtHead("the world moved the player before the next pose");

            mac.World.Vehicle.Board(Library.FindAsset("golf_cart"), Color.white, new Vector3(9f, 0f, 4f), 40f, 42);
            Step(camera, 1f / 60f);
            AtHead("first frame in a ride");
            pose.In = 42;
            pose.Jump++;
            pose.Turn = Quaternion.Euler(0f, -12f, 20f);
            proxy.Posed(pose, 3);
            Step(camera, 1f / 60f);
            AtHead("first tracked pose in a ride");
            mac.World.Vehicle.Dismount(true);
            Step(camera, 1f / 60f);
            AtHead("stepping out of the ride");

            Vector3 held = camera.transform.position;
            Quaternion facing = camera.transform.rotation;
            pose.In = 0;
            pose.Tracked = false;
            pose.Rig = new Vector3(30f, 0f, 10f);
            proxy.Posed(pose, 3);
            Step(camera, 0.1f);
            Assert.AreEqual(held, camera.transform.position);
            Assert.AreEqual(facing, camera.transform.rotation);

            pose.Tracked = true; // even if the resumed sample happens to carry the same jump number
            proxy.Posed(pose, 3);
            Step(camera, 1f / 60f);
            AtHead("tracking came back");

            void AtHead(string when)
            {
                Assert.That(Vector3.Distance(camera.transform.position, proxy.Head.position), Is.LessThan(0.001f), when);
                Assert.That(Vector3.Angle(camera.transform.forward, proxy.Head.forward), Is.LessThan(0.1f), when);
            }
        }

        [UnityTest]
        public IEnumerator TheLiveFigureShowsTrackedHandsAndHidesTheHeadAndBodyInEyes()
        {
            using var mac = new OwnWorld();
            Proxy proxy = mac.Authority.Wearer;
            SpectatorCamera camera = SpectatorCamera.Of(mac.World.transform, mac.World, proxy);
            Wearer pose = Hosted.Wearing();
            pose.Left = pose.Right;
            pose.Left.At.x *= -1f;
            pose.Rig = new Vector3(4f, 0f, 2f);
            pose.Yaw = 70f;
            proxy.Posed(pose, 1);
            camera.SetMode(SpectatorCamera.ViewMode.Follow);
            camera.SetVisible(true);
            yield return null;
            yield return null;

            Transform figure = camera.transform.Find("Spectator wearer");
            Assert.IsNotNull(figure, "a spectator-only wearer figure is missing");
            Transform head = figure.Find("Head"), body = figure.Find("Body");
            Transform left = figure.Find("LeftHand"), right = figure.Find("RightHand");
            Assert.IsTrue(head.gameObject.activeInHierarchy);
            Assert.IsTrue(body.gameObject.activeInHierarchy);
            Assert.IsTrue(left.gameObject.activeInHierarchy);
            Assert.IsTrue(right.gameObject.activeInHierarchy);
            Assert.IsEmpty(figure.GetComponentsInChildren<Collider>(true));
            foreach (MeshRenderer part in figure.GetComponentsInChildren<MeshRenderer>(true))
            {
                Assert.AreEqual(UnityEngine.Rendering.ShadowCastingMode.Off, part.shadowCastingMode);
                Assert.IsFalse(part.receiveShadows);
                Assert.IsTrue(part.forceRenderingOff, "only the spectator render can draw the figure");
            }
            Assert.IsEmpty(proxy.GetComponentsInChildren<MeshRenderer>(true), "simulation hands must not overlap the figure");

            Transform pin = figure.Find("Pin");
            Mesh Hand() => right.GetComponent<MeshFilter>().sharedMesh;
            Mesh glove = Hand();
            Assert.IsFalse(pin.gameObject.activeInHierarchy, "a pin is for the view from above");
            camera.SetMode(SpectatorCamera.ViewMode.Tabletop);
            for (float until = Time.realtimeSinceStartup + 1.5f; Time.realtimeSinceStartup < until;) { proxy.Posed(pose, 1); yield return null; }
            Assert.IsTrue(pin.gameObject.activeInHierarchy, "nobody finds the player from above");
            Assert.That(Vector3.Distance(pin.position, proxy.Head.position), Is.LessThan(0.3f));
            float high = camera.Camera.WorldToViewportPoint(pin.position + Vector3.up * pin.lossyScale.y).y - camera.Camera.WorldToViewportPoint(pin.position).y;
            Assert.That(high, Is.InRange(0.02f, 0.12f), "how much of the picture the pin takes");

            camera.SetMode(SpectatorCamera.ViewMode.Eyes);
            Assert.IsFalse(pin.gameObject.activeInHierarchy);
            Assert.AreNotSame(glove, Hand());
            Mesh own = Rig.HandShape(true).Build("own");
            CollectionAssert.AreEqual(own.vertices, Hand().vertices, "their hands are not the ones that they see");
            UnityEngine.Object.DestroyImmediate(own);
            camera.SetPaused(true);
            Vector3 paused = camera.transform.position;
            Quaternion turn = camera.transform.rotation;
            pose.Left.Tracked = false;
            pose.Rig += Vector3.forward;
            pose.Jump++;
            proxy.Posed(pose, 2);
            WatchSheet.Dragged(camera, new Vector2(100f, 100f), false);
            WatchSheet.Dragged(camera, new Vector2(100f, 100f), true);
            camera.Zoom(3f);
            yield return null;
            yield return null;

            Assert.IsFalse(head.gameObject.activeInHierarchy);
            Assert.IsFalse(body.gameObject.activeInHierarchy);
            Assert.IsFalse(left.gameObject.activeInHierarchy);
            Assert.IsTrue(right.gameObject.activeInHierarchy);
            Assert.That(Vector3.Distance(right.position, proxy.RightHand.position), Is.LessThan(0.001f));
            Assert.That(Quaternion.Angle(right.rotation, proxy.RightHand.rotation), Is.LessThan(0.1f));
            Assert.AreEqual(paused, camera.transform.position);
            Assert.AreEqual(turn, camera.transform.rotation);

            camera.SetPaused(false);
            yield return null;
            yield return null;
            Assert.That(Vector3.Distance(camera.transform.position, proxy.Head.position), Is.LessThan(0.001f));
            Assert.That(Vector3.Distance(right.position, proxy.RightHand.position), Is.LessThan(0.001f));
            pose.Tracked = false;
            proxy.Posed(pose, 2);
            yield return null;
            yield return null;
            Assert.IsFalse(figure.gameObject.activeInHierarchy, "a lost player should not leave a figure behind");
        }

        /// <summary>Leave to go on, and nobody who hears of it.</summary>
        sealed class Quiet : IUplink
        {
            public bool HasLease => true;
            public void Tick() { }
            public void Commit(long rev, string commit) { }
            public void Moves(HostedMotion moves) { }
            public void NewWorld(long generation, string why, string id = null, string request = null) { }
        }

        static Texture2D Read(RenderTexture from, string name)
        {
            RenderTexture was = RenderTexture.active;
            RenderTexture.active = from;
            var into = new Texture2D(from.width, from.height, TextureFormat.RGB24, false);
            into.ReadPixels(new Rect(0, 0, from.width, from.height), 0, 0);
            into.Apply();
            RenderTexture.active = was;
            if (Environment.GetEnvironmentVariable("CHECK_OUT") is string kept)
            {
                Directory.CreateDirectory(Path.Combine(kept, "live-view"));
                File.WriteAllBytes(Path.Combine(kept, "live-view", name + ".png"), into.EncodeToPNG());
            }
            return into;
        }

        /// <summary>How light a part of the picture is, from 0 to 1, measured from its lower left corner.</summary>
        static float Light(Texture2D picture, float x, float y, float width, float height)
        {
            Color[] all = picture.GetPixels((int)(x * picture.width), (int)(y * picture.height), (int)(width * picture.width), (int)(height * picture.height));
            float sum = 0f;
            foreach (Color c in all) sum += c.grayscale;
            return sum / all.Length;
        }

        /// <summary>The page as a friend at the Mac has it, over a world with somebody in it. The pictures are left in $CHECK_OUT/live-view, to be looked at.</summary>
        [UnityTest]
        public IEnumerator TheLiveViewShowsTheWorldUnderItsSky()
        {
            const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            HostedWorld up = null;
            Func<HostService> made = HostApp.Made;
            HostWorld world = null;
            HostApp host = null;
            var window = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var taken = new List<Texture2D>();
            try
            {
                world = HostWorld.Of(null, authority => up = new HostedWorld(1, 1, "token", authority, capabilities: "none"));
                world.Authority.Speaks(new Quiet());        // what the room is, the test says
                int line = 0;
                foreach (string each in OwnWorld.Goal)
                {
                    for (int i = 0; i < 2000 && !world.Authority.Stands; i++) yield return null;
                    Assert.IsTrue(Statement.TryParse(each.Replace("morning", "clear_noon").Replace("concrete", "grass").Replace("'asset':'ball'", "'asset':'basketball'").Replace('\'', '"'), out Statement s), each);
                    world.Authority.Play(s, OwnWorld.Wish, ++line);
                }
                Wearer wearer = Hosted.Wearing();
                wearer.Rig = new Vector3(-1.8f, 0f, 5f);
                wearer.Yaw = 12f;
                wearer.Turn = Quaternion.Euler(9f, 0f, 0f);
                wearer.Right.At = new Vector3(0.25f, 1.32f, 0.6f);
                wearer.Left = wearer.Right;
                wearer.Left.At.x *= -1f;
                wearer.Left.At.y -= 0.04f;
                wearer.Right.Grip = 1f;
                Prop ball = world.World.Props.All.Single(p => p.GroupId == "ball");
                wearer.Right.Holds = ball.Number;
                world.Authority.Posed(wearer, 1000);
                Vector3 palm = world.Authority.Wearer.RightHand.position;
                ball.transform.position = palm;
                Physics.SyncTransforms();
                Quaternion palmTurn = world.Authority.Wearer.RightHand.rotation;
                var grab = Hosted.Said("k", "act", "g", 1, "a", 1, "do", "grab", "hand", "r", "in", 0, "jump", 0,
                    "i", ball.Number, "how", "touch", "at", HostedState.Numbers(palm.x, palm.y, palm.z, palmTurn.x, palmTurn.y, palmTurn.z, palmTurn.w));
                Assert.AreEqual("done", world.Authority.Acted(grab).Text("code"));

                new HostSettings(Path.Combine(ImagineApp.Data, "host.json")) { SkipOpening = true }.Keep();
                HostApp.Made = () => new HostService { Without = "Nothing can be built here." };
                host = new GameObject("Host").AddComponent<HostApp>();
                host.Camera.targetTexture = window;
                host.Screens.World = () => world;
                typeof(HostedWorld).GetProperty("RoomState").GetSetMethod(true).Invoke(up, new object[] { "active" });
                typeof(HostedWorld).GetMethod("SetWatch", Inst).Invoke(up, new object[] { new WatchGrant(true, false, false, 1, 1) });
                Assert.IsNotNull(world.Spectator);
                host.Screens.Go(HostPage.Watch);
                IEnumerator Settles() { for (float until = Time.realtimeSinceStartup + 2f; Time.realtimeSinceStartup < until;) { world.Authority.Posed(wearer, (long)(Time.realtimeSinceStartup * 1000f)); yield return null; } }

                Assert.AreEqual(SpectatorCamera.ViewMode.Eyes, world.Spectator.Mode, "choose the wearer's view on first open");
                foreach (SpectatorCamera.ViewMode mode in new[] { SpectatorCamera.ViewMode.Eyes, SpectatorCamera.ViewMode.Follow, SpectatorCamera.ViewMode.Free, SpectatorCamera.ViewMode.Tabletop })
                {
                    world.Spectator.SetMode(mode);
                    yield return Settles();
                    Assert.IsNotNull(world.Spectator.Texture, mode + ": nothing is shown");
                    Texture2D view = Read(world.Spectator.Texture, mode.ToString().ToLowerInvariant());
                    taken.Add(view);
                    taken.Add(Read(window, "page-" + mode.ToString().ToLowerInvariant()));
                    Assert.Greater(Light(view, 0f, 0f, 1f, 1f), 0.15f, mode + ": it is a picture of the dark");
                    if (mode != SpectatorCamera.ViewMode.Tabletop) Assert.Greater(Light(view, 0f, 0.93f, 1f, 0.06f), 0.3f, mode + ": there is no sky at noon");
                }
                Assert.AreEqual(0, world.Spectator.Camera.cullingMask & 1 << HostLook.Layer, "the app's own screens stand in the picture");

                Assert.AreSame(world.Authority.Wearer.RightGrabber, ball.Holder, "watching must leave the held prop alone");
                var score = host.GetComponentsInChildren<TMPro.TextMeshProUGUI>().Single(text => text.name == "Watch score");
                Assert.AreEqual("Goals 0", score.text, "show a labelled game score in Live view");
                Assert.IsFalse(score.isTextOverflowing, "the score is clipped");
                world.World.Play.Set("score", 1.0);
                yield return Settles();
                Assert.AreEqual("Goals 1", score.text, "show changes in the live score");
                // Put the game counter back for the next run, and leave the camera in Tabletop for the drag checks.
                world.World.Play.Set("score", 0.0);

                // what the page does with a mouse or a trackpad
                Vector3 seen = world.Spectator.transform.position;
                WatchSheet.Dragged(world.Spectator, new Vector2(200f, 0f), true);
                yield return Settles();
                Assert.Greater(Vector3.Distance(seen, world.Spectator.transform.position), 0.5f, "dragged, and it stayed");
                Quaternion turned = world.Spectator.transform.rotation;
                WatchSheet.Dragged(world.Spectator, new Vector2(300f, 0f), false);
                yield return Settles();
                Assert.Greater(Quaternion.Angle(turned, world.Spectator.transform.rotation), 20f);
                float high = world.Spectator.transform.position.y;
                world.Spectator.Zoom(3f);
                yield return Settles();
                Assert.Less(world.Spectator.transform.position.y, high * 0.85f, "it came no nearer");
            }
            finally
            {
                HostApp.Made = made;
                File.Delete(Path.Combine(ImagineApp.Data, "host.json"));
                foreach (Texture2D each in taken) Object.DestroyImmediate(each);
                if (host != null) { host.Camera.targetTexture = null; Object.DestroyImmediate(host.gameObject); }
                if (world != null) world.End();
                window.Release();
                Object.DestroyImmediate(window);
            }
            yield return null;
        }
    }
}
