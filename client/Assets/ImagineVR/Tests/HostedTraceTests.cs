using System.Collections.Generic;
using System.Globalization;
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
            trace.Keep();           // (what went well is held, and written only around trouble)
            Dictionary<string, object>[] lines = Lines(trace);
            Assert.IsTrue(lines.All(each => each.Text("severity") == "info"), "what went well is no warning");
            Dictionary<string, object> example = MiniJson.ParseObject((string)((List<object>)Said.Under("logs").Values.First())[2]);
            CollectionAssert.AreEquivalent(example.Keys, lines[1].Keys);
            Assert.AreEqual(new object[] { 2.0, "1.0.0-test", Game, "headset", trace.Process, 1.0, Game + "-" + trace.Process + "-1", 41209.3, "session", "link", "info" },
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
                lines.Where(each => each.Text("event") == "dropped").Select(each => (each.Under("details").Text("why"), each.Under("details").Number("count").Value)).OrderBy(each => each.Item1).ToArray());
            string all = File.ReadAllText(Directory.GetFiles(_folder).Single());
            foreach (string never in new[] { "somebody", "192.168", "042137" }) StringAssert.DoesNotContain(never, all);
        }

        // ------------------------------------------------------------------ what is worth writing (#323)

        /// <summary>`["many", ms, count, event, details]` is that many, a millisecond apart.</summary>
        static IEnumerable<List<object>> Steps(Dictionary<string, object> of, string name)
        {
            foreach (List<object> step in (List<object>)of.Get(name))
            {
                if (!(step[0] is "many")) { yield return step; continue; }
                for (int i = 0; i < (double)step[2]; i++) yield return new List<object> { (double)step[1] + i, step[3], step[4] };
            }
        }

        static TraceLine Told(List<object> step)
        {
            var more = step.Count > 3 ? (Dictionary<string, object>)step[3] : new Dictionary<string, object>();
            var line = new TraceLine
            {
                At = (double)step[0], Event = (string)step[1], Details = new Dictionary<string, object>((Dictionary<string, object>)step[2]), Request = more.Text("request"), Action = (long?)more.Number("action")
            };
            line.Json = "{\"monotonic_ms\":" + line.At.ToString(CultureInfo.InvariantCulture) + ",\"event\":\"" + line.Event + "\",\"details\":" + MiniJson.Serialize(line.Details) + "}";
            return line;
        }

        static IEnumerable<TestCaseData> Cases(string of) =>
            ((List<object>)Said.Get(of)).Cast<Dictionary<string, object>>().Select(each => new TestCaseData(each).SetName(of + ": " + each.Text("why").Replace('.', ',')));

        static IEnumerable<TestCaseData> Keeping => Cases("keeping");
        static IEnumerable<TestCaseData> OnTheDisk => Cases("held");

        [TestCaseSource(nameof(Keeping))]
        public void WhatIsWrittenIsAsTheOthersWriteIt(Dictionary<string, object> said)
        {
            var keeper = new TraceKeeper();
            var written = new List<TraceLine>();
            foreach (List<object> step in Steps(said, "in"))
                written.AddRange(step[0] switch
                {
                    "tick" => keeper.Tick((double)step[1]), "keep" => keeper.Keep((double)step[1]), "close" => keeper.Close((double)step[1]), _ => keeper.Takes(Told(step))
                });
            List<List<object>> wanted = Steps(said, "out").ToList();
            Assert.AreEqual(wanted.Select(each => each[0] + " " + each[1]).ToArray(), written.Select(each => each.At + " " + each.Event).ToArray());
            for (int i = 0; i < wanted.Count; i++)
                foreach (KeyValuePair<string, object> detail in (Dictionary<string, object>)wanted[i][2])
                    Assert.AreEqual(MiniJson.Serialize(detail.Value), MiniJson.Serialize(written[i].Details.Get(detail.Key)), written[i].At + " " + written[i].Event + " " + detail.Key);
        }

        [TestCase(10)]
        [TestCase(5000)]
        public void WhatIsHeldInMemoryHasALimit(int bytes)
        {
            var keeper = new TraceKeeper();
            for (int i = 0; i < 2000; i++)
                Assert.IsEmpty(keeper.Takes(new TraceLine { Event = "applied", At = i, Details = new Dictionary<string, object> { ["changes"] = 1L }, Json = new string('x', bytes) }));
            Assert.AreEqual(bytes == 10 ? TraceKeeper.MostHeld : TraceKeeper.MostHeldBytes / bytes, keeper.Held);
            Assert.LessOrEqual(keeper.HeldBytes, TraceKeeper.MostHeldBytes);
            Assert.AreEqual(1999, keeper.Keep(2000).Last().At, "the oldest go first");
        }

        // ------------------------------------------------------------------ what a crash leaves

        [TestCaseSource(nameof(OnTheDisk))]
        public void WhatAWriterHasOnTheDiskIsAsTheOthersHaveIt(Dictionary<string, object> said)
        {
            var keeper = new TraceKeeper();
            var files = new HeldFiles(_folder, Game, "headset", Game);
            foreach (List<object> step in Steps(said, "in"))
            {
                if (step[0] is "away") files.Away();
                else if (step[0] is "close")
                {
                    keeper.Close((double)step[1]);
                    files.Flush();
                    files.Remove();
                    continue;
                }
                else
                {
                    TraceLine told = step[0] is "tick" ? null : Told(step);
                    if ((told == null ? keeper.Tick((double)step[1]) : keeper.Takes(told)).Any(each => each.Event == "health")) files.Summed();
                    if (told != null) files.Told(told.At, told.Json);
                }
                files.Flush();          // after each, as a writer may at any moment
            }
            foreach (string name in new[] { "a", "b" })
                Assert.AreEqual(said.Get(name) is List<object> all ? all.Cast<List<object>>().Select(each => string.Join(" ", each)).ToArray() : null, Left(Game, Game, name), name);
        }

        /// <summary>What is in one of the two files, as the cases say it, or null.</summary>
        string[] Left(string game, string process, string name)
        {
            string path = Path.Combine(_folder, "held-" + game + "-headset-" + process + "-" + name + ".ndjson");
            return !File.Exists(path) ? null : Hosted.Peeks(path).Select(MiniJson.ParseObject).Select(each => each.Number("h") + " "
                + (each.Under("line") is Dictionary<string, object> line ? line.Number("monotonic_ms") + " " + line.Text("event") : each.Yes("summed") ? "summed" : each.Yes("away") ? "away" : "?")).ToArray();
        }

        /// <summary>The thread has done all that it was told so far.</summary>
        static void Waits(System.Func<bool> until)
        {
            for (int i = 0; i < 300 && !until(); i++) System.Threading.Thread.Sleep(10);
            Assert.IsTrue(until());
        }

        [Test]
        public void ACalmGameIsAFewLinesAndACrashWouldLeaveAllOfThem()
        {
            HeadsetTrace trace = Writes();
            trace.Write("link", 1, 0, null, null, "what", "open");
            for (int i = 1; i <= 90; i++)
            {
                _now += 1.0;
                trace.Write("sample", 1, 3, 7, null, "frames", 72, "slow_frames", 0, "late_ms", 0.5);
                trace.Tick();
            }
            string[] a = null, b = null;
            // the first and 59 samples; then the other file, with 31 and that the first minute has been told
            Waits(() => (a = Left(Game, trace.Process, "a"))?.Length == 60 && (b = Left(Game, trace.Process, "b"))?.Length == 32);
            StringAssert.EndsWith("link", a[0]);
            Assert.AreEqual(1, b.Count(each => each.EndsWith("summed")));
            trace.Away();
            Waits(() => Left(Game, trace.Process, "b").Last().EndsWith("away"));
            string left = Hosted.Peeks(Directory.GetFiles(_folder, "held-*-b.ndjson").Single())[0];
            Hosted.Has(MiniJson.ParseObject(left).Under("line"), "schema_version", 2, "world_generation", 3, "revision", 7);
            StringAssert.DoesNotContain("sequence", left);

            Dictionary<string, object>[] lines = Lines(trace);
            Assert.AreEqual(new[] { "link", "health", "health" }, lines.Select(each => each.Text("event")).ToArray());
            Assert.AreEqual(new[] { 1.0, 2.0, 3.0 }, lines.Select(each => each.Number("sequence").Value).ToArray());
            Hosted.Has(lines[1].Under("details"), "seconds", 60, "frames", 60 * 72, "late_ms", 0.5);
            Hosted.Has(lines[2].Under("details"), "seconds", 30);
            Assert.IsEmpty(Directory.GetFiles(_folder, "held-*"), "it was closed, and has left nothing");
        }

        [Test]
        public void AnotherGameBeginsAnewAndTheOneBeforeIsClosed()
        {
            const string other = "5c0f9a1be2d34877";
            HeadsetTrace trace = Writes();
            trace.Write("sample", 1, 0, null, null, "frames", 72);
            trace.Tick();
            Waits(() => Left(Game, trace.Process, "a") != null);
            trace.Game(Game);           // (as after each time the line broke)
            trace.Write("sample", 1, 0, null, null, "frames", 72);
            trace.Game(other);
            trace.Write("sample", 1, 0, null, null, "frames", 60);
            trace.Tick();
            Waits(() => Left(other, trace.Process, "a") != null && Left(Game, trace.Process, "a") == null);
            Hosted.Has(Lines(trace).Single().Under("details"), "seconds", 2, "frames", 144);
            Hosted.Has(Lines(trace, other).Single().Under("details"), "seconds", 1, "frames", 60);
        }

        [Test]
        public void TheServiceSaysThatThereIsTroubleAndTheHeadsetWritesWhatItHeld()
        {
            HeadsetTrace trace = Writes();
            var mac = new PlainMac(trace);
            mac.LetsIn("recovering");
            trace.Write("applied", 1, 3, 1, null, "changes", 2, "bytes", 20);
            mac.Says("k", "keep");
            trace.Write("applied", 1, 3, 2, null, "changes", 3, "bytes", 30);
            Assert.AreEqual(2, Lines(trace).Count(each => each.Text("event") == "applied"));
        }

        [Test]
        public void WhatACrashLeftIsKeptUntilItsGameGoes()
        {
            Directory.CreateDirectory(_folder);
            for (int i = 0; i < 22; i++)
                foreach (string name in new[] { "trace-" + i.ToString("x16") + "-headset-aaaaaaaaaaaaaaaa.ndjson", "held-" + i.ToString("x16") + "-headset-aaaaaaaaaaaaaaaa-a.ndjson" })
                {
                    File.WriteAllText(Path.Combine(_folder, name), "{}\n");
                    File.SetLastWriteTimeUtc(Path.Combine(_folder, name), System.DateTime.UtcNow.AddHours(i - 30));
                }
            HeadsetTrace trace = Writes();
            trace.Write("asked", 1, 0, null, null);
            Lines(trace);
            Assert.AreEqual(19, Directory.GetFiles(_folder, "held-*").Length);
            Assert.AreEqual(20, Directory.GetFiles(_folder, "trace-*").Length);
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
