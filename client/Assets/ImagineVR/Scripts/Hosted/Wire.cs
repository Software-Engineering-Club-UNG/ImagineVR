using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>What came cannot go on like this, and the connection ends. `Code` is one of docs/hosted-play.md, "Codes".</summary>
    public sealed class WireFault : Exception
    {
        public string Code { get; }
        public WireFault(string code) : base(code) { Code = code; }
    }

    /// <summary>How the wearer is in this frame: what the Mac gets to know of them (docs/hosted-play.md, "The one frame").</summary>
    public struct Wearer
    {
        public struct Hand
        {
            /// <summary>Whether the headset knows where it is. If not, nothing else here is said to anybody.</summary>
            public bool Tracked;
            /// <summary>In the rig. `Points`: which way the controller points.</summary>
            public Vector3 At;
            public Quaternion Turn, Points;
            public float Grip, Trigger;
            public Vector2 Stick;
            /// <summary>The thing that it still squeezes, by its `i`, or 0.</summary>
            public long Holds;
        }

        /// <summary>The headset is worn and the app is in front. `Focus` is false while the system's menu is over it.</summary>
        public bool Ready, Focus;
        /// <summary>Whether the headset knows where the head is.</summary>
        public bool Tracked;
        public Vector3 Head;
        public Quaternion Turn;
        public Hand Left, Right;
        /// <summary>Where the wearer's floor stands, in the world or in the thing `In`.</summary>
        public Vector3 Rig;
        public float Yaw;
        public long In;
        /// <summary>One more wherever the poses do not go on from the one before.</summary>
        public ushort Jump;
    }

    /// <summary>What moves on the Mac just now. The object is used again for the next one.</summary>
    public sealed class HostedMotion
    {
        public struct Thing
        {
            public long I;
            public Vector3 At, Speed;
            public Quaternion Turn;
            /// <summary>0, or for a creature 1 walking, 2 striking, 3 falling, 4 down.</summary>
            public int Does;
        }

        public long E, G, N, Tick, Rev;
        /// <summary>How fast the world goes: 1, or 0.3 in slow motion.</summary>
        public float Rate;
        public int Count;
        public Thing[] Things = new Thing[64];
    }

    /// <summary>
    /// What the headset and the Mac say to each other, whatever carries it: docs/hosted-play.md, "Messages". The service has the same in
    /// openrouter-api/imagine/wire.py, and both are held to shared/hosted-wire.json.
    /// </summary>
    public static class Wire
    {
        /// <summary>Of a message, in bytes: at any time, before it is known who speaks, and of one that says what moves.</summary>
        public const int Longest = 65536, LongestBefore = 4096, LongestMotion = 16384;
        public const int PoseSize = 128;
        const int MotionHead = 28, MotionThing = 32;
        const int Deepest = 8, DeepestOfWorld = 16;        // what the world says may have a rule in a statement in a commit

        // ------------------------------------------------------------------ text

        /// <summary>A message, or a WireFault. Nothing of what was wrong with it is repeated in that.</summary>
        public static Dictionary<string, object> Read(string text, int longest = Longest)
        {
            if (text.Length > longest || Encoding.UTF8.GetByteCount(text) > longest) throw new WireFault("too_long");
            int deep = Depth(text);
            Dictionary<string, object> said = deep <= DeepestOfWorld ? MiniJson.ParseObject(text) : null;
            string kind = said.Text("k");
            if (kind == null || deep > Deepest && kind != "commit") throw new WireFault("not_understood");
            return said;
        }

        /// <summary>How many levels it has, with every number looked at: one that is infinite when it is read is none.</summary>
        static int Depth(string text)
        {
            int deep = 0, deepest = 0;
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '\\') i++;
                    else if (c == '"') quoted = false;
                }
                else if (c == '"') quoted = true;
                else if (c == '{' || c == '[') deepest = Math.Max(deepest, ++deep);
                else if (c == '}' || c == ']') deep--;
                else if (c >= '0' && c <= '9')
                {
                    int from = i;
                    while (i + 1 < text.Length && "+-.eE0123456789".IndexOf(text[i + 1]) >= 0) i++;
                    if (i - from < 15) { if (text.IndexOfAny(Exponent, from, i - from + 1) < 0) continue; }
                    bool read;
                    double value = 0.0;
                    try { read = double.TryParse(text.Substring(from, i - from + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out value); }
                    catch (OverflowException) { read = false; }
                    if (!read || double.IsInfinity(value)) throw new WireFault("not_understood");
                }
            }
            return deepest;
        }

        static readonly char[] Exponent = { 'e', 'E' };

        /// <summary>A whole number that has to be there, and that both ends can hold.</summary>
        public static long Whole(Dictionary<string, object> said, string name, long least = 0)
        {
            if (!(said.Get(name) is double value) || value != Math.Floor(value) || value < least || value > uint.MaxValue) throw new WireFault("not_understood");
            return (long)value;
        }

        /// <summary>A text that has to be there.</summary>
        public static string Word(Dictionary<string, object> said, string name) => said.Text(name) ?? throw new WireFault("not_understood");

        public static List<object> List(Dictionary<string, object> said, string name)
        {
            object there = said.Get(name);
            return there == null ? new List<object>() : there as List<object> ?? throw new WireFault("not_understood");
        }

        // ------------------------------------------------------------------ what is binary

        static bool Good(float f) => !float.IsNaN(f) && !float.IsInfinity(f);
        static bool Good(Vector3 v) => Good(v.x) && Good(v.y) && Good(v.z);
        static bool Good(Quaternion q) => Good(q.x) && Good(q.y) && Good(q.z) && Good(q.w);
        static bool Good(in Wearer.Hand hand) => hand.Tracked && Good(hand.At) && Good(hand.Turn) && Good(hand.Points);

        /// <summary>
        /// Writes how the wearer is into `into`. What is not tracked stays 0, and so does what is no number, as the Mac would end the connection for
        /// one. False: not even the rig is anywhere, and there is nothing to be said.
        /// </summary>
        public static bool Pose(byte[] into, in Wearer wearer, long e, long g, long n, long t)
        {
            if (!Good(wearer.Rig) || !Good(wearer.Yaw)) return false;
            Array.Clear(into, 0, PoseSize);
            bool head = wearer.Tracked && Good(wearer.Head) && Good(wearer.Turn), left = Good(wearer.Left), right = Good(wearer.Right);
            into[0] = into[1] = 1;
            U16(into, 2, (head ? 1 : 0) | (left ? 2 : 0) | (right ? 4 : 0) | (wearer.Focus ? 8 : 0));
            U32(into, 4, e);
            U32(into, 8, g);
            U32(into, 12, n);
            U32(into, 16, t);
            U32(into, 20, wearer.In);
            U16(into, 24, wearer.Jump);
            At(into, 28, wearer.Rig);
            F32(into, 40, wearer.Yaw);
            if (head)
            {
                At(into, 44, wearer.Head);
                Turn(into, 56, wearer.Turn);
            }
            Hand(into, 64, left, wearer.Left);
            Hand(into, 92, right, wearer.Right);
            into[120] = Squeezed(wearer.Left.Grip);
            into[121] = Squeezed(wearer.Right.Grip);
            into[122] = Squeezed(wearer.Left.Trigger);
            into[123] = Squeezed(wearer.Right.Trigger);
            into[124] = Pushed(wearer.Left.Stick.x);
            into[125] = Pushed(wearer.Left.Stick.y);
            into[126] = Pushed(wearer.Right.Stick.x);
            into[127] = Pushed(wearer.Right.Stick.y);
            return true;
        }

        /// <summary>Reads how the wearer is, with its generation, number and time, or a WireFault. What is not tracked is nowhere: nobody may ask where.</summary>
        public static (long E, long G, long N, long T) Pose(byte[] data, int length, out Wearer wearer)
        {
            if (length != PoseSize || data[0] != 1 || data[1] != 1) throw new WireFault("not_understood");
            int bits = BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(data, 2, 2));
            wearer = new Wearer
            {
                Ready = true, Tracked = (bits & 1) != 0, Focus = (bits & 8) != 0, In = Read32(data, 20), Jump = BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(data, 24, 2)),
                Rig = Read3(data, 28), Yaw = ReadF(data, 40), Head = Read3(data, 44), Turn = ReadTurn(data, 56),
                Left = ReadHand(data, 64, (bits & 2) != 0, 0), Right = ReadHand(data, 92, (bits & 4) != 0, 1)
            };
            if (!Good(wearer.Rig) || !Good(wearer.Yaw) || !Good(wearer.Head) || !Good(wearer.Left.At) || !Good(wearer.Right.At)) throw new WireFault("not_understood");
            return (Read32(data, 4), Read32(data, 8), Read32(data, 12), Read32(data, 16));
        }

        static Wearer.Hand ReadHand(byte[] data, int at, bool tracked, int k) => new Wearer.Hand
        {
            Tracked = tracked, At = Read3(data, at), Turn = ReadTurn(data, at + 12), Points = ReadTurn(data, at + 20), Grip = data[120 + k] / 255f, Trigger = data[122 + k] / 255f,
            Stick = new Vector2(unchecked((sbyte)data[124 + 2 * k]), unchecked((sbyte)data[125 + 2 * k])) / 127f
        };

        static Vector3 Read3(byte[] data, int at) => new Vector3(ReadF(data, at), ReadF(data, at + 4), ReadF(data, at + 8));

        static Quaternion ReadTurn(byte[] data, int at)
        {
            var q = new Quaternion(Read16(data, at) / 32767f, Read16(data, at + 2) / 32767f, Read16(data, at + 4) / 32767f, Read16(data, at + 6) / 32767f);
            return Quaternion.Dot(q, q) < 0.5f ? Quaternion.identity : q.normalized;
        }

        static void Hand(byte[] into, int at, bool tracked, in Wearer.Hand hand)
        {
            if (!tracked) return;
            At(into, at, hand.At);
            Turn(into, at + 12, hand.Turn);
            Turn(into, at + 20, hand.Points);
        }

        static void U16(byte[] into, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(new Span<byte>(into, at, 2), (ushort)value);
        static void U32(byte[] into, int at, long value) => BinaryPrimitives.WriteUInt32LittleEndian(new Span<byte>(into, at, 4), (uint)value);
        static void F32(byte[] into, int at, float value) => BinaryPrimitives.WriteInt32LittleEndian(new Span<byte>(into, at, 4), BitConverter.SingleToInt32Bits(value));
        static void At(byte[] into, int at, Vector3 v) { F32(into, at, v.x); F32(into, at + 4, v.y); F32(into, at + 8, v.z); }
        static short Part(float f) => (short)Mathf.RoundToInt(Mathf.Clamp(f, -1f, 1f) * 32767f);
        static byte Squeezed(float f) => Good(f) ? (byte)Mathf.RoundToInt(Mathf.Clamp01(f) * 255f) : (byte)0;
        static byte Pushed(float f) => Good(f) ? unchecked((byte)(sbyte)Mathf.RoundToInt(Mathf.Clamp(f, -1f, 1f) * 127f)) : (byte)0;

        static void Turn(byte[] into, int at, Quaternion q)
        {
            for (int k = 0; k < 4; k++) BinaryPrimitives.WriteInt16LittleEndian(new Span<byte>(into, at + 2 * k, 2), Part(q[k]));
        }

        /// <summary>Reads what moves out of the first `length` bytes, or a WireFault.</summary>
        public static void Motion(byte[] data, int length, HostedMotion into)
        {
            if (length < MotionHead || length > LongestMotion || data[0] != 2 || data[1] != 1) throw new WireFault("not_understood");
            int count = BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(data, 2, 2));
            if (length != MotionHead + MotionThing * count) throw new WireFault("not_understood");
            into.E = Read32(data, 4);
            into.G = Read32(data, 8);
            into.N = Read32(data, 12);
            into.Tick = Read32(data, 16);
            into.Rev = Read32(data, 20);
            into.Rate = BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(data, 24, 2)) / 1000f;
            into.Count = count;
            if (into.Things.Length < count) into.Things = new HostedMotion.Thing[Math.Max(count, 2 * into.Things.Length)];
            for (int each = 0, at = MotionHead; each < count; each++, at += MotionThing)
            {
                var thing = new HostedMotion.Thing
                {
                    I = Read32(data, at),
                    At = new Vector3(ReadF(data, at + 4), ReadF(data, at + 8), ReadF(data, at + 12)),
                    Turn = new Quaternion(Read16(data, at + 16) / 32767f, Read16(data, at + 18) / 32767f, Read16(data, at + 20) / 32767f, Read16(data, at + 22) / 32767f),
                    Speed = new Vector3(Read16(data, at + 24), Read16(data, at + 26), Read16(data, at + 28)) / 100f,
                    Does = BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(data, at + 30, 2))
                };
                if (!Good(thing.At)) throw new WireFault("not_understood");
                into.Things[each] = thing;
            }
        }

        /// <summary>The bytes of what moves. What is no number has not been anywhere, and is left out.</summary>
        public static byte[] Motion(HostedMotion moves)
        {
            int count = 0;
            var data = new byte[MotionHead + MotionThing * moves.Count];
            for (int each = 0, at = MotionHead; each < moves.Count; each++)
            {
                ref HostedMotion.Thing thing = ref moves.Things[each];
                if (!Good(thing.At) || !Good(thing.Turn) || !Good(thing.Speed)) continue;
                U32(data, at, thing.I);
                At(data, at + 4, thing.At);
                Turn(data, at + 16, thing.Turn);
                for (int k = 0; k < 3; k++) BinaryPrimitives.WriteInt16LittleEndian(new Span<byte>(data, at + 24 + 2 * k, 2), (short)Mathf.RoundToInt(Mathf.Clamp(thing.Speed[k] * 100f, -32767f, 32767f)));
                U16(data, at + 30, thing.Does);
                at += MotionThing;
                count++;
            }
            data[0] = 2;
            data[1] = 1;
            U16(data, 2, count);
            U32(data, 4, moves.E);
            U32(data, 8, moves.G);
            U32(data, 12, moves.N);
            U32(data, 16, moves.Tick);
            U32(data, 20, moves.Rev);
            U16(data, 24, Mathf.RoundToInt(moves.Rate * 1000f));
            if (count < moves.Count) Array.Resize(ref data, MotionHead + MotionThing * count);
            return data;
        }

        static long Read32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(data, at, 4));
        static short Read16(byte[] data, int at) => BinaryPrimitives.ReadInt16LittleEndian(new ReadOnlySpan<byte>(data, at, 2));
        static float ReadF(byte[] data, int at) => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(new ReadOnlySpan<byte>(data, at, 4)));
    }

    /// <summary>What has been had from the other end. What is ordered is read once and with nothing missing before it; of the rest only what is newer.</summary>
    public sealed class Heard
    {
        static readonly HashSet<string> Latest = new HashSet<string> { "beat", "pose", "motion", "renew", "lease" };

        readonly Dictionary<string, long> _newest = new Dictionary<string, long>();
        long _n;

        public long E { get; private set; }

        /// <summary>An epoch begins, and the counting with it.</summary>
        public void Anew(long e)
        {
            E = e;
            _n = 0;
            _newest.Clear();
        }

        /// <summary>Of what only the newest matters: whether this is.</summary>
        public bool Newer(string kind, long n)
        {
            if (_newest.TryGetValue(kind, out long last) && n <= last) return false;
            _newest[kind] = n;
            return true;
        }

        /// <summary>Whether it is to be read, or was had already, or is of another epoch. A WireFault if something before it is missing.</summary>
        public bool Reads(Dictionary<string, object> said)
        {
            if (said.Number("e") != E) return false;
            string kind = Wire.Word(said, "k");
            long n = Wire.Whole(said, "n", 1);
            if (Latest.Contains(kind)) return Newer(kind, n);
            if (n <= _n) return false;
            if (n != _n + 1) throw new WireFault("out_of_order");
            _n = n;
            return true;
        }
    }
}
