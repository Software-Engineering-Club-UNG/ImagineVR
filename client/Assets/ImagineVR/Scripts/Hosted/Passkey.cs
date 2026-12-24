using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ImagineVR
{
    /// <summary>The Mac has not shown that it is the one. Nothing more is said to it.</summary>
    public sealed class NotThisMac : Exception { }

    /// <summary>
    /// Hashes, chance and letters. The classes are named themselves and never asked for by a name in a text, as a headset build
    /// leaves out what it doesn't see used (link.xml keeps what the system's own code asks for in that way).
    /// </summary>
    public static class Crypto
    {
        public static byte[] Sha256(byte[] data) { using (var hash = new SHA256Managed()) return hash.ComputeHash(data); }

        public static byte[] Random(int bytes)
        {
            var random = new byte[bytes];
            using (var source = new RNGCryptoServiceProvider()) source.GetBytes(random);
            return random;
        }

        public static bool Same(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int other = 0;
            for (int i = 0; i < a.Length; i++) other |= a[i] ^ b[i];
            return other == 0;
        }

        public static string Hex(byte[] data)
        {
            var text = new StringBuilder(data.Length * 2);
            foreach (byte each in data) text.Append(each.ToString("x2"));
            return text.ToString();
        }

        /// <summary>So many bytes of lower case hex, or null if that is something else.</summary>
        public static byte[] OfHex(string text, int bytes)
        {
            if (text == null || text.Length != 2 * bytes) return null;
            var data = new byte[bytes];
            for (int i = 0; i < text.Length; i++)
            {
                int digit = "0123456789abcdef".IndexOf(text[i]);
                if (digit < 0) return null;
                data[i / 2] = (byte)(data[i / 2] << 4 | digit);
            }
            return data;
        }

        public static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        public static string Base32(byte[] data)
        {
            var text = new StringBuilder();
            int bits = 0, value = 0;
            foreach (byte each in data)
            {
                value = value << 8 | each;
                for (bits += 8; bits >= 5; bits -= 5) text.Append(Letters[value >> (bits - 5) & 31]);
                value &= (1 << bits) - 1;
            }
            if (bits > 0) text.Append(Letters[value << (5 - bits) & 31]);
            return text.ToString();
        }

        /// <summary>RFC 4648 without its `=`, or null if that is something else.</summary>
        public static byte[] OfBase32(string text)
        {
            var data = new List<byte>();
            int bits = 0, value = 0;
            foreach (char each in text)
            {
                int five = Letters.IndexOf(each);
                if (five < 0) return null;
                value = value << 5 | five;
                if ((bits += 5) < 8) continue;
                data.Add((byte)(value >> (bits -= 8)));
                value &= (1 << bits) - 1;
            }
            return data.ToArray();
        }

        /// <summary>
        /// Whether this device gets it right, by the example of docs/hosted-play.md. It is asked once, before the first connection: a build that
        /// lacks a part of this would only find that every code is wrong.
        /// </summary>
        public static bool Works()
        {
            try
            {
                byte[] u = OfHex("f7f09ee47b32c34a35569a717dffbe73698246100fcfd86591f23da42865b41e", 32), v = Sha256(Encoding.ASCII.GetBytes("a certificate stands here"));
                return Hex(Passkey.F1(u, v, OfHex("9b6332920f7435018c0db5a9c7c4b3a7", 16), 0x81)) == "103dc01afe6823e80e6ae5d5a6fe2e14" && !Same(Random(16), Random(16));
            }
            catch (Exception) { return false; }
        }
    }

    /// <summary>What the QR code on the Mac says (docs/hosted-play.md, "By QR"). Nothing in it is ever opened.</summary>
    public sealed class QrText
    {
        static readonly Regex Form = new Regex(@"\AIVR1:([0-9.]{7,15}):([0-9]{4,5}):([A-Z2-7]{52}):([A-Z2-7]{26})\z", RegexOptions.CultureInvariant);

        public string Address { get; private set; }
        public int Port { get; private set; }
        /// <summary>The hash of the certificate that this Mac has, and no other.</summary>
        public byte[] Host { get; private set; }
        public string Proof { get; private set; }

        /// <summary>Null: it is no text of ours.</summary>
        public static QrText Of(string text)
        {
            Match found = Form.Match(text ?? "");
            if (!found.Success || !Addresses.Private(found.Groups[1].Value)) return null;
            int port = int.Parse(found.Groups[2].Value);
            byte[] host = Crypto.OfBase32(found.Groups[3].Value);
            return port > 65535 || host.Length != 32 ? null : new QrText { Address = found.Groups[1].Value, Port = port, Host = host, Proof = found.Groups[4].Value };
        }
    }

    /// <summary>
    /// The side that types the code: Bluetooth's Passkey Entry as docs/hosted-play.md has it, "By the list of nearby computers". Each round shows one
    /// bit of the code to a Mac that has shown that it knew all those before, and `NotThisMac` ends it at the first that is wrong.
    /// </summary>
    public sealed class Passkey
    {
        public const int Rounds = 20;

        /// <summary>f1 of the specification: U and V are the two ends of this connection, X a nonce and Z a bit of the code.</summary>
        public static byte[] F1(byte[] u, byte[] v, byte[] x, byte z)
        {
            var all = new byte[u.Length + v.Length + 1];
            Buffer.BlockCopy(u, 0, all, 0, u.Length);
            Buffer.BlockCopy(v, 0, all, u.Length, v.Length);
            all[all.Length - 1] = z;
            using (var hash = new HMACSHA256(x))
            {
                var first = new byte[16];
                Buffer.BlockCopy(hash.ComputeHash(all), 0, first, 0, 16);
                return first;
            }
        }

        /// <summary>U: that it is this connection, and that nobody has changed what either has offered.</summary>
        public static byte[] Binding(string ours, string theirs)
        {
            var both = new byte[64];
            Buffer.BlockCopy(Crypto.Sha256(Encoding.UTF8.GetBytes(ours)), 0, both, 0, 32);
            Buffer.BlockCopy(Crypto.Sha256(Encoding.UTF8.GetBytes(theirs)), 0, both, 32, 32);
            return Crypto.Sha256(both);
        }

        readonly byte[] _u, _v;
        readonly int _code;
        readonly Func<byte[]> _nonce;
        readonly HashSet<string> _mine = new HashSet<string>();
        byte[] _na, _cb;
        int _i;

        /// <summary>All twenty were right.</summary>
        public bool Done { get; private set; }

        public Passkey(byte[] u, byte[] v, string code, Func<byte[]> nonce = null)
        {
            if (Crypto.Same(u, v)) throw new NotThisMac();
            _u = u;
            _v = v;
            _code = int.Parse(code, System.Globalization.CultureInfo.InvariantCulture);
            _nonce = nonce ?? (() => Crypto.Random(16));
        }

        byte Bit => (byte)(0x80 | _code >> (_i - 1) & 1);

        /// <summary>The first message of the next round.</summary>
        public string Begins()
        {
            _i++;
            _cb = null;
            _na = _nonce();
            string ca = Crypto.Hex(F1(_u, _v, _na, Bit));
            _mine.Add(ca);
            _mine.Add(Crypto.Hex(_na));
            return Says("c", ca);
        }

        string Says(string name, string what) => "{\"k\":\"pass\",\"i\":" + _i + ",\"" + name + "\":\"" + what + "\"}";

        /// <summary>What is said to that answer, or null when nothing is left to be said.</summary>
        public string Hears(Dictionary<string, object> said)
        {
            string name = _cb == null ? "c" : "x", what = said.Text(name);
            byte[] came = Crypto.OfHex(what, 16);
            if (Done || said.Text("k") != "pass" || said.Number("i") != _i || came == null || _mine.Contains(what)) throw new NotThisMac();
            if (_cb == null)
            {
                _cb = came;
                return Says("x", Crypto.Hex(_na));
            }
            if (!Crypto.Same(F1(_v, _u, came, Bit), _cb)) throw new NotThisMac();
            Done = _i == Rounds;
            return Done ? null : Begins();
        }
    }
}
