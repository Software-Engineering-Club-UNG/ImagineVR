using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Ground given another material is the same ground: what was dug and raised in it is still there. Other ground is not.</summary>
    public class RepaintTests : SavesOnDisk
    {
        const string Trench = "{\"op\":\"sculpt\",\"mode\":\"dig\",\"at\":[-14,0,24],\"radius\":6,\"depth\":2}", Mound = "{\"op\":\"sculpt\",\"mode\":\"raise\",\"at\":[16,0,20],\"radius\":7,\"depth\":3}";
        static readonly Vector2[] Spots = { new Vector2(-14f, 24f), new Vector2(-12f, 25f), new Vector2(16f, 20f), new Vector2(19f, 21f), new Vector2(0f, 30f), new Vector2(35f, -20f), new Vector2(10f, 44f) };

        TerrainSystem Ground => _world.Terrain;

        IEnumerator Made(bool settled = true)
        {
            for (int i = 0; i < 1200 && (Ground.Generating || !Ground.Covers(0f, 0f) || settled && Ground.Settling); i++) yield return null;
            Assert.IsFalse(Ground.Generating);
            for (int i = 0; i < 60; i++) yield return null;
        }

        /// <summary>Hills with a raised patch in them, said by someone who had turned round and walked off.</summary>
        IEnumerator Hills()
        {
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _world.Roads = new RoadSystem(_world);
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"hills\",\"material\":\"grass\",\"seed\":77,\"tint\":\"#FFDDDD\",\"t\":0.3,\"frame\":[10,14,90]," +
                "\"regions\":[{\"id\":\"green\",\"material\":\"sand\",\"at\":[0,0,20],\"size\":[12,8],\"rot_y\":30,\"height\":1.5,\"level\":true}]}");
            yield return Made();
        }

        static float[] Heights(TerrainSystem ground) => Spots.Select(p => ground.HeightAt(p.x, p.y)).ToArray();

        static float Solid(Vector2 at)
        {
            foreach (RaycastHit hit in Physics.RaycastAll(new Vector3(at.x, 60f, at.y), Vector3.down, 120f))
                if (hit.collider.name == "TerrainCollider") return hit.point.y;
            return float.NaN;
        }

        void Same(float[] was, string when)
        {
            float[] now = Heights(Ground);
            for (int i = 0; i < was.Length; i++)
            {
                Assert.AreEqual(was[i], now[i], 0.01f, when + ", at " + Spots[i]);
                Assert.AreEqual(Ground.SolidHeightAt(Spots[i].x, Spots[i].y), Solid(Spots[i]), 0.05f, when + ", solid at " + Spots[i]);
            }
        }

        /// <summary>The colour the ground is drawn in here, whatever is painted over it.</summary>
        Color Drawn(Vector2 at)
        {
            Transform root = _world.transform.Find("Terrain");
            foreach (Transform child in _world.transform) if (child.name == "Terrain") root = child;       // the newest
            Mesh mesh = root.GetComponent<MeshFilter>().sharedMesh;
            Vector3[] all = mesh.vertices;
            int best = 0;
            for (int i = 1; i < all.Length; i++) if ((new Vector2(all[i].x, all[i].z) - at).sqrMagnitude < (new Vector2(all[best].x, all[best].z) - at).sqrMagnitude) best = i;
            return mesh.colors[best];
        }

        Color Tint()
        {
            Transform root = null;
            foreach (Transform child in _world.transform) if (child.name == "Terrain") root = child;
            return root.GetComponent<MeshRenderer>().sharedMaterial.GetColor("_Tint");
        }

        IEnumerator SavedAndLoaded()
        {
            Assert.IsTrue(_saves.Save("place"));
            _saves.Flush();
            _world.ResetEverything(0.2f);
            yield return null;
            Assert.IsTrue(_saves.Load("place"));
            for (int i = 0; i < 4000 && _saves.Loading; i++) yield return null;
            yield return Made();
        }

        [UnityTest]
        public IEnumerator SnowOnAHillsideLeavesTheTrenchInIt([Values(false, true)] bool named)
        {
            yield return Hills();
            float[] made = Heights(Ground);
            Play(Trench);
            Play(Mound);
            yield return Made();
            float[] dug = Heights(Ground);
            Assert.Less(dug[0], made[0] - 1.5f, "precondition");
            Assert.Greater(dug[2], made[2] + 2f, "precondition");
            Color grass = Drawn(new Vector2(35f, -20f)), tint = Tint();
            Assert.AreNotEqual(Color.white, tint);

            Play("{\"op\":\"terrain\"," + (named ? "\"type\":\"hills\"," : "") + "\"material\":\"snow\",\"t\":0.3}");
            for (int i = 0; i < 600 && Ground.Generating; i++) { Same(dug, "while it is on its way"); yield return null; }
            Same(dug, "as soon as it is there");
            yield return Made();
            Same(dug, "after it");
            Assert.Greater(Drawn(new Vector2(35f, -20f)).b, grass.b + 0.2f, "and it is snow");
            Assert.AreEqual("snow", Ground.MaterialAt(35f, -20f));
            Assert.AreEqual(tint, Tint(), "with what was painted over it");
            Assert.AreEqual(2, Ground.Changes.Count, "each change is remembered once");

            yield return SavedAndLoaded();
            Same(dug, "after a load");
            Assert.AreEqual("snow", Ground.MaterialAt(35f, -20f));
            Assert.AreEqual(tint, Tint());
            Assert.AreEqual(2, Ground.Changes.Count);
            Play("{\"op\":\"terrain\",\"material\":\"sand\",\"t\":0.3}");
            yield return Made();
            Same(dug, "and painted once more");
        }

        [UnityTest]
        public IEnumerator WhatWasAskedForJustBeforeOrDuringItIsDoneOnce()
        {
            yield return Hills();
            Play(Trench);
            Play(Mound);
            yield return Made();
            float[] dug = Heights(Ground);
            Play("{\"op\":\"clear\",\"keep\":[\"terrain\",\"sky\"]}");
            yield return Made();
            Assert.AreEqual(0, Ground.Changes.Count, "precondition: it is as it was made");
            Play(Trench);
            Play("{\"op\":\"terrain\",\"material\":\"snow\",\"t\":0.3}");
            Assert.IsTrue(Ground.Generating);
            yield return null;
            Play(Mound);
            Play("{\"op\":\"terrain\",\"material\":\"dirt\",\"t\":0.3}");
            Assert.AreEqual(2, Ground.Changes.Count, "a save made now has them");
            yield return Made();
            Same(dug, "once each");
            Assert.AreEqual(2, Ground.Changes.Count);
            Assert.AreEqual("dirt", Ground.MaterialAt(35f, -20f));
        }

        [UnityTest]
        public IEnumerator UndoTakesBackThePaintAndNotTheTrench()
        {
            yield return Hills();
            Play(Trench);
            Play(Mound);
            yield return Made();
            float[] dug = Heights(Ground);
            _saves.BeginTurn("snow");
            _saves.Mark();
            Play("{\"op\":\"terrain\",\"material\":\"snow\",\"t\":0.3}");
            _saves.TurnEnded();
            yield return Made();
            Assert.IsTrue(_saves.Undo());
            for (int i = 0; i < 4000 && _saves.Loading; i++) yield return null;
            yield return Made();
            Same(dug, "undone");
            Assert.AreEqual("grass", Ground.MaterialAt(35f, -20f));
        }

        [UnityTest]
        public IEnumerator GroundMovingUnderTheUserGetsThere()
        {
            yield return Hills();
            _head.transform.position = new Vector3(-14f, 1.6f, 24f);
            yield return Made();
            float made = Ground.HeightAt(-14f, 24f);
            Play(Trench);
            for (int i = 0; i < 20; i++) yield return null;
            Assert.IsTrue(Ground.Lifting, "precondition: on its way");
            Play("{\"op\":\"terrain\",\"material\":\"snow\",\"t\":0.3}");
            yield return Made();
            Assert.IsFalse(Ground.Lifting);
            Assert.AreEqual(made - 2f, Ground.HeightAt(-14f, 24f), 0.1f);
        }

        [UnityTest]
        public IEnumerator AShapedPatchElsewhereLeavesItAndOneOnItTakesItsPlace()
        {
            yield return Hills();
            Play(Trench);
            Play(Mound);
            yield return Made();
            float[] dug = Heights(Ground);
            Play("{\"op\":\"terrain\",\"t\":0.3,\"regions\":[{\"material\":\"sand\",\"at\":[16,0,20],\"radius\":14,\"level\":true}]}");
            yield return Made();
            Assert.AreEqual(dug[0], Ground.HeightAt(-14f, 24f), 0.05f, "the trench");
            Assert.AreEqual(Ground.HeightAt(16f, 20f), Ground.HeightAt(19f, 21f), 0.05f, "a level green, with no mound in it");
            Assert.AreEqual(1, Ground.Changes.Count);
            float trench = Ground.HeightAt(-14f, 24f);
            yield return SavedAndLoaded();
            Assert.AreEqual(trench, Ground.HeightAt(-14f, 24f), 0.01f);
            Assert.AreEqual(Ground.HeightAt(16f, 20f), Ground.HeightAt(19f, 21f), 0.05f);
        }

        [UnityTest]
        public IEnumerator OnFlatGroundTooALevelPitchTakesTheMoundAway()
        {
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            Build("rock");
            yield return Made();
            Play(Trench);
            Play(Mound);
            yield return Made();
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.3,\"regions\":[{\"material\":\"dirt\",\"at\":[-14,0,24],\"radius\":12}]}");
            yield return Made();
            Assert.Less(Ground.HeightAt(-14f, 24f), -1.5f, "dirt is only paint");
            Assert.Greater(Ground.HeightAt(16f, 20f), 2f);
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.3,\"regions\":[{\"material\":\"dirt\",\"at\":[-14,0,24],\"radius\":12},{\"material\":\"sand\",\"at\":[16,0,20],\"radius\":14,\"level\":true}]}");
            Play("{\"op\":\"terrain\",\"material\":\"snow\",\"t\":0.3}");
            yield return Made();
            Assert.Less(Ground.HeightAt(-14f, 24f), -1.5f);
            Assert.AreEqual(0f, Ground.HeightAt(16f, 20f), 0.05f, "a pitch is level");
            Play(Mound);
            yield return Made();
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.3,\"regions\":[{\"material\":\"dirt\",\"at\":[-14,0,24],\"radius\":12},{\"material\":\"dirt\",\"at\":[16,0,20],\"radius\":14,\"level\":true}]}");
            yield return Made();
            Assert.Greater(Ground.HeightAt(16f, 20f), 2f, "raised in it since, and it is only painted again");
            Assert.AreEqual("dirt", Ground.MaterialAt(16f, 20f));
        }

        [UnityTest]
        public IEnumerator OtherGroundHasNothingDugInIt([Values("type", "seed", "clear", "everything")] string how)
        {
            yield return Hills();
            Play(Trench);
            Play(Mound);
            yield return Made();
            if (how == "type") Play("{\"op\":\"terrain\",\"type\":\"flat\",\"t\":0.3}");
            if (how == "seed") Play("{\"op\":\"terrain\",\"type\":\"hills\",\"seed\":5,\"t\":0.3}");
            if (how == "clear" || how == "everything")
            {
                Play(how == "clear" ? "{\"op\":\"clear\"}" : "{\"op\":\"clear\",\"everything\":true}");
                Play("{\"op\":\"terrain\",\"type\":\"hills\",\"material\":\"grass\",\"t\":0.3}");
            }
            Assert.AreEqual(0, Ground.Changes.Count, "from the start");
            yield return Made();
            Assert.AreEqual(0, Ground.Changes.Count);
            Assert.AreEqual(how == "seed" ? "sand" : how == "type" ? Ground.MaterialId : "grass", Ground.MaterialAt(30f, 14f), "the patch is of the place it was made for");
            Assert.AreEqual(how != "seed", Tint() == Color.white, "and so is the tint");
            float[] now = Heights(Ground);
            yield return SavedAndLoaded();
            Same(now, "after a load");
        }
    }
}
