using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The way to the goal (#262), as whoever plays in the Mac's world has it before them. What it is like by itself is in GoalTests.</summary>
    public sealed partial class HostedPlayTests
    {
        GoalMark Goal => _play.GetComponent<GoalMark>();
        Vector3 Eyes => _rig.Head.position;

        IEnumerator Looks(float yaw, float pitch, float seconds, bool plays = true)
        {
            for (float until = Time.time + seconds; Time.time < until;)
            {
                yield return Frames(1, plays);
                _rig.Head.rotation = Quaternion.Euler(pitch, yaw, 0f);
            }
            yield return null;
            _rig.Head.rotation = Quaternion.Euler(pitch, yaw, 0f);
        }

        /// <summary>How much of the picture before their eyes is another with this than without it, in the same frame. (The mark and the arrow are drawn whether or not they can be seen.)</summary>
        int Seen(Transform sign)
        {
            var eye = new RenderTexture(640, 550, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            (float wide, RenderTexture was) = (_rig.Cam.fieldOfView, RenderTexture.active);
            _rig.Cam.fieldOfView = 84f;
            _rig.Cam.targetTexture = eye;
            Color32[] Takes()
            {
                _rig.Cam.Render();
                RenderTexture.active = eye;
                var into = new Texture2D(eye.width, eye.height, TextureFormat.RGB24, false);
                into.ReadPixels(new Rect(0, 0, eye.width, eye.height), 0, 0);
                Color32[] all = into.GetPixels32();
                Object.DestroyImmediate(into);
                return all;
            }
            Color32[] with = Takes();
            Renderer[] looks = sign.GetComponentsInChildren<Renderer>();
            foreach (Renderer each in looks) each.enabled = false;
            Color32[] without = Takes();
            foreach (Renderer each in looks) each.enabled = true;
            RenderTexture.active = was;
            _rig.Cam.targetTexture = null;
            _rig.Cam.fieldOfView = wide;
            Object.DestroyImmediate(eye);
            return with.Where((c, i) => Mathf.Abs(c.r - without[i].r) + Mathf.Abs(c.g - without[i].g) + Mathf.Abs(c.b - without[i].b) > 24).Count();
        }

        [UnityTest]
        public IEnumerator TheGoalIsShownInTheMacsWorldBehindWhatTheyReadAndNotInTheMenu()
        {
            Wears();
            yield return Enters("{'op':'sky','preset':'clear_noon','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'tower','asset':'tower','at':[0,0,40]}", "{'op':'hud','objective':'Reach the tower','at':'tower'}");
            ImagineApp.Quiet = false;
            Terminal terminal = _play.Terminal;
            yield return Frames(2);
            terminal.SetCollapsed(true);
            yield return Looks(0f, 0f, 1.5f);
            StringAssert.IsMatch(@"^\d+ m", Goal.Shown);
            Assert.Greater(Seen(Goal.Mark), 40, "with the terminal tucked away it is before them");
            Photo("1-tucked-away", "goal");

            terminal.SetCollapsed(false);
            terminal.Recenter(true);
            yield return Looks(0f, 0f, 1.5f);
            Assert.IsNotNull(Goal.Shown);
            Assert.AreEqual(0, Seen(Goal.Mark), "it is behind the terminal");
            Photo("2-terminal", "goal");

            // it stays where it was for a while when they turn, and when they step back: the arrow then points across it
            foreach (float back in new[] { 0f, 0.8f })
            {
                yield return Looks(0f, 0f, 1.5f);
                terminal.Recenter(true);
                _rig.Head.position -= Vector3.forward * back;
                yield return Looks(40f, 0f, 1.1f);
                Assert.IsNotNull(Goal.Points, "out of view");
                Assert.AreEqual(0, Seen(Goal.Arrow), "it is behind the terminal, " + back + " m further from it");
                Photo("3-arrow-terminal-" + back, "goal");
                _rig.Head.position += Vector3.forward * back;
            }
            yield return Looks(-100f, 0f, 2.5f);
            Assert.Greater(Seen(Goal.Arrow), 40, "and beside it before them");
            Photo("4-arrow", "goal");

            // the card with what was heard
            yield return Looks(0f, 0f, 2f);
            Heard("put fifteen trees by the door");
            foreach (bool tucked in new[] { false, true })
            {
                terminal.SetCollapsed(tucked);
                yield return Looks(0f, 0f, 1.5f);
                var card = (RectTransform)Card;
                Vector3 middle = card.TransformPoint(card.rect.center), over = Goal.Mark.position;      // (it is put behind the card, wherever that is)
                Goal.Mark.position = Eyes + (middle - Eyes).normalized * Vector3.Distance(over, Eyes);
                Assert.AreEqual(0, Seen(Goal.Mark), "it is behind the card, the terminal " + (tucked ? "tucked away" : "open"));
            }
            _draft = null;

            // the menu, the headset taken off, or another app before this one: the lobby says of each that they don't play
            terminal.SetCollapsed(true);
            foreach (float yaw in new[] { 0f, 100f })
            {
                yield return Looks(yaw, 0f, 1.5f);
                Assert.AreEqual((yaw == 0f, yaw != 0f), (Goal.Shown != null, Goal.Points != null));
                yield return Looks(yaw, 0f, 0.4f, false);
                Assert.IsTrue(Goal.Shown == null && Goal.Points == null, "nothing of it in the menu");
            }
            Photo("5-menu", "goal");
            yield return Looks(0f, 0f, 1f);
            Assert.IsNotNull(Goal.Shown, "and back");
        }

        /// <summary>What they ride goes along with their head and is not between them and the goal, whatever of it is solid. Here it is a thing of the Mac's world and no part of their rig.</summary>
        [UnityTest]
        public IEnumerator WhatTheyRideDoesNotStandInTheWayOfTheGoal([Values("sports_car", "prop_plane")] string asset)
        {
            yield return Enters("{'op':'sky','preset':'clear_noon','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'tower','asset':'tower','at':[0,0,90]}",
                "{'op':'hud','objective':'Reach the tower','at':'tower'}", "{'op':'ride','asset':'" + asset + "'}");
            ImagineApp.Quiet = false;
            yield return Frames(2);
            _play.Terminal.SetCollapsed(true);
            Transform ride = _play.Follower.Riding.Value.Frame;
            for (int solid = 0; solid < 2; solid++)
            {
                foreach (float yaw in new[] { 0f, -20f, 20f })
                {
                    yield return Looks(yaw, 0f, 1f);
                    Assert.IsNotNull(Goal.Shown);
                    Assert.Greater(Vector3.Distance(Goal.Mark.position, Eyes), 15f, asset + (solid == 1 ? ", with a windscreen" : "") + ": it stands before their face");
                }
                yield return Looks(-90f, 0f, 1f);
                Assert.Greater(Vector3.Distance(Goal.Arrow.position, Eyes), 1.9f, asset);
                yield return Looks(0f, 0f, 1f);
                Photo("6-" + asset, "goal");
                // none has anything solid today that eyes in the seat would look at: here is one that has
                Vector3 seat = Eyes;
                foreach (Vector3 way in new[] { Vector3.forward, Vector3.left })
                {
                    var pane = new GameObject("Windscreen").AddComponent<BoxCollider>();
                    pane.transform.SetParent(ride, false);
                    pane.transform.SetPositionAndRotation(seat + way * 0.9f, Quaternion.LookRotation(way));
                    pane.size = new Vector3(3f, 3f, 0.05f);
                }
            }
        }
    }
}
