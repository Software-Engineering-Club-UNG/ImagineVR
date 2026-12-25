using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>What the tests of a hosted game have in common: the examples that both ends are held to, and a Mac that has no network.</summary>
    public static class Hosted
    {
        public static Dictionary<string, object> Shared(string name) => MiniJson.ParseObject(File.ReadAllText(Path.Combine(Application.dataPath, "..", "..", "shared", name + ".json")));

        /// <summary>`name`, `value` and so on as they come from JSON.</summary>
        public static Dictionary<string, object> Said(params object[] pairs)
        {
            var said = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2) said[(string)pairs[i]] = pairs[i + 1];
            return MiniJson.ParseObject(MiniJson.Serialize(said));
        }

        /// <summary>That these are in it, by name and value.</summary>
        public static void Has(Dictionary<string, object> said, params object[] pairs)
        {
            Assert.IsNotNull(said, "nothing of that kind was said");
            for (int i = 0; i < pairs.Length; i += 2) Assert.AreEqual(pairs[i + 1], said.Get((string)pairs[i]), pairs[i] + " of " + MiniJson.Serialize(said));
        }

        public static byte[] Hex(string text)
        {
            byte[] data = Crypto.OfHex(text, text.Length / 2);
            Assert.NotNull(data, text);
            return data;
        }

        public static string Code(TestDelegate does)
        {
            try { does(); }
            catch (WireFault fault) { return fault.Code; }
            return null;
        }

        /// <summary>What is in a file that is being written. (File.ReadAllText would keep the writer out for as long as it reads: they are in one process here, and never in the apps.)</summary>
        public static string[] Peeks(string path)
        {
            using (var open = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reads = new StreamReader(open)) return reads.ReadToEnd().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>Somebody who wears the headset and stands there.</summary>
        public static Wearer Wearing(bool ready = true, bool tracked = true) => new Wearer
        {
            Ready = ready, Focus = ready, Tracked = tracked, Head = new Vector3(0f, 1.6f, 0f), Turn = Quaternion.identity,
            Right = new Wearer.Hand { Tracked = tracked, At = new Vector3(0.25f, 1.1f, 0.3f), Turn = Quaternion.identity, Points = Quaternion.identity }
        };
    }

    /// <summary>The Mac's side of a room, for a `Seat` that has no network, on a clock that the test moves.</summary>
    public sealed class PlainMac
    {
        public readonly Seat Seat;
        public double Now = 100.0;
        public long E = 7, N;
        /// <summary>What it was told, but for beats and poses, which are counted.</summary>
        public readonly List<Dictionary<string, object>> Heard = new List<Dictionary<string, object>>();
        public Dictionary<string, object> Beat;
        public int Beats, Poses, Ordered;
        public bool Answers = true;
        public Wearer Wearer = Hosted.Wearing();
        public Action<byte[]> Posed;

        public PlainMac(HeadsetTrace trace = null) { Seat = new Seat(trace); }

        public void LetsIn(string state = "connected", string participant = "aaaa", string instance = "1567546f20ed65b6")
        {
            N = 0;
            Seat.Admitted(Hosted.Said("k", "admitted", "e", E, "instance", instance, "room", "r", "participant", participant, "trace", "5c0f9a1be2d34876", "pass", "pass " + E, "state", state), Now);
        }

        /// <summary>`k`, and the rest by name and value. What is ordered gets its number.</summary>
        public void Says(params object[] pairs)
        {
            Dictionary<string, object> said = Hosted.Said(pairs);
            Says(said);
        }

        public void Says(Dictionary<string, object> said)
        {
            said["e"] = (double)E;
            if (said.Text("k") != "bye") said["n"] = (double)++N;
            string text = MiniJson.Serialize(said);
            Seat.Hears(Wire.Read(text), text.Length, Now);
        }

        /// <summary>Another epoch on the same connection.</summary>
        public void Begins(string state, string why = null)
        {
            E++;
            N = 0;
            Says("k", "room", "state", state, "why", why, "left_ms", 50000, "g", 3, "rev", 40, "tick", 1, "pass", "pass " + E);
        }

        /// <summary>Time goes on, in steps of a tenth of a second, with frames and what goes back and forth.</summary>
        public void Goes(double seconds, bool frames = true)
        {
            for (int left = (int)Math.Round(seconds * 10.0); left >= 0; left--)
            {
                if (frames) Seat.Is(Wearer, Now);
                Seat.Look(Now);
                Reads();
                if (left > 0) Now = Math.Round(Now + 0.1, 3);
            }
        }

        public void Reads()
        {
            while (Seat.Next(Now) is object said)
            {
                if (said is byte[] pose) { Poses++; Posed?.Invoke((byte[])pose.Clone()); continue; }
                Dictionary<string, object> read = MiniJson.ParseObject((string)said);
                Assert.AreEqual((double)E, read.Number("e"), (string)said);
                if (read.Text("k") != "beat")
                {
                    Ordered++;
                    Heard.Add(read);
                    continue;
                }
                Beats++;
                Beat = read;
                if (!Answers) continue;
                string answer = MiniJson.Serialize(Hosted.Said("k", "beat", "e", E, "n", read.Get("n"), "t", read.Get("t"), "at", read.Number("t") + 5000.0, "state", Seat.State));
                Seat.Hears(Wire.Read(answer), answer.Length, Now);
            }
        }

        public List<string> Kinds => Heard.Select(each => each.Text("k")).ToList();

        public Dictionary<string, object> Last(string kind) => Heard.LastOrDefault(each => each.Text("k") == kind);

        /// <summary>All that is for the main thread, which does it at once.</summary>
        public List<object> Shows(bool good = true)
        {
            var told = new List<object>();
            while (Seat.Told.Count > 0)
            {
                object each = Seat.Told.Dequeue();
                told.Add(each);
                if (each is HostedCommit commit) Seat.Shows(commit, Now);
                if (each is HostedSnapshot whole) Seat.Stands(whole, good, Now);
            }
            return told;
        }

        public static readonly byte[] World = System.Text.Encoding.UTF8.GetBytes("{\"op\":\"snapshot\"}\n{\"op\":\"state\"}\n");

        public void Announces(long g, long rev, byte[] world = null, string id = "00112233aabbccdd") =>
            Says("k", "snapshot", "id", id, "g", g, "rev", rev, "tick", 5, "bytes", (world ?? World).Length, "sha256", Crypto.Hex(Crypto.Sha256(world ?? World)));

        public Seat.Announced Fetches(byte[] data)
        {
            Seat.Announced what = Seat.ToFetch;
            Assert.NotNull(what, "nothing is to be fetched");
            Seat.ToFetch = null;
            Seat.Fetched(what, data, data != null ? Crypto.Hex(Crypto.Sha256(data)) : null, Now);
            return what;
        }

        /// <summary>All the way into a world that goes, which is had up to `rev`.</summary>
        public static PlainMac Playing(long g = 3, long rev = 40, HeadsetTrace trace = null)
        {
            var mac = new PlainMac(trace);
            mac.LetsIn();
            mac.Seat.Enter();
            mac.Goes(0.2);
            Assert.AreEqual("enter", mac.Kinds.LastOrDefault(), "it did not want to come in");
            mac.Announces(g, rev);
            mac.Fetches(World);
            mac.Shows();
            mac.Goes(0.1);
            Assert.AreEqual("applied", mac.Kinds.Last());
            mac.Says("k", "room", "state", "active", "why", null, "left_ms", null, "g", g, "rev", rev, "tick", 5);
            mac.Heard.Clear();
            return mac;
        }
    }
}
