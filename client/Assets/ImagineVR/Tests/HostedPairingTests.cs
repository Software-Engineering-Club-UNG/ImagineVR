using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace ImagineVR.Tests
{
    /// <summary>How the headset shows who it is, held to the examples that the service is held to as well: shared/hosted-pairing.json (#274, #278).</summary>
    public sealed class HostedPairingTests
    {
        static readonly Dictionary<string, object> Said = Hosted.Shared("hosted-pairing");
        static Dictionary<string, object> Rounds => Said.Under("rounds");
        static string[] Texts(Dictionary<string, object> of, string name) => ((List<object>)of.Get(name)).Cast<string>().ToArray();

        /// <summary>One that is to type the code of the examples, with their nonces, after both have said hello.</summary>
        static Knock Knocks()
        {
            string[] hello = Texts(Rounds, "hello");
            var knock = new Knock(hello[0], Hosted.Hex(Rounds.Text("v")), null);
            knock.Hears(hello[1]);
            var nonces = new Queue<string>(Texts(Rounds, "na"));
            knock.ByCode(Rounds.Text("code"), () => Hosted.Hex(nonces.Dequeue()));
            Assert.AreEqual("{\"k\":\"pair\",\"way\":\"code\"}", knock.Out.Dequeue());
            return knock;
        }

        [Test]
        public void F1IsThatOfTheSpecification()
        {
            foreach (Dictionary<string, object> each in Said.Each("f1"))
                Assert.AreEqual(each.Text("is"), Crypto.Hex(Passkey.F1(Hosted.Hex(each.Text("u")), Hosted.Hex(each.Text("v")), Hosted.Hex(each.Text("x")), Hosted.Hex(each.Text("z"))[0])), each.Text("why"));
            Assert.AreEqual(Rounds.Text("u"), Crypto.Hex(Passkey.Binding(Texts(Rounds, "hello")[0], Texts(Rounds, "hello")[1])));
            Assert.IsTrue(Crypto.Works());
        }

        [Test]
        public void TwentyRoundsWithTheRightCodeLetItIn()
        {
            Knock knock = Knocks();
            string[] messages = Texts(Rounds, "messages");
            for (int i = 0; i < messages.Length; i += 2)
            {
                Assert.AreEqual(messages[i], knock.Out.Dequeue());
                Assert.AreEqual(i > 0, knock.Revealed, "message " + i);
                Assert.IsNull(knock.Admitted);
                knock.Hears(messages[i + 1]);
            }
            Assert.AreEqual(0, knock.Out.Count);
            Assert.IsTrue(knock.InRounds);
            knock.Hears("{\"k\":\"admitted\",\"e\":7}");
            Assert.IsNotNull(knock.Admitted);
            Assert.IsFalse(knock.InRounds);
        }

        [Test]
        public void ARoundThatDoesNotFitIsTheLastThing()
        {
            string[] right = Texts(Rounds, "messages");
            int many = 0;
            foreach (Dictionary<string, object> each in Said.Each("wrong"))
            {
                if (each.Text("against") != "headset") continue;
                many++;
                Knock knock = Knocks();
                int ends = (int)each.Number("ends_at");
                for (int i = 0; i <= ends; i++)
                {
                    string message = each.Under("replace").Text(i.ToString()) ?? right[i];
                    if (i % 2 == 0) Assert.AreEqual(message, knock.Out.Dequeue(), each.Text("why"));
                    else if (i < ends) knock.Hears(message);
                    else Assert.Throws<NotThisMac>(() => knock.Hears(message), each.Text("why"));
                }
                Assert.AreEqual(0, knock.Out.Count, "it goes on: " + each.Text("why"));
                Assert.IsNull(knock.Admitted);
            }
            Assert.AreEqual(6, many);
        }

        [Test]
        public void TheSecretAndTheProofAreForOneMacOnly()
        {
            string[] hello = Texts(Rounds, "hello");
            byte[] right = Hosted.Hex(Rounds.Text("v")), wrong = Crypto.Sha256(right);
            foreach (byte[] pin in new[] { null, wrong })
            {
                var knock = new Knock(hello[0], right, pin);
                knock.Hears(hello[1]);
                Assert.Throws<NotThisMac>(() => knock.ByDevice("a device", "a secret"));
                Assert.Throws<NotThisMac>(() => knock.ByProof("a proof"));
                Assert.AreEqual(0, knock.Out.Count);
            }
            var good = new Knock(hello[0], right, right.ToArray());
            good.Hears(hello[1]);
            good.ByProof("a proof");
            Assert.AreEqual("{\"k\":\"pair\",\"way\":\"qr\",\"proof\":\"a proof\"}", good.Out.Dequeue());
            Assert.Throws<NotThisMac>(() => new Passkey(right, right, "042137"), "both ends are the same one");
        }

        [Test]
        public void NobodyIsLetInWhoHasNotShownWhoTheyAre()
        {
            string[] hello = Texts(Rounds, "hello");
            byte[] host = Hosted.Hex(Rounds.Text("v"));
            Assert.AreEqual("not_understood", Hosted.Code(() => new Knock(hello[0], host, host).Hears("{\"k\":\"admitted\",\"e\":7}")), "before hello");
            var knock = new Knock(hello[0], host, host);
            knock.Hears(hello[1]);
            Assert.AreEqual("ImagineVR K7Q2", knock.Alias);
            Assert.AreEqual("not_understood", Hosted.Code(() => knock.Hears("{\"k\":\"admitted\",\"e\":7}")), "before it has asked");
            Assert.AreEqual("wrong_version", Hosted.Code(() => new Knock(hello[0], host, host).Hears(hello[1].Replace("\"v\":1", "\"v\":2"))));
            Assert.AreEqual("not_understood", Hosted.Code(() => new Knock(hello[0], host, host).Hears(hello[1].Replace("O2Uu2RFdqfXZKV6Ic", "short"))));
        }

        [Test]
        public void AQrTextIsTakenAsAWholeOrNotAtAll()
        {
            foreach (Dictionary<string, object> each in Said.Each("qr"))
            {
                QrText qr = QrText.Of(each.Text("text"));
                Assert.AreEqual(each.Text("address"), qr?.Address, each.Text("why"));
                if (qr == null) continue;
                Assert.AreEqual((each.Number("port"), each.Text("host"), each.Text("proof")), ((double?)qr.Port, Crypto.Hex(qr.Host), qr.Proof), each.Text("why"));
                Assert.AreEqual(each.Text("text").Split(':')[3], Crypto.Base32(qr.Host));
            }
        }

        [Test]
        public void WhatAHeadsetBuildHasToKeepIsStillCalledSo()
        {
            var link = new System.Xml.XmlDocument();
            link.Load(System.IO.Path.Combine(UnityEngine.Application.dataPath, "ImagineVR", "link.xml"));
            int many = 0;
            foreach (System.Xml.XmlElement each in link.GetElementsByTagName("type"))
            {
                many++;
                string name = each.GetAttribute("fullname"), assembly = ((System.Xml.XmlElement)each.ParentNode).GetAttribute("fullname");
                Assert.IsNotNull(Type.GetType(name + ", " + assembly), name);
            }
            Assert.Greater(many, 5);
        }

        [Test]
        public void EachHelloIsAnother()
        {
            HeadsetSelf me = HeadsetSelf.Here("M4T9");
            string one = me.Hello(), two = me.Hello();
            Assert.AreNotEqual(one, two);
            Dictionary<string, object> said = MiniJson.ParseObject(one);
            Assert.AreEqual(43, said.Text("random").Length);
            Assert.IsNotEmpty(said.Text("catalog"));
            Assert.AreEqual((double)Statement.Language, said.Number("language"));
            CollectionAssert.IsSubsetOf(new[] { "play-v1", "edits-v1", "structures-v2" }, (List<object>)said.Get("caps"));
            for (int i = 0; i < 50; i++) Assert.IsTrue(HeadsetSelf.Labelled(HeadsetSelf.NewLabel()));
        }

        [Test]
        public void EveryCodeOfTheContractHasWordsAndANextStep()
        {
            string page = System.IO.File.ReadAllText(System.IO.Path.Combine(UnityEngine.Application.dataPath, "..", "..", "docs", "hosted-play.md"));
            string table = page.Substring(page.IndexOf("\n## Codes", StringComparison.Ordinal));
            table = table.Substring(0, table.IndexOf("What H finds out by itself", StringComparison.Ordinal));
            var codes = new List<string>();
            foreach (string row in table.Split('\n').Where(each => each.StartsWith("| `")))
                codes.AddRange(System.Text.RegularExpressions.Regex.Matches(row.Split('|')[1], "`([a-z_]+)`").Cast<System.Text.RegularExpressions.Match>().Select(each => each.Groups[1].Value));
            Assert.Greater(codes.Count, 25);
            CollectionAssert.IsSubsetOf(codes.Where(each => each != "wait_ms" && each != "code"), Trouble.Codes);
            foreach (string code in Trouble.Codes)
            {
                Trouble trouble = Trouble.Of(code);
                Assert.IsNotEmpty(trouble.Message, code);
                if (code != "replaced") Assert.IsNotEmpty(trouble.Steps, code);
            }
            Trouble later = Trouble.Of("sings", "It <b>sings</b>.\n");
            Assert.AreEqual("It  b sings /b . ", later.Message);
            CollectionAssert.DoesNotContain(Trouble.Of("unreachable_qr").Steps, NextStep.ScanQr, "the code has worked already");
        }
    }
}
