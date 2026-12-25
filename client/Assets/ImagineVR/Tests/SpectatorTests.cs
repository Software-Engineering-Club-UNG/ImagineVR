using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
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
                    Assert.IsTrue(Statement.TryParse(each.Replace("morning", "clear_noon").Replace('\'', '"'), out Statement s), each);
                    world.Authority.Play(s, OwnWorld.Wish, ++line);
                }
                Wearer wearer = Hosted.Wearing();
                wearer.Rig = new Vector3(-6f, 0f, 1f);
                wearer.Yaw = 180f;
                world.Authority.Posed(wearer, 1000);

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

                foreach (SpectatorCamera.ViewMode mode in new[] { SpectatorCamera.ViewMode.Follow, SpectatorCamera.ViewMode.Free, SpectatorCamera.ViewMode.Tabletop })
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
