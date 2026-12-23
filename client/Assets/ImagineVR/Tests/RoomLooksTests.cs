using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Rooms of one interior that look like themselves: a warm library, a plain passage and a cool observatory, as the server
    /// sends them (RoomsSent.txt). What is measured is what is drawn: the same white block, seen in each.
    /// </summary>
    public class RoomLooksTests
    {
        const int Size = 64;
        GameObject _head, _root;
        World _world;
        Camera _camera;
        Saves _saves;
        string _folder;

        [SetUp]
        public void SetUp()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("no graphics device");
            Time.captureDeltaTime = 0.1f;
            _folder = Path.Combine(Application.temporaryCachePath, "looks-test-" + System.Guid.NewGuid().ToString("N"));
            _head = new GameObject("TestHead");
            _camera = _head.AddComponent<Camera>();
            _camera.enabled = false;
            _camera.fieldOfView = 60f;
            _camera.nearClipPlane = 0.05f;
            _camera.allowHDR = false;
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            if (_folder != null && Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        static string Club()
        {
            string[] lines = File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "RoomsSent.txt"));
            return lines[System.Array.IndexOf(lines, "# a library and an observatory") + 1];
        }

        IEnumerator Furnished(string plan)
        {
            Play(plan);
            Assert.IsTrue(_world.Structures.Active, "it was not built");
            foreach (string room in new[] { "library", "passage", "observatory" })
                Play("{\"op\":\"spawn\",\"id\":\"block_" + room + "\",\"asset\":\"cube\",\"room\":\"" + room + "\",\"at\":[0,0,0],\"scale\":[0.8,1,0.8],\"tint\":\"#FFFFFF\",\"t\":0.2}");
            for (int i = 0; i < 25; i++) yield return null;
        }

        /// <summary>What is seen from this place in a room, looking to another: the middle of the picture, as light (not as written in a file).</summary>
        Color Seen(string room, Vector3 from, Vector3 to)
        {
            Assert.IsTrue(_world.Structures.TryRoomPose(room, out Pose pose));
            _camera.transform.position = pose.position + pose.rotation * from;
            _camera.transform.LookAt(pose.position + pose.rotation * to);
            var target = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            _camera.targetTexture = target;
            _camera.Render();
            RenderTexture.active = target;
            var picture = new Texture2D(Size, Size, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            RenderTexture.active = null;
            _camera.targetTexture = null;
            Color[] middle = picture.GetPixels(Size / 2 - 3, Size / 2 - 3, 6, 6);
            Object.DestroyImmediate(picture);
            target.Release();
            Object.DestroyImmediate(target);
            Color sum = Color.black;
            foreach (Color c in middle) sum += c / middle.Length;
            return sum.linear;
        }

        Color Block(string room) => Seen(room, new Vector3(0, 1.6f, -1.6f), new Vector3(0, 0.95f, -0.4f));
        Color Floor(string room) => Seen(room, new Vector3(0, 1.6f, -1.6f), new Vector3(0.9f, 0, -0.9f));
        Color SideWall(string room, float half) => Seen(room, new Vector3(0, 1.6f, -1.2f), new Vector3(-half, 1.7f, -1.2f));

        Dictionary<string, Color> Everything() => new Dictionary<string, Color>
        {
            ["library block"] = Block("library"), ["library floor"] = Floor("library"), ["library wall"] = SideWall("library", 3),
            ["passage block"] = Block("passage"), ["passage floor"] = Floor("passage"), ["passage wall"] = SideWall("passage", 1.5f),
            ["observatory block"] = Block("observatory"), ["observatory floor"] = Floor("observatory"), ["observatory wall"] = SideWall("observatory", 4),
        };

        static float Warmth(Color c) => c.r / Mathf.Max(c.b, 0.001f);

        static void Alike(Color want, Color got, string what)
        {
            for (int i = 0; i < 3; i++) Assert.AreEqual(want[i], got[i], 0.004f, what + ": " + want + " and " + got);
        }

        [UnityTest]
        public IEnumerator EachRoomIsInItsOwnColoursAndUnderItsOwnLight()
        {
            yield return Furnished(Club());
            Dictionary<string, Color> seen = Everything();
            string all = string.Join("; ", seen.Select(p => p.Key + " " + p.Value));
            foreach (string what in new[] { "block", "floor", "wall" })
            {
                // (a white block has only the light to tell by, and that has some white in it)
                Assert.Greater(Warmth(seen["library " + what]), what == "block" ? 1.5f : 4f, all);
                Assert.Less(Warmth(seen["observatory " + what]), what == "block" ? 0.75f : 0.4f, all);
                Assert.That(Warmth(seen["passage " + what]), Is.InRange(0.9f, 1.5f), all);
            }
            foreach (KeyValuePair<string, Color> one in seen) Assert.Greater(one.Value.maxColorComponent, 0.01f, one.Key + " can be seen: " + all);
            // what each says is over what the interior says, and what it does not say is the interior's
            Vector4[] glows = Shader.GetGlobalVectorArray("_ImRoomLightColors"), centres = Shader.GetGlobalVectorArray("_ImRoomCenters");
            Assert.AreEqual(Mathf.Lerp(0.02f, 0.6f, 0.35f), centres[0].w, 0.0001f);
            Assert.AreEqual(Mathf.Lerp(0.02f, 0.6f, 0.2f), centres[2].w, 0.0001f);
            for (int i = 0; i < 5; i++)
            {
                Color lamp = Pal.Hex(i == 0 ? "#FFA050" : i == 2 ? "#60A0FF" : "#FFF4E0");
                Assert.Less(Vector4.Distance(new Vector4(lamp.r, lamp.g, lamp.b, 0), glows[i]), 0.001f, "the lamps of zone " + i);
                if (i != 0 && i != 2) Assert.AreEqual(Mathf.Lerp(0.02f, 0.6f, 0.5f), centres[i].w, 0.0001f, "zone " + i);
            }
        }

        [UnityTest]
        public IEnumerator WhatShinesInOneRoomIsNotSeenOnTheWallsOfAnother()
        {
            yield return Furnished(Club());
            Dictionary<string, Color> before = Everything();
            // the observatory another colour altogether and as bright as day
            string red = Club().Replace("\"wall\":\"#24406A\",\"floor\":\"#1A2A4A\",\"light\":\"#60A0FF\",\"brightness\":0.2", "\"wall\":\"#FF2010\",\"floor\":\"#FF2010\",\"light\":\"#FF2010\",\"brightness\":1");
            Assert.AreNotEqual(Club(), red);
            yield return Furnished(red);
            Dictionary<string, Color> after = Everything();
            foreach (string where in before.Keys)
                if (where.StartsWith("observatory", System.StringComparison.Ordinal)) Assert.Greater(Warmth(after[where]), 1.5f * Warmth(before[where]), where);
                else Alike(before[where], after[where], where);
        }

        /// <summary>A room and the way out of it each have a wall round the doorway, and both are in the same place: each is seen from its own side.</summary>
        [UnityTest]
        public IEnumerator TheWallRoundADoorwayIsThatOfTheRoomItIsSeenFrom()
        {
            yield return Furnished(Club());
            var wrong = new List<string>();
            void Look(string from, float near, float wall, float least, float most)
            {
                foreach (Vector2 at in new[] { new Vector2(-0.8f, 0.5f), new Vector2(-0.8f, 1.3f), new Vector2(0.8f, 0.9f), new Vector2(0.8f, 1.7f), new Vector2(0.8f, 2.4f), new Vector2(0, 2.4f), new Vector2(-0.4f, 2.6f) })
                {
                    Color seen = Seen(from, new Vector3(0, 1.5f, near), new Vector3(at.x, at.y, wall));
                    if (Warmth(seen) < least || Warmth(seen) > most) wrong.Add(from + " at " + at + ": " + seen);
                }
            }
            Look("library", 1.5f, 3.9f, 4f, 1000f);
            Look("observatory", -1.5f, -3.9f, 0f, 0.4f);
            Look("corridor_1", 0.5f, -1.9f, 0.9f, 1.5f);
            Look("corridor_2", -0.5f, 1.9f, 0.9f, 1.5f);
            Assert.IsEmpty(wrong, string.Join("\n", wrong));
        }

        [UnityTest]
        public IEnumerator TheRoomsLookAsTheyDidWhenTheyComeBack()
        {
            yield return Furnished(Club());
            Dictionary<string, Color> before = Everything();
            Assert.IsTrue(_saves.Save("kept"));
            _saves.Flush();
            _world.ResetEverything(0.2f);
            yield return null;
            Assert.IsFalse(_world.Structures.Active);
            Assert.IsTrue(_saves.Load("kept"));
            for (int i = 0; i < 2000 && _saves.Loading; i++) yield return null;
            for (int i = 0; i < 25; i++) yield return null;
            Dictionary<string, Color> after = Everything();
            foreach (string where in before.Keys) Alike(before[where], after[where], where);
        }

        const string Plain = "{\"op\":\"structure\",\"id\":\"club\",\"theme\":\"@\",\"entry\":\"library\",\"rooms\":[{\"id\":\"library\"},{\"id\":\"observatory\"}],\"zones\":[" +
            "{\"id\":\"library\",\"center\":[0,0,-6],\"size\":[6,3,8],\"openings\":[{\"side\":\"north\"}]#},{\"id\":\"observatory\",\"center\":[0,0,6],\"size\":[8,3,8],\"openings\":[{\"side\":\"south\"}]#}," +
            "{\"id\":\"corridor_1\",\"center\":[0,0,0],\"size\":[2,3,4],\"openings\":[{\"side\":\"south\"},{\"side\":\"north\"}]}],\"doors\":[]}";

        /// <summary>The colours an interior is painted with, room by room.</summary>
        List<Color[]> Painted() => _root.GetComponentsInChildren<MeshFilter>().Where(f => f.name.StartsWith("Room_", System.StringComparison.Ordinal)).Select(f => f.sharedMesh.colors).ToList();

        /// <summary>An interior whose rooms say nothing, or nothing that can be used, is what its theme has always been.</summary>
        [UnityTest]
        public IEnumerator AThemeIsWhatItWasAndWhatIsNoColourChangesNothing([Values("plain", "dungeon", "house", "sci_fi")] string theme)
        {
            Play(Plain.Replace("@", theme).Replace("#", ""));
            yield return null;
            List<Color[]> plain = Painted();
            Assert.AreEqual(3, plain.Count);
            Color lamp = theme == "dungeon" ? new Color(1.1f, 0.55f, 0.16f) : theme == "sci_fi" ? new Color(0.65f, 0.85f, 1f) : new Color(1f, 0.93f, 0.8f);
            float ambient = theme == "dungeon" ? 0.035f : theme == "plain" ? 0.3f : 0.22f;
            void AsItWas()
            {
                Vector4[] glows = Shader.GetGlobalVectorArray("_ImRoomLightColors"), centres = Shader.GetGlobalVectorArray("_ImRoomCenters");
                for (int i = 0; i < 3; i++)
                {
                    Assert.AreEqual(ambient, centres[i].w, 0.0001f);
                    Assert.Less(Vector4.Distance(new Vector4(lamp.r, lamp.g, lamp.b, theme == "dungeon" ? 1 : 0), glows[i]), 0.0001f);
                }
            }
            AsItWas();
            // given outright, the colours the theme has always had make the same rooms
            string wall = theme == "dungeon" ? "#77756C" : theme == "house" ? "#C6B79B" : theme == "plain" ? "#D6D2C8" : "#738899";
            string floor = theme == "dungeon" ? "#55534B" : theme == "house" ? "#84603C" : theme == "plain" ? "#8A8478" : "#495E70";
            Play(Plain.Replace("@", theme).Replace("#", ",\"wall\":\"" + wall + "\",\"floor\":\"" + floor + "\""));
            yield return null;
            List<Color[]> given = Painted();
            for (int i = 0; i < 3; i++) CollectionAssert.AreEqual(plain[i], given[i]);
            Play(Plain.Replace("@", theme).Replace("#", ",\"wall\":\"bluish\",\"floor\":7,\"light\":[1,2,3],\"brightness\":\"dim\""));
            yield return null;
            AsItWas();
            List<Color[]> odd = Painted();
            for (int i = 0; i < 3; i++) CollectionAssert.AreEqual(plain[i], odd[i]);
        }
    }
}
