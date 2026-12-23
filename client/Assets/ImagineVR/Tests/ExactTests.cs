using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// What already stands, changed by exactly what was asked for (`edits-v1`): and the same after a `reset`, an undo and a
    /// save as it was in front of the user.
    /// </summary>
    public sealed class ExactTests
    {
        const float Frame = 1f / 72f;
        GameObject _head, _root;
        World _world;
        Saves _saves;
        string _folder;
        readonly List<string> _notes = new List<string>();

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _folder = Path.Combine(Application.temporaryCachePath, "exact-test-" + System.Guid.NewGuid().ToString("N"));
            Start();
        }

        void Start()
        {
            _head = new GameObject("TestHead");
            _head.transform.position = new Vector3(0f, 1.6f, 0f);
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, TMP_Settings.defaultFontAsset);
            _world.Noted += _notes.Add;
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
            _notes.Clear();
        }

        void Stop()
        {
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            Stop();
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        /// <summary>A line as the conductor plays it. `{'op':...}`: with the quotes the other way about.</summary>
        Statement Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line.Replace('\'', '"'), out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
            return s;
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }

        IEnumerator Made()
        {
            for (int i = 0; i < 3000 && _world.Terrain.Busy; i++) yield return null;
            Assert.IsFalse(_world.Terrain.Busy);
            yield return Seconds(0.3f);
        }

        IEnumerator Ground(string type = "flat")
        {
            Play("{'op':'terrain','type':'" + type + "','material':'grass','height':0.6,'seed':4,'t':0.2}");
            yield return Made();
        }

        IEnumerator Loaded()
        {
            for (int i = 0; i < 4000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            yield return Made();
        }

        /// <summary>Saved, the app started again, and the save loaded in it.</summary>
        IEnumerator Restart()
        {
            Assert.IsTrue(_saves.Save("place"));
            _saves.Flush();
            Stop();
            yield return null;
            Start();
            Assert.IsTrue(_saves.Load("place"));
            yield return Loaded();
        }

        IEnumerator Undone()
        {
            Assert.IsTrue(_saves.Undo());
            yield return Loaded();
        }

        /// <summary>A turn that changes the place begins: what stands now is what an undo goes back to.</summary>
        void Turn() { _saves.BeginTurn("a change"); _saves.Mark(); }

        // ------------------------------------------------------------------ #194: a label, a sign, a light taken off

        /// <summary>Everything that wears what a statement gave this thing.</summary>
        List<GameObject> Hosts(string id)
        {
            var hosts = new List<GameObject>();
            Group g = _world.Objects.Get(id);
            if (g != null) hosts.AddRange(g.Extras.Where(e => e != null && (e.name.StartsWith("Look_") || e.GetComponent<Mover>() != null)));
            hosts.AddRange(_world.Props.All.Where(p => p != null && p.GroupId == id).Select(p => p.gameObject));
            hosts.AddRange(Creature.All.Where(c => c != null && c.GroupId == id).Select(c => c.gameObject));
            return hosts.Distinct().ToList();
        }

        string Worn(string id)
        {
            var worn = new List<string>();
            List<GameObject> hosts = Hosts(id);
            if (hosts.Exists(h => h.transform.Find("Label") != null)) worn.Add("label " + hosts.Find(h => h.transform.Find("Label") != null).transform.Find("Label").GetComponent<TextMeshPro>().text);
            if (hosts.Exists(h => h.transform.Find("Sign") != null)) worn.Add("sign " + hosts.Find(h => h.transform.Find("Sign") != null).transform.Find("Sign").GetComponent<TextMeshPro>().text);
            if (hosts.Exists(h => h.TryGetComponent(out LightSource l) && LightSource.All.Contains(l))) worn.Add("light");
            return string.Join(", ", worn);
        }

        const string Look = "'label':'Bob','sign':'OPEN','light':{'color':'#FFD9A0','range':8,'intensity':1},'tint':'#CC4040'";
        static readonly string[] Dressed =
        {
            "{'op':'spawn','id':'it','asset':'barn','at':[0,0,12],'solid':true," + Look + "}",
            "{'op':'spawn','id':'it','asset':'crate','at':[0,0,4],'physics':true," + Look + "}",
            "{'op':'spawn','id':'it','asset':'person','at':[0,0,5],'persona':'A baker.','name':'Bob'," + Look + "}",
            "{'op':'spawn','id':'it','asset':'car','path':[[5,0,5],[5,0,20]],'speed':1," + Look + "}",
        };

        [UnityTest]
        public IEnumerator EachPartOfALookComesOffByItselfAndTheThingStays([ValueSource(nameof(Dressed))] string line)
        {
            yield return Ground();
            Play(line);
            yield return Seconds(0.2f);
            Assert.AreEqual("label Bob, sign OPEN, light", Worn("it"));
            int hosts = Hosts("it").Count;
            Color tint = _world.Objects.Get("it")?.Tint ?? Color.clear;

            Play("{'op':'modify','id':'it','label':null}");
            Assert.AreEqual("sign OPEN, light", Worn("it"));
            Play("{'op':'modify','id':'it','light':null}");
            Assert.AreEqual("sign OPEN", Worn("it"));
            Play("{'op':'modify','id':'it','light':null,'label':null}");
            Assert.AreEqual("sign OPEN", Worn("it"), "taking off what is not there");
            Play("{'op':'modify','id':'it','label':'Bill','sign':null}");
            Assert.AreEqual("label Bill", Worn("it"), "put on again, and another taken off in the same breath");
            Play("{'op':'modify','id':'it','light':'#40FF40','sign':'SHUT'}");
            Assert.AreEqual("label Bill, sign SHUT, light", Worn("it"));
            Play("{'op':'modify','id':'it','light':null,'label':null,'sign':null,'health':null,'wobble':null}");
            Assert.AreEqual("", Worn("it"));
            Assert.AreEqual(hosts, Hosts("it").Count, "the thing itself is still there");
            Assert.AreEqual(tint, _world.Objects.Get("it")?.Tint ?? Color.clear, "the colour it was painted is not the light's");
        }

        [UnityTest]
        public IEnumerator WhatWasTakenOffStaysOffThroughAResizeAResetASaveAndAnUndo()
        {
            yield return Ground();
            Play(Dressed[0]);
            Play("{'op':'scatter','id':'posts','asset':'crate','count':3,'area':'front','radius':[5,8]," + Look + "}");
            Play("{'op':'modify','id':'it','label':null,'light':null}");
            Play("{'op':'modify','id':'posts','sign':null}");
            yield return Seconds(0.2f);
            Play("{'op':'modify','id':'it','scale':1.5}");
            Play("{'op':'modify','id':'posts','count':5}");
            Assert.AreEqual("sign OPEN", Worn("it"), "made bigger");
            Assert.AreEqual("label Bob, light", Worn("posts"), "and made again");
            _world.Play.Reset("it");
            yield return Seconds(0.2f);
            Assert.AreEqual("sign OPEN", Worn("it"), "and stood back where it began");
            yield return Restart();
            Assert.AreEqual("sign OPEN", Worn("it"), "and after a save");
            Assert.AreEqual("label Bob, light", Worn("posts"));

            Turn();
            Play("{'op':'modify','id':'it','sign':null,'light':'#FFFFFF'}");
            Assert.AreEqual("light", Worn("it"));
            yield return Undone();
            Assert.AreEqual("sign OPEN", Worn("it"), "and as it was, when that is taken back");
        }
    }
}
