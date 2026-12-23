using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>A world with saves in a folder of its own, for tests of what becomes of the files.</summary>
    public abstract class SavesOnDisk
    {
        protected GameObject _head, _root;
        protected World _world;
        protected Saves _saves;
        protected string _folder;
        protected readonly List<string> _notes = new List<string>();

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = 1f / 72f;
            _folder = Path.Combine(Application.temporaryCachePath, "disk-test-" + System.Guid.NewGuid().ToString("N"));
            _head = new GameObject("TestHead");
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_head.transform, null);
            _notes.Clear();
            _world.Noted += _notes.Add;
            Start();
        }

        protected void Start()
        {
            _saves = _root.AddComponent<Saves>();
            _saves.Init(_world, null, _folder);
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        // ------------------------------------------------------------------ helpers

        protected void Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line, out Statement s), line);
            _world.Apply(s);
            _saves.Record(s);
        }

        /// <summary>A place that is told from every other by one thing in it.</summary>
        protected void Build(string only)
        {
            Play("{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}");
            Play("{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"grass\",\"t\":0.2}");
            Play("{\"op\":\"spawn\",\"id\":\"tower\",\"asset\":\"rock\",\"at\":[0,0,8]}");
            Add(only);
        }

        protected void Add(string id) => Play("{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"rock\",\"at\":[4,0,8]}");
        protected void Remove(string id) => Play("{\"op\":\"remove\",\"id\":\"" + id + "\"}");
        protected bool Here(string id) => _world.Objects.Get(id) != null;
        protected string PathOf(string file) => Path.Combine(_folder, file + ".ndjson");
        protected int Said(string what) => _notes.Count(n => n.Contains(what));
        protected string Notes => string.Join("\n", _notes);

        protected void Save(string name) { Assert.IsTrue(_saves.Save(name)); _saves.Flush(); }

        /// <summary>Cuts a file off in the middle of the line after this many statements.</summary>
        protected static void Truncate(string path, int statements)
        {
            string[] lines = File.ReadAllText(path).Split('\n');
            Assert.Greater(lines.Length, statements + 2, path);
            File.WriteAllText(path, string.Join("\n", lines.Take(statements + 1)) + "\n" + lines[statements + 1].Substring(0, 9));
        }

        protected static void Garble(string path) => File.WriteAllText(path, "\0\0\0 not a save");

        protected void Restart()
        {
            Object.DestroyImmediate(_saves);
            _world.ResetEverything(0.2f);
            _notes.Clear();
            Start();
        }

        protected IEnumerator Load(string name)
        {
            _notes.Clear();
            Assert.IsTrue(_saves.Load(name), Notes);
            for (int i = 0; i < 3000 && _saves.Loading; i++) yield return null;
            Assert.IsFalse(_saves.Loading);
            _saves.Flush();
        }
    }
}
