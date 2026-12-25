using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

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
    }
}
