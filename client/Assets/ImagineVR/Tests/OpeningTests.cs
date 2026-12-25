using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>What is seen to have a way through it can be gone through, and what stands beside the way still stops things.</summary>
    public sealed class OpeningTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, -20f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        void Make(string name, string parts) => Play("{\"op\":\"make\",\"name\":\"" + name + "\",\"parts\":[" + parts + "]}");

        static string Part(string shape, float x, float y, float z, float sx, float sy, float sz, string more = "") =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, "{{\"shape\":\"{0}\",\"position\":[{1},{2},{3}],\"scale\":[{4},{5},{6}]{7}}}", shape, x, y, z, sx, sy, sz, more);

        GameObject Body(string id) => _world.Objects.Get(id).Extras.Single(e => e != null && e.name == "Solid");
        Prop Only(string id) => _world.Props.All.Single(p => p != null && p.GroupId == id);

        /// <summary>Things with a way through them or into them, and where in each a ball can pass: from, to, how big a ball. Those with no parts are the library's own.</summary>
        static readonly (string name, string parts, Vector3 from, Vector3 to, float radius)[] Open =
        {
            ("arch", Part("arch", 0, 1.5f, 0, 3, 3, 0.8f), new Vector3(0, 0.6f, -2), new Vector3(0, 0.6f, 2), 0.5f),
            ("goal", Part("cylinder", -1.5f, 1, 0, 0.1f, 2, 0.1f) + "," + Part("cylinder", 1.5f, 1, 0, 0.1f, 2, 0.1f) + "," + Part("cylinder", 0, 2, 0, 0.1f, 3, 0.1f, ",\"rotation\":[0,0,90]"), new Vector3(0, 1, -2), new Vector3(0, 1, 2), 0.8f),
            ("trestle", Part("cube", 0, 0.8f, 0, 2, 0.1f, 1) + "," + Part("cube", -0.9f, 0.4f, -0.4f, 0.1f, 0.8f, 0.1f, ",\"repeat\":2,\"step\":[0,0,0.8]") + "," + Part("cube", 0.9f, 0.4f, -0.4f, 0.1f, 0.8f, 0.1f, ",\"repeat\":2,\"step\":[0,0,0.8]"), new Vector3(0, 0.4f, -2), new Vector3(0, 0.4f, 2), 0.3f),
            ("hoop", Part("torus", 0, 2, 0, 2, 2, 2, ",\"rotation\":[90,0,0],\"radius\":0.05") + "," + Part("cube", 0, 0.5f, 0, 0.1f, 1, 0.1f), new Vector3(0, 2, -2), new Vector3(0, 2, 2), 0.55f),
            ("wicket", "{\"shape\":\"tube\",\"points\":[[-0.06,0,0],[-0.06,0.25,0],[0,0.3,0],[0.06,0.25,0],[0.06,0,0]],\"radius\":0.006}", new Vector3(0, 0.1f, -1), new Vector3(0, 0.1f, 1), 0.035f),
            ("gateway", "{\"shape\":\"slab\",\"outline\":[[-4,0],[-4,5],[4,5],[4,0],[1.2,0],[1.2,2.6],[0,3.4],[-1.2,2.6],[-1.2,0]],\"thickness\":1,\"rotation\":[0,90,0]}", new Vector3(0, 1.2f, -2), new Vector3(0, 1.2f, 2), 1f),
            ("pipe", "{\"shape\":\"lathe\",\"profile\":[[1,-3],[1.2,-3],[1.2,3],[1,3],[1,-3]],\"rotation\":[90,0,0],\"position\":[0,1.2,0]}", new Vector3(0, 1.2f, -5), new Vector3(0, 1.2f, 5), 0.7f),
            ("hut", Part("cube", -1.5f, 1.2f, 0, 0.2f, 2.4f, 3) + "," + Part("cube", 1.5f, 1.2f, 0, 0.2f, 2.4f, 3) + "," + Part("cube", 0, 1.2f, 1.5f, 3, 2.4f, 0.2f) + "," + Part("cube", -1, 1.2f, -1.5f, 1, 2.4f, 0.2f) + "," + Part("cube", 1, 1.2f, -1.5f, 1, 2.4f, 0.2f) + "," + Part("pyramid", 0, 3, 0, 3.6f, 1.2f, 3.6f),
                new Vector3(0, 1, -3), new Vector3(0, 1, 0.8f), 0.4f),
            ("bin", Part("cube", 0, 0.05f, 0, 1, 0.1f, 1) + "," + Part("cube", -0.45f, 0.5f, 0, 0.1f, 1, 1) + "," + Part("cube", 0.45f, 0.5f, 0, 0.1f, 1, 1) + "," + Part("cube", 0, 0.5f, -0.45f, 1, 1, 0.1f) + "," + Part("cube", 0, 0.5f, 0.45f, 1, 1, 0.1f), new Vector3(0, 2, 0), new Vector3(0, 0.45f, 0), 0.3f),
            ("frame", Part("cube", 0.4f, 1.1f, -1, 0.08f, 2.4f, 0.08f, ",\"rotation\":[0,0,20]") + "," + Part("cube", -0.4f, 1.1f, -1, 0.08f, 2.4f, 0.08f, ",\"rotation\":[0,0,-20]") + "," + Part("cube", 0.4f, 1.1f, 1, 0.08f, 2.4f, 0.08f, ",\"rotation\":[0,0,20]") + "," + Part("cube", -0.4f, 1.1f, 1, 0.08f, 2.4f, 0.08f, ",\"rotation\":[0,0,-20]") + "," + Part("cube", 0, 2.2f, 0, 0.08f, 0.08f, 2.2f),
                new Vector3(0, 0.4f, -2), new Vector3(0, 0.4f, 2), 0.25f),
            ("basketball_hoop", null, new Vector3(0, 4.3f, 0.28f), new Vector3(0, 1, 0.28f), 0.12f),
            ("soccer_goal", null, new Vector3(0, 0.45f, 2), new Vector3(0, 0.45f, -0.6f), 0.4f),
        };

        static readonly (string name, string parts)[] Plain =
        {
            ("block", Part("cube", 0, 0.5f, 0, 1, 1, 1)),
            ("snowman", Part("sphere", 0, 0.5f, 0, 1, 1, 1) + "," + Part("sphere", 0, 1.3f, 0, 0.7f, 0.7f, 0.7f) + "," + Part("sphere", 0, 1.8f, 0, 0.4f, 0.4f, 0.4f)),
            ("oak", Part("cylinder", 0, 1, 0, 0.4f, 2, 0.4f) + "," + Part("blob", 0, 3, 0, 3, 2.5f, 3)),
            ("couch", Part("cube", 0, 0.25f, 0, 2, 0.5f, 0.9f) + "," + Part("cube", 0, 0.6f, -0.35f, 2, 0.8f, 0.2f)),
            ("clapboard", Part("cube", 0, 0.1f, 0, 2, 0.18f, 0.1f, ",\"repeat\":10,\"step\":[0,0.2,0]") + "," + Part("cube", 0, 1, -0.1f, 2, 2, 0.1f)),
            ("post", Part("cube", 0, 0.05f, 0, 1, 0.1f, 1) + "," + Part("cylinder", 0, 1, 0, 0.1f, 2, 0.1f) + "," + Part("cube", 0, 2, 0, 1, 0.3f, 0.05f)),
            ("cushion", Part("lathe", 0, 0, 0, 1, 1, 1, ",\"profile\":[[0,0],[0.5,0.1],[0.5,0.3],[0,0.4]]")),
        };

        [UnityTest]
        public IEnumerator AWayThroughIsLeftOpenHoweverItIsTurnedAndSized()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");
            yield return Seconds(1f);
            foreach (var (name, parts, from, to, radius) in Open)
            {
                if (parts != null) Make(name, parts);
                AssetDef def = Library.Asset(name);
                Assert.IsNotNull(def.Shapes, name + " has a way through it");
                Assert.That(def.Shapes.Count, Is.InRange(2, Openings.Most), name);
                foreach (var (scale, turn, uneven) in new[] { (1f, 0f, false), (2.5f, 37f, false), (0.4f, -110f, false), (1f, 200f, true) })
                {
                    var size = uneven ? new Vector3(1.5f, 1f, 2f) : Vector3.one * scale;
                    Play(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{{\"op\":\"spawn\",\"id\":\"it\",\"asset\":\"{0}\",\"at\":[3,0,5],\"rot_y\":{1},\"scale\":[{2},{3},{4}],\"solid\":true}}", name, turn, size.x, size.y, size.z));
                    yield return null;      // the one before it is gone
                    Physics.SyncTransforms();
                    Transform body = Body("it").transform;
                    string what = name + " at " + size + " turned " + turn;
                    BoxCollider[] boxes = body.GetComponents<BoxCollider>();
                    Assert.AreEqual(def.Shapes.Count, boxes.Length, what);
                    Vector3 a = body.TransformPoint(from), b = body.TransformPoint(to);
                    float ball = radius * Mathf.Min(size.x, Mathf.Min(size.y, size.z)) * 0.95f;
                    // only what is of this thing: the ground is under it
                    foreach (RaycastHit hit in Physics.SphereCastAll(a, ball, (b - a).normalized, (b - a).magnitude, ~0, QueryTriggerInteraction.Ignore))
                        Assert.IsFalse(hit.collider.transform == body, what + ": something in the way at " + body.InverseTransformPoint(hit.point));
                    // and what is drawn beside the way is solid: rays at the pieces themselves are stopped
                    Bounds all = def.Bounds;
                    all.Expand(0.05f);      // a rod's box is made that thick, whatever the rod is
                    int solid = 0;
                    foreach (Bounds piece in def.Shapes)
                    {
                        Vector3 middle = body.TransformPoint(piece.center);
                        if (Physics.OverlapSphere(middle, 0.001f, ~0, QueryTriggerInteraction.Ignore).Any(c => c.transform == body)) solid++;
                        Assert.IsTrue(all.Contains(piece.min) && all.Contains(piece.max), what + ": a box reaches outside it: " + piece + " of " + def.Bounds);
                    }
                    Assert.AreEqual(def.Shapes.Count, solid, what);
                }
                Play("{\"op\":\"remove\",\"id\":\"it\"}");
                yield return Seconds(0.6f);
            }
        }

        [UnityTest]
        public IEnumerator APlainThingIsStillOneBox()
        {
            yield return null;
            foreach (var (name, parts) in Plain)
            {
                Make(name, parts);
                Play("{\"op\":\"spawn\",\"id\":\"" + name + "\",\"asset\":\"" + name + "\",\"at\":[0,0,5],\"solid\":true}");
                BoxCollider box = Body(name).GetComponents<BoxCollider>().Single();
                Assert.AreEqual(Library.Asset(name).Bounds.center, box.center, name);
                Assert.AreEqual(Library.Asset(name).Bounds.size, box.size, name);
            }
            foreach (string id in new[] { "crate", "ladder", "sports_car", "townhouse", "barrier" }) Assert.IsNull(Library.Asset(id).Shapes, id);
            Assert.IsNotNull(Library.Asset("ring_gate").Shapes);
        }

        [UnityTest]
        public IEnumerator AllOfThemTogetherKeepToTheBudget()
        {
            yield return null;
            Make("gate", Part("arch", 0, 1.5f, 0, 3, 3, 0.8f));
            int each = Library.Asset("gate").Shapes.Count, many = ObjectSystem.MaxBoxes / each + 20;
            Play("{\"op\":\"spawn\",\"id\":\"gates\",\"asset\":\"gate\",\"at\":[0,0,5],\"solid\":true,\"repeat\":" + 24 + ",\"step\":[4,0,0]}");
            for (int k = 0; k * 24 < many; k++) Play("{\"op\":\"spawn\",\"id\":\"gates" + k + "\",\"asset\":\"gate\",\"at\":[0,0," + (10 + k * 3) + "],\"solid\":true,\"repeat\":24,\"step\":[4,0,0]}");
            var bodies = _root.GetComponentsInChildren<Footing>().Where(f => f.name == "Solid").ToList();
            Assert.Greater(bodies.Count, many - 1, "every one of them is solid");
            Assert.LessOrEqual(bodies.Where(b => b.Boxes > 1).Sum(b => b.Boxes), ObjectSystem.MaxBoxes);
            Assert.AreEqual(each, bodies[0].GetComponents<BoxCollider>().Length);
            Assert.AreEqual(1, bodies[bodies.Count - 1].GetComponents<BoxCollider>().Length, "past the budget they are one box each");
        }

        /// <summary>The course in shared/playbook, played: a putt down the middle goes under the windmill and in, one at a support does not.</summary>
        [UnityTest]
        public IEnumerator APuttDownTheMiddleGoesUnderTheWindmillAndIntoTheCup()
        {
            string path = Path.Combine(Application.dataPath, "..", "..", "shared", "playbook", "mini_golf.ndjson");
            foreach (string line in File.ReadAllLines(path).Skip(1)) if (line.Trim().Length > 0) Play(line);
            while (_world.Terrain.Generating) yield return null;
            yield return Seconds(2f);
            Prop ball = Only("golf_ball");
            Vector3 tee = ball.transform.position;
            var said = new List<string>();
            int through = 0, holed = 0, goes = 0;
            // gentle ones, as the course asks for: the felt is what it rolls on, not the grass under that
            foreach (float speed in new[] { 6f, 7f, 9f })
                foreach (float aim in new[] { 0f, -0.6f, 0.6f })
                {
                    goes++;
                    double hole = _world.Play.Number("hole");
                    float furthest = 0f;
                    yield return Putt(tee, Quaternion.Euler(0f, aim, 0f) * Vector3.forward * speed, z => furthest = z);
                    if (furthest > 9f) through++;
                    if (_world.Play.Number("hole") > hole) holed++;
                    said.Add(speed + " m/s, " + aim + " degrees: got to " + furthest.ToString("0.0") + (_world.Play.Number("hole") > hole ? " and in" : ""));
                    _world.Play.Set("hole", 1.0);
                }
            string all = string.Join("; ", said);
            Assert.AreEqual(goes, through, "every one of them is through: " + all);
            Assert.GreaterOrEqual(holed, 6, "and most go in: " + all);
            foreach (float side in new[] { -0.8f, 0.8f, -0.6f, 0.6f, 1f })
                foreach (float speed in new[] { 6f, 14f, 18f })
                {
                    float furthest = 0f;
                    yield return Putt(tee + Vector3.right * side, Vector3.forward * speed, z => furthest = z);
                    Assert.Less(furthest, 7.7f, "a ball at a support, " + side + " to the side at " + speed + " m/s");
                    Assert.Greater(furthest, 7f, "which it did reach");
                }
        }

        IEnumerator Putt(Vector3 from, Vector3 velocity, System.Action<float> furthest)
        {
            yield return Seconds(2.2f);     // one that was holed is put back by the course after two seconds
            Prop ball = Only("golf_ball");
            ball.Body.position = ball.transform.position = from;
            ball.Body.linearVelocity = ball.Body.angularVelocity = Vector3.zero;
            yield return Seconds(0.2f);
            ball.Body.linearVelocity = velocity;
            float most = 0f;
            double hole = _world.Play.Number("hole");
            // until it is in, or lies still
            for (float t = 0f; t < 15f && _world.Play.Number("hole") == hole; t += Frame)
            {
                if (ball == null || t > 0.5f && ball.Body.linearVelocity.sqrMagnitude < 0.0025f) break;
                float z = ball.transform.position.z;
                most = Mathf.Max(most, z);
                yield return null;
            }
            furthest(most);
        }

        /// <summary>An arch of nobody's in particular, turned across the ground: balls go through it, and off its legs.</summary>
        [UnityTest]
        public IEnumerator BallsRollThroughAnyArchAndOffItsLegs()
        {
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"concrete\",\"t\":0.2}");
            yield return Seconds(1f);
            Make("gate", Part("arch", 0, 1.5f, 0, 3, 3, 0.8f));
            Play("{\"op\":\"spawn\",\"id\":\"gate\",\"asset\":\"gate\",\"at\":[2,0,8],\"rot_y\":40,\"scale\":0.6,\"solid\":true}");
            Transform gate = Body("gate").transform;
            foreach (float side in new[] { 0f, -0.4f, 0.4f, 1.23f, -1.23f })
                foreach (float speed in new[] { 3f, 6f, 9f })
                {
                    Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"soccer_ball\",\"at\":[0,0,0],\"physics\":true}");
                    Prop ball = Only("ball");
                    ball.Body.position = ball.transform.position = gate.TransformPoint(new Vector3(side, 0f, -4f)) + Vector3.up * 0.15f;
                    ball.Body.linearVelocity = gate.forward * speed;
                    float most = float.MinValue;
                    // (once in some dozen whole runs one of them has stopped short, and never when asked to: so it says where it went)
                    var went = new System.Text.StringBuilder(" It went, as the gate has it:");
                    int frame = 0;
                    for (float t = 0f; t < 2f; t += Frame)
                    {
                        Vector3 at = gate.InverseTransformPoint(ball.transform.position);
                        most = Mathf.Max(most, at.z);
                        if (frame++ % 9 == 0) went.Append(" ").Append(at.ToString("0.00")).Append(" at ").Append(ball.Body.linearVelocity.magnitude.ToString("0.0")).Append(" m/s, drag ").Append(ball.Body.linearDamping.ToString("0.00")).Append(";");
                        yield return null;
                    }
                    if (Mathf.Abs(side) < 1f) Assert.Greater(most, 1f, "through it: " + side + " from the middle at " + speed + went);
                    else Assert.Less(most, 0f, "off a leg: " + side + " from the middle at " + speed + went);
                }
        }
    }
}
