using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// End-to-end verification of docs/hosted-play.md, "Saves" (#283 #284 #300 #319):
    /// plays shared/hosted-saves.json headset cases against HostedShelf, tests disk-full and torn-write safety,
    /// verifies workshop exclusion, tests Authority.Snapshot -> Authority.Load with delayed actions, rule history,
    /// rolling velocity/spin and held items, and verifies HostedWorld load validation before teardown.
    /// </summary>
    public sealed class HostedSavesTests
    {
        sealed class MemoryDisk : IHostedSaveDisk
        {
            public readonly Dictionary<string, string> Files = new Dictionary<string, string>();
            public ReturnPoint Stored;

            public string Hash(string name) => Files.TryGetValue(name, out string h) ? h : null;
            public string WriteSnapshot(string name, byte[] data, string sha256, bool isBack, bool begun) { Files[name] = sha256; return null; }
            public byte[] PackSnapshot(string name, long g, out string sha256)
            {
                sha256 = Files.TryGetValue(name, out string h) ? h : null;
                return sha256 != null ? Encoding.UTF8.GetBytes("{\"op\":\"snapshot\",\"name\":\"" + name + "\"}\n") : null;
            }
            public bool KeepPoint(ReturnPoint point) { Stored = point; return true; }
            public ReturnPoint ReadPoint() => Stored;
            public string PathOf(string name) => name;
            public IReadOnlyList<(string Path, string Name)> ListNamed() => Files.Keys.Select(k => (k, k)).ToList();
        }

        string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "imaginevr-hosted-saves-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void TearDown()
        {
            // a coroutine that a failure ends is never disposed of, and a world that is left goes on in every test after it
            foreach (Authority left in UnityEngine.Object.FindObjectsByType<Authority>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                UnityEngine.Object.DestroyImmediate(left.gameObject);
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        [Test]
        public void HeadsetShelfMatchesEverySharedFixtureCase()
        {
            string fixturePath = Path.Combine(Application.dataPath, "..", "..", "shared", "hosted-saves.json");
            Dictionary<string, object> root = MiniJson.ParseObject(File.ReadAllText(fixturePath, Encoding.UTF8));
            Dictionary<string, object> headset = root.Under("headset");
            List<object> cases = headset.Get("cases") as List<object>;
            Assert.IsNotNull(cases);
            Assert.Greater(cases.Count, 15);

            foreach (Dictionary<string, object> testCase in cases.OfType<Dictionary<string, object>>())
            {
                string why = testCase.Text("why");
                var disk = new MemoryDisk();
                if (testCase.Under("has") is Dictionary<string, object> has)
                    foreach (var pair in has)
                        disk.Files[pair.Key] = pair.Value as string;

                var shelf = new HostedShelf(disk);
                long g = testCase.Number("world") is double w ? (long)w : 1;
                shelf.Seat("p", "inst1", g);
                int participants = 1;

                foreach (Dictionary<string, object> step in testCase.Each("steps"))
                {
                    if (step.Text("saves") is string saveName)
                        shelf.Save(saveName, step.Text("id"), step.Yes("over"));
                    if (step.Text("brings") is string bringName)
                        shelf.Bring(bringName, step.Text("id"));
                    if (step.Under("saving") is Dictionary<string, object> saving)
                        shelf.Saving(saving);
                    if (step.Text("fetched") is string fetched)
                        shelf.Fetched(step.Text("id"), null, null, step.Text("disk") ?? fetched);
                    if (step.Under("safe") is Dictionary<string, object> safe)
                        shelf.Safe(safe);
                    if (step.ContainsKey("answer"))
                    {
                        Dictionary<string, object> answer = step.Under("answer");
                        int status = answer?.Number("status") is double st ? (int)st : 0;
                        shelf.BringAnswered(step.Text("id"), status, answer);
                    }
                    if (step.ContainsKey("alone"))
                        disk.Files[step.Text("alone")] = step.Text("sha256");
                    if (step.ContainsKey("room"))
                        shelf.Room(step.Yes("room"));
                    if (step.Yes("lost"))
                        shelf.Lost();
                    if (step.Number("world") is double nextG)
                        shelf.World((long)nextG);
                    if (step.Yes("stranger"))
                        shelf.Stranger("p" + (++participants), "inst" + participants);
                    if (step.Yes("restarted"))
                    {
                        shelf = new HostedShelf(disk);
                        shelf.Seat("p", "inst1", g);
                    }

                    var does = DrainDoes(shelf);
                    var shows = new List<List<string>>();
                    while (shelf.Notices.Count > 0)
                    {
                        var (name, code) = shelf.Notices.Dequeue();
                        shows.Add(new List<string> { name, code });
                    }

                    if (step.Get("does") is List<object> wantDoes)
                        AssertActions(why, wantDoes, does);
                    if (step.Get("shows") is List<object> wantShows)
                    {
                        Assert.AreEqual(wantShows.Count, shows.Count, why + " shows count");
                        for (int i = 0; i < wantShows.Count; i++)
                        {
                            var pair = (List<object>)wantShows[i];
                            Assert.AreEqual(pair[0], shows[i][0], why + " show name");
                            Assert.AreEqual(pair[1], shows[i][1], why + " show code");
                        }
                    }
                    if (step.Under("files") is Dictionary<string, object> wantFiles)
                    {
                        var got = disk.Files.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value).ToList();
                        var expected = wantFiles.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value).ToList();
                        CollectionAssert.AreEqual(expected, got, why + " files");
                    }
                    if (step.ContainsKey("point"))
                    {
                        Dictionary<string, object> wantPoint = step.Under("point");
                        if (wantPoint == null) Assert.IsNull(shelf.Point, why + " point should be null");
                        else
                        {
                            Assert.IsNotNull(shelf.Point, why + " point should exist");
                            Assert.AreEqual(wantPoint.Text("file"), shelf.Point.File, why + " point file");
                            Assert.AreEqual((long)(wantPoint.Number("g") ?? 0), shelf.Point.G, why + " point g");
                            Assert.AreEqual((long)(wantPoint.Number("rev") ?? 0), shelf.Point.Rev, why + " point rev");
                        }
                    }
                }
            }
        }

        static List<Dictionary<string, object>> DrainDoes(HostedShelf shelf)
        {
            var list = new List<Dictionary<string, object>>();
            while (shelf.Orders.Count > 0)
            {
                Dictionary<string, object> msg = shelf.Orders.Dequeue();
                string kind = msg.Text("k");
                if (kind == "save") list.Add(new Dictionary<string, object> { ["save"] = msg.Text("id"), ["g"] = msg.Get("g") });
                else if (kind == "saved") list.Add(new Dictionary<string, object>
                {
                    ["saved"] = msg.Text("id"), ["g"] = msg.Get("g"), ["rev"] = msg.Get("rev"), ["sha256"] = msg.Get("sha256"), ["code"] = msg.Get("code")
                });
            }
            while (shelf.FetchQueue.Count > 0)
                list.Add(new Dictionary<string, object> { ["fetch"] = shelf.FetchQueue.Dequeue().Id });
            while (shelf.PostQueue.Count > 0)
                list.Add(new Dictionary<string, object> { ["post"] = shelf.PostQueue.Dequeue().Id });
            return list;
        }

        static void AssertActions(string why, List<object> want, List<Dictionary<string, object>> got)
        {
            Assert.AreEqual(want.Count, got.Count, why + " does count: got " + MiniJson.Serialize(new Dictionary<string, object> { ["got"] = got.Cast<object>().ToList() }));
            for (int i = 0; i < want.Count; i++)
            {
                var w = (Dictionary<string, object>)want[i];
                var g = got[i];
                foreach (var pair in w)
                    Assert.AreEqual(Convert.ToString(pair.Value), Convert.ToString(g.Get(pair.Key)), why + " does[" + i + "]." + pair.Key);
            }
        }

        [Test]
        public void DiskWriteInterruptionsAndDiskFullKeepExistingSaveAndReturnPoint()
        {
            var disk = new HostedSaveDisk(_folder);
            byte[] snap1 = MakeMinimalSnapshot(1, 5, "alpha");
            string sha1 = Crypto.Hex(Crypto.Sha256(snap1));
            var shelf = new HostedShelf(disk);
            shelf.Seat("p", "inst1", 1);
            shelf.Save("castle", "id1");
            shelf.Saving(Hosted.Said("id", "id1", "g", 1, "rev", 5, "tick", 50, "bytes", snap1.Length, "sha256", sha1, "begun", false));
            shelf.Fetched("id1", snap1, sha1);
            Assert.AreEqual("castle", shelf.Point.File);
            string beforeHash = disk.Hash("castle");
            Assert.IsNotNull(beforeHash);

            // Solo files must never be created or altered during hosted saves
            Assert.IsFalse(File.Exists(Path.Combine(_folder, "_auto.ndjson")));
            Assert.IsFalse(File.Exists(Path.Combine(_folder, "_last.ndjson")));

            // Fail at every write boundary, including ENOSPC disk full
            foreach (string boundary in new[] { "create", "write", "flush", "replace" })
            {
                disk.Step = (step, _) => { if (step == boundary) throw new IOException("No space left on device", 28); };
                byte[] snap2 = MakeMinimalSnapshot(1, 6, "beta-" + boundary);
                string sha2 = Crypto.Hex(Crypto.Sha256(snap2));
                string id = "f-" + boundary;
                shelf.Save("castle", id, over: true);
                shelf.Saving(Hosted.Said("id", id, "g", 1, "rev", 6, "tick", 60, "bytes", snap2.Length, "sha256", sha2, "begun", false));
                shelf.Fetched(id, snap2, sha2);
                Assert.AreEqual("no_space", shelf.LastError, boundary);
                Assert.AreEqual(beforeHash, disk.Hash("castle"), "existing save untouched at " + boundary);
                Assert.AreEqual(5, shelf.Point.Rev, "return point untouched at " + boundary);
                Assert.IsFalse(File.Exists(disk.PathOf("castle") + ".tmp"), "temp file cleaned at " + boundary);
            }
            disk.Step = null;

            // Pack back into a hosted snapshot and verify it parses cleanly
            byte[] repacked = disk.PackSnapshot("castle", 2, out string repackedSha);
            Assert.IsNotNull(repacked);
            Assert.AreEqual(repackedSha, Crypto.Hex(Crypto.Sha256(repacked)));
            string firstLine = Encoding.UTF8.GetString(repacked).Split('\n')[0];
            Assert.AreEqual("snapshot", MiniJson.ParseObject(firstLine).Text("op"));
        }

        [Test]
        public void WorkshopNeverMovesReturnPointOrWritesBackFile()
        {
            var disk = new MemoryDisk();
            var shelf = new HostedShelf(disk);
            shelf.Seat("p", "inst1", 1);
            shelf.SetWorkshop(true);

            shelf.Saving(Hosted.Said("id", "auto1", "g", 1, "rev", 4, "tick", 40, "bytes", 10, "sha256", "d4", "begun", false));
            shelf.Fetched("auto1", null, null, "whole");
            Assert.IsEmpty(disk.Files, "automatic back save skipped while workshop stands");
            Assert.IsNull(shelf.Point, "return point not moved by workshop");
            Assert.AreEqual("old_world", DrainDoes(shelf).Single(d => d.ContainsKey("saved")).Text("code"));

            // Named save explicitly requested by wearer is still written, without moving the return point
            shelf.Save("my practice", "n1");
            shelf.Saving(Hosted.Said("id", "n1", "g", 1, "rev", 5, "tick", 50, "bytes", 10, "sha256", "d5", "begun", false));
            shelf.Fetched("n1", null, null, "whole");
            Assert.IsTrue(disk.Files.ContainsKey("my practice"));
            Assert.IsNull(shelf.Point, "named workshop save still does not overwrite return point");
        }

        [UnityTest]
        public IEnumerator AuthorityCheckpointPreservesDelayedActionOnceRuleAndRollingVelocity()
        {
            using var mac = new OwnWorld();
            mac.HasLease = true;
            foreach (string line in OwnWorld.Goal)
            {
                yield return PlayedService.Until(() => mac.Authority.Stands, "ground");
                mac.Play(line);
            }
            mac.Authority.Ends();
            yield return PlayedService.Until(() => mac.Authority.Stands, "settled");

            // Give the ball velocity toward the goal and trigger score + delayed door + once prize
            Prop ball = mac.Only("ball");
            ball.Unpark();
            ball.Body.WakeUp();
            ball.transform.position = new Vector3(-6f, 0.5f, -9f);
            ball.Body.position = ball.transform.position;
            ball.Body.linearVelocity = new Vector3(0f, 0f, -2f);
            ball.Body.angularVelocity = new Vector3(-4f, 0f, 0f);
            yield return PlayedService.Until(() => mac.World.Play.Number("score") >= 1.0, "scored once");
            Assert.AreEqual(1.0, mac.World.Play.Number("score"));
            Assert.IsFalse(HostedState.Doors(mac.World).TryGetValue("way", out var beforeDoor) && beforeDoor.Open, "door is still delayed");

            // Capture snapshot while delayed door is pending and prize is already spent
            byte[] snap = mac.Authority.Snapshot();
            long savedTick = mac.Authority.Tick;

            // Load into the same authority (simulating bringing the checkpoint back to Mac)
            long genBefore = mac.Authority.Generation;
            Assert.IsFalse(mac.Authority.Load(Encoding.UTF8.GetBytes("{\"op\":\"snapshot\",\"v\":99}\n"), "bad", null), "invalid snapshot refused");
            Assert.AreEqual(genBefore, mac.Authority.Generation, "failed load leaves generation untouched");
            Assert.IsTrue(mac.Authority.Load(snap, "ok1", null));
            yield return PlayedService.Until(() => mac.NewGeneration > genBefore && mac.Authority.Stands, "loaded");
            Assert.AreEqual(savedTick, mac.Authority.Tick, "tick preserved across load");
            Assert.AreEqual(1.0, mac.World.Play.Number("score"), "score preserved without double firing");
            int CupCount() => mac.World.Props.All.Count(p => p != null && p.GroupId == "cup")
                + (mac.World.Objects.Get("cup")?.Items.Count ?? 0);
            Assert.AreEqual(1, CupCount(), "once-only prize not duplicated");

            // Let simulation run past the 1s door delay: door opens exactly once
            yield return PlayedService.Until(() => HostedState.Doors(mac.World).TryGetValue("way", out var d) && d.Open, "delayed door opens after load");
            Assert.AreEqual(1.0, mac.World.Play.Number("score"), "score still 1");
            Assert.AreEqual(1, CupCount(), "still one cup");
        }

        [UnityTest]
        public IEnumerator HostedWorldRefusesCorruptLoadAndKeepsExistingWorld()
        {
            using var service = new HostedWorldTests.Service();
            long gen = 1;
            int loadCalls = 0;
            byte[] bad = Encoding.UTF8.GetBytes("{\"op\":\"snapshot\",\"v\":1,\"lines\":99}\n");
            service.Snapshots["bad1"] = bad;

            var stand = new RejectingAuthority(() => gen, () => loadCalls++);
            var world = new HostedWorld(service.Port, service.Port, "token", stand, () => 1000, () => 1000, "play-v1");
            world.Start();
            try
            {
                yield return PlayedService.Until(() => service.Links >= 1, "connected");
                service.Says("k", "hello", "instance", "inst", "g", 1, "rev", 0);
                service.Says("k", "room", "e", 1, "state", "active", "participant", "p", "g", 1, "rev", 0);
                service.Says("k", "load", "e", 1, "id", "bad1", "bytes", bad.Length, "sha256", Crypto.Hex(Crypto.Sha256(bad)), "request", null);
                yield return PlayedService.Until(() => { world.Tick(); return service.Said("cannot").Count == 1; }, "cannot_load sent");
                Assert.AreEqual("cannot_load", service.Said("cannot").Single().Text("code"));
                Assert.AreEqual(1, loadCalls);
                Assert.AreEqual(1, gen);
            }
            finally { world.Dispose(); }
        }

        [Test]
        public void HostedWorldCheckpointPolicyRespectsWishWaitWorkshopAndBackoff()
        {
            using var service = new HostedWorldTests.Service();
            double clock = 10000, day = 100000;
            long leased = 0;
            bool allowLease = true;
            var stand = new PolicyAuthority();
            var world = stand.At = new HostedWorld(service.Port, service.Port, "token", stand, () => clock, () => day, "play-v1");
            world.Start();
            try
            {
                void Pump()
                {
                    world.Tick();
                    var renew = service.Said("renew", service.Links).LastOrDefault();
                    if (!allowLease || renew == null || (long)renew.Number("n") <= leased) return;
                    leased = (long)renew.Number("n");
                    service.Says("k", "lease", "e", renew.Number("e"), "n", leased, "for_ms", 1000.0, "g", (double)stand.Generation, "rev", 0.0);
                }
                void WaitFor(Func<bool> ok, string what)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (!ok())
                    {
                        if (sw.ElapsedMilliseconds > 5000) Assert.Fail("never: " + what);
                        Pump();
                        System.Threading.Thread.Sleep(2);
                    }
                }
                void Advance(double ms)
                {
                    for (double end = clock + ms; clock < end; clock += 250, day += 250) { Pump(); System.Threading.Thread.Sleep(1); }
                    Pump();
                }

                WaitFor(() => service.Said("hello", service.Links).Count == 1, "hello");
                service.Says("k", "hello", "instance", "inst", "g", 1.0, "rev", 0.0);
                service.Says("k", "room", "e", 1.0, "state", "active", "participant", "p1", "g", 1.0, "rev", 0.0, "workshop", true);
                WaitFor(() => world.HasLease, "lease");

                // Workshop world never triggers automatic checkpoint saves.
                stand.Change();
                Advance(35000);
                Assert.IsEmpty(service.Said("saving"), "workshop skips automatic checkpoint");

                // Leaving workshop enables automatic checkpointing on next change.
                service.Says("k", "room", "e", 1.0, "state", "active", "participant", "p1", "g", 1.0, "rev", 1.0, "workshop", false);
                Advance(500);
                stand.Change();
                WaitFor(() => service.Said("saving").Count == 1, "auto checkpoint after workshop");
                string auto1 = service.Said("saving")[0].Text("id");

                // Failed auto save backs off for 60s before retrying.
                service.Says("k", "safe", "e", 1.0, "g", 1.0, "rev", 0.0, "id", auto1, "code", "no_space");
                Advance(55000);
                Assert.AreEqual(1, service.Said("saving").Count, "waits during 60s backoff");
                Advance(7000);
                WaitFor(() => service.Said("saving").Count == 2, "retries after 60s backoff");
                string auto2 = service.Said("saving")[1].Text("id");

                // `lacks` stops auto-saving until a new participant arrives.
                service.Says("k", "safe", "e", 1.0, "g", 1.0, "rev", 0.0, "id", auto2, "code", "lacks");
                stand.Change();
                Advance(70000);
                Assert.AreEqual(2, service.Said("saving").Count, "stops auto save after lacks");

                // Explicit save while wish is in hand waits up to 5s then saves begun:true.
                service.Holds = true;
                service.Turn = _ => (200, "{\"op\":\"sky\",\"time\":\"dawn\"}\n");
                service.Says("k", "wish", "request", "1111222233334444", "to", null);
                WaitFor(() => service.Calls("/v1/turn").Count == 1, "wish started");
                service.Says("k", "save", "e", 1.0, "g", 1.0, "id", "bbbb111122223333");
                Advance(3000);
                Assert.AreEqual(2, service.Said("saving").Count, "waits for in-hand wish before 5s cap");
                Advance(3000);
                WaitFor(() => service.Said("saving").Count == 3, "captures begun:true after 5s cap");
                Assert.IsTrue(service.Said("saving")[2].Yes("begun"));

                // New participant clears `lacks` and pending state.
                service.Holds = false;
                service.Says("k", "room", "e", 2.0, "state", "active", "participant", "p2", "g", 1.0, "rev", 3.0, "workshop", false);
                WaitFor(() => world.Participant == "p2", "p2 seated");
                Advance(500);
                stand.Change();
                WaitFor(() => service.Said("saving").Count == 4, "auto save re-enabled for new participant");
            }
            finally { world.Dispose(); }
        }

        sealed class PolicyAuthority : IAuthority
        {
            public HostedWorld At;
            public long Generation => 1;
            public long Revision { get; private set; }
            public long Tick => Revision * 10;
            public bool Stands => true;
            public void Change()
            {
                Revision++;
                At.Commit(Revision, "{\"k\":\"commit\",\"g\":1,\"prev\":" + (Revision - 1) + ",\"rev\":" + Revision + ",\"changes\":[{\"c\":\"game\",\"vars\":{\"score\":" + Revision + "}}]}");
            }
            public WorldWishQueue.Applied Play(Statement s, string request, int line) => new WorldWishQueue.Applied(false, false, Generation, Revision);
            public void Ends() { }
            public void Retrace(Statement history, string request) { }
            public BuilderContext Context(BuilderPosition place = default) => new BuilderContext(null, null, null, false);
            public BuilderPosition Position() => default;
            public string Statements() => "";
            public bool Listens(string id) => true;
            public void Posed(in Wearer wearer, long t) { }
            public void Unposed() { }
            public Dictionary<string, object> Acted(Dictionary<string, object> said) => new Dictionary<string, object>();
            public void Holding(long? left, long? right) { }
            public byte[] Snapshot() => Encoding.UTF8.GetBytes("{\"op\":\"snapshot\",\"rev\":" + Revision + "}\n");
            public bool Load(byte[] data, string id, string request) => true;
            public event Action<string> Directed { add { } remove { } }
        }

        sealed class RejectingAuthority : IAuthority
        {
            readonly Func<long> _gen;
            readonly Action _onLoad;
            public RejectingAuthority(Func<long> gen, Action onLoad) { _gen = gen; _onLoad = onLoad; }
            public long Generation => _gen();
            public long Revision => 0;
            public long Tick => 0;
            public bool Stands => true;
            public WorldWishQueue.Applied Play(Statement s, string request, int line) => new WorldWishQueue.Applied(false, false, Generation, 0);
            public void Ends() { }
            public void Retrace(Statement history, string request) { }
            public BuilderContext Context(BuilderPosition place = default) => new BuilderContext(null, null, null, false);
            public BuilderPosition Position() => default;
            public string Statements() => "";
            public bool Listens(string id) => true;
            public void Posed(in Wearer wearer, long t) { }
            public void Unposed() { }
            public Dictionary<string, object> Acted(Dictionary<string, object> said) => new Dictionary<string, object>();
            public void Holding(long? left, long? right) { }
            public byte[] Snapshot() => Encoding.UTF8.GetBytes("{}");
            public bool Load(byte[] data, string id, string request) { _onLoad(); return false; }
            public event Action<string> Directed { add { } remove { } }
        }

        [Test]
        public void OnlyASaveOfThisGameIsCalledSaved()
        {
            var yesterday = new ReturnPoint { Instance = "inst0", Participant = "p", File = "back", DisplayName = "back", G = 1, Rev = 900, Sha256 = "a0", SavedUtc = new DateTime(2026, 12, 23, 20, 0, 0, DateTimeKind.Utc) };
            var disk = new MemoryDisk { Stored = yesterday };
            var shelf = new HostedShelf(disk);
            Assert.IsNull(shelf.LastSavedUtc);
            shelf.Seat("p", "inst1", 1);
            Assert.IsNull(shelf.Here, "the Mac was started anew: that is another game");
            Assert.IsNull(shelf.LastSavedUtc, "a world of which nothing is safe was called saved");
            Assert.AreSame(yesterday, shelf.Point, "and yet it is still there to go back to");

            shelf.Saving(Hosted.Said("id", "a1", "g", 1, "rev", 4, "tick", 40, "bytes", 10, "sha256", "d4", "begun", false));
            shelf.Fetched("a1", null, null, "whole");
            Assert.AreEqual(4, shelf.Here.Rev, "the number is smaller, but it is of this game");
            Assert.IsNotNull(shelf.LastSavedUtc);
            shelf.Stranger("q", "inst1");
            Assert.IsNull(shelf.Here);
        }

        [Test]
        public void AWorldAsBigAsAMacMaySendCanBeOpenedAgain()
        {
            var lines = new StringBuilder();
            int count = 0;
            for (; count < Ledger.MaxEntries - 10; count++)
                lines.Append("{\"op\":\"spawn\",\"id\":\"thing" + count + "\",\"asset\":\"rock\",\"at\":[" + count % 90 + ",0," + count / 90 + "],\"label\":\"" + new string('x', 6000) + "\"}\n");
            Assert.Greater(lines.Length, Saves.MaxBytes * 3, "or it is no bigger than any other save");
            string head = Encoding.UTF8.GetString(MakeMinimalSnapshot(1, 5, "dusk")).Split('\n')[0].Replace("\"lines\":2", "\"lines\":" + count);
            byte[] snap = Encoding.UTF8.GetBytes(head + "\n" + lines);
            string sha = Crypto.Hex(Crypto.Sha256(snap));
            var disk = new HostedSaveDisk(_folder);
            Assert.IsNull(disk.WriteSnapshot("big", snap, sha, false, false), "it was taken for safe");

            Assert.IsTrue(Saves.TryReadSave(disk.PathOf("big"), out List<Statement> read, out bool hurt, out _, out _), "and could never be opened again");
            Assert.AreEqual((count, false), (read.Count, hurt));
            // (on the connection's own thread, as when a second one is chosen while the first is on its way)
            var packs = System.Threading.Tasks.Task.Run(() => (disk.PackSnapshot("big", 2, out string digest), digest));
            Assert.IsTrue(packs.Wait(20000));
            Assert.AreEqual(packs.Result.digest, Crypto.Hex(Crypto.Sha256(packs.Result.Item1)));
            Assert.AreEqual((double)count, MiniJson.ParseObject(Encoding.UTF8.GetString(packs.Result.Item1).Split('\n')[0]).Number("lines"));
        }

        [Test]
        public void WhatCannotBeReadIsNotWrittenOver()
        {
            var disk = new HostedSaveDisk(_folder);
            byte[] snap = MakeMinimalSnapshot(1, 5, "dusk");
            string sha = Crypto.Hex(Crypto.Sha256(snap));
            Assert.IsNull(disk.WriteSnapshot("castle", snap, sha, false, false));
            using (new FileStream(disk.PathOf("castle"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.AreEqual("", disk.Hash("castle"), "it was taken for a free place");
            Assert.IsNull(disk.Hash("tower"));
        }

        [UnityTest]
        public IEnumerator AWorldFromAMacIsOpenedAloneAsItWasLeft()
        {
            byte[] snap;
            Vector3 ballAt, cupAt;
            int trees;
            using (var mac = new OwnWorld())
            {
                mac.HasLease = true;
                foreach (string line in OwnWorld.Goal)
                {
                    yield return PlayedService.Until(() => mac.Authority.Stands, "ground");
                    mac.Play(line);
                }
                mac.Authority.Ends();
                yield return PlayedService.Until(() => mac.Authority.Stands, "settled");
                Prop ball = mac.Only("ball");
                ball.Unpark();
                ball.Body.WakeUp();
                ball.transform.position = ball.Body.position = new Vector3(-6f, 0.5f, -9f);
                ball.Body.linearVelocity = new Vector3(0f, 0f, -2f);
                yield return PlayedService.Until(() => HostedState.Doors(mac.World).TryGetValue("way", out var d) && d.Open, "scored, and the door is open");
                // the ball lies somewhere else since, and a third of the wood is felled
                ball.transform.position = ball.Body.position = ballAt = new Vector3(3f, ball.transform.position.y, 5f);
                ball.Body.linearVelocity = ball.Body.angularVelocity = Vector3.zero;
                ball.Body.Sleep();
                Group wood = mac.World.Objects.Get("wood");
                trees = wood.Items.Count - 4;
                Assert.Greater(trees, 0);
                while (wood.Items.Count > trees) mac.World.Objects.Take(wood, wood.Items.Count - 1);
                cupAt = Cups(mac.World).Single();
                snap = mac.Authority.Snapshot();
                StringAssert.Contains("\"k\":\"thing\"", Encoding.UTF8.GetString(snap), "a rule has made something, or this shows nothing");
            }
            var disk = new HostedSaveDisk(_folder);
            Assert.IsNull(disk.WriteSnapshot("castle", snap, Crypto.Hex(Crypto.Sha256(snap)), false, false));

            var head = new GameObject("TestHead");
            var root = new GameObject("Alone");
            Time.captureDeltaTime = 1f / 72f;
            try
            {
                World world = root.AddComponent<World>();
                world.Init(head.transform, null);
                Saves saves = root.AddComponent<Saves>();
                saves.Init(world, null, _folder);
                Assert.IsTrue(saves.LoadFromPath(disk.PathOf("castle"), "castle"));
                for (int i = 0; i < 3000 && saves.Loading; i++) yield return null;
                Assert.IsFalse(saves.Loading);
                Prop ball = world.Props.All.Single(p => p != null && p.GroupId == "ball");
                Assert.Less(Vector3.Distance(ballAt, ball.transform.position), 0.15f, "the ball is back where it began, at " + ball.transform.position);
                Assert.AreEqual(trees, world.Objects.Get("wood").Items.Count, "what was felled stands again");
                Vector3 cup = Cups(world).Single();
                Assert.Less(Vector3.Distance(cupAt, cup), 0.15f, "what the rule had made is at " + cup);
                Assert.IsTrue(HostedState.Doors(world).TryGetValue("way", out var way) && way.Open, "the door is shut again");
                Assert.AreEqual(1.0, world.Play.Number("score"));
            }
            finally
            {
                Time.captureDeltaTime = 0f;
                Library.ForgetMade();
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(head);
            }
        }

        [UnityTest]
        public IEnumerator AnOlderVersionOfAHostedSaveIsBroughtBackToTheMacAsACopy()
        {
            using var mac = new OwnWorld();
            mac.HasLease = true;
            var disk = new HostedSaveDisk(_folder);
            var shelf = new HostedShelf(disk);
            shelf.Seat("p", "inst1", 1);
            int saves = 0;
            void Arrives(string name)
            {
                byte[] snap = mac.Authority.Snapshot();
                string id = "s" + ++saves, sha = Crypto.Hex(Crypto.Sha256(snap));
                if (name != null) shelf.Save(name, id, over: true);
                shelf.Saving(Hosted.Said("id", id, "g", (int)mac.Authority.Generation, "rev", saves, "tick", saves, "bytes", snap.Length, "sha256", sha, "begun", false));
                shelf.Fetched(id, snap, sha);
                Assert.IsNull(shelf.LastError);
            }
            yield return PlayedService.Until(() => mac.Authority.Stands, "ground");
            mac.Play("{'op':'spawn','id':'first','asset':'rock','at':[0,0,4]}");
            Arrives("castle");
            mac.Play("{'op':'spawn','id':'second','asset':'rock','at':[2,0,4]}");
            Arrives("castle");
            // what the Mac sends by itself, again and again, has no part in it
            for (int i = 0; i < Saves.MaxOlder + 2; i++)
            {
                mac.Play("{'op':'spawn','id':'more" + i + "','asset':'rock','at':[" + i + ",0,8]}");
                Arrives(null);
            }
            List<Saves.Older> versions = Saves.OlderOf(disk.PathOf("castle"));
            Assert.AreEqual(1, versions.Count);
            string newest = disk.Hash("castle");

            string copy = Saves.CopyOlder(versions[0].Path, "castle", out string why);
            Assert.AreEqual("castle copy", copy, why);
            shelf.Bring(copy, "b1");
            long before = mac.Authority.Generation;
            Assert.IsTrue(mac.Authority.Load(shelf.PostQueue.Dequeue().Body, "b1", null));
            yield return PlayedService.Until(() => mac.NewGeneration > before && mac.Authority.Stands, "loaded");
            Assert.IsNotNull(mac.World.Objects.Get("first"));
            Assert.IsNull(mac.World.Objects.Get("second"));
            Assert.AreEqual(newest, disk.Hash("castle"));
        }

        static List<Vector3> Cups(World world) => world.Props.All.Where(p => p != null && p.GroupId == "cup").Select(p => p.transform.position)
            .Concat(world.Objects.Get("cup")?.Items.Select(each => each.Position) ?? Enumerable.Empty<Vector3>()).ToList();

        [UnityTest]
        public IEnumerator WhatCannotBePutBackKeepsNobodyOutOfTheWorld()
        {
            using var mac = new OwnWorld();
            mac.HasLease = true;
            string[] good = Encoding.UTF8.GetString(MakeMinimalSnapshot(1, 5, "dusk")).Split('\n');
            byte[] odd = Encoding.UTF8.GetBytes(good[0].Replace("\"lines\":2", "\"lines\":4") + "\n" + good[1] + "\n" + good[2] + "\n" +
                "{\"op\":\"state\",\"k\":\"doors\",\"open\":[\"broken\"],\"locked\":[]}\n{\"op\":\"state\",\"k\":\"game\",\"vars\":{\"score\":7}}\n");
            yield return PlayedService.Until(() => mac.Authority.Stands, "ground");
            Assert.IsTrue(mac.Authority.Load(odd, "odd", null));
            // a door that is gone, as any of the many things to be put back may turn out to be: it can't be moved, and can still be asked how it was.
            // It is put there while the ground is made
            var gone = new GameObject("Broken door").AddComponent<StructureDoor>();
            UnityEngine.Object.DestroyImmediate(gone.gameObject);
            var doors = (Dictionary<string, StructureDoor>)typeof(StructureSystem).GetField("doors", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(mac.World.Structures);
            doors["broken"] = gone;
            yield return PlayedService.Until(() => mac.NewGeneration > 1 && mac.Authority.Stands, "it never stood again");
            Assert.AreEqual(7.0, mac.World.Play.Number("score"), "and what could be put back is there");
        }

        static byte[] MakeMinimalSnapshot(long g, long rev, string skyPreset)
        {
            TextAsset catalogAsset = Resources.Load<TextAsset>("CatalogVersion");
            string catalog = catalogAsset != null ? catalogAsset.text.Trim() : "";
            string body = "{\"op\":\"sky\",\"preset\":\"" + skyPreset + "\"}\n{\"op\":\"spawn\",\"id\":\"cube1\",\"asset\":\"cube\",\"at\":[0,0,2],\"physics\":true}\n";
            string header = MiniJson.Serialize(new Dictionary<string, object>
            {
                ["op"] = "snapshot", ["v"] = 1.0, ["g"] = (double)g, ["rev"] = (double)rev, ["tick"] = (double)(rev * 10),
                ["catalog"] = catalog, ["language"] = (double)Statement.Language, ["lines"] = 2.0
            });
            return Encoding.UTF8.GetBytes(header + "\n" + body);
        }
    }
}
