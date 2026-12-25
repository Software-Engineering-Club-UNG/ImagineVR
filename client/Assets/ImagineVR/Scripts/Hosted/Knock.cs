using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>What this app says of itself to a Mac.</summary>
    public sealed class HeadsetSelf
    {
        /// <summary>The letters and digits that nobody takes for one another.</summary>
        public const string Letters = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

        public string Build, Catalog, Label;
        public int Language;
        public string[] Caps;

        /// <summary>Asked on the main thread. `label`: the four letters by which the Mac's screen tells this headset from another.</summary>
        public static HeadsetSelf Here(string label)
        {
            TextAsset catalog = Resources.Load<TextAsset>("CatalogVersion");
            var caps = new List<string>(TurnClient.Capabilities.Split(','));
            if (!caps.Contains("hosted-saves-v1")) caps.Add("hosted-saves-v1");
            return new HeadsetSelf { Build = HostService.Build, Catalog = catalog != null ? catalog.text.Trim() : "", Language = Statement.Language, Caps = caps.ToArray(), Label = label };
        }

        public static string NewLabel() => new string(Crypto.Random(4).Select(each => Letters[each % Letters.Length]).ToArray());

        public static bool Labelled(string label) => label != null && Regex.IsMatch(label, @"\A[" + Letters + @"]{4}\z");

        /// <summary>The first message of a connection. No two are the same.</summary>
        public string Hello() => MiniJson.Serialize(new Dictionary<string, object>
        {
            ["k"] = "hello", ["v"] = new List<object> { Knock.Speaks, Knock.Speaks }, ["build"] = Build, ["catalog"] = Catalog, ["language"] = Language,
            ["caps"] = Caps, ["label"] = Label, ["random"] = Crypto.Base64Url(Crypto.Random(32))
        });
    }

    /// <summary>
    /// A headset at the Mac's door that has not been let in yet: docs/hosted-play.md, "Pairing". It has no network of its own: what is to be
    /// said is in `Out`, and what has come is told to `Hears`, until `Admitted` or `Bye` is there.
    /// </summary>
    public sealed class Knock
    {
        public const int Speaks = 1;

        readonly string _ours;
        readonly byte[] _shown, _pin;
        string _theirs;
        Passkey _rounds;

        public readonly Queue<string> Out = new Queue<string>();
        /// <summary>What it calls itself, which proves nothing, and its build. Null until it has said hello.</summary>
        public string Alias { get; private set; }
        public string Build { get; private set; }
        public bool Greeted => _theirs != null;
        /// <summary>The headset has begun to show who it is.</summary>
        public bool Asked { get; private set; }
        /// <summary>The first message of the rounds has been said, so that the code is used up, and nobody has been let in.</summary>
        public bool InRounds => _rounds != null && Admitted == null;
        /// <summary>The Mac has got something from which it could tell a bit of the code.</summary>
        public bool Revealed { get; private set; }
        public Dictionary<string, object> Admitted { get; private set; }
        public Dictionary<string, object> Bye { get; private set; }

        /// <summary>`ours`: the hello that was said. `shown`: the hash of the certificate that the other end has. `pin`: the only one that will do, or null if none is known yet.</summary>
        public Knock(string ours, byte[] shown, byte[] pin)
        {
            _ours = ours;
            _shown = shown;
            _pin = pin;
        }

        /// <summary>The secret, or the proof, is for one Mac. The carrier has looked at the certificate already; here it is looked at once more, where they are said.</summary>
        void OnlyToTheOne() { if (_pin == null || !Crypto.Same(_shown, _pin)) throw new NotThisMac(); }

        void Pairs(string way, params string[] more)
        {
            var said = new Dictionary<string, object> { ["k"] = "pair", ["way"] = way };
            for (int i = 0; i < more.Length; i += 2) said[more[i]] = more[i + 1];
            Asked = true;
            Out.Enqueue(MiniJson.Serialize(said));
        }

        public void ByDevice(string device, string secret)
        {
            OnlyToTheOne();
            Pairs("device", "device", device, "secret", secret);
        }

        public void ByProof(string proof)
        {
            OnlyToTheOne();
            Pairs("qr", "proof", proof);
        }

        /// <summary>`nonce`: only a test says where they come from.</summary>
        public void ByCode(string code, Func<byte[]> nonce = null)
        {
            _rounds = new Passkey(Passkey.Binding(_ours, _theirs), _shown, code, nonce);
            Pairs("code");
            Out.Enqueue(_rounds.Begins());
        }

        /// <summary>The code that the Mac shows has been tried here already, and somebody may know some of it.</summary>
        public void Spent()
        {
            Asked = true;
            Out.Enqueue("{\"k\":\"pair\",\"way\":\"code\",\"spent\":true}");
        }

        /// <summary>A WireFault or `NotThisMac` ends it, and then nothing more is said.</summary>
        public void Hears(string text)
        {
            Dictionary<string, object> said = Wire.Read(text, Wire.LongestBefore);
            string kind = said.Text("k");
            if (kind == "bye") { Bye = said; return; }
            if (!Greeted)
            {
                if (kind != "hello" || !Regex.IsMatch(said.Text("random") ?? "", @"\A[A-Za-z0-9_-]{43}\z")) throw new WireFault("not_understood");
                if (said.Number("v") != Speaks) throw new WireFault("wrong_version");
                Alias = Nearby.Plain(said.Text("alias"));
                Build = Nearby.Plain(said.Text("build"));
                _theirs = text;
            }
            else if (_rounds != null && !_rounds.Done)
            {
                string next = _rounds.Hears(said);
                if (next != null) Out.Enqueue(next);
                Revealed = true;            // the answer to a commitment is the nonce
            }
            else if (kind == "admitted" && Asked) Admitted = said;
            else throw new WireFault("not_understood");
        }
    }
}
