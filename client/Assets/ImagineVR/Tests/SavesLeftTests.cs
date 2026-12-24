using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The headset comes off whenever it likes (#295). What was whole before a build, an undo or a load is what there is to come
    /// back to until that is over, with all that had been done in it by hand; what had been built by then is beside it.
    /// </summary>
    public class SavesLeftTests : SavesOnDisk
    {
        readonly List<string> _written = new List<string>(), _copies = new List<string>();

        [TearDown]
        public void AndTheCopies() { foreach (string copy in _copies) if (Directory.Exists(copy)) Directory.Delete(copy, true); _copies.Clear(); }

        /// <summary>From here on, which files are written.</summary>
        void Count()
        {
            _written.Clear();
            _saves.Step = (step, path) => { if (step == "replace") lock (_written) _written.Add(Path.GetFileNameWithoutExtension(path)); };
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += 1f / 72f) yield return null; }
        void Pause() => _saves.SendMessage("OnApplicationPause", true);
        void Quit() => _saves.SendMessage("OnApplicationQuit");
        string Auto => File.ReadAllText(PathOf("_auto"));

        Prop Ball => _world.Props.All.Single(p => p != null && p.GroupId == "ball");

        /// <summary>A castle with a ball and a score, finished and kept; and then played in, of which nothing is written yet.</summary>
        IEnumerator Castle(bool clock = false)
        {
            _saves.KeepEvery = 1000f;
            Build("castle");
            while (_world.Terrain.Generating) yield return null;
            Play("{\"op\":\"spawn\",\"id\":\"ball\",\"asset\":\"ball\",\"at\":[2,0,10],\"physics\":true}");
            Play("{\"op\":\"var\",\"name\":\"score\",\"value\":0}");
            if (clock) Play("{\"op\":\"stage\",\"id\":\"one\"}");
            yield return Seconds(2f);
            _saves.TurnEnded();
            _saves.Flush();
            _world.Play.Set("score", 7.0);
            Prop ball = Ball;
            ball.Body.position = ball.transform.position = new Vector3(5f, ball.transform.position.y, 12f);
            yield return Seconds(0.5f);
            StringAssert.DoesNotContain("\"score\":7", Auto, "precondition: that is not on the disk yet");
        }

        void CastleAsItWasLeft()
        {
            Assert.IsTrue(Here("castle") && Here("tower"), "all of the castle: " + Notes);
            Assert.IsFalse(Here("hut"), "and nothing of what was to stand in its place");
            Assert.AreEqual(7.0, _world.Play.Number("score"), "what was done by hand before the build");
            Assert.Less(Vector3.Distance(new Vector3(5f, Ball.transform.position.y, 12f), Ball.transform.position), 0.5f, "and the ball");
        }

        /// <summary>As much of a turn as takes the castle away and puts a hut there.</summary>
        void HalfABuild()
        {
            _saves.BeginTurn("a hut instead");
            _saves.Mark();
            Play("{\"op\":\"clear\"}");
            _saves.Mark();
            Play("{\"op\":\"spawn\",\"id\":\"hut\",\"asset\":\"rock\",\"at\":[0,0,8]}");
        }

        [UnityTest]
        public IEnumerator APlaceIsStillThereWhenTheHeadsetComesOffInTheMiddleOfABuild([Values(0f, 0.5f)] float before, [Values(0f, 0.5f)] float between)
        {
            yield return Castle();
            Count();
            HalfABuild();
            yield return Seconds(before);
            Pause();
            yield return Seconds(between);
            Pause();
            Quit();
            CollectionAssert.AreEqual(new[] { "_auto", "_auto_begun" }, _written, "each once, however often it is said");
            Restart();
            _saves.Offer();
            Assert.AreEqual(1, Said("bring back my last world"), Notes);
            Assert.AreEqual(1, Said("bring back the unfinished world"), Notes);
            StringAssert.Contains("unfinished world", _saves.Summary, "the model is to know what that means");
            yield return Load("last");
            Assert.AreEqual(1, Said("before what was being built when you left"), Notes);
            CastleAsItWasLeft();
        }

        [UnityTest]
        public IEnumerator WhatHadBeenBuiltIsBesideItAndSaysSo()
        {
            yield return Castle();
            HalfABuild();
            Pause();
            Restart();
            Assert.IsTrue(_saves.Load("the unfinished world", Saves.ByName), Notes);
            while (_saves.Loading) yield return null;
            Assert.IsTrue(Here("hut") && !Here("castle"), Notes);
            Assert.AreEqual(1, Said("as far as it had come"), Notes);
            Assert.IsNull(_saves.Current, "saved now, it is a save of its own");
            // it did not cost the whole one
            _world.ResetEverything(0.2f);
            yield return Load("last");
            CastleAsItWasLeft();
        }

        [UnityTest]
        public IEnumerator ASaveOfThatNameIsWhatItMeans()
        {
            Build("mill");
            Save("unfinished world");
            HalfABuild();
            Pause();
            Restart();
            yield return Load("unfinished world");
            Assert.IsTrue(Here("mill"), Notes);
        }

        [UnityTest]
        public IEnumerator WhereNothingWasBeforeWhatHadBeenBuiltIsAllThereIs()
        {
            _saves.BeginTurn("a hut");
            _saves.Mark();
            Build("hut");
            Pause();
            Assert.IsFalse(File.Exists(PathOf("_auto")), "it is not called whole");
            Restart();
            _saves.Offer();
            Assert.AreEqual(1, Said("being built when you left is kept as far as it had come: say \"bring back my last world\""), Notes);
            yield return Load("last");
            Assert.IsTrue(Here("hut"), Notes);
            Assert.AreEqual(1, Said("not finished when you left"), Notes);
        }

        [UnityTest]
        public IEnumerator ABuildThatComesToItsEndAfterAllIsThePlace()
        {
            yield return Castle();
            HalfABuild();
            Pause();
            string begun = File.ReadAllText(PathOf("_auto_begun"));
            yield return Seconds(0.2f);
            _saves.TurnEnded();
            _saves.Flush();
            StringAssert.Contains("hut", Auto);
            Assert.IsFalse(File.Exists(PathOf("_auto_begun")));
            // the app ended before that could be taken away
            File.WriteAllText(PathOf("_auto_begun"), begun);
            Restart();
            _saves.Offer();
            Assert.AreEqual(0, Said("unfinished"), Notes);
            yield return Load("last");
            Assert.IsTrue(Here("hut") && !Here("castle"), Notes);
        }

        [UnityTest]
        public IEnumerator APlaceIsStillThereWhenTheHeadsetComesOffWhileAnotherIsPutUp([Values("load", "undo")] string by, [Values(0, 1, 50)] int frames)
        {
            Build("mill");
            Save("mill");
            if (by == "undo")
            {
                _saves.BeginTurn("a castle");
                _saves.Mark();
                Play("{\"op\":\"clear\"}");
            }
            else _world.ResetEverything(0.2f);
            yield return Castle();
            Assert.IsTrue(by == "load" ? _saves.Load("mill") : _saves.Undo(), Notes);
            for (int i = 0; i < frames; i++) yield return null;
            Assert.IsTrue(_saves.Loading, "precondition: it goes on");
            Pause();
            Quit();
            Assert.IsFalse(File.Exists(PathOf("_auto_begun")), "half of what is there whole is nothing to keep");
            Restart();
            yield return Load("last");
            CastleAsItWasLeft();
            Assert.IsFalse(Here("mill"));
        }

        [UnityTest]
        public IEnumerator StartingOverInTheMiddleOfABuildLeavesThePlaceBeforeIt()
        {
            yield return Castle();
            HalfABuild();
            _world.ResetEverything(0.2f);       // before anything of it can have been written
            Pause();
            Quit();
            Restart();
            yield return Load("last");
            CastleAsItWasLeft();
        }

        /// <summary>No pause and no quit: the process is gone, a little after the build began.</summary>
        [UnityTest]
        public IEnumerator WhatWasDoneByHandIsWrittenDownWhenABuildBegins()
        {
            yield return Castle();
            Count();
            HalfABuild();
            for (int i = 0; i < 300 && !Auto.Contains("\"score\":7"); i++) yield return null;
            StringAssert.Contains("\"score\":7", Auto);
            StringAssert.Contains("castle", Auto);
            // and the next one, with nothing done since, writes nothing before it is over
            _saves.TurnEnded();
            _saves.Flush();
            yield return Seconds(1f);
            Count();
            _saves.BeginTurn("a well");
            _saves.Mark();
            Add("well");
            yield return Seconds(1f);
            CollectionAssert.IsEmpty(_written);
        }

        // ------------------------------------------------------------------ nothing is being built

        [UnityTest]
        public IEnumerator WhatWasDoneByHandIsWrittenOnceHoweverOftenTheAppIsLeft([Values(false, true)] bool clock)
        {
            yield return Castle(clock);
            Count();
            Pause();
            if (!clock) yield return Seconds(1f);       // (where a clock runs there would be something new to say)
            Pause();
            Quit();
            CollectionAssert.AreEqual(new[] { "_auto" }, _written);
            Restart();
            yield return Load("last");
            CastleAsItWasLeft();
        }

        [UnityTest]
        public IEnumerator WhatAClockSaysIsKeptWhenTheAppIsLeft()
        {
            yield return Castle(true);
            Pause();
            yield return Seconds(5f);
            double then = _world.Play.Number("time");
            Pause();
            Restart();
            yield return Load("last");
            Assert.AreEqual(then, _world.Play.Number("time"), 1.5, "and not the five seconds before");
        }

        [UnityTest]
        public IEnumerator WhatTheDiskRefusedAtThePauseIsWrittenAtTheQuit([Values(false, true)] bool building)
        {
            yield return Castle();
            if (building) HalfABuild();
            _saves.Step = (step, path) => { if (step == "flush") throw new IOException("no room"); };
            Pause();
            _saves.Step = null;
            Quit();
            Restart();
            yield return Load("last");
            CastleAsItWasLeft();
            Assert.AreEqual(building ? 1 : 0, Said("unfinished"), Notes);
        }

        // ------------------------------------------------------------------ the process ends while a file is being written

        /// <summary>What is on the disk at every step of what is written meanwhile, each as a folder of its own.</summary>
        void CopyEveryStep()
        {
            _saves.Step = (step, path) =>
            {
                string copy = _folder + "-" + _copies.Count + "-" + step;
                Directory.CreateDirectory(copy);
                foreach (string file in Directory.GetFiles(_folder))
                {
                    string to = Path.Combine(copy, Path.GetFileName(file));
                    if (file.EndsWith(".tmp")) File.WriteAllText(to, "{\"imagine_save\":1,\"name\":\"la");      // as much of it as had got there
                    else File.Copy(file, to);
                }
                _copies.Add(copy);
            };
        }

        [UnityTest]
        public IEnumerator WhereverTheProcessEndsThereIsAWholePlace()
        {
            yield return Castle();
            _world.Play.Set("score", 7.0);
            Pause();            // the castle is there as it was left, and all else is about the hut
            CopyEveryStep();
            HalfABuild();
            _world.Play.Set("score", 8.0);
            Pause();
            int left = _copies.Count;
            _saves.TurnEnded();
            _saves.Flush();
            _saves.Step = null;
            Assert.AreEqual(4, left, "the hut so far, beside it");
            Assert.AreEqual(8, _copies.Count);
            string mine = _folder;
            try
            {
                foreach (string copy in _copies.ToArray())
                {
                    _folder = copy;
                    Restart();
                    yield return Load("last");
                    CastleAsItWasLeft();
                    Assert.AreEqual(0, Said("damaged"), copy + ": " + Notes);
                }
            }
            finally { _folder = mine; }
        }
    }

    /// <summary>The same with a real turn in the whole app, of which the server has not sent the end.</summary>
    public class LeftInAppTests : InApp
    {
        [UnityTest]
        public IEnumerator TheHeadsetComesOffWhileTheServerIsStillBuilding()
        {
            Time.captureDeltaTime = 1f / 72f;
            _app.Conductor.SubmitText("a castle");
            yield return Until(() => Turns.Count == 1, "the request");
            Turns[0].Answer(200, "{\"op\":\"spawn\",\"id\":\"castle\",\"asset\":\"rock\",\"at\":[0,0,8]}\n" + Done);
            yield return Until(() => !_app.Conductor.Busy, "the castle");
            _app.Saves.Flush();
            _app.World.Play.Set("score", 7.0);

            _app.Conductor.SubmitText("a hut instead");
            yield return Until(() => Turns.Count == 2, "the second request");
            Turns[1].Send("{\"op\":\"clear\"}\n{\"op\":\"spawn\",\"id\":\"hut\",\"asset\":\"rock\",\"at\":[0,0,8]}\n");
            yield return Until(() => _app.World.Objects.Get("hut") != null, "the hut");
            Assert.IsTrue(_app.Conductor.Busy);
            _app.Saves.SendMessage("OnApplicationPause", true);

            string worlds = Path.Combine(ImagineApp.DataFolder, "worlds");
            string whole = File.ReadAllText(Path.Combine(worlds, "_auto.ndjson")), begun = File.ReadAllText(Path.Combine(worlds, "_auto_begun.ndjson"));
            StringAssert.Contains("\"castle\"", whole);
            StringAssert.Contains("\"score\":7", whole);
            StringAssert.DoesNotContain("\"hut\"", whole);
            StringAssert.Contains("\"hut\"", begun);

            // it is put on again, and the build goes on to its end
            Turns[1].Answer(200, Done);
            yield return Until(() => !_app.Conductor.Busy, "the end of it");
            _app.Saves.Flush();
            StringAssert.Contains("\"hut\"", File.ReadAllText(Path.Combine(worlds, "_auto.ndjson")));
            Assert.IsFalse(File.Exists(Path.Combine(worlds, "_auto_begun.ndjson")));
        }

        [TearDown]
        public void Clock() { Time.captureDeltaTime = 0f; }
    }
}
