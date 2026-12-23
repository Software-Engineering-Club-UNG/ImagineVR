using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>Roads as places to race on and to drive over: laps counted once, and decks, bridges and tracks that hold up what is on them.</summary>
    public class RoadTests
    {
        const float Frame = 1f / 72f;
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _world.Roads = new RoadSystem(_world);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            foreach (Creature c in Object.FindObjectsByType<Creature>(FindObjectsSortMode.None)) Object.DestroyImmediate(c.gameObject);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        // ------------------------------------------------------------------ laps

        /// <summary>The lines of shared/playbook/race.ndjson that make it a race, as the server's checker sends them on.</summary>
        static readonly string[] Race =
        {
            "{\"op\":\"road\",\"id\":\"track\",\"kind\":\"track\",\"shape\":\"oval\",\"at\":[0.0,0.0,60.0],\"size\":[260.0,150.0],\"width\":14.0,\"barriers\":true,\"checkpoints\":6}",
            "{\"op\":\"var\",\"name\":\"laps_to_go\",\"value\":3.0,\"label\":\"Laps to go\"}",
            "{\"op\":\"when\",\"id\":\"lapped\",\"event\":\"lap\",\"target\":\"any\",\"do\":[{\"act\":\"add\",\"var\":\"laps_to_go\",\"by\":-1.0},{\"act\":\"banner\",\"text\":\"Lap {lap}: {lap_time}s (best {best_lap}s)\"},{\"act\":\"sound\",\"name\":\"beep\"}]}",
            "{\"op\":\"when\",\"id\":\"finish\",\"event\":\"becomes\",\"target\":\"any\",\"test\":\"laps_to_go <= 0\",\"do\":[{\"act\":\"win\",\"text\":\"Chequered flag! Best lap {best_lap}s\"},{\"act\":\"sound\",\"name\":\"cheer\"},{\"act\":\"set\",\"delay\":8.0,\"var\":\"laps_to_go\",\"to\":3.0}]}",
        };

        /// <summary>The middle of the only road there is, from its start line round to it again.</summary>
        List<Vector3> Circuit()
        {
            var ends = new List<Vector4>();
            _world.Roads.Near(0f, 0f, 5000f, ends, new List<float>());
            var line = new List<Vector3>();
            foreach (Vector4 e in ends) line.Add(new Vector3(e.x, 1.6f, e.y));
            line.Add(new Vector3(ends[ends.Count - 1].z, 1.6f, ends[ends.Count - 1].w));
            line.Add(line[0]);
            return line;
        }

        /// <summary>The user is taken along a line, `step` metres a frame.</summary>
        IEnumerator Go(List<Vector3> line, float step = 3f)
        {
            foreach (Vector3 to in line)
                while (_head.transform.position != to)
                {
                    _head.transform.position = Vector3.MoveTowards(_head.transform.position, to, step);
                    yield return null;
                }
        }

        double Number(string name) => _world.Play.Number(name);

        void Listen(string id, string target)
        {
            Play("{\"op\":\"var\",\"name\":\"" + id + "\",\"value\":0}");
            Play("{\"op\":\"when\",\"id\":\"on_" + id + "\",\"event\":\"lap\",\"target\":\"" + target + "\",\"do\":[{\"act\":\"add\",\"var\":\"" + id + "\"}]}");
        }

        [UnityTest]
        public IEnumerator TheServersRaceIsThreeLapsLongAndWonOnce()
        {
            foreach (string line in Race) Play(line);
            Listen("by_user", "player");
            Listen("by_road", "track");
            Listen("elsewhere", "other_road");
            List<Vector3> circuit = Circuit();
            _head.transform.position = circuit[0];
            yield return Seconds(0.3f);
            Assert.AreEqual(3.0, Number("laps_to_go"), 0.01);
            for (int lap = 1; lap <= 3; lap++)
            {
                Assert.AreEqual(0.0, Number("wins"), 0.01, "not won before three laps");
                yield return Go(circuit);
                yield return Seconds(0.3f);
                Assert.AreEqual(lap, Number("lap"), 0.01);
                Assert.AreEqual(3.0 - lap, Number("laps_to_go"), 0.01, "to go after lap " + lap);
                Assert.AreEqual(lap, Number("by_user"), 0.01, "a rule about the user hears each lap once");
                Assert.AreEqual(lap, Number("by_road"), 0.01, "a rule about the road hears each lap once");
            }
            Assert.AreEqual(1.0, Number("wins"), 0.01);
            Assert.AreEqual(0.0, Number("elsewhere"), 0.01, "a rule about another road hears nothing");
            yield return Go(circuit.GetRange(0, circuit.Count / 2));
            Assert.AreEqual(1.0, Number("wins"), 0.01, "won once");
        }

        [UnityTest]
        public IEnumerator CuttingAcrossOrTurningBackIsNotALap()
        {
            foreach (string line in Race) Play(line);
            List<Vector3> circuit = Circuit();
            _head.transform.position = circuit[0];
            yield return null;
            // straight over the grass to the far side, and home along the road from there
            int half = circuit.Count / 2;
            yield return Go(circuit.GetRange(half, circuit.Count - half));
            Assert.AreEqual(0.0, Number("lap"), 0.01, "half of it was never driven");
            // over the line and back over it, again and again
            for (int i = 0; i < 4; i++)
            {
                yield return Go(new List<Vector3> { circuit[2], circuit[0], circuit[circuit.Count - 3], circuit[0] });
                Assert.AreEqual(0.0, Number("lap"), 0.01, "to and fro over the line");
            }
            // nearly all the way round, and all the way back
            List<Vector3> most = circuit.GetRange(0, circuit.Count * 9 / 10);
            yield return Go(most);
            most.Reverse();
            yield return Go(most);
            Assert.AreEqual(0.0, Number("lap"), 0.01, "it was never finished");
            yield return Go(circuit);
            Assert.AreEqual(1.0, Number("lap"), 0.01, "and once driven properly it counts");
            Assert.AreEqual(2.0, Number("laps_to_go"), 0.01);
        }

        [UnityTest]
        public IEnumerator ACircuitTooSmallForItsCheckpointsMustStillBeGoneRound(
            [Values("\"radius\":8,\"checkpoints\":12", "\"radius\":30,\"checkpoints\":1", "\"radius\":30,\"checkpoints\":2")] string circuit)
        {
            Play("{\"op\":\"road\",\"id\":\"ring\",\"kind\":\"path\",\"shape\":\"ring\",\"width\":4," + circuit + "}");
            List<Vector3> round = Circuit();
            _head.transform.position = round[0];
            yield return Seconds(1f);
            Assert.AreEqual(0.0, Number("lap"), 0.01, "standing at the line");
            var middle = new Vector3(0f, 1.6f, 0f);
            foreach (Vector3 p in round) middle += new Vector3(p.x, 0f, p.z) / round.Count;
            var about = new List<Vector3>();
            for (int i = 0; i < 40; i++) about.Add(middle + Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward);
            yield return Go(about, 0.5f);
            Assert.AreEqual(0.0, Number("lap"), 0.01, "pacing about in the middle of it");
            int half = round.Count / 2;
            for (int i = 0; i < 2; i++)
            {
                List<Vector3> there = round.GetRange(0, half + 1);
                yield return Go(there, 1f);
                there.Reverse();
                yield return Go(there, 1f);
            }
            Assert.AreEqual(0.0, Number("lap"), 0.01, "half way and back, twice");
            yield return Go(round, 1f);
            yield return Go(round, 1f);
            Assert.AreEqual(2.0, Number("lap"), 0.01, "round it twice");
        }
    }
}
