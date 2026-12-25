using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>The whole line to a Mac, over real sockets and TLS, with a stand-in for the service at the other end (#278, #312).</summary>
    public sealed class MacLinkTests
    {
        /// <summary>A world that only writes down what it is told.</summary>
        sealed class Shown : IReplica
        {
            public readonly List<string> Told = new List<string>();
            public long Rev;
            public Action<bool> Then;
            public bool Slowly;
            public float MovedTo;

            public void Whole(HostedSnapshot snapshot, Action<bool> then)
            {
                Told.Add("whole " + snapshot.Rev);
                Rev = snapshot.Rev;
                if (Slowly) Then = then;
                else then(true);
            }
            public void Commit(HostedCommit commit)
            {
                Assert.AreEqual(Rev + 1, commit.Rev);
                Rev = commit.Rev;
            }
            public void Moves(HostedMotion motion) { MovedTo = motion.Things[0].At.x; }
            public void Came(HostedAct act) { Told.Add(act.Do + " " + act.Code + " " + act.Rev); }
            public void Gone() { Told.Add("gone"); }
        }

        string _folder;
        StandInMac _mac;
        MacLink _link;
        Shown _shown;
        HeadsetTrace _trace;
        double _shift;
        Wearer _wearer;
        List<CarrierKind> _opened;
        List<Reach> _reaches;
        Func<Reach, Exception> _breaks;
        SlowDisk _disk;
        Action<Reach> _after;           // something becomes known about a connection that stands already

        [SetUp]
        public void Begin()
        {
            _folder = Path.Combine(ImagineApp.Data, "link-tests");
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
            _shift = 0.0;
            _wearer = Hosted.Wearing();
            _breaks = null;
            _after = null;
            _disk = null;
            _mac = new StandInMac();
            Starts();
        }

        [TearDown]
        public void End()
        {
            _link.Dispose();
            _mac.Dispose();
            SpareCarrier.Taken.Clock = () => HostedClock.Awake;
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        /// <summary>The app, as when it is opened anew with what it had kept.</summary>
        void Starts(string build = "1.0.0-test")
        {
            _link?.Dispose();
            _shown = new Shown();
            _opened = new List<CarrierKind>();
            _reaches = new List<Reach>();
            var main = new System.Collections.Concurrent.ConcurrentQueue<Action>();
            _main = main;
            var keep = new HostedKeep(_folder, build);
            Func<double> clock = () => HostedClock.Now + _shift;
            _trace = new HeadsetTrace(Path.Combine(_folder, "logs"), build, clock);
            _link = new MacLink(HeadsetSelf.Here(keep.Label), keep, _shown, null, _trace, clock, (by, reach) =>
            {
                lock (_opened)
                {
                    _opened.Add(by);
                    _reaches.Add(reach);
                }
                reach.Address = "127.0.0.1";
                if (by == CarrierKind.WebSocket && _breaks?.Invoke(reach) is Exception fails) return Task.FromException<ICarrier>(WebSocketCarrier.Why(reach, fails));
                Task<ICarrier> opens = by == CarrierKind.WebSocket ? WebSocketCarrier.Open(reach) : SpareCarrier.Open(reach, main.Enqueue);
                _opens = opens;
                return _after == null ? opens : opens.ContinueWith(done => { _after(reach); return done.Result; });
            }, _disk);
        }

        System.Collections.Concurrent.ConcurrentQueue<Action> _main;
        volatile Task _opens;       // the last try

        void Frame()
        {
            while (_main.TryDequeue(out Action does)) does();
            _link.Tick(_wearer);
        }

        IEnumerator Until(Func<bool> done, string what, double seconds = 8.0)
        {
            double until = Time.realtimeSinceStartupAsDouble + seconds;
            while (true)
            {
                Frame();
                if (done()) yield break;
                Assert.Less(Time.realtimeSinceStartupAsDouble, until, what + ". It is " + _link.State + ", " + _link.Trouble?.Code);
                yield return null;
            }
        }

        IEnumerator Until(LinkState state) => Until(() => _link.State == state, "it is not " + state);

        IEnumerator ByCode()
        {
            _link.Choose(_mac.Found);
            yield return Until(LinkState.WantsCode);
            Assert.IsTrue(_link.Type(_mac.Code));
            yield return Until(LinkState.Lobby);
        }

        IEnumerator Plays()
        {
            yield return ByCode();
            _link.Enter();
            yield return Until(LinkState.Playing);
        }

        // ------------------------------------------------------------------ getting in

        [UnityTest]
        public IEnumerator WithTheSixDigitsItIsLetInAndSeesTheWorld()
        {
            _link.Choose(_mac.Found);
            yield return Until(LinkState.WantsCode);
            Assert.AreEqual("ImagineVR K7Q2", _link.Alias);
            foreach (string none in new[] { null, "", "12345", "1234567", "12a456", "١٢٣٤٥٦" }) Assert.IsFalse(_link.Type(none));
            Assert.IsTrue(_link.Type("042137"));
            yield return Until(LinkState.Lobby);
            Assert.AreEqual(20 * 2, _mac.Said("pass"));
            Assert.AreEqual(CarrierKind.WebSocket, _link.Carrier.By);
            for (int i = 0; i < 20; i++) { Frame(); yield return null; }
            Assert.AreEqual(0, _mac.Said("enter"), "it went in by itself");
            _link.Enter();
            yield return Until(LinkState.Playing);
            Assert.AreEqual(new[] { "whole 40" }, _shown.Told);
            Assert.IsTrue(_link.WorldGoes);
            _mac.Commits();
            HostedAct act = _link.Act("grab", Hosted.Said("i", 1007));
            yield return Until(() => act.Code != null, "no outcome");
            Assert.AreEqual(("done", 42L, 42L), (act.Code, act.Rev.Value, _shown.Rev));
            byte[] motion = Hosted.Hex(((Dictionary<string, object>)((List<object>)Hosted.Shared("hosted-wire").Get("motion"))[0]).Text("hex"));
            motion[4] = (byte)_mac.E;
            motion[8] = (byte)_mac.G;
            _mac.Moves(motion);
            yield return Until(() => _shown.MovedTo == 1.5f, "nothing moved");
            Assert.Greater(_mac.Poses, 0);
        }

        [UnityTest]
        public IEnumerator WithTheQrCodeTheWearerOnlySaysYes()
        {
            Assert.IsFalse(_link.Scan("https://192.168.1.20:53792/"));
            Assert.AreEqual("bad_qr", _link.Trouble.Code);
            for (int i = 0; i < 5; i++) Assert.IsTrue(_link.Scan(_mac.Qr));
            yield return Until(LinkState.WantsYes);
            Assert.IsTrue(_link.Scan(_mac.Qr));
            Assert.AreEqual(1, _mac.Hellos, "the next picture of the same code is no other attempt");
            Assert.AreEqual("ImagineVR K7Q2", _link.Alias);
            StringAssert.DoesNotContain(_mac.Proof, _mac.All, "the proof was sent before the wearer had said yes");
            _link.Confirm();
            yield return Until(LinkState.Lobby);
            StringAssert.Contains(_mac.Proof, _mac.All);
        }

        [UnityTest]
        public IEnumerator AnotherCertificateThanThatOfTheQrCodeGetsNotAByte()
        {
            using (var other = new StandInMac("b"))
            {
                // the other one stands where the code says that ours is
                string qr = _mac.Qr.Replace(":" + _mac.Port + ":", ":" + other.Port + ":");
                _link.Scan(qr);
                yield return Until(LinkState.Idle);
                Assert.AreEqual("wrong_host", _link.Trouble.Code);
                Assert.AreEqual((1, 0, ""), (other.Connections, other.Hellos, other.All));
                Assert.AreEqual(new[] { CarrierKind.WebSocket }, _opened, "it tried another way, though it was no fault of this one");
            }
        }

        [UnityTest]
        public IEnumerator ACodeIsNeverUsedTwice()
        {
            _mac.False = true;
            _link.Choose(_mac.Found);
            yield return Until(LinkState.WantsCode);
            _link.Type("042137");
            // it stops at the first round that doesn't fit, and at once tells the Mac to show another code
            yield return Until(() => _link.Trouble?.Code == "wrong_code" && _link.State == LinkState.WantsCode, "it was not told");
            Assert.AreEqual(2, _mac.Said("pass"), "it went on after a round that was wrong");
            StringAssert.Contains("\"spent\":true", _mac.All);
            yield return Until(() => _mac.Hellos == 3, "it did not come back for the next code");
            _mac.False = false;
            _mac.Code = "042137";
            int before = _mac.Said("pass");
            _link.Type("042137");
            yield return Until(() => _mac.Hellos == 4, "nothing was said");
            Assert.AreEqual(before, _mac.Said("pass"), "the same code was used for rounds again");
            Assert.AreEqual("wrong_code", _link.Trouble.Code);
            yield return Until(LinkState.WantsCode);
            _link.Type(_mac.Code);
            yield return Until(LinkState.Lobby);
        }

        [UnityTest]
        public IEnumerator ALineThatIsLostInTheRoundsUsesUpTheCode()
        {
            _mac.Cuts = "rounds";
            _link.Choose(_mac.Found);
            yield return Until(LinkState.WantsCode);
            _link.Type("042137");
            yield return Until(() => _link.Trouble?.Code == "wrong_code", "it was not told");
            StringAssert.Contains("\"spent\":true", _mac.All);
            Assert.AreEqual(1, _mac.All.Split('\n').Count(each => each.Contains("\"way\":\"code\"}")));
        }

        [UnityTest]
        public IEnumerator WhenTheMacIsBusyTheSameCodeIsGoodASecondLater()
        {
            int asked = 0;
            _mac.Refuses = way => ++asked == 1 ? new object[] { "code", "busy" } : null;
            _link.Choose(_mac.Found);
            yield return Until(LinkState.WantsCode);
            _link.Type("042137");
            yield return Until(LinkState.Waiting);
            Assert.AreEqual("busy", _link.Trouble.Code);
            Assert.That(_link.SecondsLeft, Is.InRange(0.0, 1.0));
            yield return Until(LinkState.Lobby);
            Assert.IsNull(_link.Trouble);
        }

        [UnityTest]
        public IEnumerator EachRefusalComesWithItsNextStep()
        {
            foreach (var (code, step) in new[] { ("not_pairing", NextStep.OpenPairing), ("occupied", NextStep.GoHome), ("expired", NextStep.ScanQr), ("too_late", NextStep.Again) })
            {
                _mac.Refuses = _ => new object[] { "code", code };
                _link.Choose(_mac.Found);
                yield return Until(LinkState.WantsCode);
                _link.Type("111111");
                yield return Until(LinkState.Idle);
                Assert.AreEqual(code, _link.Trouble.Code);
                CollectionAssert.Contains(_link.Trouble.Steps, step);
            }
            _mac.Refuses = _ => new object[] { "code", "wrong_catalog", "build", "2.0.0-later", "update", "headset" };
            _link.Choose(_mac.Found);
            yield return Until(LinkState.WantsCode);
            _link.Type("111111");
            yield return Until(LinkState.Idle);
            Assert.AreEqual(("wrong_catalog", "2.0.0-later", HostService.Build), (_link.Trouble.Code, _link.Trouble.MacBuild, _link.Trouble.HeadsetBuild));
            Assert.AreEqual(new[] { NextStep.UpdateHeadset }, _link.Trouble.Steps);
        }

        // ------------------------------------------------------------------ being remembered

        [UnityTest]
        public IEnumerator AMacThatIsRememberedIsJoinedWithoutACode()
        {
            yield return ByCode();
            Assert.AreEqual(0, _link.Known.Count, "by itself nothing is remembered");
            Assert.IsFalse(File.ReadAllText(Path.Combine(_folder, "macs.json")).Contains(_mac.Devices.Values.Single()));
            _link.Remember();
            yield return Until(() => _link.Remembered == true, "it is not remembered");
            _link.Leave();
            yield return Until(LinkState.Idle);
            Assert.IsNull(_link.Trouble);
            Starts();
            KnownMac known = _link.Known.Single();
            Assert.AreEqual(("ImagineVR K7Q2", Crypto.Hex(_mac.Host), _mac.Port), (known.Alias, Crypto.Hex(known.Host), known.Port));
            int rounds = _mac.Said("pass");
            _link.Join(known);
            yield return Until(LinkState.Lobby);
            Assert.AreEqual(rounds, _mac.Said("pass"));
            string kept = File.ReadAllText(Path.Combine(_folder, "macs.json"));
            foreach (string never in new[] { "042137", _mac.Proof }) StringAssert.DoesNotContain(never, kept);
            // the wearer forgets it, and it is gone on both sides
            _link.Forget(known);
            yield return Until(LinkState.Idle);
            Assert.AreEqual("forgotten", _link.Trouble.Code);
            Assert.AreEqual(0, _link.Known.Count);
            Assert.IsFalse(File.ReadAllText(Path.Combine(_folder, "macs.json")).Contains(known.Secret));
            _link.Join(known);
            yield return Until(LinkState.Idle);
            Assert.AreEqual("unknown_device", _link.Trouble.Code);
        }

        [UnityTest]
        public IEnumerator AMacThatDoesNotKnowThisHeadsetAnyMoreIsForgottenHereToo()
        {
            yield return ByCode();
            _link.Remember();
            yield return Until(() => _link.Remembered == true, "it is not remembered");
            _link.Leave();
            yield return Until(LinkState.Idle);
            KnownMac known = _link.Known.Single();
            _mac.Devices.Clear();
            _link.Join(known);
            yield return Until(LinkState.Idle);
            Assert.AreEqual("unknown_device", _link.Trouble.Code);
            yield return Until(() => _link.Known.Count == 0 && !File.ReadAllText(Path.Combine(_folder, "macs.json")).Contains(known.Secret), "it still knows a Mac that doesn't know it");
        }

        [UnityTest]
        public IEnumerator AMacWithAnotherCertificateIsToldOfAndGetsNoSecret()
        {
            yield return ByCode();
            _link.Remember();
            yield return Until(() => _link.Remembered == true, "it is not remembered");
            _link.Leave();
            yield return Until(LinkState.Idle);
            int port = _mac.Port;
            _mac.Dispose();
            _mac = new StandInMac("b", port);
            _link.Choose(_mac.Found);
            yield return Until(LinkState.Idle);
            Assert.AreEqual("another_mac", _link.Trouble.Code);
            Assert.AreEqual(("", 0), (_mac.All, _mac.Hellos));
            Assert.AreEqual(1, _link.Known.Count, "it takes the new one only when the wearer says so");
            _link.PairAnew();
            yield return Until(LinkState.WantsCode);
            _link.Type("333333");
            yield return Until(() => _link.Trouble?.Code == "wrong_code", "it was let in with a wrong code");
        }

        [UnityTest]
        public IEnumerator WhoeverTakesTheMacsPlaceWhileWeAreWithItGetsNothing()
        {
            yield return ByCode();
            _mac.Becomes("b");
            int before = _mac.Connections;
            _link.Enter();
            yield return Until(() => _link.Trouble != null, "it goes on as if nothing were wrong");
            Assert.Greater(_mac.Connections, before);
            Assert.AreEqual(("world_broken", 0), (_link.Trouble.Code, _mac.Fetches), "it asked another computer for the world, with its pass");
            _mac.Cut();
            yield return Until(LinkState.Idle);
            Assert.AreEqual("another_mac", _link.Trouble.Code);
            Assert.AreEqual(0, _mac.All.Split('\n').Count(each => each.Contains("\"way\":\"device\"")), "the secret was said to another computer");
        }

        [UnityTest]
        public IEnumerator ACarrierThatOpenedAllTheSameIsNotBelieved()
        {
            _after = reach => reach.Takes(new byte[] { 1 });
            _link.Choose(_mac.Found);
            yield return Until(LinkState.Idle);
            Assert.AreEqual("another_mac", _link.Trouble.Code);
        }

        // ------------------------------------------------------------------ losing the line

        [UnityTest]
        public IEnumerator WhoLosesTheLineComesBackToWhereTheyWere()
        {
            yield return Plays();
            _mac.Cut();
            yield return Until(LinkState.Paused);
            Assert.That(_link.SecondsLeft, Is.InRange(50.0, 60.0));
            Assert.IsFalse(_link.WorldGoes);
            Assert.IsNull(_link.Act("use", null));
            _mac.Rev += 3;
            yield return Until(LinkState.Playing);
            Assert.AreEqual(new[] { "whole 40" }, _shown.Told, "it was sent all of it again");
            Assert.AreEqual(43, _shown.Rev);
            Assert.AreEqual(1, _mac.All.Split('\n').Count(each => each.Contains("\"way\":\"device\"")));
        }

        [UnityTest]
        public IEnumerator AMacThatSaysNothingAnyMoreIsLeftAndTriedAgain()
        {
            yield return Plays();
            _mac.Mute = true;
            for (int i = 0; i < 20; i++) { Frame(); yield return null; }
            for (int i = 0; i < 11; i++)
            {
                _shift += 0.5;
                for (int k = 0; k < 4; k++) { Frame(); yield return new WaitForSecondsRealtime(0.02f); }
            }
            yield return Until(LinkState.Paused);
            _mac.Mute = false;
            yield return Until(LinkState.Playing);
        }

        [UnityTest]
        public IEnumerator AHeadsetThatSleptTenMinutesTriesOnceAndIsTold()
        {
            yield return Plays();
            _mac.Cut();
            _mac.Frees();
            _shift += 600.0;
            yield return Until(LinkState.Idle);
            Assert.AreEqual("unknown_device", _link.Trouble.Code);
            CollectionAssert.Contains(_shown.Told, "gone");
        }

        [UnityTest]
        public IEnumerator WhenTheMinuteIsOverItIsGivenUp()
        {
            yield return Plays();
            _mac.Dispose();
            yield return Until(LinkState.Paused);
            _shift += 40.0;
            for (int i = 0; i < 10; i++) { Frame(); yield return new WaitForSecondsRealtime(0.02f); }
            Assert.AreEqual(LinkState.Paused, _link.State);
            Assert.That(_link.SecondsLeft, Is.InRange(10.0, 20.0));
            _shift += 26.0;
            yield return Until(LinkState.Idle);
            Assert.AreEqual("nobody_there", _link.Trouble.Code);
        }

        [UnityTest]
        public IEnumerator AfterAGoodbyeItDoesNotComeBackByItself()
        {
            yield return Plays();
            _mac.Ends("ended");
            yield return Until(LinkState.Idle);
            Assert.AreEqual("ended", _link.Trouble.Code);
            int connections = _mac.Connections;
            _shift += 5.0;
            for (int i = 0; i < 10; i++) { Frame(); yield return new WaitForSecondsRealtime(0.02f); }
            Assert.AreEqual(connections, _mac.Connections);
        }

        [UnityTest]
        public IEnumerator AWorldThatBreaksOffIsFetchedAgain()
        {
            _mac.BreaksOff = 2;
            yield return Plays();
            Assert.AreEqual(new[] { "whole 40" }, _shown.Told);
        }

        [UnityTest]
        public IEnumerator NothingIsShownWhileAWorldIsBeingBuilt()
        {
            yield return ByCode();
            _shown.Slowly = true;
            _link.Enter();
            yield return Until(() => _shown.Then != null, "no world came");
            for (int i = 0; i < 20; i++) { Frame(); yield return null; }
            Assert.AreEqual(LinkState.Entering, _link.State);
            Assert.AreEqual(0, _mac.Said("applied"));
            _shown.Then(true);
            yield return Until(LinkState.Playing);
        }

        // ------------------------------------------------------------------ saves

        /// <summary>A disk that is not done before the test says so.</summary>
        sealed class SlowDisk : IHostedSaveDisk
        {
            public readonly System.Threading.ManualResetEventSlim Goes = new System.Threading.ManualResetEventSlim();
            public volatile bool Writes;
            public int Written;

            public string Hash(string name) => null;
            public string WriteSnapshot(string name, byte[] data, string sha256, bool isBack, bool begun)
            {
                Writes = true;
                Goes.Wait(4000);
                Written++;
                return null;
            }
            public byte[] PackSnapshot(string name, long g, out string sha256) { sha256 = null; return null; }
            public bool KeepPoint(ReturnPoint point) => true;
            public ReturnPoint ReadPoint() => null;
            public string PathOf(string name) => name;
            public IReadOnlyList<(string Path, string Name)> ListNamed() => Array.Empty<(string, string)>();
        }

        [UnityTest]
        public IEnumerator NoFrameWaitsForTheDiskWhileASaveIsWritten()
        {
            _disk = new SlowDisk();
            Starts();
            yield return Plays();
            void Saving() => _mac.Says("k", "saving", "id", "5c1f00112233aabb", "g", 1, "rev", 41, "tick", 410, "snapshot", "08aa00112233aabb", "begun", false,
                "bytes", _mac.World.Length, "sha256", Crypto.Hex(Crypto.Sha256(_mac.World)));
            Saving();
            yield return Until(() => _disk.Writes, "nothing was written");
            double longest = 0.0;
            for (int i = 0; i < 20; i++)
            {
                double began = Time.realtimeSinceStartupAsDouble;
                Frame();
                Assert.AreEqual((LinkState.Playing, true, false), (_link.State, _link.SavingNow, _link.LastSavedUtc.HasValue));
                longest = Math.Max(longest, Time.realtimeSinceStartupAsDouble - began);
                yield return null;
            }
            Assert.Less(longest, 0.5, "a frame stood still while the file was written");
            Assert.AreEqual(0, _mac.Said("saved"), "it was called safe before it was");
            Saving();       // as after a break: it is on its way to the disk already
            for (int i = 0; i < 20; i++) { Frame(); yield return null; }
            _disk.Goes.Set();
            yield return Until(() => _mac.Said("saved") > 0 && _link.LastSavedUtc != null, "it was never said");
            for (int i = 0; i < 20; i++) { Frame(); yield return null; }
            Assert.AreEqual((1, 1), (_disk.Written, _mac.Said("saved")));
        }

        // ------------------------------------------------------------------ what a crash would leave (#323)

        [UnityTest]
        public IEnumerator WhileItPlaysAllOfTheLastMinuteIsOnTheDiskAndClosedNoneOfItIs()
        {
            yield return Plays();
            string[] Held() => Directory.Exists(Path.Combine(_folder, "logs")) ? Directory.GetFiles(Path.Combine(_folder, "logs"), "held-*-headset-" + _trace.Process + "-a.ndjson") : new string[0];
            string Left() => Held().Length == 1 ? string.Join("\n", Hosted.Peeks(Held()[0])) : "";
            yield return Until(() => Left().Contains("\"event\":\"sample\""), "nobody looks after it once a second");
            StringAssert.DoesNotContain("away", Left());
            _link.Away();
            yield return Until(() => Left().EndsWith("\"away\":true}"), "it does not say that it was put away");
            _link.Dispose();
            Assert.IsEmpty(Held(), "it was closed");
        }

        // ------------------------------------------------------------------ the spare

        [UnityTest]
        public IEnumerator WhenTheWebSocketCannotBeHadTheSpareCarriesItAll()
        {
            _mac.Spare = true;
            // what a build says that has left something out
            _breaks = reach =>
            {
                Assert.IsTrue(reach.Takes(StandInMac.Certificate("a").GetRawCertData()));
                reach.Stage = Stage.Upgrading;
                return new MissingMethodException("Method not found: void System.Net.WebSockets.Something");
            };
            yield return Plays();
            Assert.AreEqual((CarrierKind.Spare, "websocket_failed"), _link.Carrier);
            Assert.AreEqual(new[] { CarrierKind.WebSocket, CarrierKind.Spare }, _opened);
            Assert.AreEqual(new[] { "whole 40" }, _shown.Told);
            Assert.Greater(_mac.Ups, 20);
            yield return Until(() => _mac.Poses > 0, "no pose came");
            _mac.Commits();
            HostedAct act = _link.Act("grab", Hosted.Said("i", 1007));
            yield return Until(() => act.Code == "done", "no outcome");
            _mac.Cut();
            yield return Until(LinkState.Paused);
            yield return Until(LinkState.Playing);
            Assert.AreEqual(CarrierKind.Spare, _opened.Last());
            Assert.AreEqual(2, _opened.Count(each => each == CarrierKind.Spare));
            // the next time it begins with what worked, and a new build begins anew
            _link.Leave();
            yield return Until(LinkState.Idle);
            string said = File.ReadAllText(Path.Combine(_folder, "logs", "trace-5c0f9a1be2d34876-headset-" + _trace.Process + ".ndjson"));
            StringAssert.Contains("{\"what\":\"spare\",\"code\":\"websocket_failed\"}", said);
            Starts();
            _link.Choose(_mac.Found);
            yield return Until(LinkState.WantsCode);
            Assert.AreEqual(new[] { CarrierKind.Spare }, _opened);
            Starts("1.0.1-test");
            Assert.AreEqual((CarrierKind.WebSocket, (string)null), _link.Carrier);
        }

        /// <summary>What the Mac hears when somebody tries their microphone (#186) is asked once, told apart from their wishes and gone with the line; an older Mac isn't asked.</summary>
        [UnityTest]
        public IEnumerator WhatTheMacHearsOfATestIsNoWish([Values(false, true)] bool spare)
        {
            _mac.Spare = spare;
            if (spare) _breaks = reach => new MissingMethodException("x");
            var tried = new List<WishNotice>();
            var wished = new List<WishNotice>();
            var taken = new List<string>();
            _link.Tried += notice => { if (notice.State == "heard") taken.Add(notice.Request); else tried.Add(notice); };
            _link.WishChanged += wished.Add;
            byte[] wav = Voice.EncodeWav(new float[1600], 1, 16000);
            yield return Plays();
            Assert.AreEqual(spare ? CarrierKind.Spare : CarrierKind.WebSocket, _link.Carrier.By);
            Assert.IsFalse(_link.CanTry, "an older Mac");
            Assert.IsNull(_link.Try(wav));

            _mac.Can = new List<object> { "something-v9", "check-v1" };
            _mac.Cut();
            yield return Until(LinkState.Paused);
            Assert.IsFalse(_link.CanTry, "nobody is there");
            yield return Until(LinkState.Playing);
            Assert.IsTrue(_link.CanTry);
            Assert.AreEqual(0, _mac.Wished.Count);
            string first = _link.Try(wav);
            yield return Until(() => _mac.Wished.Count == 1, "it never came");
            (string, string, string, string, int) As(StandInMac.Came came) => (came.Request, came.Type, came.Check, came.Checked, came.Bytes);
            Assert.AreEqual((first, "audio/wav", "always", (string)null, wav.Length), As(_mac.Wished[0]));
            yield return Until(() => taken.Contains(first), "nobody said that the Mac has it");
            _mac.Says("k", "turn", "request", first, "state", "transcribing", "told", 0);
            _mac.Says("k", "told", "request", first, "i", 1, "s", Hosted.Said("op", "transcript", "text", "a red boat"));
            _mac.Says("k", "turn", "request", first, "state", "stopped", "code", "check", "told", 1, "asked", 0, "landed", 0);
            yield return Until(() => tried.Any(each => each.Final), "no end of it");
            Assert.AreEqual(("transcribing", "a red boat", "stopped", "check", (bool?)false), (tried[0].State, tried[1].Line.Text("text"), tried[2].State, tried[2].Code, tried[2].MayHaveCost));
            Assert.AreEqual((3, 0), (tried.Count, wished.Count), "their wishes know nothing of it");

            // what they wish for afterwards goes as ever
            string wish = _link.Wish(wav);
            yield return Until(() => wished.Count > 0, "the wish was not taken");
            Assert.AreEqual((wish, "audio/wav", "unsure", (string)null, wav.Length), As(_mac.Wished[1]));
            Assert.AreEqual((wish, 3), (wished[0].Request, tried.Count));

            // refused; and let go of
            _mac.Answer = (409, "full");
            string refused = _link.Try(wav);
            yield return Until(() => tried.Count == 4, "nobody said that it was refused");
            Assert.AreEqual((refused, "failed", "full"), (tried[3].Request, tried[3].State, tried[3].Code));
            _mac.Answer = (200, null);
            string dropped = _link.Try(wav);
            _link.Drop(dropped);
            yield return Until(() => _mac.All.Contains("\"k\":\"stop\",\"request\":\"" + dropped + "\""), "the Mac goes on with it");

            // the line breaks: it isn't sent again, as a wish is
            _mac.Answer = (500, null);
            yield return Until(() => _mac.Wished.Any(each => each.Request == dropped), "that one never came");
            string lost = _link.Try(wav);
            yield return Until(() => _mac.Wished.Any(each => each.Request == lost), "it never came");
            _mac.Cut();
            yield return Until(LinkState.Paused);
            yield return Until(LinkState.Playing);
            double on = Time.realtimeSinceStartupAsDouble;
            yield return Until(() => Time.realtimeSinceStartupAsDouble - on > 1.5, "");
            Assert.AreEqual(1, _mac.Wished.Count(each => each.Request == lost));

            _link.Dispose();
            string log = string.Concat(Directory.GetFiles(Path.Combine(_folder, "logs")).Select(File.ReadAllText));
            StringAssert.Contains(wish, log);
            foreach (string each in new[] { first, refused, dropped, lost, "a red boat" }) StringAssert.DoesNotContain(each, log);
        }

        /// <summary>The voice of a line is asked for at the Mac and fetched there, by either way, and at no other address, whatever the Mac says; and what can't be had is not waited for.</summary>
        [UnityTest]
        public IEnumerator AVoiceComesFromTheMacAndFromNowhereElse([Values(false, true)] bool spare)
        {
            _mac.Spare = spare;
            if (spare) _breaks = reach => new MissingMethodException("x");
            yield return Plays();
            Lines lines = new GameObject("Lines").AddComponent<Lines>();
            try
            {
                HostedVoices.Of(lines, _link);
                var said = new List<string>();
                var got = new List<AudioClip>();
                void Asks(string text, string voice) => lines.StartCoroutine(lines.Asks(text, voice, said.Add));
                void Gets(string url, Func<bool> wanted = null) => lines.StartCoroutine(lines.Gets(url, 5, wanted ?? (() => true), got.Add));
                string name = "/v1/audio/" + new string('a', 32) + ".wav", other = "http://10.0.0.7:8000" + name;
                _mac.Sounds[name] = Voice.EncodeWav(new float[4321], 1, 16000);
                _mac.Speaks = line => (200, other);
                Asks("Which way?", "gruff");
                yield return Until(() => said.Count == 1, "no answer");
                Assert.AreEqual(other, said[0]);
                Dictionary<string, object> asked = MiniJson.ParseObject(_mac.Lines.Single());
                Assert.AreEqual(("Which way?", "gruff"), (asked.Text("text"), asked.Text("voice")));

                // of the address only the end counts
                Gets(other);
                yield return Until(() => got.Count == 1, "it never comes");
                Assert.AreEqual(4321, got[0].samples);
                CollectionAssert.AreEqual(new[] { name }, _mac.Listened);
                foreach (string odd in new[] { "https://example.invalid/voice.mp3", "http://10.0.0.7/v1/audio/../hosted/snapshot/1", "", null }) Gets(odd);
                yield return Until(() => got.Count == 5, "it waits for what can't be had");
                Assert.IsTrue(got.Skip(1).All(each => each == null));
                Assert.AreEqual(1, _mac.Listened.Count, "it asks for something that is no voice");
                Gets(name.Replace('a', 'b'));
                yield return Until(() => got.Count == 6, "it waits for one that the Mac has no more");
                Assert.IsNull(got[5]);

                // many at once are asked for in their order, a few at a time, and one that nobody wants any more is not
                bool wanted = true;
                for (int i = 0; i < 8; i++) Asks("line " + i, null);
                Gets(name, () => wanted);
                wanted = false;
                yield return Until(() => said.Count == 9, "not all are answered");
                Assert.AreEqual(9, _mac.Lines.Count);
                Assert.IsFalse(MiniJson.ParseObject(_mac.Lines.Last()).ContainsKey("voice"));
                Assert.AreEqual((6, 1), (got.Count, _mac.Listened.Count(each => each == name)), "what nobody wants is fetched");

                // nothing can speak, or not now, or nobody is there
                foreach (var answer in new (int, string)[] { (200, null), (429, null), (409, null), (500, null) })
                {
                    _mac.Speaks = line => answer;
                    int before = said.Count;
                    Asks("Hello.", null);
                    yield return Until(() => said.Count == before + 1, "no answer to " + answer);
                    Assert.IsNull(said[before]);
                }
                _mac.Cut();
                yield return Until(LinkState.Paused);
                int all = said.Count;
                Asks("Anybody?", null);
                yield return Until(() => said.Count == all + 1, "it waits for a Mac that is gone");
                Assert.IsNull(said[all]);
                string kept = Path.Combine(Application.temporaryCachePath, "voices");
                Assert.AreEqual(0, Directory.Exists(kept) ? Directory.GetFiles(kept).Length : 0, "a voice is left on the disk");
            }
            finally { UnityEngine.Object.DestroyImmediate(lines.gameObject); }
        }

        /// <summary>What was heard is shown before it is built, if they want it so or the recogniser is unsure of it (#185). An older Mac knows nothing of it.</summary>
        [UnityTest]
        public IEnumerator WhatWasHeardWaitsForAYesAndGoesOnceWithTheOneItWasSaidTo([Values(false, true)] bool spare)
        {
            _mac.Spare = spare;
            if (spare) _breaks = reach => new MissingMethodException("x");
            var told = new List<WishNotice>();
            _link.WishChanged += told.Add;
            byte[] wav = Voice.EncodeWav(new float[1600], 1, 16000);
            const string words = "put fifty \"trees\" by the door";
            void Hears(string request, string code)
            {
                _mac.Says("k", "told", "request", request, "i", 1, "s", Hosted.Said("op", "transcript", "text", words));
                _mac.Says("k", "told", "request", request, "i", 2, "s", Hosted.Said("op", "say", "text", "x", "kind", code));
                _mac.Says("k", "turn", "request", request, "state", "stopped", "code", code, "message", "It says so.", "told", 2, "asked", 0, "landed", 0);
            }
            yield return Plays();
            Assert.IsFalse(_link.CanCheck);
            _link.ChecksWords = true;
            string old = _link.Wish(wav);
            yield return Until(() => _mac.Wished.Count == 1 && told.Count == 1, "it never came");
            Assert.AreEqual((old, (string)null), (_mac.Wished[0].Request, _mac.Wished[0].Check), "an older Mac is told nothing that it does not know");

            // off, and the recogniser is unsure. It was said to somebody
            _mac.Can = new List<object> { "check-v1" };
            _mac.Cut();
            yield return Until(LinkState.Paused);
            yield return Until(LinkState.Playing);
            Assert.IsTrue(_link.CanCheck && _link.ChecksWords);
            _link.ChecksWords = false;
            string unsure = _link.Wish(wav, "rosa");
            yield return Until(() => _mac.Wished.Count == 2, "it never came");
            Assert.AreEqual((unsure, "unsure", "rosa"), (_mac.Wished[1].Request, _mac.Wished[1].Check, _mac.Wished[1].To));
            Assert.IsNull(_link.Draft);
            told.Clear();
            Hears(unsure, "unsure");
            yield return Until(() => told.Any(each => each.Final), "no end of it");
            Assert.AreEqual((1, 0), (told.Count(each => each.Line != null), told.Count(each => each.Line.Text("op") == "say")), "what can be done about it is not said as well");
            HostedDraft draft = _link.Draft;
            Assert.AreEqual((unsure, words, true, "It says so."), (draft.Request, draft.Text, draft.Unsure, draft.Message));

            // yes: one wish, however often it is pressed, sent until there is an answer
            _mac.Answer = (500, null);
            string built = _link.Build(draft);
            Assert.IsNotNull(built);
            Assert.AreNotEqual(unsure, built);
            Assert.IsNull(_link.Build(draft), "pressed twice");
            Assert.IsNull(_link.Draft);
            yield return Until(() => _mac.Wished.Count == 4, "it was not sent again");
            _mac.Answer = (200, null);
            yield return Until(() => told.Any(each => each.Request == built && each.State == "heard"), "nobody took it");
            foreach (StandInMac.Came came in _mac.Wished.Skip(2))
                Assert.AreEqual((built, "application/json", (string)null, unsure, "rosa", words), (came.Request, came.Type, came.Check, came.Checked, came.To, MiniJson.ParseObject(came.Body).Text("text")));

            // on: everything that is said, and nothing that is typed. And no is no
            _link.ChecksWords = true;
            string typed = _link.Wish("a red boat"), always = _link.Wish(wav);
            yield return Until(() => _mac.Wished.Any(each => each.Request == always), "it never came");
            Assert.AreEqual(((string)null, "always"), (_mac.Wished.First(each => each.Request == typed).Check, _mac.Wished.First(each => each.Request == always).Check));
            Hears(always, "check");
            yield return Until(() => _link.Draft != null, "it is not shown");
            Assert.IsFalse(_link.Draft.Unsure);
            int sent = _mac.Wished.Count;
            draft = _link.Draft;
            _link.LetGo(draft);
            Assert.IsNull(_link.Draft);
            Assert.IsNull(_link.Build(draft));

            // the line breaks while one waits: it is not built afterwards, and that is said once
            always = _link.Wish(wav);
            yield return Until(() => _mac.Wished.Any(each => each.Request == always), "it never came");
            Hears(always, "check");
            yield return Until(() => _link.Draft != null && told.Any(each => each.Request == always && each.State == "stopped"),
                "the draft and the end of its recording did not both arrive");
            told.Clear();
            _mac.Cut();
            yield return Until(LinkState.Paused);
            yield return Until(LinkState.Playing);
            yield return Until(() => told.Any(each => each.Request == always && each.Final), "no final notice for the lost draft");
            WishNotice over = told.Single(each => each.Request == always && each.Final);
            Assert.AreEqual(("failed", "stale", HostedWishes.Stale, (bool?)false), (over.State, over.Code, over.Message, over.MayHaveCost));
            Assert.IsNull(_link.Draft);
            Assert.AreEqual(sent + 1, _mac.Wished.Count, "the Mac hears nothing of a no");

            // the headset keeps what they have chosen, and nothing of what they have said
            _link.Dispose();
            Assert.IsTrue(new HostedKeep(_folder, "2.0.0-test").ChecksWords);
            foreach (string file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories))
                foreach (string never in new[] { "fifty", "red boat", "It says so" }) StringAssert.DoesNotContain(never, File.ReadAllText(file), file);
        }

        /// <summary>When a connection was used again, so that nobody was asked: it is believed by what else was let through there, and only if that leaves no doubt.</summary>
        [Test]
        public void AConnectionOfWhichNobodyWasAskedIsWhoseAllTheOthersAre()
        {
            byte[] mac = Crypto.Random(32), other = Crypto.Random(32);
            Reach To(byte[] pin, byte[] before) => new Reach("192.168.1.20", UnityEngine.Random.Range(100000, 100000000), pin, "") { Before = before };
            bool Sure(Reach reach, params byte[][] taken)
            {
                foreach (byte[] each in taken) SpareCarrier.Taken.Note(reach.Where, each);
                bool sure = SpareCarrier.Taken.Sure(reach);
                Assert.AreEqual(sure, reach.Shown != null && Crypto.Same(reach.Shown, mac));
                return sure;
            }
            Assert.IsTrue(Sure(To(mac, null), mac), "it is the pin");
            Assert.IsTrue(Sure(To(null, mac), mac), "it is the one that was there a moment ago");
            Assert.IsFalse(Sure(To(mac, null)), "nobody was ever let through there");
            Assert.IsFalse(Sure(To(mac, null), other), "it is another one than the pin");
            Assert.IsFalse(Sure(To(mac, other), other), "with a pin nothing else counts");
            Assert.IsFalse(Sure(To(null, null), mac), "there is nothing to hold it to");
            Assert.IsFalse(Sure(To(mac, null), mac, other), "it may be either");
            Assert.IsFalse(Sure(To(null, mac), other, mac), "it may be either");
        }

        [UnityTest]
        public IEnumerator BeforeThereIsAPinTheNextTryKnowsWhoWasThere()
        {
            yield return Tries(1);
            Assert.IsNull(_reaches[0].Before);
            _link.Type("111111");
            yield return Until(() => _link.Trouble?.Code == "wrong_code" && _link.State == LinkState.WantsCode && _mac.Hellos == 2, "it did not come back for the next code");
            Assert.IsTrue(Crypto.Same(_mac.Host, _reaches[1].Before));
            _reaches.Clear();
            yield return Tries(3);
            Assert.IsNull(_reaches[0].Before, "the wearer has chosen anew, and that is another way in");
        }

        IEnumerator Tries(int hellos)
        {
            _link.Choose(_mac.Found);
            yield return Until(() => _mac.Hellos == hellos && _link.State == LinkState.WantsCode, "it did not get there");
        }

        [UnityTest]
        public IEnumerator TwoCertificatesAtTheAddressCostNoSeatAsLongAsItIsKept()
        {
            double awake = 0.0;
            SpareCarrier.Taken.Clock = () => HostedClock.Awake + awake;
            _mac.Spare = true;
            _breaks = _ => new AuthenticationException("no");
            yield return Plays();
            SpareCarrier.Taken.Note("127.0.0.1:" + _mac.Port, Crypto.Random(32));
            yield return Until(LinkState.Paused);           // nothing is said any more, as nobody can tell to whom
            int opened = _opened.Count;
            yield return Until(() => _opened.Count >= opened + 2 || _link.State == LinkState.Idle, "it is not tried again");
            Assert.AreEqual(LinkState.Paused, _link.State);
            awake = SpareCarrier.Taken.Lasts + 1.0;         // whatever was open to the other one is closed by now
            yield return Until(LinkState.Playing);
        }

        [UnityTest]
        public IEnumerator WhoHasNoSeatIsToldOfTheTwoAfterAFewTries()
        {
            _mac.Spare = true;
            _breaks = _ => new AuthenticationException("no");
            SpareCarrier.Taken.Note("127.0.0.1:" + _mac.Port, Crypto.Random(32));
            _link.Choose(_mac.Found);
            // only the pauses are hurried through: a try has five seconds, and they are a hundred frames then
            yield return Until(() => { if (_opens?.IsCompleted == true) _shift += 0.05; return _link.State == LinkState.Idle; }, "it goes on for ever");
            Assert.AreEqual("two_macs", _link.Trouble.Code);
            Assert.AreEqual(5, _opened.Count(each => each == CarrierKind.Spare));
            Assert.AreEqual(0, _mac.Said("pair"));
        }

        [UnityTest]
        public IEnumerator WhoseAConnectionIsIsKnownForAsLongAsItMayBeUsedAgain()
        {
            double awake = 0.0;
            SpareCarrier.Taken.Clock = () => HostedClock.Awake + awake;
            _mac.Spare = true;
            byte[] other = Crypto.Random(32);
            var reach = new Reach("127.0.0.1", _mac.Port, _mac.Host, HeadsetSelf.Here("GPMG").Hello());
            Task<ICarrier> opens = SpareCarrier.Open(reach, _main.Enqueue);
            yield return Until(() => opens.IsCompleted, "it is not open");
            // as when a connection is used for longer than anything is remembered: the handshake is long ago when the request ends
            _mac.Slow = true;
            Task says = opens.Result.Send(new object[] { "{\"k\":\"pair\",\"way\":\"none\"}" });
            yield return Until(() => _mac.Ups == 1, "nothing was said");
            awake += SpareCarrier.Taken.Lasts + 10.0;
            _mac.Slow = false;
            yield return Until(() => says.IsCompleted, "it was not taken");
            Assert.IsFalse(SpareCarrier.Taken.Only(reach.Where, other), "after the end of a request");
            awake += SpareCarrier.Taken.Lasts + 10.0;
            _mac.CutLines();
            Task<Carried> last = opens.Result.Receive();
            while (true)
            {
                yield return Until(() => last.IsCompleted, "the line goes on");
                if (last.IsFaulted || last.Result.Over) break;
                last = opens.Result.Receive();
            }
            Assert.IsFalse(SpareCarrier.Taken.Only(reach.Where, other), "after the end of the line");
            opens.Result.Close();
        }

        [UnityTest]
        public IEnumerator TheSpareLooksAtTheCertificateToo()
        {
            _mac.Dispose();
            _mac = new StandInMac("b") { Spare = true };
            _breaks = _ => new AuthenticationException("no");
            using (var ours = new StandInMac("a"))
            {
                _link.Scan(ours.Qr.Replace(":" + ours.Port + ":", ":" + _mac.Port + ":"));
                yield return Until(LinkState.Idle);
            }
            Assert.AreEqual("wrong_host", _link.Trouble.Code);
            Assert.AreEqual(new[] { CarrierKind.WebSocket, CarrierKind.Spare }, _opened);
            Assert.AreEqual(("", 0), (_mac.All, _mac.Hellos));
        }

        [UnityTest]
        public IEnumerator AMacWithoutTheSpareIsSaidToBeTheOlder()
        {
            _breaks = _ => new AuthenticationException("no");
            _link.Choose(_mac.Found);
            yield return Until(LinkState.Idle);
            Assert.AreEqual("no_spare", _link.Trouble.Code);
            Assert.AreEqual(new[] { CarrierKind.WebSocket, CarrierKind.Spare }, _opened);
            Assert.AreEqual(CarrierKind.WebSocket, _link.Carrier.By);
        }

        [UnityTest]
        public IEnumerator WhenNobodyListensNoOtherWayIsTried()
        {
            FoundMac mac = _mac.Found;
            _mac.Dispose();
            _link.Choose(mac);
            yield return Until(LinkState.Idle);
            Assert.AreEqual("nobody_there", _link.Trouble.Code);
            Assert.AreEqual(new[] { CarrierKind.WebSocket }, _opened);
        }

        [UnityTest]
        public IEnumerator ALineThatIsCutBeforeItStandsIsTriedTwiceAndThenTheOtherWay()
        {
            _mac.Cuts = "hello";
            _mac.Spare = true;
            _link.Choose(_mac.Found);
            yield return Until(LinkState.Idle);
            Assert.AreEqual(new[] { CarrierKind.WebSocket, CarrierKind.WebSocket, CarrierKind.Spare }, _opened);
            Assert.AreEqual("cut_off", _link.Trouble.Code);
        }

        // ------------------------------------------------------------------ what is written down

        [UnityTest]
        public IEnumerator NothingThatLetsAnybodyInIsWrittenDown()
        {
            SessionLog.Open();
            string log = SessionLog.Path;
            try
            {
                yield return Plays();
                _link.Remember();
                yield return Until(() => _link.Remembered == true, "it is not remembered");
                _mac.Cut();
                yield return Until(LinkState.Paused);
                yield return Until(LinkState.Playing);
                _link.Leave();
                yield return Until(LinkState.Idle);
            }
            finally { SessionLog.Close(); }
            _link.Dispose();
            var never = new List<string> { "042137", _mac.Proof, _mac.Pass, Crypto.Hex(_mac.Host), "127.0.0.1" };
            never.AddRange(_mac.Devices.Values);
            var files = Directory.GetFiles(Path.Combine(_folder, "logs")).ToList();
            Assert.AreEqual(1, files.Count);
            if (log != null) files.Add(log);
            foreach (string each in files)
            {
                string said = File.ReadAllText(each);
                foreach (string one in never) Assert.IsFalse(said.Contains(one), "something that nobody may see is in " + Path.GetFileName(each));
            }
            string[] events = File.ReadAllLines(files[0]).Select(each => MiniJson.ParseObject(each)).Select(each => each.Text("event") + " " + each.Under("details").Text("what")).Where(each => each.StartsWith("link")).ToArray();
            Assert.AreEqual(new[] { "link open", "link websocket", "link closed", "link open", "link websocket", "link closed" }, events);
            CollectionAssert.IsSubsetOf(new[] { "clock", "applied" }, File.ReadAllLines(files[0]).Select(each => MiniJson.ParseObject(each).Text("event")));
        }

        // ------------------------------------------------------------------ why there is no connection

        [Test]
        public void WhoseFaultItWasShowsInHowFarItGot()
        {
            Reach At(Stage stage) => new Reach("192.168.1.20", 5, null, "") { Stage = stage };
            (string, bool) Why(Stage stage, Exception e) { CarrierFailure why = WebSocketCarrier.Why(At(stage), e); return (why.Code, why.Platform); }
            Assert.AreEqual(("nobody_there", false), Why(Stage.Reaching, new SocketException((int)SocketError.ConnectionRefused)));
            Assert.AreEqual(("unreachable", false), Why(Stage.Reaching, new SocketException((int)SocketError.HostUnreachable)));
            Assert.AreEqual(("unreachable", false), Why(Stage.Reaching, new ObjectDisposedException("TcpClient")));
            Assert.AreEqual(("no_network", false), Why(Stage.Reaching, new SocketException((int)SocketError.NetworkUnreachable)));
            Assert.AreEqual(("socket_failed", true), Why(Stage.Reaching, new TypeInitializationException("X", null)));
            Assert.AreEqual(("tls_failed", true), Why(Stage.Shaking, new AuthenticationException("x")));
            Assert.AreEqual(("tls_failed", true), Why(Stage.Shaking, new NotSupportedException()));
            Assert.AreEqual(("cut_off", false), Why(Stage.Shaking, new IOException("x", new SocketException((int)SocketError.ConnectionReset))));
            Assert.AreEqual(("websocket_failed", true), Why(Stage.Upgrading, new MissingMethodException()));
            var other = new Reach("192.168.1.20", 5, new byte[32], "") { Stage = Stage.Shaking };
            Assert.IsFalse(other.Takes(new byte[] { 1 }));
            Assert.AreEqual("another_mac", WebSocketCarrier.Why(other, new AuthenticationException("x")).Code, "a wrong certificate is never a reason to try another way");
            Assert.IsFalse(WebSocketCarrier.Why(other, new AuthenticationException("x")).Platform);
        }

        [Test]
        public void TwoCertificatesAtOneAddressAreNoCertificate()
        {
            byte[] one = Crypto.Random(32), two = Crypto.Random(32);
            string where = "192.168.1.20:" + UnityEngine.Random.Range(1, 1000000);
            SpareCarrier.Taken.Note(where, one);
            Assert.IsTrue(SpareCarrier.Taken.Only(where, one));
            Assert.IsFalse(SpareCarrier.Taken.Only(where, two));
            SpareCarrier.Taken.Note(where, two);
            Assert.IsFalse(SpareCarrier.Taken.Only(where, one), "Unity may still have a connection to the other one, and uses it without asking");
        }
    }
}
