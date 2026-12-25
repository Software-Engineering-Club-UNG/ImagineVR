using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    public sealed class HostingTests : OnHost
    {
        [UnityTest]
        public IEnumerator TheLobbyShowsTheInvitationAndForgetsAHeadsetOnConfirmation()
        {
            using (var played = new PlayedService())
            {
                HostApp.Made = played.Service;
                var room = played.Status.Under("room");
                var invitation = new Dictionary<string, object>
                {
                    ["code"] = "061729", ["left_ms"] = 174000, ["asking"] = new List<object> { "Q3S7" },
                    ["qr"] = File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "HostedQr.txt"))
                };
                played.Answers["GET /control/room"] = _ => (200, MiniJson.Serialize(room));
                played.Answers["POST /control/room/open"] = _ =>
                {
                    room["state"] = "waiting";
                    room["advertised"] = "on";
                    room["alias"] = "ImagineVR Test";
                    return (200, MiniJson.Serialize(room));
                };
                played.Answers["POST /control/pairing/open"] = _ => (200, MiniJson.Serialize(invitation));
                played.Answers["GET /control/pairing"] = _ => (200, MiniJson.Serialize(invitation));
                played.Answers["POST /control/pairing/close"] = _ => (200, MiniJson.Serialize(room));
                played.Answers["GET /control/devices"] = _ => (200, "[{\"device\":\"test-device\",\"label\":\"Q3S7\",\"here\":false}]");
                played.Answers["POST /control/devices/forget"] = request =>
                {
                    Assert.AreEqual("test-device", MiniJson.ParseObject(request.Body).Text("device"));
                    return (200, "[]");
                };

                yield return OpenAtHome();
                yield return UntilRead("Headset.*Not connected");
                yield return Press(Key.Enter);
                yield return UntilRead("Ready to host");
                Assert.IsFalse(played.Http.All.Any(request => request.Path == "/control/room/open"));
                yield return Press(Key.Enter);
                yield return UntilRead("ImagineVR Test.*Visible in Nearby computers");
                Screens.Select(Screens.Order.Single(button => button.Label.text == "Pair a headset"));
                yield return Press(Key.Enter);
                yield return UntilRead("061729.*Pairing request from Q3S7");
                Whole("with a code: ");
                RawImage qr = _host.GetComponentsInChildren<RawImage>().Single();
                Assert.AreEqual(45, qr.texture.width, "37 modules plus a four-module quiet zone on each side");
                Screens.Select(Screens.Order.Single(button => button.Label.text == "Enlarge QR"));
                float small = qr.rectTransform.sizeDelta.x;
                yield return Press(Key.Enter);
                Assert.Greater(qr.rectTransform.sizeDelta.x, small);

                Screens.Select(Screens.Order.Single(button => button.Label.text == "Remembered headsets"));
                yield return Press(Key.Enter);
                yield return UntilRead("Forget Q3S7");
                StringAssert.DoesNotContain("061729", Read());
                Assert.IsNull(qr.texture, "the invitation is no longer displayed");
                Screens.Select(Screens.Order.Single(button => button.Label.text == "Forget Q3S7"));
                yield return Press(Key.Enter);
                StringAssert.Contains("Confirm forget Q3S7", Read());
                Assert.IsFalse(played.Http.All.Any(request => request.Path == "/control/devices/forget"));
                yield return Press(Key.Enter);
                yield return UntilRead("No headsets are remembered");
                Assert.AreEqual(1, played.Http.All.Count(request => request.Path == "/control/devices/forget"));
            }
        }

        [UnityTest]
        public IEnumerator ThereIsAWorldAsLongAsSomebodyMayComeAndAnotherForAnotherService()
        {
            using (var played = new PlayedService())
            {
                HostApp.Made = played.Service;
                yield return OpenAtHome();
                yield return Until(() => _host.Service.Runs, "it runs");
                yield return UntilRead("Not connected");
                Assert.IsNull(_host.World);
                Assert.AreEqual(1f, Time.timeScale);

                played.Now(() => played.Status.Under("room")["state"] = "waiting");
                yield return Until(() => _host.World != null, "somebody may come");
                HostWorld first = _host.World;
                yield return Frames(2);
                Assert.AreEqual(0f, Time.timeScale, "it stands as long as nobody is there");

                played.Last.Ended = 1;
                yield return Until(() => _host.World != first, "that service is over");
                yield return Until(() => _host.World != null, "there is one for the next");
                Assert.IsTrue(first == null);

                played.Now(() => played.Status.Under("room")["state"] = "closed");
                yield return Until(() => _host.World == null, "nobody may come any more");
                Assert.AreEqual(1f, Time.timeScale);
                yield return null;
                Assert.AreEqual(0, Object.FindObjectsByType<World>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length);
            }
        }

        [UnityTest]
        public IEnumerator ClosingWithAWearerShowsAChoiceBeforeStoppingTheService()
        {
            using (var played = new PlayedService())
            {
                played.Status.Under("room")["state"] = "active";
                HostApp.Made = played.Service;
                yield return OpenAtHome();
                yield return UntilRead("Headset.*Playing");
                Assert.IsFalse(_host.MayClose());
                Assert.AreEqual(HostPage.CloseHosting, Screens.Page);
                Assert.IsFalse(played.Last.Told);
                yield return Press(Key.Escape);
                Assert.AreEqual(HostPage.Home, Screens.Page);
                Assert.IsFalse(played.Last.Told);
                Screens.Go(HostPage.Hosting);
                yield return UntilRead("End session.*Delete research.*Live view");
                Whole("while somebody plays: ");
                Screens.Go(HostPage.Home);
                Assert.IsFalse(_host.MayClose());
                bool ended = false;
                played.Answers["POST /control/room/end"] = _ =>
                {
                    ended = true;
                    played.Status.Under("room")["state"] = "closed";
                    return (200, MiniJson.Serialize(played.Status.Under("room")));
                };
                Screens.Select(Screens.Order.Single(button => button.Label.text == "End and quit"));
                yield return Press(Key.Enter);
                Assert.AreEqual(1, _quits);
                Assert.IsFalse(_host.MayClose(), "waits for room/end before stopping the service");
                yield return Until(() => ended && played.Last.Told, "room ended and service stopped");
                Assert.IsTrue(_host.MayClose());
            }
        }
    }
}
