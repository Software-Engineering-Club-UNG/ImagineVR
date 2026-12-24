using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace ImagineVR.Tests
{
    /// <summary>What the headset writes down of a hosted game: docs/hosted-play.md, "Traces" (#305).</summary>
    public sealed class HostedTraceTests
    {
        static readonly Dictionary<string, object> Said = Hosted.Shared("hosted-trace");
        const string Game = "5c0f9a1be2d34876";
        string _folder;
        double _now;

        [SetUp]
        public void Begin()
        {
            _folder = Path.Combine(ImagineApp.Data, "trace-tests");
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
            _now = 41.2093;
        }

        [TearDown]
        public void End() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

        HeadsetTrace Writes(string game = Game)
        {
            var trace = new HeadsetTrace(_folder, "1.0.0-test", () => _now);
            trace.Game(game);
            return trace;
        }

        Dictionary<string, object>[] Lines(HeadsetTrace trace, string game = Game)
        {
            trace.Dispose();
            return File.ReadAllLines(Path.Combine(_folder, "trace-" + game + "-headset-" + trace.Process + ".ndjson")).Select(MiniJson.ParseObject).ToArray();
        }

        [Test]
        public void ItHasTheEventsOfTheContractAndNoOthers()
        {
            Dictionary<string, object> events = Said.Under("events");
            string[] mine = events.Keys.Where(each => ((List<object>)events.Under(each).Get("by")).Contains("headset")).ToArray();
            CollectionAssert.AreEquivalent(mine, HeadsetTrace.Events.Keys);
            foreach (string each in mine)
            {
                Assert.AreEqual(events.Under(each).Text("category"), HeadsetTrace.Events[each].Category);
                CollectionAssert.AreEquivalent((List<object>)events.Under(each).Get("details"), HeadsetTrace.Events[each].Details, each);
            }
        }

        [Test]
        public void ALineIsAsInTheExample()
        {
            HeadsetTrace trace = Writes();
            trace.Write("link", 1, 0, null, null, "what", "open", "code", null);
            _now += 0.0339;
            trace.Write("applied", 1, 3, 0, null, "changes", 212, "bytes", 48120);
            trace.Write("confirmed", 1, 3, 1, 12, "do", "grab", "code", "done");
            Dictionary<string, object>[] lines = Lines(trace);
            Dictionary<string, object> example = MiniJson.ParseObject((string)((List<object>)Said.Under("logs").Values.First())[2]);
            CollectionAssert.AreEquivalent(example.Keys, lines[1].Keys);
            Assert.AreEqual(new object[] { 1.0, "1.0.0-test", Game, "headset", trace.Process, 1.0, Game + "-" + trace.Process + "-1", 41209.3, "session", "link", "info" },
                new[] { "schema_version", "build_id", "session_id", "device_role", "process_id", "sequence", "event_id", "monotonic_ms", "category", "event", "severity" }.Select(each => lines[0].Get(each)).ToArray());
            Assert.AreEqual(41243.2, lines[1].Number("monotonic_ms"));
            Hosted.Has(lines[1], "world_generation", 3, "revision", 0);
            Hosted.Has(lines[1].Under("details"), "changes", 212, "bytes", 48120);
            Assert.AreEqual(12.0, lines[2].Number("action"));
            StringAssert.IsMatch(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$", lines[0].Text("timestamp_utc"));
        }

        [Test]
        public void AnActionIsWrittenDownByTheNumberThatItGets()
        {
            HeadsetTrace trace = Writes();
            var mac = new PlainMac(trace);
            mac.LetsIn("recovering");       // an app that was opened again, and doesn't know how far it had counted
            mac.Goes(0.3);
            mac.Announces(3, 43);
            mac.Fetches(PlainMac.World);
            mac.Shows();
            mac.Says("k", "room", "state", "active", "why", null, "left_ms", null, "g", 3, "rev", 43, "tick", 5);
            mac.Seat.Act("grab", null, mac.Now);
            mac.Goes(0.0);
            mac.Says("k", "outcome", "g", 3, "a", mac.Last("act").Number("a"), "code", "missing", "rev", null, "from", 18);
            mac.Says("k", "outcome", "g", 3, "a", 18, "code", "done", "rev", 44);
            Assert.AreEqual(new[] { "input 18", "confirmed 18" }, Lines(trace).Where(each => each.Get("action") != null).Select(each => each.Text("event") + " " + each.Number("action")).ToArray());
        }

        [Test]
        public void WhatHasNoPlaceInItIsLeftOutAndCounted()
        {
            HeadsetTrace trace = Writes();
            trace.Write("link", 1, 0, null, null, "what", "A name of somebody", "address", "192.168.1.20");
            trace.Write("secret", 1, 0, null, null, "code", "042137");
            trace.Write("sample", 1, 0, null, null, "late_ms", double.NaN, "frames", 72);
            trace.TellLost(1);
            Dictionary<string, object>[] lines = Lines(trace);
            Assert.AreEqual(0, lines[0].Under("details").Count);
            Assert.AreEqual(1, lines[1].Under("details").Count);
            Assert.AreEqual(new[] { ("bad_value", 2.0), ("unknown_event", 1.0), ("unknown_field", 1.0) },
                lines.Skip(2).Select(each => (each.Under("details").Text("why"), each.Under("details").Number("count").Value)).OrderBy(each => each.Item1).ToArray());
            string all = File.ReadAllText(Directory.GetFiles(_folder).Single());
            foreach (string never in new[] { "somebody", "192.168", "042137" }) StringAssert.DoesNotContain(never, all);
        }

        [Test]
        public void TwentyGamesAreKeptAndNothingElseIsTouched()
        {
            Directory.CreateDirectory(_folder);
            for (int i = 0; i < 22; i++)
            {
                string path = Path.Combine(_folder, "trace-" + i.ToString("x16") + "-headset-aaaaaaaaaaaaaaaa.ndjson");
                File.WriteAllText(path, "{}\n");
                File.SetLastWriteTimeUtc(path, System.DateTime.UtcNow.AddHours(i - 30));
            }
            File.WriteAllText(Path.Combine(_folder, "session-20260101-000000.ndjson"), "{}\n");
            HeadsetTrace trace = Writes();
            trace.Write("asked", 1, 0, null, null);
            Lines(trace);
            string[] left = Directory.GetFiles(_folder, "trace-*").Select(Path.GetFileName).OrderBy(each => each).ToArray();
            Assert.AreEqual(20, left.Length);
            StringAssert.Contains(3.ToString("x16"), left[0], "the oldest go first");
            Assert.IsTrue(File.Exists(Path.Combine(_folder, "session-20260101-000000.ndjson")));
        }

        [Test]
        public void ADiskThatDoesNotTakeItCostsALineAndNotTheGame()
        {
            Directory.CreateDirectory(ImagineApp.Data);
            File.WriteAllText(_folder, "this is a file, and no folder can be there");
            HeadsetTrace trace = Writes();
            for (int i = 0; i < 2000; i++) trace.Write("sample", 1, 0, null, null, "frames", 72);
            trace.Dispose();
            Assert.IsTrue(File.Exists(_folder));
            File.Delete(_folder);
        }
    }
}
