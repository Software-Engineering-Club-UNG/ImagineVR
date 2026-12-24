using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>What two devices need to have the same place: a seed for all that is left to chance, and for each thing a number that can be given to it (#280).</summary>
    public sealed class NumberTests
    {
        GameObject _root, _head;
        World _world;

        [SetUp]
        public void SetUp()
        {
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
            Library.ForgetMade();
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_head);
        }

        Statement Play(string line)
        {
            Assert.IsTrue(Statement.TryParse(line.Replace('\'', '"'), out Statement s), line);
            _world.Apply(s);
            return s;
        }

        /// <summary>Everything that stands, lies, drives or walks here and goes by such a name: what it is, and where.</summary>
        List<string> There(string id)
        {
            var all = new List<string>();
            void Add(string of, string asset, Vector3 at) { if (of != null && of.StartsWith(id)) all.Add(asset + " " + at.ToString("0.00")); }
            foreach (Group g in _world.Objects.Groups)
            {
                foreach (Placement p in g.Items) Add(g.Id, g.Asset, p.Position);
                foreach (GameObject extra in g.Extras) if (extra.GetComponent<Mover>() != null || extra.GetComponent<Creature>() != null) Add(g.Id, extra.name, extra.transform.position);
            }
            foreach (Prop p in _world.Props.All) Add(p.GroupId, p.Def.Id, p.transform.position);
            return all;
        }

        [Test]
        public void WhatIsLeftToChanceFallsTheSameUnderAnotherNameOnceItIsWrittenDown()
        {
            foreach (string line in new[]
            {
                "{'op':'scatter','id':'one','asset':'pine_tree','count':20}",
                "{'op':'scatter','id':'one','asset':'barrel','count':6,'physics':true}",
                "{'op':'road','id':'one','kind':'street','points':[[-60,0,40],[60,0,40]],'buildings':{'density':0.7},'traffic':{'count':4},'walkers':{'count':4}}",
            })
            {
                Statement said = Play(line);
                List<string> was = There("one");
                Assert.Greater(was.Count, 3, line);
                Assert.IsTrue(said.Has("seed"), "it does not say what it was drawn from: " + line);
                var ledger = new Ledger();
                ledger.Record(said);
                string kept = ledger.Lines().Single();
                _world.ResetEverything(0.1f);
                // another name is what another device might make another number of
                Play(kept.Replace("\"one\"", "\"another\""));
                CollectionAssert.AreEqual(was, There("another"), line);
                _world.ResetEverything(0.1f);
            }
        }

        [Test]
        public void ASaveWithoutASeedIsWhatItWasAndTheServerIsToldOnlyOfItsOwn()
        {
            Assert.AreEqual((double)"lane".GetHashCode(), Play("{'op':'road','id':'lane','kind':'path','points':[[-20,0,40],[20,0,40]]}").Fields["seed"]);
            Statement mine = Play("{'op':'scatter','id':'wood','asset':'pine_tree','count':5}"), theirs = Play("{'op':'scatter','id':'grove','asset':'pine_tree','count':5,'seed':412}");
            Assert.AreEqual((double)("wood".GetHashCode() & 0x7FFFFFFF), mine.Fields["seed"]);
            Assert.IsFalse(Ledger.ForServer(mine.Fields).Contains("seed"), "the server would take it for " + Statement.MostSeed);
            StringAssert.Contains("412", Ledger.ForServer(theirs.Fields));
        }

        [Test]
        public void EveryThingHasANumberOfItsOwnAndTakesTheOneItIsGiven()
        {
            Play("{'op':'spawn','id':'cars','asset':'car','repeat':3,'step':[0,0,6],'path':[[0,0,20],[40,0,20]],'speed':5}");
            Play("{'op':'spawn','id':'ball','asset':'ball','at':[0,0,3],'physics':true,'repeat':2,'step':[1,0,0]}");
            Play("{'op':'spawn','id':'cow','asset':'cow','at':[8,0,8],'behavior':'wander'}");
            Mover[] cars = _root.GetComponentsInChildren<Mover>();
            var numbers = cars.Select(m => m.Number).Concat(_world.Props.All.Select(p => p.Number)).Concat(_root.GetComponentsInChildren<Creature>().Select(c => c.Number)).ToList();
            Assert.AreEqual(6, numbers.Count);
            CollectionAssert.AllItemsAreUnique(numbers);
            Assert.Greater(numbers.Min(), 0);
            cars[0].Number = 100007;
            _world.Props.All[0].Number = 100008;
            Assert.AreEqual((100007, 100008), (cars[0].Number, _world.Props.All[0].Number));
        }
    }
}
