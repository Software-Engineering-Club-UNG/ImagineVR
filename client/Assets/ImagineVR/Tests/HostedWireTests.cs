using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>What the headset and the Mac say to each other, held to the examples that the service is held to as well: shared/hosted-wire.json (#274).</summary>
    public sealed class HostedWireTests
    {
        static readonly Dictionary<string, object> Said = Hosted.Shared("hosted-wire");

        static float[] Numbers(Dictionary<string, object> of, string name) => ((List<object>)of.Get(name)).Select(each => (float)(double)each).ToArray();
        static Vector3 At(float[] n) => new Vector3(n[0], n[1], n[2]);
        static Quaternion Turn(float[] n, int from) => new Quaternion(n[from], n[from + 1], n[from + 2], n[from + 3]);

        static Wearer.Hand Hand(Dictionary<string, object> fields, string name, int bit, int side)
        {
            float[] n = Numbers(fields, name), squeezed = Numbers(fields, "squeezed"), sticks = Numbers(fields, "sticks");
            return new Wearer.Hand
            {
                Tracked = ((int)fields.Number("bits") & bit) != 0, At = At(n), Turn = Turn(n, 3), Points = Turn(n, 7),
                Grip = squeezed[side] / 255f, Trigger = squeezed[side + 2] / 255f, Stick = new Vector2(sticks[2 * side], sticks[2 * side + 1]) / 127f
            };
        }

        [Test]
        public void APoseIsWrittenAsTheMacReadsIt()
        {
            foreach (Dictionary<string, object> each in Said.Each("pose"))
            {
                Dictionary<string, object> fields = each.Under("fields");
                float[] rig = Numbers(fields, "rig"), head = Numbers(fields, "head");
                int bits = (int)fields.Number("bits");
                var wearer = new Wearer
                {
                    Ready = true, Focus = (bits & 8) != 0, Tracked = (bits & 1) != 0, Head = At(head), Turn = Turn(head, 3), Rig = At(rig), Yaw = rig[3],
                    In = (long)fields.Number("in"), Jump = (ushort)fields.Number("jump"), Left = Hand(fields, "left", 2, 0), Right = Hand(fields, "right", 4, 1)
                };
                var into = new byte[Wire.PoseSize];
                Assert.IsTrue(Wire.Pose(into, wearer, (long)fields.Number("e"), (long)fields.Number("g"), (long)fields.Number("n"), (long)fields.Number("t")));
                Assert.AreEqual(each.Text("hex"), Crypto.Hex(into), each.Text("why"));

                // and as the Mac's world has it from there
                (long e, long g, long n, long t) = Wire.Pose(into, into.Length, out Wearer read);
                Assert.AreEqual((fields.Number("e"), fields.Number("g"), fields.Number("n"), fields.Number("t")), ((double?)e, (double?)g, (double?)n, (double?)t));
                Assert.AreEqual((wearer.Tracked, wearer.Focus, wearer.Left.Tracked, wearer.Right.Tracked, wearer.In, wearer.Jump), (read.Tracked, read.Focus, read.Left.Tracked, read.Right.Tracked, read.In, read.Jump));
                var again = new byte[Wire.PoseSize];
                Assert.IsTrue(Wire.Pose(again, read, e, g, n, t));
                Assert.AreEqual(each.Text("hex"), Crypto.Hex(again), each.Text("why"));
            }
            foreach (Dictionary<string, object> each in Said.Under("bad").Each("pose"))
            {
                byte[] bad = Hosted.Hex(each.Text("hex"));
                Assert.Throws<WireFault>(() => Wire.Pose(bad, bad.Length, out _), each.Text("why"));
            }
        }

        [Test]
        public void APlaceThatIsNoNumberIsNeverSaid()
        {
            // the Mac ends the connection for one, and a headset that has just lost its tracking has been seen to give them
            var into = new byte[Wire.PoseSize];
            Wearer wearer = Hosted.Wearing();
            wearer.Head = new Vector3(float.NaN, 1f, 0f);
            wearer.Right.At = new Vector3(0f, float.PositiveInfinity, 0f);
            wearer.Right.Grip = float.NaN;
            Assert.IsTrue(Wire.Pose(into, wearer, 1, 1, 1, 1));
            Assert.AreEqual(8, into[2], "it says that something is tracked");
            Assert.IsTrue(into.Skip(44).All(each => each == 0));
            wearer.Rig = new Vector3(0f, float.NaN, 0f);
            Assert.IsFalse(Wire.Pose(into, wearer, 1, 1, 1, 1));
        }

        [Test]
        public void WhatMovesIsReadAsTheMacWroteIt()
        {
            var motion = new HostedMotion();
            foreach (Dictionary<string, object> each in Said.Each("motion"))
            {
                Dictionary<string, object> fields = each.Under("fields");
                byte[] data = Hosted.Hex(each.Text("hex"));
                // as a carrier has it: in a buffer that is longer, with something else behind it
                Wire.Motion(data.Concat(new byte[] { 1, 2, 3 }).ToArray(), data.Length, motion);
                Assert.AreEqual(new[] { fields.Number("e"), fields.Number("g"), fields.Number("n"), fields.Number("tick"), fields.Number("rev") }, new double?[] { motion.E, motion.G, motion.N, motion.Tick, motion.Rev });
                Assert.AreEqual((double)fields.Number("speed") / 1000.0, motion.Rate, 1e-6);
                List<Dictionary<string, object>> things = fields.Each("things").ToList();
                Assert.AreEqual(things.Count, motion.Count);
                for (int i = 0; i < things.Count; i++)
                {
                    HostedMotion.Thing thing = motion.Things[i];
                    Assert.AreEqual(things[i].Number("i"), thing.I);
                    Assert.AreEqual(things[i].Number("does"), thing.Does);
                    Assert.Less((At(Numbers(things[i], "at")) - thing.At).magnitude, 1e-4);
                    Assert.Less((At(Numbers(things[i], "v")) - thing.Speed).magnitude, 0.01);
                    float[] q = Numbers(things[i], "q");
                    for (int k = 0; k < 4; k++) Assert.AreEqual(q[k], thing.Turn[k], 1e-4);
                }
                CollectionAssert.AreEqual(data, Wire.Motion(motion), "and written as it is read");
            }
            foreach (Dictionary<string, object> each in Said.Under("bad").Each("motion"))
            {
                byte[] data = Hosted.Hex(each.Text("hex"));
                Assert.AreEqual("not_understood", Hosted.Code(() => Wire.Motion(data, data.Length, motion)), each.Text("why"));
            }
        }

        [Test]
        public void ATextIsReadOrEndsTheConnection()
        {
            foreach (Dictionary<string, object> each in Said.Each("texts"))
            {
                string text = each.Text("text");
                if (each.Number("fill") is double fill) text = "{\"k\":\"act\",\"x\":\"" + new string('x', (int)fill - 18) + "\"}";
                else if (each.Under("repeat") is Dictionary<string, object> repeat) text = "{\"k\":\"act\",\"x\":" + new string('[', (int)repeat.Number("open"));
                if (each.Number("fill") is double bytes) Assert.AreEqual((int)bytes, text.Length);
                Assert.AreEqual(each.Text("code"), Hosted.Code(() => Wire.Read(text)), each.Text("why"));
            }
            Assert.AreEqual("too_long", Hosted.Code(() => Wire.Read("{\"k\":\"" + new string('ä', 2048) + "\"}", Wire.LongestBefore)), "it is bytes that count, and not letters");
        }

        [Test]
        public void WhatIsOrderedIsReadOnceAndWithNothingMissing()
        {
            foreach (Dictionary<string, object> each in Said.Each("heard"))
            {
                var heard = new Heard();
                heard.Anew(7);
                foreach (List<object> message in (List<object>)each.Get("messages"))
                {
                    var said = (Dictionary<string, object>)message[0];
                    string became = null;
                    string code = Hosted.Code(() => became = heard.Reads(said) ? "read" : "dropped");
                    Assert.AreEqual(message[1], code ?? became, each.Text("why") + ": " + MiniJson.Serialize(said));
                }
            }
        }

        [Test]
        public void CommitsAreShownInOrderAndWhatIsMissingIsAskedFor()
        {
            foreach (Dictionary<string, object> each in Said.Each("commits"))
            {
                string why = each.Text("why");
                PlainMac mac = PlainMac.Playing((long)each.Number("g"), (long)each.Number("rev"));
                double began = mac.Now;
                foreach (Dictionary<string, object> step in each.Each("steps"))
                {
                    mac.Goes(began + (double)step.Number("at") - mac.Now);
                    if (step.Under("comes") is Dictionary<string, object> comes) mac.Says(new Dictionary<string, object>(comes));
                    mac.Goes(0.0);
                    long[] applied = mac.Shows().Cast<HostedCommit>().Select(commit => commit.Rev).ToArray();
                    Assert.AreEqual(((List<object>)step.Get("applies")).Select(one => (long)(double)one).ToArray(), applied, why + " at " + step.Number("at"));
                    List<Dictionary<string, object>> says = step.Each("says").ToList();
                    Assert.AreEqual(says.Select(one => (one.Text("k"), one.Number("g"), one.Number("from"))).ToArray(), mac.Heard.Select(one => (one.Text("k"), one.Number("g"), one.Number("from"))).ToArray(), why + " at " + step.Number("at"));
                    mac.Heard.Clear();
                    if (step.Get("may_act") is bool may) Assert.AreEqual(may, mac.Seat.InStep, why);
                }
                Assert.AreEqual((long)each.Under("ends").Number("rev"), mac.Seat.Has.Rev, why);
            }
        }
    }
}
