using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// A friend at the Mac who sends the wearer something to see (#288): the page with its mouse and keys, the Mac's own world, and a service that a test plays.
    /// The pictures are left in $CHECK_OUT/play-along, to be looked at.
    /// </summary>
    public sealed partial class TrayTests : OnHost
    {
        static readonly string[] Yard =
        {
            "{'op':'sky','preset':'clear_noon','t':0.1}",
            "{'op':'terrain','type':'flat','material':'grass','t':0.1}",
            "{'op':'spawn','id':'snowman','asset':'snowman','at':[-2.4,0,5]}",
            "{'op':'spawn','id':'dog','asset':'dog','at':[2.6,0,5.5]}",
            "{'op':'spawn','id':'tree','asset':'oak_tree','at':[-6,0,9]}",
            "{'op':'spawn','id':'barrel','asset':'barrel','at':[3.8,0,7.5],'physics':true}",
            "{'op':'spawn','id':'lever','asset':'lever','at':[1.2,0,8.5]}",
            "{'op':'spawn','id':'lamp','asset':'street_lamp','at':[5.5,0,10]}",
        };

        HostedWorldTests.Service _service;
        HostWorld _world;
        Wearer _wearer;
        double _skipped;            // that much later it is than it would be, in ms
        long _leased, _pose, _version;
        int _heard;
        /// <summary>What the service makes of what is asked for. Null: it says nothing.</summary>
        Func<Dictionary<string, object>, Dictionary<string, object>> _answers;

        [TearDown]
        public void Ends()
        {
            Close();
            if (_world != null) Object.DestroyImmediate(_world.gameObject);
            _service?.Dispose();
            (_world, _service) = (null, null);
            Library.ForgetMade();
            Time.timeScale = 1f;
        }

        const double E = 2.0;

        /// <summary>One frame, with all that the service and the headset say meanwhile.</summary>
        void Frame()
        {
            _time += Time.unscaledDeltaTime;
            if (_service.Links == 0) return;
            Dictionary<string, object> renew = _service.Said("renew").LastOrDefault();
            if (renew != null && (long)renew.Number("n") > _leased)
            {
                _leased = (long)renew.Number("n");
                _service.Says("k", "lease", "e", renew.Number("e"), "n", _leased, "for_ms", 1000.0, "g", (double)_world.Authority.Generation, "rev", 0.0);
            }
            if (_world.RoomState != "active") return;
            var pose = new byte[Wire.PoseSize];
            if (Wire.Pose(pose, _wearer, (long)E, _world.Authority.Generation, ++_pose, (long)(Time.realtimeSinceStartupAsDouble * 1000.0))) _service.Poses(pose);
            List<Dictionary<string, object>> asked = _service.Said("effect");
            for (; _heard < asked.Count; _heard++)
            {
                Dictionary<string, object> said = _answers(asked[_heard]);
                if (said != null) _service.Says(said.SelectMany(each => new[] { each.Key, each.Value }).ToArray());
            }
            Rovers();
        }

        IEnumerator Until_(Func<bool> so, string what, float seconds = 10f)
        {
            for (float until = Time.realtimeSinceStartup + seconds; !so();)
            {
                Assert.Less(Time.realtimeSinceStartup, until, what + "\n" + (_host != null ? Read() : ""));
                Frame();
                yield return null;
            }
        }

        IEnumerator Passes(float seconds) { for (float until = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < until;) { Frame(); yield return null; } }

        static Dictionary<string, object> Taken(Dictionary<string, object> asked)
        {
            var said = new Dictionary<string, object> { ["k"] = "effect", ["e"] = E, ["start"] = 1000.0 };
            foreach (string each in new[] { "id", "g", "kind", "points", "i", "seed", "ms" }) if (asked.ContainsKey(each)) said[each] = asked[each];
            return said;
        }

        void Allows(bool watch, bool help, bool mischief, bool rover = false) =>
            _service.Says("k", "watch_state", "e", E, "watch", watch, "help", help, "mischief", mischief, "rover", rover, "version", (double)++_version, "g", (double)_world.Authority.Generation);

        void Room(string state) => _service.Says("k", "room", "e", E, "state", state, "participant", "aaaa1111bbbb2222", "g", (double)_world.Authority.Generation, "rev", 0.0);

        /// <summary>Later by so much, for the wait. The lease is renewed before the world goes on.</summary>
        IEnumerator Later(double seconds)
        {
            _skipped += seconds * 1000.0;
            yield return Until_(() => Time.timeScale > 0f, "the world goes on");
        }

        IEnumerator Opens(IEnumerable<string> lines, bool help = true, bool mischief = true)
        {
            _answers = Taken;
            _skipped = _leased = _pose = _version = _heard = _roversAsked = _roversEnded = 0;
            _a = 0;
            _service = new HostedWorldTests.Service();
            _world = HostWorld.Of(null, authority => new HostedWorld(_service.Port, _service.Port, "token", authority, () => HostedClock.Now * 1000.0 + _skipped,
                () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + _skipped, "none"));
            yield return Until_(() => _service.Said("hello").Count == 1, "it says who it is");
            _service.Says("k", "hello", "instance", "abcd", "g", 1.0, "rev", 0.0);
            _wearer = Hosted.Wearing();
            _wearer.Turn = Quaternion.Euler(8f, 0f, 0f);
            _wearer.Left = _wearer.Right;
            _wearer.Left.At.x *= -1f;
            Room("active");
            yield return Until_(() => _world.RoomState == "active" && _world.Authority.Wearer.Here, "they are in it");
            int line = 0;
            foreach (string each in lines)
            {
                yield return Until_(() => _world.Authority.Stands, "the ground is there");
                Assert.IsTrue(Statement.TryParse(each.Replace('\'', '"'), out Statement s), each);
                _world.Authority.Play(s, OwnWorld.Wish, ++line);
            }
            yield return Until_(() => _world.Authority.Stands && !_world.World.Terrain.Settling, "all of it is there");
            // (new ground has put them somewhere: they say that they are there)
            _wearer.Jump++;
            yield return Until_(() => !_world.Authority.Wearer.Put && _world.Authority.Wearer.Is.Jump == _wearer.Jump, "they stand there");

            Settled("{\"skip_opening\":true}");
            HostApp.Made = () => new HostService { Without = "Nothing can be built here." };
            yield return Open();
            _host.Camera.targetTexture = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Screens.World = () => _world;
            Screens.Go(HostPage.Watch);
            yield return Passes(0.2f);
            StringAssert.Contains("Nobody can watch yet", Read(), "and it says how that is allowed");
            Allows(true, help, mischief);
            yield return Until_(() => _world.Watch.Watch, "they let somebody watch");
            yield return Passes(1.6f);
            Assert.IsNotNull(View, "the picture comes up by itself");
            Assert.IsFalse(_world.Authority.Wearer.Put, "they stand where they stood: nothing has put them anywhere since");
        }

        // ------------------------------------------------------------------ the mouse and the page

        RectTransform View => (RectTransform)_host.GetComponentsInChildren<UnityEngine.UI.RawImage>().Single(each => each.name == "Spectator viewport").transform;
        Camera Eye => _world.Spectator.Camera;
        Offers Offers => _world.Offers;
        int Asked => _service.Said("effect").Count;
        Transform Preview => _world.World.transform.Find("Would be sent");
        bool Previews => Preview != null && Preview.Cast<Transform>().Any(each => each.gameObject.activeSelf);
        string Tip => _host.GetComponentsInChildren<TextMeshProUGUI>().SingleOrDefault(each => each.name == "Tip words")?.text;
        HostButton Card(string kind) => Button(kind == Rover.Kind ? "Rover" : Offers.Name(kind));
        string Side(string kind) => Card(kind).GetComponentsInChildren<TextMeshProUGUI>().Single(each => each.name == "Side").text;

        /// <summary>Where a place in the world is on the Mac's screen, by the picture of it.</summary>
        Vector2 OnScreen(Vector3 at)
        {
            Vector3 seen = Eye.WorldToViewportPoint(at);
            Assert.IsTrue(seen.z > 0f && seen.x > 0f && seen.x < 1f && seen.y > 0f && seen.y < 1f, at + " is not in the picture: " + seen + " in " + _world.Spectator.Mode);
            Rect rect = On(_host.Camera, View);
            return rect.min + Vector2.Scale(new Vector2(seen.x, seen.y), rect.size);
        }

        void PointAt(Vector2 screen, bool down = false) => InputSystem.QueueStateEvent(_mouse, new MouseState { position = screen }.WithButton(MouseButton.Left, down));

        IEnumerator Over(Vector3 at)
        {
            PointAt(OnScreen(at));
            yield return Passes(0.5f);
        }

        IEnumerator Click(Vector3 at)
        {
            Vector2 there = OnScreen(at);
            PointAt(there);
            yield return Passes(0.1f);
            PointAt(there, true);
            yield return Passes(0.05f);
            PointAt(there);
            yield return Passes(0.05f);
        }

        IEnumerator Click(HostButton on)
        {
            yield return Mouse(on, true);
            yield return Mouse(on, false);
            yield return Passes(0.05f);
        }

        void Photo(string name)
        {
            RenderTexture window = _host.Camera.targetTexture, was = RenderTexture.active;
            RenderTexture.active = window;
            var into = new Texture2D(window.width, window.height, TextureFormat.RGB24, false);
            into.ReadPixels(new Rect(0, 0, window.width, window.height), 0, 0);
            into.Apply();
            RenderTexture.active = was;
            if (Environment.GetEnvironmentVariable("CHECK_OUT") is string kept)
            {
                Directory.CreateDirectory(Path.Combine(kept, "play-along"));
                File.WriteAllBytes(Path.Combine(kept, "play-along", "page-" + name + ".png"), into.EncodeToPNG());
            }
            Object.DestroyImmediate(into);
        }

        Vector3 Top(string id, float up = 0.6f)
        {
            Prop prop = _world.World.Props.All.SingleOrDefault(each => each != null && each.GroupId == id);
            if (prop != null) return prop.transform.position + Vector3.up * up * prop.Def.Bounds.size.y;
            Creature creature = Creature.All.SingleOrDefault(each => each.GroupId == id && HostedState.Of(_world.World, each));
            if (creature != null) return creature.transform.position + Vector3.up * 0.4f;
            Placement one = _world.World.Objects.Get(id).Items[0];
            return one.Position + Vector3.up * up * one.Mesh.bounds.size.y * one.Scale.y;
        }

        int Number(string id)
        {
            Prop prop = _world.World.Props.All.SingleOrDefault(each => each != null && each.GroupId == id);
            return prop != null ? prop.Number : _world.World.Objects.Get(id).Items[0].Number;
        }

        // ------------------------------------------------------------------ and what is to be so

        [UnityTest, Timeout(300000)]
        public IEnumerator InEveryViewItIsSeenBeforeItIsSentAndOneClickSendsItOnce()
        {
            yield return Opens(Yard);
            Whole("live view: ");
            Photo("nothing-yet");
            foreach (SpectatorCamera.ViewMode mode in new[] { SpectatorCamera.ViewMode.Eyes, SpectatorCamera.ViewMode.Follow, SpectatorCamera.ViewMode.Free, SpectatorCamera.ViewMode.Tabletop })
            {
                _world.Spectator.SetMode(mode);
                yield return Passes(1.2f);
                string view = mode.ToString().ToLowerInvariant();
                foreach ((string kind, Vector3 at) in new[] { (Effect.Hat, Top("snowman")), (Effect.Ducks, new Vector3(1.3f, 0f, 3.6f)), (Effect.Fireflies, new Vector3(2.4f, 0f, 10f)) })
                {
                    int before = Asked;
                    yield return Click(Card(kind));
                    Assert.IsFalse(Previews, "it is over the card, and not over the picture");
                    yield return Over(at);
                    Assert.AreEqual("Click to send.", Tip, view + " " + kind);
                    Assert.IsTrue(Previews, view + " " + kind + ": nothing is seen of it");
                    Assert.AreEqual((before, 0), (Asked, Offers.Count), "nobody has clicked");
                    Photo(kind + "-" + view + "-1-before");

                    // let it be
                    yield return Press(Key.Escape);
                    yield return Passes(0.2f);
                    Assert.AreEqual((HostPage.Watch, false, false, before), (Screens.Page, Previews, Tip != null, Asked), "let it be: nobody hears of it");

                    // and now it is sent, by somebody who can't wait
                    yield return Click(Card(kind));
                    for (int i = 0; i < 5; i++) yield return Click(at);
                    Assert.AreEqual(before + 1, Asked, view + " " + kind + ": one click, and four that come to nothing");
                    Dictionary<string, object> said = _service.Said("effect").Last();
                    Hosted.Has(said, "e", E, "g", 1.0, "v", 1.0, "kind", kind);
                    if (kind == Effect.Hat) Assert.AreEqual((double)Number("snowman"), said.Get("i"));
                    yield return Until_(() => Offers.Count == 1 && _world.Along.Count == 1, "it is on show");
                    Assert.IsFalse(Previews);
                    yield return Passes(kind == Effect.Fireflies ? 4f : 2.5f);
                    StringAssert.StartsWith("on · ", Side(kind));
                    Photo(kind + "-" + view + "-2-on-show");
                    _service.Says("k", "effect_over", "e", E, "id", said.Text("id"), "why", "dismissed");
                    yield return Until_(() => _world.Along.Count == 0, "they sent it away");
                    yield return Passes(0.1f);
                    StringAssert.Contains("They sent it away.", Read());
                    yield return Later(Offers.BetweenMs / 1000.0);
                }
            }
            CollectionAssert.IsEmpty(_service.Calls("/v1/"), "nobody was asked anything for it");
        }

        /// <summary>What they are after stands under the picture, with the way to it in the picture: from there somebody can call out where to go (#262).</summary>
        [UnityTest, Timeout(300000)]
        public IEnumerator WhoWatchesSeesWhereTheirGoalIs()
        {
            TextMeshProUGUI Words(string name) => _host.GetComponentsInChildren<TextMeshProUGUI>().SingleOrDefault(each => each.name == name);
            yield return Opens(Yard);
            Assert.IsNull(Words("Their goal"), "they are after nothing");
            _world.Authority.Play(Statement.Wrap(MiniJson.ParseObject("{\"op\":\"hud\",\"objective\":\"Pull the lever\",\"at\":\"lever\"}")).WithOp("hud"), OwnWorld.Wish, 100);
            yield return Until_(() => Words("Their goal") != null && Words("Goal words") != null, "it is there");
            Assert.IsTrue(_world.World.Play.Goal.Find(out Bounds lever));
            Vector3 eyes = _world.World.Player.Eyes;
            int off = Mathf.RoundToInt(Vector3.Distance(lever.ClosestPoint(eyes), eyes));
            foreach (SpectatorCamera.ViewMode mode in new[] { SpectatorCamera.ViewMode.Eyes, SpectatorCamera.ViewMode.Follow, SpectatorCamera.ViewMode.Free, SpectatorCamera.ViewMode.Tabletop })
            {
                _world.Spectator.SetMode(mode);
                yield return Passes(1.2f);
                Assert.AreEqual("Their goal, " + off + " m: Pull the lever", Words("Their goal").text, "from them, and not from the camera");
                Assert.AreEqual(off + " m", Words("Goal words").text);
                Rect mark = On(_host.Camera, (RectTransform)Words("Goal words").transform.parent);
                Vector2 thing = OnScreen(lever.center);
                Assert.AreEqual(thing.x, mark.center.x, 6f, mode + ": it is over the lever");
                Assert.Greater(mark.yMin, OnScreen(new Vector3(lever.center.x, lever.max.y, lever.center.z)).y - 2f, mode + ": and covers nothing of it");
                Assert.IsNull(Words("Way to the goal"));
                Whole("goal, " + mode + ": ");
                Photo("goal-" + mode.ToString().ToLowerInvariant());
            }

            _world.Spectator.SetMode(SpectatorCamera.ViewMode.Eyes);
            foreach ((float yaw, float points) in new[] { (-100f, 0f), (100f, 180f) })
            {
                _wearer.Turn = Quaternion.Euler(8f, yaw, 0f);
                yield return Passes(1.5f);
                Assert.IsNull(Words("Goal words"));
                TextMeshProUGUI arrow = Words("Way to the goal");
                Assert.AreEqual(0f, Mathf.DeltaAngle(points, arrow.rectTransform.localEulerAngles.z), 15f, "the way they have to turn");
                Rect picture = On(_host.Camera, View);
                Vector2 at = On(_host.Camera, arrow.rectTransform).center;
                Assert.IsTrue(picture.Contains(at));
                Assert.Less(points == 0f ? picture.xMax - at.x : at.x - picture.xMin, 40f, "at that edge of the picture");
                Photo("goal-aside-" + yaw);
            }
            // many words stay on one line, and the metres are still there
            _world.Authority.Play(Statement.Wrap(MiniJson.ParseObject("{\"op\":\"hud\",\"objective\":\"Find the lever behind the old oak tree, pull it twice before the lamp goes out, and be back at the snowman in time for tea\",\"at\":\"lever\"}")).WithOp("hud"), OwnWorld.Wish, 101);
            _wearer.Turn = Quaternion.Euler(8f, 0f, 0f);
            yield return Passes(1.5f);
            TextMeshProUGUI line = Words("Their goal");
            StringAssert.StartsWith("Their goal, " + off + " m: Find the lever", line.text);
            Assert.IsTrue(line.isTextTruncated && line.textInfo.lineCount == 1, "one line, that ends in dots");
            Whole("a long goal: ");
            Photo("goal-long");
            yield return Press(Key.C);
            yield return Passes(0.2f);
            Assert.IsNull(Words("Their goal"), "a clean view is clean");
            Assert.IsNull(Words("Way to the goal"));
            yield return Press(Key.C);
            yield return Passes(0.2f);
            Assert.IsNotNull(Words("Their goal"));
            Allows(false, false, false);
            yield return Until_(() => Words("Their goal") == null && Words("Way to the goal") == null, "nobody may watch: nothing is told of it");
        }

        /// <summary>Asks for one, and it is on show.</summary>
        IEnumerator Sends(string kind, Vector3 at)
        {
            yield return Click(Card(kind));
            yield return Over(at);
            Assert.AreEqual("Click to send.", Tip, kind);
            yield return Click(at);
            yield return Until_(() => Offers.Last?.State == Offers.Stands.On && Offers.Last.Is.Kind == kind, kind + " is on show");
        }

        /// <summary>The service hears once that the Mac itself has ended one, and why.</summary>
        IEnumerator Ended(string id, string why)
        {
            List<Dictionary<string, object>> Told() => _service.Said("effect_end").Where(each => each.Text("id") == id).ToList();
            yield return Until_(() => Told().Count > 0, "the service is told of it");
            yield return Passes(0.4f);
            Hosted.Has(Told().Single(), "e", E, "why", why);
        }

        IEnumerator Holds(float seconds, params Key[] keys)
        {
            InputSystem.QueueStateEvent(_keys, new KeyboardState(keys));
            yield return Passes(seconds);
            InputSystem.QueueStateEvent(_keys, new KeyboardState());
            yield return Passes(0.1f);
        }

        /// <summary>It is always drawn as at the same moment, and made anew wherever the pointer goes: a duck that peeps just then would do so with every step.</summary>
        [UnityTest]
        public IEnumerator WhatIsOnlyLookedAtIsSilentAndWhatIsSentIsNot()
        {
            yield return Opens(Yard);
            using var tray = new Tray(_world);
            Ray To(float x) => Eye.ViewportPointToRay(Eye.WorldToViewportPoint(new Vector3(x, 0f, 3.6f)));
            float now = 0f;
            bool speaks = false;
            for (int i = 0; i < 300 && !speaks; i++)
            {
                tray.Take(Effect.Ducks);        // (each time by another seed)
                tray.Point(To(1.3f), now += 100f);
                Assert.IsNotNull(tray.Preview, tray.Choice?.No);
                speaks = tray.Preview.Cues.Any(cue => cue.At > 6.85f && cue.At < 6.99f);
            }
            Assert.IsTrue(speaks, "none of them says anything at the moment that is shown");
            var made = new HashSet<Sight>();
            int said = 0;
            for (int i = 0; i < 10; i++)
            {
                tray.Point(To(1.3f - 0.1f * i), now += 100f);
                Assert.IsNotNull(tray.Preview, tray.Choice?.No);
                made.Add(tray.Preview);
                said += tray.Preview.Said;
            }
            Assert.Greater(made.Count, 5, "it was not made anew");
            Assert.AreEqual(0, said, "the preview is heard");
            Offers.Offer sent = tray.Send(To(1.3f));
            Assert.IsNotNull(sent, tray.Choice?.No);
            yield return Until_(() => _world.Along.LooksOf(sent.Is.Id)?.Said > 0, "nothing is heard of what was sent");
        }

        [UnityTest, Timeout(120000)]
        public IEnumerator TheKeysAloneDoAllOfIt()
        {
            yield return Opens(Yard);
            yield return Press(Key.Digit1);
            yield return Passes(0.4f);
            Assert.AreEqual("Enter to send.", Tip, "it is aimed at the middle of the picture");
            Assert.IsTrue(Previews);
            StringAssert.Contains("Arrows aim, Enter sends it.", Read());
            Vector3 middle = _world.Places.Under(Effect.Ducks, Eye.ViewportPointToRay(new Vector3(0.5f, 0.45f)), 1).At;
            yield return Holds(0.35f, Key.DownArrow, Key.LeftArrow);
            Photo("keys");
            Assert.AreEqual(0, Asked);
            yield return Press(Key.Enter);
            yield return Until_(() => Offers.Count == 1, "Enter sends it");
            Assert.AreEqual(1, Asked);
            Vector3 there = Offers.Last.Is.Points.Last();
            Assert.Less(there.z, middle.z - 1f, "the arrow down brings it nearer");
            Assert.Less(there.x, middle.x - 0.2f, "and the one to the left takes it there");
            Assert.AreEqual(HostPage.Watch, Screens.Page);

            // another is chosen while they are given a moment, and the reason is told in place of sending it
            yield return Press(Key.Digit2);
            yield return Passes(0.3f);
            StringAssert.StartsWith("Wait ", Tip);
            yield return Press(Key.Enter);
            Assert.AreEqual(1, Asked);
            // the sky wears no hat
            yield return Press(Key.Digit3);
            yield return Holds(1.3f, Key.UpArrow);
            Assert.AreEqual("Point at something that can wear it.", Tip);
            Assert.IsFalse(Previews);
            yield return Press(Key.Enter);
            Assert.AreEqual(1, Asked);
            yield return Press(Key.Escape);
            yield return Passes(0.1f);
            Assert.AreEqual((HostPage.Watch, (string)null), (Screens.Page, Tip), "the first Esc lets it be");
            yield return Later(Offers.BetweenMs / 1000.0);
            Assert.AreEqual(1, Asked, "and it is not sent later on either");
            yield return Press(Key.Escape);
            yield return Passes(0.1f);
            Assert.AreNotEqual(HostPage.Watch, Screens.Page, "the second goes back");
        }

        [UnityTest, Timeout(240000)]
        public IEnumerator WhyItWasNotSentAndWhatBecameOfItAreToldOnThePage()
        {
            yield return Opens(Yard, false, false);
            Photo("neither-allowed");
            CollectionAssert.AreEqual(new[] { "Help is off", "Mischief is off", "Mischief is off" }, new[] { Side(Effect.Fireflies), Side(Effect.Ducks), Side(Effect.Hat) });
            StringAssert.Contains("They can allow it in the headset", Read());
            Vector3 clear = new Vector3(1.3f, 0f, 3.6f);
            yield return Click(Card(Effect.Ducks));
            yield return Over(clear);
            Assert.AreEqual(((string)null, false, 0), (Tip, Previews, Asked), "there is nothing to choose");
            Allows(true, true, false);
            yield return Passes(0.3f);
            CollectionAssert.AreEqual(new[] { "Help", "Mischief is off" }, new[] { Side(Effect.Fireflies), Side(Effect.Ducks) });
            Photo("help-alone");
            Allows(true, true, true);
            yield return Passes(0.3f);

            // whatever the service says no with
            foreach ((string code, string told) in new[]
            {
                ("stale_grant", "They have just changed what they allow. Try again."), ("wrong_scope", "The world has just changed. Try again."), ("too_many", "Two are on show. Wait for one to end."),
                ("bad_effect", "That place won't do."), ("a_new_one", "That place won't do.")
            })
            {
                _answers = asked => Hosted.Said("k", "effect_no", "e", E, "id", asked.Text("id"), "code", code, "wait_ms", 0.0);
                yield return Click(Card(Effect.Ducks));
                yield return Over(clear);
                yield return Click(clear);
                yield return Until_(() => Offers.Last?.State == Offers.Stands.Refused, code);
                yield return Passes(0.1f);
                StringAssert.Contains("Not sent. " + told, Regex.Replace(Read(), "\\s+", " "), code);
                Assert.AreEqual((0, 0), (Offers.Count, _world.Along.Count));
            }
            Photo("refused");
            _answers = asked => Hosted.Said("k", "effect_no", "e", E, "id", asked.Text("id"), "code", "cooldown", "wait_ms", 3000.0);
            yield return Click(Card(Effect.Ducks));
            yield return Over(clear);
            yield return Click(clear);
            yield return Until_(() => Offers.Last.Why == "cooldown", "it has to wait");
            yield return Passes(0.1f);
            StringAssert.StartsWith("wait ", Side(Effect.Fireflies));
            yield return Later(3.0);

            // a service that says nothing
            _answers = _ => null;
            yield return Click(Card(Effect.Ducks));
            yield return Over(clear);
            yield return Click(clear);
            yield return Passes(0.1f);
            StringAssert.Contains("Duck parade: on its way.", Read());
            yield return Later(3.1);
            yield return Until_(() => Offers.Last.Why == "no_answer", "nobody waits for ever");
            yield return Passes(0.1f);
            StringAssert.Contains("Nothing answered", Regex.Replace(Read(), "\\s+", " "));

            // two at once, and what each is over for
            _answers = Taken;
            yield return Sends(Effect.Ducks, clear);
            yield return Later(Offers.BetweenMs / 1000.0);
            yield return Sends(Effect.Hat, Top("barrel"));
            string hat = Offers.Last.Is.Id;
            Assert.AreEqual((2, 2), (Offers.Count, _world.Along.Count));
            yield return Later(Offers.BetweenMs / 1000.0);
            yield return Passes(0.2f);
            Assert.AreEqual("two are on", Side(Effect.Fireflies));
            Photo("two-are-on");
            int before = Asked;
            yield return Press(Key.Digit1);
            yield return Over(new Vector3(-1f, 0f, 9f));
            Assert.AreEqual("Two are on show. Wait for one to end.", Tip);
            yield return Click(new Vector3(-1f, 0f, 9f));
            Assert.AreEqual(before, Asked);
            yield return Press(Key.Escape);

            // they take the barrel
            Prop barrel = _world.World.Props.All.Single(each => each.GroupId == "barrel");
            Proxy wearer = _world.Authority.Wearer;
            barrel.transform.position = wearer.RightHand.position;
            Physics.SyncTransforms();
            _wearer.Right.Grip = 1f;
            yield return Until_(() => wearer.Is.Right.Grip > 0.9f, "their hand is closed");
            Vector3 palm = wearer.RightHand.position;
            Assert.AreEqual("done", _world.Authority.Acted(Hosted.Said("k", "act", "g", 1, "a", 1, "do", "grab", "hand", "r", "in", 0, "jump", (int)_wearer.Jump, "i", barrel.Number, "how", "touch",
                "at", HostedState.Numbers(palm.x, palm.y, palm.z, 0, 0, 0, 1))).Text("code"));
            yield return Until_(() => _world.Along.Find(hat) == null, "the hat is off");
            yield return Ended(hat, "held");
            yield return Passes(0.1f);
            StringAssert.Contains("They picked it up, so the hat is off.", Regex.Replace(Read(), "\\s+", " "));
            // it is put down, out of the way
            Assert.AreEqual("done", _world.Authority.Acted(Hosted.Said("k", "act", "g", 1, "a", 2, "do", "release", "hand", "r", "i", barrel.Number, "lost", true)).Text("code"));
            barrel.transform.position = new Vector3(-9f, 0.6f, 4f);
            _wearer.Right.Grip = 0f;
            // something is put where the ducks walk
            yield return Later(Effect.Longest / 1000.0);
            yield return Until_(() => Offers.Count == 0, "the first ones are through");
            yield return Sends(Effect.Ducks, clear);
            string ducks = Offers.Last.Is.Id;
            Vector3 half = (_world.Along.Find(ducks).Points[0] + _world.Along.Find(ducks).Points[1]) * 0.5f;
            Assert.IsTrue(Statement.TryParse("{\"op\":\"spawn\",\"id\":\"rock\",\"asset\":\"boulder\",\"at\":[" + half.x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ",0,"
                + half.z.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "]}", out Statement rock));
            _world.Authority.Play(rock, OwnWorld.Wish, 100);
            yield return Until_(() => Offers.Count == 0, "the ducks are off");
            yield return Ended(ducks, "blocked");

            // what wears one is taken away
            yield return Later(Offers.BetweenMs / 1000.0);
            yield return Sends(Effect.Hat, Top("snowman"));
            hat = Offers.Last.Is.Id;
            Assert.IsTrue(Statement.TryParse("{\"op\":\"remove\",\"id\":\"snowman\",\"t\":0.1}", out Statement gone));
            _world.Authority.Play(gone, OwnWorld.Wish, 101);
            yield return Until_(() => Offers.Count == 0, "the hat went with it");
            yield return Ended(hat, "gone");

            // they take the leave back while it is on show, or the game stands still
            yield return Later(Offers.BetweenMs / 1000.0);
            yield return Sends(Effect.Hat, Top("dog"));
            _service.Says("k", "effect_over", "e", E, "id", Offers.Last.Is.Id, "why", "revoked");
            Allows(true, true, false);
            yield return Until_(() => _world.Along.Count == 0, "it is over at once");
            yield return Passes(0.1f);
            StringAssert.Contains("They took Mischief back.", Read());
            Assert.AreEqual("Mischief is off", Side(Effect.Hat));
            Photo("taken-back");
            Allows(true, true, true);
            yield return Later(Offers.BetweenMs / 1000.0);
            yield return Sends(Effect.Hat, Top("dog"));
            Room("paused");
            yield return Until_(() => _world.Along.Count == 0 && Offers.Count == 0, "nothing goes on while they are away");
            Room("active");
            yield return Until_(() => _world.RoomState == "active", "they are back");
            Assert.AreEqual("watch_off", Offers.No(Effect.Hat), "the leave ended with it");
            Allows(true, true, true);
            yield return Until_(() => Offers.No(Effect.Hat) is null or "cooldown", "they allow it again");
            yield return Passes(0.3f);
            Assert.AreEqual((0, 0), (Offers.Count, _world.Along.Count), "it does not come back with them");
            CollectionAssert.IsEmpty(_service.Calls("/v1/"), "nobody was asked anything for any of it");
        }
    }
}
