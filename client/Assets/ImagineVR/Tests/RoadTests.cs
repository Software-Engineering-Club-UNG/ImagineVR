using System.Collections;
using System.Collections.Generic;
using System.IO;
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
        GameObject _root, _head, _rigObject;
        World _world;
        Rig _rig;
        Vehicle _vehicle;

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
            if (_rigObject != null) Object.DestroyImmediate(_rigObject);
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

        // ------------------------------------------------------------------ decks

        /// <summary>A user with a body of their own, who can ride and walk.</summary>
        void Embody()
        {
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _world.Head = _rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(null, _rig.Head);
            _vehicle.Init(_rig, _world, terminal);
            _world.Vehicle = _vehicle;
        }

        IEnumerator Ground(string more)
        {
            Play("{\"op\":\"terrain\",\"material\":\"grass\",\"t\":0.2," + more + "}");
            for (int i = 0; i < 900 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
            yield return Seconds(0.3f);
        }

        /// <summary>Flat ground with a cutting five metres deep across it, from z 32 to 58, and a road over it at three metres: 8 m of room beneath.</summary>
        IEnumerator Bridge(string more = "")
        {
            yield return Ground("\"type\":\"flat\",\"regions\":[{\"at\":[0,0,45],\"size\":[90,26],\"height\":-5,\"level\":true}]");
            Assert.AreEqual(-5f, _world.Terrain.HeightAt(0f, 45f), 0.1f);
            Play("{\"op\":\"road\",\"id\":\"span\",\"kind\":\"bridge\",\"width\":8,\"points\":[[0,0,8],[0,3,26],[0,3,64],[0,0,82]]" + more + "}");
            yield return Seconds(0.2f);
        }

        Prop Only(string id)
        {
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == id) return p;
            Assert.Fail("no prop " + id);
            return null;
        }

        Mesh RoadMesh(string id) => GameObject.Find("Road_" + id).GetComponent<MeshFilter>().sharedMesh;

        /// <summary>The height of the road as it is drawn at this spot: of the surfaces that face up there, the one nearest to `near`. NaN where there is none.</summary>
        static float Drawn(Vector3[] v, int[] t, float x, float z, float near)
        {
            float best = float.NaN;
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                if (Mathf.Min(a.x, b.x, c.x) > x || Mathf.Max(a.x, b.x, c.x) < x || Mathf.Min(a.z, b.z, c.z) > z || Mathf.Max(a.z, b.z, c.z) < z) continue;
                if (Vector3.Cross(b - a, c - a).normalized.y < 0.3f) continue;
                float d = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
                if (Mathf.Abs(d) < 1e-6f) continue;
                float p = ((b.z - c.z) * (x - c.x) + (c.x - b.x) * (z - c.z)) / d, q = ((c.z - a.z) * (x - c.x) + (a.x - c.x) * (z - c.z)) / d;
                if (p < -0.001f || q < -0.001f || p + q > 1.001f) continue;
                float y = p * a.y + q * b.y + (1f - p - q) * c.y;
                if (float.IsNaN(best) || Mathf.Abs(y - near) < Mathf.Abs(best - near)) best = y;
            }
            return best;
        }

        float Drawn(string id, float x, float z, float near) { Mesh m = RoadMesh(id); return Drawn(m.vertices, m.triangles, x, z, near); }

        /// <summary>The underside of what is ridden: where its wheels are.</summary>
        float Wheels => _rigObject.transform.position.y + _vehicle.BodyRest.y + _vehicle.Def.Bounds.min.y;

        static string[] Example(string name) => File.ReadAllLines(Path.Combine(Application.dataPath, "..", "..", "shared", "playbook", name + ".ndjson"));

        [UnityTest]
        public IEnumerator TheCoastersCarStaysOnTheRailsThroughEveryClimbAndDrop()
        {
            Embody();
            string ride = null;
            foreach (string line in Example("coaster"))
            {
                if (line.StartsWith("{\"op\":\"ride\"")) ride = line;
                if (line.StartsWith("{\"op\":\"make\"")) Play(line);
            }
            yield return Ground("\"type\":\"flat\",\"size\":\"wide\"");
            foreach (string line in Example("coaster")) if (line.StartsWith("{\"op\":\"road\"")) Play(line);
            Mesh mesh = RoadMesh("rails");
            Vector3[] v = mesh.vertices;
            int[] t = mesh.triangles;
            // the track goes where it was drawn, two metres (its `height`) above the heights it was drawn at
            Assert.IsTrue(Statement.TryParse(ride, out Statement said) && said.TryPath("path", out List<Vector3> path) && path.Count == 10);
            said.TryPath("path", out path);
            foreach (Vector3 p in path) Assert.AreEqual(p.y + 2f, Drawn(v, t, p.x, p.z, p.y + 2f), 0.25f, "the track at " + p);

            Play(ride);
            yield return Seconds(1f);
            float low = float.MaxValue, high = float.MinValue, worst = 0f, gone = 0f;
            Vector3 was = _rigObject.transform.position, start = was;
            int seen = 0;
            for (int i = 0; i < 4000 && (gone < 200f || Vector3.Distance(was, start) > 3f); i++)
            {
                yield return null;
                Vector3 at = _rigObject.transform.position;
                gone += Vector3.Distance(at, was);
                was = at;
                if (i % 12 != 0) continue;
                float rail = Drawn(v, t, at.x, at.z, Wheels);
                Assert.IsFalse(float.IsNaN(rail), "off the track at " + at);
                low = Mathf.Min(low, rail);
                high = Mathf.Max(high, rail);
                worst = Mathf.Max(worst, Mathf.Abs(Wheels - rail));
                Assert.Less(Mathf.Abs(Wheels - rail), 0.3f, "the car is off its rails at " + at);
                seen++;
            }
            Debug.Log("Roads: coaster: " + seen + " places, track from " + low + " to " + high + " m, wheels at most " + worst + " m from it");
            Assert.Greater(seen, 100, "all the way round");
            Assert.Greater(high - low, 25f, "over the top and down again");
        }

        [UnityTest]
        public IEnumerator ACarCrossesARaisedBridgeOnItsDeck()
        {
            Embody();
            yield return Bridge();
            Play("{\"op\":\"ride\",\"asset\":\"car\"}");
            yield return Seconds(1f);       // (whoever gets into a ride sinks into its seat first, on any ground)
            Assert.AreEqual(8f, _rigObject.transform.position.z, 1f, "it starts on the road");
            _vehicle.Autopilot = Vector2.up;
            int seen = 0;
            float worst = 0f;
            string bare = null;
            for (int i = 0; i < 1500 && _rigObject.transform.position.z < 78f; i++)
            {
                yield return null;
                if (i % 6 != 0) continue;
                Vector3 at = _rigObject.transform.position;
                float deck = Drawn("span", at.x, at.z, Wheels);
                Assert.IsFalse(float.IsNaN(deck), "off the road at " + at);
                worst = Mathf.Max(worst, Mathf.Abs(Wheels - deck));
                Assert.Less(Mathf.Abs(Wheels - deck), 0.2f, "the wheels leave the deck at " + at);
                if (at.z > 30f && at.z < 60f) Assert.Greater(Wheels, 2.8f, "it is held up over the low ground");
                if (Surfaces.At(_world, new Vector3(at.x, deck + 0.5f, at.z), 1.5f) != "asphalt") bare = at.ToString();
                seen++;
            }
            Debug.Log("Roads: bridge: " + seen + " places, wheels at most " + worst + " m from the deck");
            Assert.Greater(_rigObject.transform.position.z, 78f, "it got across");
            Assert.IsNull(bare, "the road was not what it drove on");
            // and off the end of it on to the grass
            for (int i = 0; i < 600 && _rigObject.transform.position.z < 95f; i++) yield return null;
            Assert.AreEqual(_world.Terrain.HeightAt(0f, 95f), Wheels, 0.2f);
        }

        /// <summary>Of a grid's streets the ride takes the one at the user's feet, where the rest of the place is, and not the first that was laid.</summary>
        [UnityTest]
        public IEnumerator ARideInACityStartsOnTheStreetTheUserStandsIn([Values(2, 3, 4)] int blocks)
        {
            Embody();
            Play("{\"op\":\"road\",\"id\":\"grid\",\"kind\":\"street\",\"shape\":\"grid\",\"blocks\":[" + blocks + ",4],\"block\":[60,46]}");
            Play("{\"op\":\"ride\",\"asset\":\"taxi\",\"drive\":\"car\"}");
            yield return Seconds(0.5f);
            Vector3 at = _rigObject.transform.position;
            Assert.Less(new Vector2(at.x, at.z).magnitude, 5f, "starts at " + at);
            Assert.AreEqual("asphalt", Surfaces.At(_world, at + Vector3.up * 0.5f, 2f));
        }

        [UnityTest]
        public IEnumerator WhatIsUnderABridgeStaysUnderIt()
        {
            Embody();
            yield return Bridge();
            _vehicle.PlaceAt(new Vector3(-25f, -5f, 45f), 90f);
            Play("{\"op\":\"ride\",\"asset\":\"car\",\"drive\":\"car\"}");
            _vehicle.PlaceAt(new Vector3(-25f, -5f, 45f), 90f);     // (a ride written after a road starts on it)
            _vehicle.Board(Library.Asset("car"), Color.white, new Vector3(-25f, -5f, 45f), 90f);
            yield return Seconds(1f);
            _vehicle.Autopilot = Vector2.up;
            for (int i = 0; i < 900 && _rigObject.transform.position.x < 25f; i++)
            {
                yield return null;
                Vector3 at = _rigObject.transform.position;
                Assert.AreEqual(_world.Terrain.HeightAt(at.x, at.z), Wheels, 0.25f, "on the ground at " + at);
                if (Mathf.Abs(at.x) < 3f) Assert.AreEqual("grass", Surfaces.At(_world, new Vector3(at.x, Wheels + 0.5f, at.z), 1.5f));
            }
            Assert.Greater(_rigObject.transform.position.x, 25f, "through and out at the other side");
        }

        [UnityTest]
        public IEnumerator ABallStaysUpOnABridgeAndAnotherRollsBeneath()
        {
            yield return Bridge();
            // (heights are above the ground, which is five metres down here)
            Play("{\"op\":\"spawn\",\"id\":\"up\",\"asset\":\"sphere\",\"at\":[1,9,40],\"physics\":true}");
            Play("{\"op\":\"spawn\",\"id\":\"down\",\"asset\":\"sphere\",\"at\":[-7,0.2,45],\"physics\":true}");
            yield return Seconds(2f);
            Prop up = Only("up"), down = Only("down");
            float Deck(Prop p) => Drawn("span", p.transform.position.x, p.transform.position.z, 3f);
            Assert.Greater(up.Shape.bounds.min.y, 2.8f, "it is held up over the low ground");
            Assert.AreEqual(Deck(up), up.Shape.bounds.min.y, 0.08f, "it came to rest on the deck");
            up.Body.WakeUp();
            up.Body.linearVelocity = new Vector3(0f, 0f, 6f);
            down.Body.WakeUp();
            down.Body.linearVelocity = new Vector3(20f, 0f, 0f);
            for (int i = 0; i < 144; i++)
            {
                yield return null;
                Assert.AreEqual(Deck(up), up.Shape.bounds.min.y, 0.15f, "rolling along it at " + up.transform.position);
                Assert.Less(down.Shape.bounds.max.y, 0f, "the other stays below");
            }
            Assert.Greater(up.transform.position.z, 44f);
            Assert.Greater(down.transform.position.x, 0f, "and rolls under it");
        }

        [UnityTest]
        public IEnumerator PeopleWalkOnABridgeAndUnderIt()
        {
            Embody();
            yield return Bridge();
            _vehicle.PlaceAt(new Vector3(0f, 3.2f, 40f), 0f);
            _vehicle.Autopilot = Vector2.up;
            for (int i = 0; i < 300; i++) yield return null;
            Vector3 feet = _rigObject.transform.position;
            Assert.Greater(feet.z, 45f, "the user walks along it");
            Assert.AreEqual(Drawn("span", feet.x, feet.z, 3f), feet.y, 0.1f, "on the deck");    // (which arches a little between its two high points)
            Assert.Greater(feet.y, 2.8f);
            _vehicle.PlaceAt(new Vector3(-7f, -5f, 45f), 90f);
            for (int i = 0; i < 420; i++) yield return null;
            feet = _rigObject.transform.position;
            Assert.Greater(feet.x, 4f, "and under it from side to side");
            Assert.AreEqual(-5f, feet.y, 0.2f);

            Play("{\"op\":\"spawn\",\"id\":\"ann\",\"asset\":\"person\",\"at\":[0,8.1,45],\"behavior\":\"wander\"}");
            Play("{\"op\":\"spawn\",\"id\":\"bob\",\"asset\":\"person\",\"at\":[0,0,45],\"behavior\":\"wander\"}");
            yield return null;
            Creature ann = Creature.All.Find(c => c.GroupId == "ann"), bob = Creature.All.Find(c => c.GroupId == "bob");
            Vector3[] v = RoadMesh("span").vertices;
            int[] t = RoadMesh("span").triangles;
            for (int i = 0; i < 2000; i++)
            {
                yield return null;
                if (i % 5 != 0) continue;
                Vector3 a = ann.transform.position, b = bob.transform.position;
                Assert.AreEqual(Drawn(v, t, a.x, a.z, a.y), a.y, 0.1f, "on the bridge at " + a);
                Assert.AreEqual(_world.Terrain.HeightAt(b.x, b.z), b.y, 0.1f, "on the ground at " + b);
            }
        }

        [UnityTest]
        public IEnumerator WhatDrivesARaisedRoadKeepsToItsDeck()
        {
            yield return Ground("\"type\":\"flat\"");
            Play("{\"op\":\"road\",\"id\":\"flyover\",\"kind\":\"street\",\"shape\":\"straight\",\"at\":[0,0,30],\"rot_y\":90,\"length\":80,\"height\":6," +
                "\"lamps\":true,\"traffic\":{\"assets\":[\"car\"],\"count\":4},\"walkers\":{\"count\":3}}");
            Play("{\"op\":\"spawn\",\"id\":\"below\",\"asset\":\"car\",\"path\":[[0,0,10],[0,0,50]],\"speed\":10}");
            int above = 0, below = 0;
            for (int i = 0; i < 600; i++)
            {
                yield return null;
                if (i % 20 != 0) continue;
                foreach (Mover m in _root.GetComponentsInChildren<Mover>())
                    if (Mathf.Abs(m.transform.position.z - 30f) < 3.9f && m.transform.position.y > 3f) { Assert.AreEqual(6f, m.transform.position.y, 0.15f, "traffic is on the road"); above++; }
                    else { Assert.AreEqual(0f, m.transform.position.y, 0.15f, "and what crosses under it is not"); below++; }
                foreach (Creature c in Creature.All) Assert.AreEqual(6.1f, c.transform.position.y, 0.2f, "people are on its pavements, at " + c.transform.position);
            }
            Assert.AreEqual(120, above);
            Assert.AreEqual(30, below);
            foreach (Placement p in _world.Objects.Get("flyover_lamps").Items) Assert.AreEqual(6.1f, p.Position.y, 0.2f, "lamps stand on it");
        }

        [UnityTest]
        public IEnumerator WhatIsSentOverABridgeStaysOnItEveryTime([Values("[[1,0,8],[1,0,82]]", "[[1,0,8],[1,3,45],[1,0,82]]")] string path)
        {
            yield return Bridge();
            Play("{\"op\":\"spawn\",\"id\":\"van\",\"asset\":\"car\",\"path\":" + path + ",\"speed\":20}");
            Vector3[] v = RoadMesh("span").vertices;
            int[] t = RoadMesh("span").triangles;
            Transform van = _root.GetComponentInChildren<Mover>().transform;
            float highest = 0f, was = van.position.z;
            int over = 0;
            for (int i = 0; i < 900; i++)
            {
                yield return null;
                Vector3 at = van.position;
                if (at.z > 45f != was > 45f) over++;
                was = at.z;
                highest = Mathf.Max(highest, at.y);
                if (i % 5 == 0) Assert.AreEqual(Drawn(v, t, at.x, at.z, at.y), at.y, 0.15f, "at " + at + ", over it " + over + " times");
            }
            Assert.Greater(over, 2, "it went on, to and fro or again from the start");
            Assert.Greater(highest, 3f);
        }

        [UnityTest]
        public IEnumerator ARoadOnTheGroundFollowsItAndGripsAsARoad()
        {
            Embody();
            yield return Ground("\"type\":\"rolling\",\"height\":0.3,\"seed\":4,\"size\":\"wide\"");
            Play("{\"op\":\"road\",\"id\":\"lane\",\"kind\":\"street\",\"shape\":\"straight\",\"at\":[0,0,40],\"length\":120}");
            yield return null;
            float low = float.MaxValue, high = float.MinValue;
            for (float z = -15f; z <= 95f; z += 5f)
            {
                float ground = _world.Terrain.HeightAt(0f, z);
                low = Mathf.Min(low, ground);
                high = Mathf.Max(high, ground);
                Assert.AreEqual(ground + 0.5f, _world.SurfaceHeight(0f, z) + 0.5f, 0.001f);
                Assert.AreEqual("asphalt", Surfaces.At(_world, new Vector3(0f, ground + 0.5f, z), 1.5f), "on the road at " + z);
                Assert.AreEqual("grass", Surfaces.At(_world, new Vector3(12f, _world.Terrain.HeightAt(12f, z) + 0.5f, z), 1.5f), "beside it");
            }
            Assert.Greater(high - low, 0.5f, "the ground rises and falls here");
            Assert.IsNull(GameObject.Find("Road_lane").GetComponentInChildren<MeshCollider>(), "it needs no body of its own");
            _vehicle.Board(Library.Asset("car"), Color.white, new Vector3(0f, _world.Terrain.HeightAt(0f, -10f), -10f), 0f);
            _vehicle.Autopilot = Vector2.up;
            yield return Seconds(4f);
            Vector3 at = _rigObject.transform.position;
            Assert.Greater(at.z, 15f);
            Assert.AreEqual(_world.Terrain.HeightAt(at.x, at.z), Wheels, 0.3f, "and a car on it stands on the ground");
        }

        [UnityTest]
        public IEnumerator TheBodyOfARaisedRoadIsBounded()
        {
            yield return Ground("\"type\":\"rolling\",\"height\":0.5,\"seed\":4,\"size\":\"wide\"");
            foreach (string road in new[]
            {
                "\"shape\":\"grid\",\"blocks\":[8,8],\"block\":[200,200],\"height\":5",
                "\"shape\":\"oval\",\"size\":[600,400],\"height\":8",
                "\"points\":[[0,0,10],[0,30,60],[60,0,90],[120,40,60],[160,3,0],[100,20,-60],[40,1,-90]],\"loop\":true",
            })
            {
                Play("{\"op\":\"road\",\"id\":\"big\",\"kind\":\"street\"," + road + "}");
                yield return null;
                MeshCollider[] bodies = GameObject.Find("Road_big").GetComponentsInChildren<MeshCollider>();
                Assert.AreEqual(1, bodies.Length, road);
                int triangles = bodies[0].sharedMesh.triangles.Length / 3;
                Debug.Log("Roads: body " + road + ": " + triangles + " triangles");
                Assert.Greater(triangles, 0);
                Assert.LessOrEqual(triangles, 17000, road);
            }
        }

        [UnityTest]
        public IEnumerator ABridgeIsLaidAgainWhenTheGroundUnderItChanges()
        {
            yield return Bridge();
            Assert.AreEqual(3f, Drawn("span", 0f, 26f, 3f), 0.1f);
            yield return Ground("\"type\":\"flat\",\"regions\":[{\"at\":[0,0,26],\"radius\":14,\"height\":4,\"level\":true}]");
            float ground = _world.Terrain.HeightAt(0f, 26f);
            Assert.Greater(ground, 3f);
            Assert.AreEqual(ground + 3f, Drawn("span", 0f, 26f, ground + 3f), 0.1f, "still three metres over it there");
            // the rise has a steep bank, which falls between the bridge's cross-sections
            Vector3[] v = RoadMesh("span").vertices;
            int[] t = RoadMesh("span").triangles;
            float worst = float.MaxValue;
            Vector3 where = default;
            for (float z = 8.1f; z < 82f; z += 0.23f)
                for (float x = -3.9f; x <= 3.9f; x += 0.6f)
                {
                    float clear = Drawn(v, t, x, z, 3f) - _world.Terrain.HeightAt(x, z);
                    if (clear < worst) { worst = clear; where = new Vector3(x, 0f, z); }
                }
            Debug.Log("Roads: laid again: least clearance " + worst + " at " + where);
            Assert.Greater(worst, 0f, "the ground comes up through it at " + where);
        }

        [UnityTest]
        public IEnumerator TheBarriersOfABridgeSlopeWithIt()
        {
            yield return Bridge(",\"barriers\":true");
            Vector3[] v = RoadMesh("span").vertices;
            int[] t = RoadMesh("span").triangles;
            for (float z = 8.5f; z < 81.5f; z += 0.7f)
                foreach (float x in new[] { -3.9f, 3.9f })
                {
                    float deck = Drawn(v, t, x * 0.9f, z, 1f);
                    Assert.AreEqual(deck + 0.7f, Drawn(v, t, x, z, deck + 0.7f), 0.03f, "its top at " + x + ", " + z);
                }
        }

        [UnityTest]
        public IEnumerator LampsStayOnTheirDeckWhenTheGroundChanges()
        {
            yield return Ground("\"type\":\"flat\"");
            Play("{\"op\":\"road\",\"id\":\"flyover\",\"kind\":\"street\",\"shape\":\"straight\",\"at\":[0,0,30],\"rot_y\":90,\"length\":120,\"height\":6,\"lamps\":true}");
            Play("{\"op\":\"road\",\"id\":\"lane\",\"kind\":\"street\",\"shape\":\"straight\",\"at\":[0,0,60],\"rot_y\":90,\"length\":120,\"lamps\":true}");
            yield return null;
            // one end of both is now on a hill, and there is a hollow under the middle
            yield return Ground("\"type\":\"flat\",\"regions\":[{\"at\":[-60,0,45],\"radius\":30,\"height\":5,\"level\":true},{\"at\":[10,0,45],\"radius\":28,\"height\":-4,\"level\":true}]");
            foreach (string id in new[] { "flyover", "lane" })
            {
                float low = float.MaxValue, high = float.MinValue;
                int lamps = 0;
                foreach (Placement p in _world.Objects.Get(id + "_lamps").Items)
                {
                    float foot = p.Position.y + (p.Grounded ? _world.SurfaceHeight(p.Position.x, p.Position.z) : 0f);
                    // (one on the ground stands beside the pavement or on it, and the ground may slope there)
                    float under = id == "lane" ? _world.Terrain.HeightAt(p.Position.x, p.Position.z) : Drawn(id, p.Position.x, p.Position.z, foot);
                    Assert.AreEqual(under, foot, 0.02f, id + ": the lamp at " + p.Position);
                    bool lit = false;
                    foreach (LightSource light in GameObject.Find("Road_" + id).GetComponentsInChildren<LightSource>())
                    {
                        Vector3 over = light.transform.position - new Vector3(p.Position.x, foot, p.Position.z);
                        lit |= Mathf.Abs(over.x) < 0.01f && Mathf.Abs(over.z) < 0.01f && over.y > 2f && over.y < 8f;
                    }
                    Assert.IsTrue(lit, id + ": the light of the lamp at " + p.Position);
                    low = Mathf.Min(low, foot);
                    high = Mathf.Max(high, foot);
                    lamps++;
                }
                Assert.GreaterOrEqual(lamps, 4);
                Assert.Greater(high - low, 2f, id + ": they are not all where they were");
            }
        }

        [UnityTest]
        public IEnumerator FlyingOverABridgeDoesNotLiftWhatFlies()
        {
            Embody();
            yield return Ground("\"type\":\"flat\",\"size\":\"wide\"");
            Play("{\"op\":\"road\",\"id\":\"flyover\",\"kind\":\"street\",\"shape\":\"straight\",\"at\":[0,0,60],\"rot_y\":90,\"length\":80,\"height\":5}");
            _world.Roads.EndTurn();
            Play("{\"op\":\"ride\",\"asset\":\"helicopter\",\"altitude\":7}");
            yield return Seconds(1.5f);
            float height = _rigObject.transform.position.y;
            _vehicle.Autopilot = Vector2.up;
            for (int i = 0; i < 1200 && _rigObject.transform.position.z < 80f; i++)
            {
                yield return null;
                Assert.AreEqual(height, _rigObject.transform.position.y, 0.4f, "at " + _rigObject.transform.position);
            }
            Assert.Greater(_rigObject.transform.position.z, 80f);
        }
    }
}
