using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Finding the Macs on a network: docs/hosted-play.md, "Being found" (#278). The network is one socket on the loopback address.</summary>
    public sealed class NearbyTests
    {
        /// <summary>A packet as a responder sends it, with names pointed back to where they stood first, as all of them do.</summary>
        sealed class Packet
        {
            readonly List<byte> _all = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            readonly Dictionary<string, int> _names = new Dictionary<string, int>();

            public byte[] Bytes => _all.ToArray();

            void Name(string name, List<byte> into, int at)
            {
                while (name.Length > 0)
                {
                    if (_names.TryGetValue(name, out int there)) { into.AddRange(new[] { (byte)(0xC0 | there >> 8), (byte)there }); return; }
                    _names[name] = at + into.Count;
                    int size = name.EndsWith("." + Nearby.Service) && name != Nearby.Service ? name.Length - Nearby.Service.Length - 1 : name.IndexOf('.') < 0 ? name.Length : name.IndexOf('.');
                    byte[] label = Encoding.UTF8.GetBytes(name.Substring(0, size));
                    into.Add((byte)label.Length);
                    into.AddRange(label);
                    name = name.Length > size ? name.Substring(size + 1) : "";
                }
                into.Add(0);
            }

            public Packet Has(string name, int type, Action<List<byte>, int> data)
            {
                var record = new List<byte>();
                Name(name, record, _all.Count);
                record.AddRange(new byte[] { 0, (byte)type, 0x80, 1, 0, 0, 0, 10, 0, 0 });
                int head = record.Count;
                data(record, _all.Count);
                record[head - 2] = (byte)((record.Count - head) >> 8);
                record[head - 1] = (byte)(record.Count - head);
                _all.AddRange(record);
                _all[7]++;
                return this;
            }

            public Packet Points(string to) => Has(Nearby.Service, 12, (into, at) => Name(to, into, at));
            public Packet Stands(string name, string host, int port) => Has(name, 33, (into, at) => { into.AddRange(new byte[] { 0, 0, 0, 0, (byte)(port >> 8), (byte)port }); Name(host, into, at); });
            public Packet Says(string name, string text) => Has(name, 16, (into, at) => { into.Add((byte)text.Length); into.AddRange(Encoding.ASCII.GetBytes(text)); });
            public Packet Is(string host, string address) => Has(host, 1, (into, at) => into.AddRange(IPAddress.Parse(address).GetAddressBytes()));
        }

        static Packet Whole(string alias = "ImagineVR K7Q2", string address = "192.168.1.20", int port = 53792, string text = "v=1")
        {
            string name = alias + "." + Nearby.Service;
            return new Packet().Points(name).Stands(name, "imaginevr-k7q2.local", port).Says(name, text).Is("imaginevr-k7q2.local", address);
        }

        static FoundMac Read(Packet packet, string sender = "192.168.1.99") => Nearby.Answers(packet.Bytes, packet.Bytes.Length, sender).Single().Mac;

        [Test]
        public void AnAnswerTellsWhichMacAndWhere()
        {
            FoundMac mac = Read(Whole());
            Assert.AreEqual(("ImagineVR K7Q2", "192.168.1.20", 53792, true), (mac.Alias, mac.Address, mac.Port, mac.Speaks));
            Assert.AreEqual("ImagineVR K7Q2 (2)", Read(Whole("ImagineVR K7Q2 (2)")).Alias);
            Assert.AreEqual("Küche v1.0 東", Read(Whole("Küche v1.0 東")).Alias, "a dot is a letter in it like any other");
            Assert.AreEqual("bevilb", Read(Whole("<b>evil</b>")).Alias, "it is shown by a text that reads orders between angle brackets");
            Assert.IsTrue(Read(Whole(text: "v=1-3")).Speaks);
            Assert.IsFalse(Read(Whole(text: "v=2")).Speaks);
            Assert.IsFalse(Read(Whole(text: "v=2-3")).Speaks);
            // without its address: the one that it came from
            string name = "ImagineVR K7Q2." + Nearby.Service;
            Assert.AreEqual("192.168.1.99", Read(new Packet().Points(name).Stands(name, "imaginevr-k7q2.local", 53792)).Address);
            Assert.IsNull(Read(new Packet().Points(name)), "it is there, and where has to be asked");
        }

        [Test]
        public void WhateverSomebodySendsNothingBreaks()
        {
            foreach (string address in new[] { "8.8.8.8", "127.0.0.1", "0.0.0.0", "172.32.0.1" }) Assert.AreEqual(0, Nearby.Answers(Whole(address: address).Bytes, Whole(address: address).Bytes.Length, "192.168.1.99").Count, address);
            Assert.AreEqual(0, Nearby.Answers(Whole(port: 80).Bytes, Whole(port: 80).Bytes.Length, "192.168.1.99").Count);
            byte[] good = Whole().Bytes;
            for (int length = 0; length <= good.Length; length++) Nearby.Answers(good, length, "192.168.1.99");
            var chance = new System.Random(7);
            for (int i = 0; i < 20000; i++)
            {
                byte[] bad = good.ToArray();
                for (int k = 0; k < 4; k++) bad[chance.Next(4, bad.Length)] = (byte)chance.Next(256);
                Nearby.Answers(bad, bad.Length, "192.168.1.99");
            }
            // a name that points to itself, and two that point to each other
            byte[] loop = { 0, 0, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0xC0, 12, 0, 12, 0, 1, 0, 0, 0, 10, 0, 2, 0xC0, 12 };
            Assert.AreEqual(0, Nearby.Answers(loop, loop.Length, "192.168.1.99").Count);
            byte[] question = Whole().Bytes;
            question[2] = 0;
            Assert.AreEqual(0, Nearby.Answers(question, question.Length, "192.168.1.99").Count, "a question is no answer");
        }

        [UnityTest]
        public IEnumerator OneThatAnswersIsInTheListAndOneThatIsGoneIsNot()
        {
            double shift = 0.0;
            using (var mac = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                int asked = 0;
                _answers = true;
                var answers = new Thread(() =>
                {
                    try
                    {
                        while (true)
                        {
                            var who = new IPEndPoint(IPAddress.Any, 0);
                            byte[] question = mac.Receive(ref who);
                            Interlocked.Increment(ref asked);
                            Assert.IsTrue(Encoding.ASCII.GetString(question).Contains("_imaginevr\u0004_tcp\u0005local"));
                            if (!_answers) continue;
                            byte[] answer = Whole().Bytes;
                            mac.Send(answer, answer.Length, who);
                        }
                    }
                    catch (Exception) { /* the test is over */ }
                }) { IsBackground = true };
                answers.Start();
                var nearby = new Nearby(() => HostedClock.Now + shift, (IPEndPoint)mac.Client.LocalEndPoint, () => new List<string> { "127.0.0.1" });
                try
                {
                    Assert.AreEqual(0, asked, "it asks though nobody wants to know");
                    nearby.Search(this, true);
                    yield return Until(() => nearby.Macs.Count == 1, "nobody was found");
                    Assert.AreEqual("ImagineVR K7Q2", nearby.Macs[0].Alias);
                    IReadOnlyList<FoundMac> list = nearby.Macs;
                    int before = asked;
                    shift += 1.0;
                    yield return Until(() => asked > before, "it asks no more");
                    for (int i = 0; i < 5; i++) yield return null;
                    Assert.AreSame(list, nearby.Macs, "nothing has changed");
                    _answers = false;
                    shift += 8.0;
                    yield return Until(() => nearby.Macs.Count == 0, "it is still there");
                    yield return Until(() => nearby.Trouble == "none_found", "nothing is said");
                    _answers = true;
                    shift += 2.0;
                    yield return Until(() => nearby.Macs.Count == 1 && nearby.Trouble == null, "it is not found again");
                    nearby.Search(this, false);
                    Assert.AreEqual(0, nearby.Macs.Count);
                }
                finally { nearby.Dispose(); }
            }
        }

        volatile bool _answers;

        [UnityTest]
        public IEnumerator WithoutANetworkThatIsWhatIsSaid()
        {
            var own = new List<string>();
            var nearby = new Nearby(null, new IPEndPoint(IPAddress.Loopback, 9), () => own);
            try
            {
                nearby.Search(this, true);
                yield return Until(() => nearby.Trouble == "no_network", "it is not said");
                Assert.IsNotNull(Trouble.Of(nearby.Trouble).Steps);
                own = new List<string> { "203.0.113.7" };           // an address that this device has not: no socket can be had
                yield return Until(() => nearby.Trouble == "cannot_search", "it is not said");
            }
            finally { nearby.Dispose(); }
        }

        static IEnumerator Until(Func<bool> done, string what, double seconds = 5.0)
        {
            double until = Time.realtimeSinceStartupAsDouble + seconds;
            while (!done())
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, until, what);
                yield return null;
            }
        }
    }
}
