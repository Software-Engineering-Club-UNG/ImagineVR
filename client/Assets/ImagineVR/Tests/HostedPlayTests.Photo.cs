using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>A photo in the Mac's world is taken by the headset, of what the camera in the hand sees, and stays there.</summary>
    public sealed partial class HostedPlayTests
    {
        static string[] Kept() => Directory.Exists(ImagineApp.Data) ? Directory.GetFiles(ImagineApp.Data, "ImagineVR-photo-*") : Array.Empty<string>();

        void Used(string hand = "r") => _play.Follower.Commit(new HostedCommit
        {
            G = 1, Rev = ++_rev, Tick = 10 * _rev, Acts = new List<object>(), Changes = new List<object>(), Events = new List<object> { Hosted.Said("act", "photo", "hand", hand) }
        });

        /// <summary>They wear a headset and hold a camera at the red one of three cubes; the green one is on its left, the yellow one to the right.</summary>
        IEnumerator HoldsACamera()
        {
            foreach (string old in Kept()) File.Delete(old);
            yield return Enters("{'op':'sky','preset':'day','t':0.1}", "{'op':'terrain','type':'flat','material':'grass','t':0.1}",
                "{'op':'spawn','id':'red','asset':'cube','at':[0,1,6],'color':'#e02020','size':1.2}", "{'op':'spawn','id':'green','asset':'cube','at':[-2,1,6],'color':'#20c020','size':1.2}",
                "{'op':'spawn','id':'yellow','asset':'cube','at':[2,1,6],'color':'#e8d020','size':1.2}", "{'op':'give','id':'cam','asset':'camera'}");
            Wears();
            yield return Waits(1.2f);       // (the light comes into the dark room first)
            yield return Holds("cam");
            yield return Frames(3);
            _rig.RightHand.position = _rig.transform.TransformPoint(new Vector3(0.2f, 1.2f, 0.45f));
            _rig.RightHand.rotation = Quaternion.LookRotation(Middle("red") - _rig.RightHand.position);
            yield return Frames(3);
        }

        Vector3 Middle(string id)
        {
            World world = _play.Follower.World;
            Placement of = world.Objects.Get(id).Items[0];
            Vector3 at = of.Position + (of.Grounded ? Vector3.up * world.Terrain.HeightAt(of.Position.x, of.Position.z) : Vector3.zero);
            return at + of.Rotation * Vector3.Scale(of.Mesh.bounds.center, of.Scale);
        }

        IEnumerator IsKept(int photos) => PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return Kept().Count(each => each.EndsWith(".png")) >= photos; }, "it was never kept");

        static Texture2D Read(string file)
        {
            var picture = new Texture2D(2, 2);
            Assert.IsTrue(picture.LoadImage(File.ReadAllBytes(file)), file);
            return picture;
        }

        static string Named(Color c)
        {
            Color.RGBToHSV(c, out float hue, out float full, out _);
            return full < 0.25f ? "none" : hue < 0.06f || hue > 0.94f ? "red" : hue < 0.2f ? "yellow" : hue < 0.45f ? "green" : "blue";
        }

        [UnityTest]
        public IEnumerator AUsedCameraTakesWhatItsLensSeesAndTheHeadsetKeepsIt()
        {
            yield return HoldsACamera();
            // the window stands right before the lens: it is no part of the world
            Vector3 lens = _rig.RightHand.position;
            _play.Terminal.transform.SetPositionAndRotation(Vector3.Lerp(lens, Middle("red"), 0.15f), Quaternion.LookRotation(Middle("red") - lens));
            var photos = _play.GetComponent<Photos>();
            Assert.IsNull(photos.Shown);
            Used();
            yield return Frames(1);
            Assert.IsNotNull(photos.Shown, "they see what they have caught");
            RenderTexture seen = (RenderTexture)photos.Shown, active = RenderTexture.active;
            RenderTexture.active = seen;
            var before = new Texture2D(seen.width, seen.height, TextureFormat.RGBA32, false);
            before.ReadPixels(new Rect(0, 0, seen.width, seen.height), 0, 0);
            RenderTexture.active = active;
            yield return IsKept(1);
            yield return Reads("Photo saved on this headset.");
            StringAssert.DoesNotContain("ImagineVR-photo", Printed());
            StringAssert.DoesNotContain("/", Printed().Split(new[] { "Photo saved" }, StringSplitOptions.None).Last());

            string file = Kept().Single();
            Texture2D photo = Read(file);
            string folder = Environment.GetEnvironmentVariable("CHECK_OUT");
            if (!string.IsNullOrEmpty(folder)) { Directory.CreateDirectory(Path.Combine(folder, "photo")); File.Copy(file, Path.Combine(folder, "photo", "taken.png"), true); }
            Assert.AreEqual((Photos.Width, Photos.Height), (photo.width, photo.height));
            int w = photo.width, h = photo.height;
            Assert.AreEqual("red", Named(photo.GetPixel(w / 2, h / 2)), "what the lens points at is in the middle, and the window is not before it");
            float side = 2f / (2f * Mathf.Tan(55f * 0.5f * Mathf.Deg2Rad) * Vector3.Distance(lens, Middle("red"))) * h;     // two metres off, in pixels
            Assert.AreEqual(("green", "yellow"), (Named(photo.GetPixel((int)(w / 2 - side), h / 2)), Named(photo.GetPixel((int)(w / 2 + side), h / 2))), "left is left");
            Assert.AreEqual("blue", Named(photo.GetPixel(w / 2, h - 20)), "the sky is above");
            Assert.AreEqual("green", Named(photo.GetPixel(w / 2, 20)), "and the grass below");
            foreach ((int x, int y) in new[] { (w / 2, h / 2), (w / 2, 20), (w / 2, h - 20), (20, h / 2) })
            {
                Color32 kept = photo.GetPixel(x, y), was = before.GetPixel(x, y);
                Assert.AreEqual(255, kept.a, "a hole in the picture");
                Assert.Less(Mathf.Max(Mathf.Abs(kept.r - was.r), Mathf.Abs(kept.g - was.g), Mathf.Abs(kept.b - was.b)), 4, "it is as they saw it, at " + (x, y));
            }
            foreach (Renderer each in _play.Terminal.GetComponentsInChildren<Renderer>(true)) Assert.IsFalse(each.forceRenderingOff, each.name + " is there again");
            Object.Destroy(photo);
            Object.Destroy(before);
        }

        [UnityTest]
        public IEnumerator ThePictureHangsOverTheHandForAWhileAndNotInTheMenu()
        {
            yield return HoldsACamera();
            var photos = _play.GetComponent<Photos>();
            Used();
            yield return Waits(1.6f);
            Transform card = _play.transform.Find("Photo");
            Assert.IsTrue(card.gameObject.activeInHierarchy);
            Assert.Less(Vector3.Distance(card.position, _rig.RightHand.position + Vector3.up * 0.23f), 0.02f);
            Assert.Greater(Vector3.Dot(card.forward, (card.position - _rig.Head.position).normalized), 0.99f, "it faces them");
            _rig.RightHand.position += Vector3.right * 0.2f;
            yield return Frames(2);
            Assert.Less(Vector3.Distance(card.position, _rig.RightHand.position + Vector3.up * 0.23f), 0.02f, "it goes with the hand");
            string folder = Environment.GetEnvironmentVariable("CHECK_OUT");
            if (!string.IsNullOrEmpty(folder)) { _rig.Head.rotation = Quaternion.LookRotation(card.position - _rig.Head.position); yield return Frames(1); Looks(Path.Combine(folder, "photo", "shown.png")); }
            yield return Waits(4f);
            Assert.IsFalse(card.gameObject.activeInHierarchy, "and is gone by itself");
            Assert.IsNull(photos.Shown);

            Used();
            yield return Frames(2);
            Assert.IsTrue(card.gameObject.activeInHierarchy);
            yield return Frames(1, false);
            Assert.IsFalse(card.gameObject.activeInHierarchy, "the menu is before them");
            yield return IsKept(2);
        }

        /// <summary>What they see, as a picture to look at.</summary>
        void Looks(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var into = new RenderTexture(1280, 960, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            Camera cam = _rig.Cam;
            (RenderTexture target, RenderTexture active) = (cam.targetTexture, RenderTexture.active);
            cam.targetTexture = into;
            cam.Render();
            RenderTexture.active = into;
            var picture = new Texture2D(into.width, into.height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, into.width, into.height), 0, 0);
            (cam.targetTexture, RenderTexture.active) = (target, active);
            File.WriteAllBytes(file, picture.EncodeToPNG());
            Object.Destroy(picture);
            into.Release();
            Object.Destroy(into);
        }

        [UnityTest]
        public IEnumerator TheNewestFiveAreKeptAlsoAfterANewStart()
        {
            yield return HoldsACamera();
            // from the last time: the third is the newest
            for (int i = 0; i < Photos.Kept; i++)
            {
                string old = Path.Combine(ImagineApp.Data, "ImagineVR-photo-" + i + ".png");
                File.WriteAllText(old, "old " + i);
                File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-10 + (i <= 2 ? i + 5 : i)));
            }
            bool Old(int i) => File.ReadAllBytes(Path.Combine(ImagineApp.Data, "ImagineVR-photo-" + i + ".png")).Length < 10;
            Used();
            yield return PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return !Old(3); }, "the oldest is replaced");
            CollectionAssert.AreEqual(new[] { true, true, true, false, true }, Enumerable.Range(0, 5).Select(Old), "and none but the oldest");
            Used();
            yield return PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return !Old(4); }, "then the next");
            Used();
            yield return PlayedService.Until(() => { _play.Tick(Time.deltaTime, true); return !Old(0); }, "and it goes round");
            Assert.AreEqual((5, true, true), (Kept().Length, Old(1), Old(2)));
        }

        [UnityTest]
        public IEnumerator WithNoCameraInThatHandThereIsNoPhoto()
        {
            yield return HoldsACamera();
            Used("l");
            yield return Waits(0.6f);
            Assert.IsNull(_play.GetComponent<Photos>().Shown);
            Assert.IsEmpty(Kept());
            StringAssert.DoesNotContain("Photo", Printed());
        }

        [UnityTest]
        public IEnumerator APhotoThatCannotBeKeptIsSaidToBeSoAndNotWhere()
        {
            yield return HoldsACamera();
            // a folder is in the way of all five
            for (int i = 0; i < Photos.Kept; i++) Directory.CreateDirectory(Path.Combine(ImagineApp.Data, "ImagineVR-photo-" + i + ".png", "x"));
            try
            {
                Used();
                yield return Reads("The photo could not be saved.");
                StringAssert.DoesNotContain("ImagineVR-photo", Printed());
            }
            finally { for (int i = 0; i < Photos.Kept; i++) Directory.Delete(Path.Combine(ImagineApp.Data, "ImagineVR-photo-" + i + ".png"), true); }
        }
    }
}
