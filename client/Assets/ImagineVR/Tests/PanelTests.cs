using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Every ride there is, ridden about: nothing of its body comes between the eye and the panel,
    /// unless the body is right in the rider's face, and then the panel is drawn over it.
    /// </summary>
    public class PanelTests
    {
        const float Frame = 1f / 36f;
        GameObject _root, _head, _rigObject, _hudObject;
        World _world;
        Rig _rig;
        Vehicle _vehicle;
        Hud _hud;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            TMP_FontAsset font = Resources.Load<TMP_FontAsset>("Fonts/ImagineMono");
            _world.Init(_head.transform, font);
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _world.Head = _rig.Head;
            _vehicle = _rigObject.AddComponent<Vehicle>();
            Terminal terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            terminal.transform.SetParent(_rigObject.transform, false);
            terminal.Build(font, _rig.Head);
            _vehicle.Init(_rig, _world, terminal);
            _world.Vehicle = _vehicle;
            _hudObject = new GameObject("TestHud");
            _hud = _hudObject.AddComponent<Hud>();
            _hud.Build(_rig.Head, font, _world.Play, _world);
            _world.Play.Hud = _hud;
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
            Play("{\"op\":\"hud\",\"objective\":\"Hover over each beam to winch a climber aboard, then land on the pad\"}");
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Library.ForgetMade();
            Object.DestroyImmediate(_hudObject);
            Object.DestroyImmediate(_rigObject);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
        }

        /// <summary>How many of the panel's corners and middle have some of the ride in front of them.</summary>
        int Covered(List<Vector3> soup)
        {
            soup.Clear();
            foreach (MeshFilter filter in _vehicle.Body.GetComponentsInChildren<MeshFilter>())
            {
                if (filter.sharedMesh == null) continue;
                Vector3[] verts = filter.sharedMesh.vertices;
                Matrix4x4 m = filter.transform.localToWorldMatrix;
                foreach (int i in filter.sharedMesh.triangles) soup.Add(m.MultiplyPoint3x4(verts[i]));
            }
            Transform back = _hud.Strip.Find("Back");
            Vector3 eye = _rig.Head.position;
            int covered = 0;
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                {
                    if ((x == 0) != (y == 0)) continue;
                    Vector3 ray = back.TransformPoint(new Vector3(x * 0.49f, y * 0.49f, 0f)) - eye;
                    for (int i = 0; i < soup.Count; i += 3)
                        if (Crosses(eye, ray, soup[i], soup[i + 1], soup[i + 2])) { covered++; break; }
                }
            return covered;
        }

        /// <summary>Which pieces are in the way, for when this fails.</summary>
        string Blocker()
        {
            Transform back = _hud.Strip.Find("Back");
            Vector3 eye = _rig.Head.position;
            var names = new HashSet<string>();
            foreach (MeshFilter filter in _vehicle.Body.GetComponentsInChildren<MeshFilter>())
            {
                Vector3[] verts = filter.sharedMesh.vertices;
                Matrix4x4 m = filter.transform.localToWorldMatrix;
                int[] tri = filter.sharedMesh.triangles;
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                    {
                        Vector3 ray = back.TransformPoint(new Vector3(x * 0.49f, y * 0.49f, 0f)) - eye;
                        for (int i = 0; i < tri.Length; i += 3)
                            if (Crosses(eye, ray, m.MultiplyPoint3x4(verts[tri[i]]), m.MultiplyPoint3x4(verts[tri[i + 1]]), m.MultiplyPoint3x4(verts[tri[i + 2]])))
                            { names.Add(filter.name + " at " + x + "," + y); break; }
                    }
            }
            return string.Join(";", names);
        }

        static bool Crosses(Vector3 from, Vector3 ray, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(ray, e2);
            float det = Vector3.Dot(e1, p);
            if (det < 1e-12f) return false;       // a face seen from behind is not drawn
            Vector3 s = from - a, q = Vector3.Cross(s, e1);
            float u = Vector3.Dot(s, p) / det, v = Vector3.Dot(ray, q) / det, t = Vector3.Dot(e2, q) / det;
            return u >= 0f && v >= 0f && u + v <= 1f && t > 0.02f && t < 1f;
        }

        // pitch, bob, and which way it rolls
        static readonly Vector3[] Leans =
        {
            Vector3.zero, new Vector3(4f, 0f, 0f), new Vector3(-4f, 0f, 0f), new Vector3(0f, 0.06f, 0f), new Vector3(0f, -0.06f, 0f),
            new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, -1f),
        };

        IEnumerator Ready()
        {
            for (int i = 0; i < 900 && (_world.Terrain.Generating || !_world.Terrain.Covers(0f, 0f)); i++) yield return null;
        }

        static IEnumerator Frames(int n) { while (n-- > 0) yield return null; }

        [UnityTest]
        public IEnumerator TrafficStopsShortOfWhatIsRidden()
        {
            yield return Ready();
            foreach (string id in new[] { "van", "bus" })
            {
                Play("{\"op\":\"ride\",\"asset\":\"taxi\",\"drive\":\"car\"}");
                Play("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"" + id + "\",\"path\":[[0,0,-60],[0,0,60]],\"speed\":14}");
                yield return null;
                Mover mover = Object.FindObjectsByType<Mover>(FindObjectsSortMode.None).Last(m => m.name == "Mover_" + id);
                float nearest = float.MaxValue;
                for (int i = 0; i < 36 * 8; i++)
                {
                    yield return null;
                    nearest = Mathf.Min(nearest, Mathf.Abs(mover.transform.position.z - _vehicle.transform.position.z));
                }
                float touching = Library.Asset(id).Bounds.extents.z + Library.Asset("taxi").Bounds.extents.z;
                Assert.Greater(nearest, touching, id + " drove into the taxi");
                Assert.Less(nearest, touching + 12f, id + " never came");
                Play("{\"op\":\"remove\",\"id\":\"" + id + "\"}");
                yield return Frames(40);
            }
        }

        [UnityTest]
        public IEnumerator APlaneIsTurnedBackAtTheEdgeOfTheWorld()
        {
            float was = World.Radius;
            yield return Ready();
            try
            {
                World.Radius = 600f;
                foreach (string id in new[] { "fighter_jet", "prop_plane" })
                {
                    Play("{\"op\":\"ride\",\"asset\":\"" + id + "\",\"drive\":\"plane\",\"altitude\":150}");
                    float slowest = float.MaxValue, furthest = 0f;
                    for (int i = 0; i < 36 * 30; i++)
                    {
                        yield return null;
                        Vector3 p = _vehicle.transform.position;
                        slowest = Mathf.Min(slowest, _vehicle.Speed);
                        furthest = Mathf.Max(furthest, new Vector2(p.x, p.z).magnitude);
                    }
                    Assert.Greater(furthest, 250f, id + " got near the edge");
                    Assert.Less(furthest, 593f, id);
                    Assert.Greater(slowest, 8f, id + " was stopped in the air");
                    _vehicle.Dismount();
                    _vehicle.Home();
                    yield return null;
                    Assert.Less(_vehicle.transform.position.y, 2f, "and the next place begins on the ground");
                }
            }
            finally { World.Radius = was; }
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator NothingOfARideComesBetweenTheEyeAndThePanel()
        {
            string[] rides = Library.AssetList.Where(a => !a.Primitive && !a.Made && (a.Category == "vehicles" || a.Category == "animals" || a.FliesRidden)).Select(a => a.Id).ToArray();
            var soup = new List<Vector3>();
            var wrong = new List<string>();
            foreach (string id in rides)
            {
                Play("{\"op\":\"ride\",\"asset\":\"" + id + "\"}");
                if (!_vehicle.Riding) continue;
                int looks = 0, bad = 0, worst = 0, live = 0, over = 0;
                float nearest = float.MaxValue;
                string where = "";
                for (int frame = 0; frame < 216; frame++)
                {
                    // away, round one way, round the other, and pull up
                    _vehicle.Autopilot = frame < 72 ? new Vector2(0f, 1f) : frame < 126 ? new Vector2(1f, 1f) : frame < 180 ? new Vector2(-1f, 1f) : new Vector2(0f, -1f);
                    yield return null;
                    if (!_vehicle.Riding) break;
                    if (frame < 3 || frame % 6 != 0) continue;
                    // as it is, then pitched, bobbed and leant as riding does it
                    Transform body = _vehicle.Body;
                    Vector3 at = body.localPosition;
                    Quaternion lean = body.localRotation;
                    float bank = Library.Asset(id).FliesRidden ? 20f : 5f;
                    for (int pose = 0; pose < (frame % 36 == 0 ? Leans.Length : 1); pose++)
                    {
                        body.localPosition = pose == 0 ? at : _vehicle.BodyRest + Vector3.up * Leans[pose].y;
                        body.localRotation = pose == 0 ? lean : Quaternion.Euler(Leans[pose].x, 0f, Leans[pose].z * bank);
                        _hud.Place();
                        looks++;
                        int covered = Covered(soup);
                        if (_hud.OnTop) { over++; covered = 0; }
                        if (covered > 0 && pose == 0) live++;
                        if (covered > 0) { bad++; if (where.Length == 0) where = "frame " + frame + " pose " + pose + " by " + Blocker(); }
                        worst = Mathf.Max(worst, covered);
                        nearest = Mathf.Min(nearest, Vector3.Distance(_hud.Strip.position, _rig.Head.position));
                    }
                    body.localPosition = at;
                    body.localRotation = lean;
                }
                Debug.Log("PANEL " + id + " over " + over + " live " + live + " covered " + bad + "/" + looks + " worst " + worst + " nearest " + nearest.ToString("0.00") + " first " + where + " scale " + _hud.Strip.localScale.x.ToString("0.00") + " strip " + _rig.transform.InverseTransformPoint(_hud.Strip.position).ToString("0.00") + " eye " + _rig.transform.InverseTransformPoint(_rig.Head.position).ToString("0.00"));
                // drawing over the body is the last resort: seldom, in anything
                if (over > looks / 2) wrong.Add(id + " drawn over its body " + over + "/" + looks);
                if (bad > 0) wrong.Add(id + " " + bad + "/" + looks + " (" + worst + " of 5)");
                _vehicle.Autopilot = Vector2.zero;
                _vehicle.Dismount();
                _vehicle.Home();
                yield return null;
            }
            Assert.Greater(rides.Length, 10);
            Assert.IsEmpty(wrong, string.Join(", ", wrong));
        }
    }
}
