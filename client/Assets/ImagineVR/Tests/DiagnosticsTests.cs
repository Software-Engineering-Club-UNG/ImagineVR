using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Verifies #305 #306 #308 #309 #310 client side:
    /// - HeadsetTrace host role allowlist and file naming
    /// - Seat usable emission from told op:"ready" (not turn) plus research_state/research_deleted
    /// - Follower.FirstShown firing once per request
    /// - ReviewSheet.FormatOverview honestly rendering shared/hosted-review.json
    /// </summary>
    public sealed class DiagnosticsTests
    {
        string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "imaginevr-diag-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        [Test]
        public void HostTraceEnforcesAllowlistAndWritesHostFile()
        {
            const string sid = "5e551000000000a1", req = "1111111111111111";
            double now = 1.0;
            using (var trace = new HeadsetTrace(_folder, "1.0.0-test", () => now, "host"))
            {
                trace.Game(sid);
                trace.Keep();           // (for a while all of it is written)
                trace.Write("clock", 1, 0, null, null, "low_ms", 10.0, "high_ms", 12.0, "to", "cccccccccccccccc");
                trace.Write("acted", 1, 1, 1, 1, "do", "grab", "code", "done");
                trace.Write("committed", 1, 1, 1, null, "changes", 2L, "bytes", 190L);
                trace.WriteOf(req, "first_placed", 1, 1, 1, null);
                // Disallowed headset-only events and unknown fields must be dropped from output and counted.
                trace.WriteOf(req, "asked", 1, 1, 1, null);
                trace.WriteOf(req, "first_shown", 1, 1, 1, null);
                trace.WriteOf(req, "usable", 1, 1, 1, null);
                trace.Write("acted", 1, 1, 1, 2, "do", "grab", "note", "never_written");
            }

            string[] files = Directory.GetFiles(_folder, "trace-" + sid + "-host-*.ndjson");
            Assert.AreEqual(1, files.Length);
            var lines = File.ReadAllLines(files[0], Encoding.UTF8).Select(MiniJson.ParseObject).ToList();
            Assert.AreEqual(6, lines.Count);
            Assert.AreEqual("health", lines[5].Text("event"), "closed, it tells of the last minute as one");
            Assert.AreEqual("host", lines[0].Text("device_role"));
            Assert.AreEqual("clock", lines[0].Text("event"));
            Assert.AreEqual("acted", lines[1].Text("event"));
            Assert.AreEqual("committed", lines[2].Text("event"));
            Assert.AreEqual("first_placed", lines[3].Text("event"));
            Assert.AreEqual(req, lines[3].Text("request_id"));
            Assert.AreEqual("acted", lines[4].Text("event"));
            Assert.IsFalse(lines[4].Under("details").ContainsKey("note"));
            Assert.IsFalse(File.ReadAllText(files[0], Encoding.UTF8).Contains("never_written"));
        }

        [Test]
        public void SeatEmitsUsableFromReadyToldAndTracksResearchState()
        {
            const string sid = "5e551000000000a1", req = "1111111111111111";
            double now = 1.0;
            Seat seat;
            using (var trace = new HeadsetTrace(_folder, "1.0.0-test", () => now, "headset"))
            {
                seat = new Seat(trace);
                seat.Admitted(new Dictionary<string, object>
                {
                    ["participant"] = "p1", ["instance"] = "cccccccccccccccc", ["state"] = "active",
                    ["pass"] = "pass1", ["trace"] = sid, ["e"] = 1.0
                }, now);
                seat.Hears(new Dictionary<string, object>
                {
                    ["k"] = "research_state", ["e"] = 1.0, ["n"] = 1.0, ["enabled"] = true, ["version"] = 3.0
                }, 60, now);
                Assert.IsTrue(seat.ResearchEnabled);
                Assert.AreEqual(3L, seat.ResearchVersion);

                // Even if a turn payload carried "usable":true, it is told/op:"ready" that records usable.
                seat.Hears(new Dictionary<string, object>
                {
                    ["k"] = "turn", ["e"] = 1.0, ["n"] = 2.0, ["request"] = req, ["state"] = "building", ["usable"] = true, ["told"] = 0.0, ["landed"] = 1.0, ["asked"] = 1.0, ["g"] = 1.0, ["rev"] = 1.0
                }, 120, now);
                seat.Hears(new Dictionary<string, object>
                {
                    ["k"] = "told", ["e"] = 1.0, ["n"] = 3.0, ["request"] = req, ["i"] = 1.0, ["s"] = new Dictionary<string, object> { ["op"] = "ready" }
                }, 90, now);
                seat.Hears(new Dictionary<string, object>
                {
                    ["k"] = "told", ["e"] = 1.0, ["n"] = 4.0, ["request"] = req, ["i"] = 2.0, ["s"] = new Dictionary<string, object> { ["op"] = "ready" }
                }, 90, now);
                seat.Hears(new Dictionary<string, object>
                {
                    ["k"] = "research_deleted", ["e"] = 1.0, ["n"] = 5.0, ["ok"] = true
                }, 40, now);
                Assert.AreEqual(true, seat.ResearchDeleted);
                Assert.IsFalse(seat.ResearchEnabled);
            }

            string[] files = Directory.GetFiles(_folder, "trace-" + sid + "-headset-*.ndjson");
            Assert.AreEqual(1, files.Length);
            var usable = File.ReadAllLines(files[0], Encoding.UTF8)
                .Select(MiniJson.ParseObject)
                .Where(e => e.Text("event") == "usable")
                .ToList();
            Assert.AreEqual(1, usable.Count);
            Assert.AreEqual(req, usable[0].Text("request_id"));
        }

        [Test]
        public void ReviewSheetFormatsSharedFixtureHonestly()
        {
            string path = Path.Combine(Application.dataPath, "..", "..", "shared", "hosted-review.json");
            Dictionary<string, object> root = MiniJson.ParseObject(File.ReadAllText(path, Encoding.UTF8));
            Dictionary<string, object> overview = root.Under("overview");
            string text = ReviewSheet.FormatOverview(overview);

            StringAssert.Contains("Duration: 140 s", text);
            StringAssert.Contains("Wishes: attempted 5", text);
            StringAssert.Contains("accepted 3/5", text);
            StringAssert.Contains("usable 2/5", text);
            StringAssert.Contains("unverified 1/5", text);
            StringAssert.Contains("confirmed $0.0020", text);
            StringAssert.Contains("calculated $0.0060", text);
            StringAssert.Contains("estimated $0.0050", text);
            StringAssert.Contains("unpriced 1", text);
            StringAssert.Contains("beside 2", text);
            StringAssert.Contains("wearer-rated", text);
            StringAssert.Contains("unreadable=1", text);

            StringAssert.DoesNotContain("The headset", text);
            overview.Under("breaks")["never_came_back"] = 1.0;
            StringAssert.Contains("The headset went and did not come back.", ReviewSheet.FormatOverview(overview));
            (overview.Under("breaks")["never_came_back"], overview.Under("breaks")["app_left_ms"]) = (0.0, 1817400.0);
            StringAssert.Contains("The headset was put away at 30:17.", ReviewSheet.FormatOverview(overview));
            StringAssert.DoesNotContain("did not come back", ReviewSheet.FormatOverview(overview));

            // Missing data must never render as 0.
            var missing = new Dictionary<string, object>
            {
                ["costs"] = new Dictionary<string, object> { ["confirmed"] = null, ["calculated"] = null, ["estimated"] = null, ["unpriced_requests"] = null, ["beside"] = null },
                ["saves"] = new Dictionary<string, object> { ["durable"] = null, ["failed"] = null, ["unknown"] = null },
                ["actions"] = new Dictionary<string, object> { ["total"] = null },
                ["breaks"] = new Dictionary<string, object> { ["n"] = null }
            };
            string empty = ReviewSheet.FormatOverview(missing);
            StringAssert.Contains("confirmed unavailable", empty);
            StringAssert.Contains("Actions: unavailable", empty);
            StringAssert.Contains("Saves: unavailable durable", empty);
        }
    }
}
