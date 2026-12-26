using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The app's side of docs/desktop-service.md (#275): how it starts the service, watches it, starts it again and ends it. The service is
    /// one that the test plays, and at the end a small program that is really started. ServiceRunTests has the one of this repository.
    /// </summary>
    public sealed class ServiceTests
    {
        PlayedService _played;
        HostService _service;
        double _now;
        readonly List<string> _log = new List<string>();
        string _folder;

        [SetUp]
        public void SetUp()
        {
            _played = new PlayedService();
            _service = _played.Service();
            _now = 100.0;
            _log.Clear();
            Application.logMessageReceivedThreaded += Note;
            _folder = Path.Combine(Path.GetTempPath(), "imaginevr service é " + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceivedThreaded -= Note;
            _service.EndNow();
            _played.Dispose();
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        void Note(string message, string stack, LogType type) { lock (_log) _log.Add(message + "\n" + stack); }

        void Tick(double more = 0.0) { _now += more; _service.Tick(_now); }

        IEnumerator Until(Func<bool> so, string what) => PlayedService.Until(() => { Tick(); return so(); }, what);

        string Service => _service.Of(Part.Service).State;
        IEnumerator Up() => Until(() => Service == "ready", "it never was ready");

        // ------------------------------------------------------------------ hello, and what is known then

        [UnityTest]
        public IEnumerator ItSaysHelloAsTheContractHasItAndHearsHowThingsAre()
        {
            _played.Listens = false;
            Assert.AreEqual("starting", Service);
            Tick();
            PlayedService.Run run = _played.Last;
            CollectionAssert.AreEquivalent(new[] { "contract", "secret", "data", "catalog", "language", "build" }, run.Hello.Keys);
            StringAssert.IsMatch("^[A-Za-z0-9_-]{32,200}$", run.Secret);
            Assert.AreEqual(2.0, run.Hello["contract"]);
            StringAssert.IsMatch("^[0-9A-Za-z.+_-]{1,64}$", (string)run.Hello["build"]);
            StringAssert.StartsWith(Application.version, (string)run.Hello["build"]);
            Assert.AreEqual("/Users/ana/Library/Application Support/ImagineVR/service", run.Hello["data"]);
            Assert.AreEqual(Resources.Load<TextAsset>("CatalogVersion").text.Trim(), run.Hello["catalog"]);
            Assert.AreEqual(MiniJson.ParseObject(File.ReadAllText(Path.Combine(Application.dataPath, "..", "..", "shared", "catalog.json")))["language_version"], run.Hello["language"]);
            StringAssert.DoesNotContain("\n", run.Line);

            Tick(HostService.Patience - 1.0);
            Assert.AreEqual("starting", Service, "the first start after an installation is slow");
            Assert.AreEqual(0, _played.Http.All.Count);
            _played.Now(() => _played.Builds("none", "unknown", "not_asked", "Nothing has been asked of the AI yet."));
            run.Said = _played.Listening(run);
            yield return Up();
            Assert.AreEqual(PlayedService.World, _service.World);
            Assert.AreEqual("ready", _service.Of(Part.Speech).State);
            Standing building = _service.Of(Part.Provider);
            Assert.AreEqual("unknown|not_asked", building.State + "|" + building.Code, "that it runs says nothing of building");
            Assert.AreEqual("closed", _service.Of(Part.Headset).State);
            Assert.IsFalse(run.Told, "its input stays open");

            // it polls status over HTTP and notices changes using only the contract's token and read endpoints
            _played.Speech["state"] = "loading";
            _played.Status["state"] = "loading_speech";
            yield return Until(() => { Tick(0.5); return Service == "loading_speech"; }, "loading");
            CollectionAssert.AreEqual(new[] { "GET /control/settings", "GET /control/status" }, _played.Http.All.Select(r => r.Method + " " + r.Path).Distinct().OrderBy(each => each));
            Assert.IsTrue(_played.Http.All.All(r => r.Header("X-App-Token") == run.Secret));
        }

        [Test]
        public void ItPollsStatusLessOftenWhenIdleAndEverySecondWhenBusyOrUnheard()
        {
            var doors = new List<Held>();
            _service.Door = (port, secret) => { var door = new Held(); doors.Add(door); return door; };
            for (int i = 0; i < 3; i++) Tick();
            Held status = doors[0];
            Assert.AreEqual(1, status.Asked.Count);

            ServiceAnswer Reply(string state, string download = "none")
            {
                string json = "{\"instance\":\"run-0\",\"state\":\"" + state + "\",\"speech\":{\"state\":\"ready\",\"download\":{\"state\":\"" + download + "\"}}}";
                return new ServiceAnswer(200, MiniJson.ParseObject(json));
            }
            void AnswerLast(ServiceAnswer answer) { status.Asked[status.Asked.Count - 1](answer); Tick(); }

            // idle: every 3 s (two polls in six seconds)
            AnswerLast(Reply("ready"));
            int before = status.Asked.Count;
            Tick(2.75);
            Assert.AreEqual(before, status.Asked.Count, "idle waits three seconds");
            Tick(0.25);
            Assert.AreEqual(before + 1, status.Asked.Count);
            AnswerLast(Reply("ready"));
            int startIdle = status.Asked.Count;
            for (int i = 0; i < 24; i++)
            {
                int prev = status.Asked.Count;
                Tick(0.25);
                if (status.Asked.Count > prev && i < 23) AnswerLast(Reply("ready"));
            }
            Assert.AreEqual(2, status.Asked.Count - startIdle, "two polls in six idle seconds");

            // busy (loading_speech, downloading, checking) and failed poll: every 1 s (six polls in six seconds)
            foreach ((string State, string Download) each in new[] { ("loading_speech", "none"), ("ready", "running"), ("ready", "checking") })
            {
                AnswerLast(Reply(each.State, each.Download));
                before = status.Asked.Count;
                Tick(0.75);
                Assert.AreEqual(before, status.Asked.Count, each.State + "/" + each.Download + " waits one second");
                Tick(0.25);
                Assert.AreEqual(before + 1, status.Asked.Count);
            }
            AnswerLast(Reply("loading_speech"));
            int startBusy = status.Asked.Count;
            for (int i = 0; i < 24; i++)
            {
                int prev = status.Asked.Count;
                Tick(0.25);
                if (status.Asked.Count > prev && i < 23) AnswerLast(Reply("loading_speech"));
            }
            Assert.AreEqual(6, status.Asked.Count - startBusy, "six polls in six busy seconds");
            AnswerLast(ServiceAnswer.Lost);
            before = status.Asked.Count;
            Tick(0.75);
            Assert.AreEqual(before, status.Asked.Count, "a lost poll retries after one second");
            Tick(0.25);
            Assert.AreEqual(before + 1, status.Asked.Count);
        }

        [UnityTest]
        public IEnumerator AnAnswerIsBelievedForAWhileAndOnlyFromTheOneThatItStarted()
        {
            yield return Up();
            _played.Answers["GET /control/status"] = _ => null;       // it hangs
            Tick(HostService.Fresh - 1.0);
            Assert.AreEqual("ready", Service);
            Tick(1.5);
            Assert.IsNull(Service, "nobody knows");
            Assert.IsNull(_service.Of(Part.Provider).State);
            int others = 0;
            _played.Answers["GET /control/status"] = _ => { others++; return (200, "{\"instance\":\"another\",\"state\":\"ready\"}"); };
            foreach (FakeServer.Request each in _played.Http.All) each.Answer(500, "{}");
            yield return Until(() => { Tick(0.05); return others >= 3; }, "asked again");
            Assert.IsNull(Service, "that was not the one that this app started");
            Assert.AreEqual(1, _played.Runs.Count);
            Assert.IsFalse(_played.Last.Told);
        }

        // ------------------------------------------------------------------ when it falls

        [UnityTest]
        public IEnumerator EachFallIsFollowedByALongerRestAndThenItIsForSomebodyToSay()
        {
            _played.Listens = false;
            Tick();
            foreach (double wait in new[] { 1.0, 2.0, 4.0, 8.0 })
            {
                int runs = _played.Runs.Count;
                _played.Last.Ended = 2;
                Tick();
                Standing told = _service.Of(Part.Service);
                Assert.AreEqual("starting|again", told.State + "|" + told.Code);
                Tick(wait - 0.1);
                Assert.AreEqual(runs, _played.Runs.Count, "not before " + wait);
                Tick(0.2);
                Assert.AreEqual(runs + 1, _played.Runs.Count, "after " + wait);
            }
            _played.Last.Ended = 2;
            Tick();
            for (int i = 0; i < 100; i++) Tick(10.0);
            Assert.AreEqual(5, _played.Runs.Count, "and no more by itself");
            Assert.AreEqual("failed", Service);
            Assert.IsTrue(_service.Of(Part.Service).Retry);

            _played.Listens = true;
            _service.Mend(Part.Service);
            yield return Up();
            Assert.AreEqual(6, _played.Runs.Count);
            Assert.AreEqual(6, _played.Runs.Select(run => run.Secret).Distinct().Count(), "a new secret at every start");

            // it counts anew when it has been up for a minute, and not before
            foreach ((double Up, int Wait) each in new[] { (30.0, 1), (30.0, 2), (HostService.Steady + 1.0, 1) })
            {
                Tick(each.Up);
                Tick();
                int runs = _played.Runs.Count;
                _played.Last.Ended = 0;       // with any code: nobody told it to
                Tick();
                Tick(each.Wait - 0.1);
                Assert.AreEqual(runs, _played.Runs.Count, each.ToString());
                Tick(0.2);
                Assert.AreEqual(runs + 1, _played.Runs.Count, each.ToString());
                yield return Up();
            }
            Assert.IsFalse(_log.Any(line => _played.Runs.Any(run => line.Contains(run.Secret))), "no secret is in the log");
        }

        [Test]
        public void ABuildIsNamedInTheLettersThatTheContractHasForIt()
        {
            Assert.AreEqual("1.0-70f2c0e1", HostService.Lettered("1.0-70f2c0e1"));
            Assert.AreEqual("1.0-beta-2--70f2c0e1", HostService.Lettered("1.0 beta/2 -70f2c0e1"));
            Assert.AreEqual(new string('9', 55) + "-70f2c0e1", HostService.Lettered(new string('9', 80) + "-70f2c0e1"));
        }

        [Test]
        public void WhatStartingAgainCannotHelpIsSaidOnceAndLeftAlone()
        {
            _played.Listens = false;
            var cannot = new (string Line, string Code, string Message)[]
            {
                (PlayedService.Failed("wrong_catalog", "Not of the same version.", false), "wrong_catalog", "Not of the same version."),
                (PlayedService.Failed("damaged_installation", "Files are missing.", false), "damaged_installation", "Files are missing."),
                ("{\"event\":\"listening\",\"contract\":99,\"port\":" + _played.Port + ",\"world\":2,\"pid\":7,\"instance\":\"x\"}", "wrong_contract", null),
                ("{\"event\":\"listening\",\"contract\":2,\"port\":" + _played.Port + ",\"pid\":7,\"instance\":\"x\"}", "wrong_contract", null),
                ("Traceback (most recent call last):", "wrong_contract", null)
            };
            foreach (var each in cannot)
            {
                _service = _played.Service();
                Tick();
                int runs = _played.Runs.Count;
                _played.Last.Said = each.Line;
                Tick();
                Standing told = _service.Of(Part.Service);
                Assert.AreEqual("failed|" + each.Code, told.State + "|" + told.Code);
                if (each.Message != null) Assert.AreEqual(each.Message, told.Message);
                Assert.IsFalse(told.Retry);
                Assert.IsTrue(_played.Last.Told, "nobody is left waiting");
                _service.Mend(Part.Service);
                for (int i = 0; i < 50; i++) Tick(5.0);
                Assert.AreEqual(runs, _played.Runs.Count);
            }
            Assert.AreEqual(0, _played.Http.All.Count);
        }

        [Test]
        public void ASecondCopyOfTheAppSaysSoAndHarmsNothing()
        {
            _played.Listens = false;
            _played.Begun = run => { run.Said = PlayedService.Failed("already_running", "ImagineVR is already running for this user.", true); run.Ended = 1; };
            for (int i = 0; i < 200; i++) Tick(0.2);
            Assert.AreEqual(5, _played.Runs.Count);
            Standing told = _service.Of(Part.Service);
            Assert.AreEqual("failed|already_running", told.State + "|" + told.Code);
            Assert.AreEqual("Already open|ImagineVR is already running for this user.|Try again", Told.Of(Part.Service, told, 0f).Word + "|" + told.Message + "|" + Told.Of(Part.Service, told, 0f).Button);
            Assert.IsFalse(_played.Runs.Any(run => run.Killed));
        }

        [Test]
        public void AStartThatHangsIsGivenUpAfterAMinuteAndEndedBeforeTheNext()
        {
            _played.Listens = false;
            _played.Begun = run => run.Goes = false;
            Tick();
            PlayedService.Run first = _played.Last;
            Tick(HostService.Patience - 0.1);
            Assert.IsFalse(first.Told);
            Tick(0.2);
            Assert.IsTrue(first.Told);
            Tick(HostService.Leaving - 0.1);
            Assert.IsFalse(first.Killed);
            Assert.AreEqual(1, _played.Runs.Count, "the folder is still its");
            Tick(0.2);
            Assert.IsTrue(first.Killed);
            Tick(5.0);
            Assert.AreEqual(1, _played.Runs.Count);
            first.Ended = 137;
            Tick();
            Assert.AreEqual(2, _played.Runs.Count);
            Assert.IsFalse(_played.Last.Killed);
            foreach (PlayedService.Run run in _played.Runs) run.Goes = true;
        }

        [UnityTest]
        public IEnumerator WhatWasAskedWhenItFellIsNotAskedAgain()
        {
            _played.Speech["state"] = "failed";
            _played.Speech["code"] = "not_heard";
            _played.Answers["POST /control/speech/check"] = _ => null;
            yield return Up();
            Assert.IsTrue(_service.Of(Part.Speech).Retry);
            _service.Mend(Part.Speech);
            yield return Until(() => _played.Http.To("/control/speech/check").Count == 1, "it is asked");
            _played.Last.Ended = 139;
            Tick();
            Assert.IsNull(_service.Of(Part.Speech).State);
            Tick(1.1);
            yield return Up();
            Assert.AreEqual(2, _played.Runs.Count);
            for (int i = 0; i < 40; i++) { Tick(1.0); yield return null; }
            Assert.AreEqual(1, _played.Http.To("/control/speech/check").Count);
        }

        /// <summary>A way in that answers when the test says so.</summary>
        sealed class Held : IServiceDoor
        {
            public readonly List<Action<ServiceAnswer>> Asked = new List<Action<ServiceAnswer>>();
            public void Ask(string path, bool post, string body, float seconds, Action<ServiceAnswer> then) { if (path == "/control/status") Asked.Add(then); }
            public void Shut() { }
        }

        [Test]
        public void AnAnswerToTheOneThatFellDoesNotHoldUpTheNext()
        {
            var doors = new List<Held>();
            _service.Door = (port, secret) => { doors.Add(new Held()); return doors[doors.Count - 1]; };
            for (int i = 0; i < 3; i++) Tick();
            Assert.AreEqual(1, doors[0].Asked.Count);
            _played.Last.Ended = 1;
            Tick();
            Tick(1.1);
            Tick();
            doors[0].Asked[0](ServiceAnswer.Lost);
            Tick();
            Assert.AreEqual(1, doors[1].Asked.Count, "it is asked at once");
        }

        [Test]
        public void WithoutAProgramItSaysSoAndNothingIsStarted()
        {
            _service = new HostService { Without = "There is none." };
            for (int i = 0; i < 20; i++) Tick(10.0);
            Told told = Told.Of(Part.Service, _service.Of(Part.Service), 0f);
            Assert.AreEqual("Can't start|There is none.|", told.Word + "|" + told.Message + "|" + told.Button);
            _service.Mend(Part.Service);
            _service.Mend(Part.Speech);
            Tick(1.0);
            Assert.AreEqual("failed", Service);
        }

        // ------------------------------------------------------------------ the end of it

        [Test]
        public void ItIsToldToGoAndEndedOnlyIfItDoesnt()
        {
            Tick();
            Tick();
            PlayedService.Run run = _played.Last;
            run.Goes = false;
            _service.End();
            Assert.IsTrue(run.Told);
            Assert.AreEqual("stopping", Service);
            Assert.IsFalse(_service.Gone);
            Assert.IsFalse(_service.Wait(0.05));
            Tick(HostService.Leaving - 0.1);
            Assert.IsFalse(run.Killed);
            Tick(0.2);
            Assert.IsTrue(run.Killed);
            run.Ended = 137;
            Assert.IsTrue(_service.Wait(0.05));
            for (int i = 0; i < 50; i++) Tick(5.0);
            Assert.AreEqual(1, _played.Runs.Count, "and there is no other");
        }

        // ------------------------------------------------------------------ which program it is, and a real one

        [Test]
        public void TheProgramIsTheOneThatIsPackedOrTheOneThatIsNamedAndNoOther()
        {
            string app = Path.Combine(_folder, "ImagineVR.app", "Contents"), packed = Path.Combine(app, ServiceProgram.Packed), named = Path.Combine(_folder, "service.sh");
            string[] none = { "ImagineVR" }, given = { "ImagineVR", ServiceProgram.Named, named };
            Assert.IsNull(ServiceProgram.Find(none, app, out string why));
            StringAssert.Contains("not in this copy", why);
            Assert.IsNull(ServiceProgram.Find(none, null, out why));
            Assert.IsNull(ServiceProgram.Find(given, app, out why));
            StringAssert.Contains(named, why);
            foreach (string each in new[] { packed, named })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(each));
                File.WriteAllText(each, "");
            }
            Assert.AreEqual(packed, ServiceProgram.Find(none, app, out why));
            Assert.IsNull(why);
            Assert.AreEqual(named, ServiceProgram.Find(given, app, out why));
            foreach (string other in new[] { "python3", "bash", "", _folder })      // nothing is looked for elsewhere, and a folder is no program
                Assert.IsNull(ServiceProgram.Find(new[] { "ImagineVR", ServiceProgram.Named, other }, app, out why), other);
            Assert.IsNull(ServiceProgram.Find(new[] { "ImagineVR", ServiceProgram.Named }, app, out why));
        }

        /// <summary>A program in a folder with a space and an accent in its name.</summary>
        string Program(string does)
        {
            Directory.CreateDirectory(_folder);
            string path = Path.Combine(_folder, "the service.sh");
            File.WriteAllText(path, "#!/bin/bash\n" + does);
            using (Process chmod = Process.Start("/bin/chmod", "+x \"" + path + "\"")) chmod.WaitForExit();
            return path;
        }

        static IEnumerator Until(Func<bool> so) => PlayedService.Until(so, "it did not come to that");

        [UnityTest]
        public IEnumerator AProgramIsStartedWithNothingInItsArgumentsOrEnvironment()
        {
            string seen = Path.Combine(_folder, "seen");
            var process = new ServiceProcess(Program(
                "read -r hello\necho \"$#\" > \"" + seen + "\"; env >> \"" + seen + "\"; ps -o command= -p $$ >> \"" + seen + "\"; echo \"in $(pwd -P).\" >> \"" + seen + "\"\n" +
                "echo \"{\\\"event\\\":\\\"listening\\\",\\\"heard\\\":${#hello}}\"\n" +
                "head -c 300000 /dev/zero\n" +           // more than a pipe holds, where nothing should be
                "cat > /dev/null; exit 3"), "{\"secret\":\"marker-of-a-secret-é\"}");
            yield return Until(() => process.Said != null);
            Assert.AreEqual("{\"event\":\"listening\",\"heard\":33}", Regex.Replace(process.Said, "heard\":3[34]", "heard\":33"), "(bash counts letters or bytes)");
            string about = File.ReadAllText(seen);
            StringAssert.StartsWith("0\n", about);
            StringAssert.DoesNotContain("marker-of-a-secret", about);
            StringAssert.Contains("\nin /.\n", about, "it is in a folder that the Mac may ask about");
            Assert.IsNull(process.Ended, "it lives as long as its input is open");
            process.LetGo();
            yield return Until(() => process.Ended != null);
            Assert.AreEqual(3, process.Ended);
        }

        [UnityTest]
        public IEnumerator AProgramThatStaysOrFallsOrIsNoneIsTold()
        {
            string pid = Path.Combine(_folder, "pid");
            var stays = new ServiceProcess(Program("trap '' TERM; echo $$ > \"" + pid + "\"; echo up; while true; do sleep 0.05; done"), "{}");
            yield return Until(() => stays.Said != null);
            stays.LetGo();
            for (int i = 0; i < 20; i++) yield return null;
            Assert.IsNull(stays.Ended);
            stays.Kill();
            yield return Until(() => stays.Ended != null);
            Assert.IsFalse(LiveServer.Running(int.Parse(File.ReadAllText(pid))));

            var falls = new ServiceProcess(Program("exit 7"), "{}");
            yield return Until(() => falls.Ended != null);
            Assert.AreEqual(7, falls.Ended);
            Assert.IsNull(falls.Said);

            var says = new ServiceProcess(Program("echo '{\"event\":\"failed\"}'; exit 1"), "{}");
            yield return Until(() => says.Ended != null);
            Assert.AreEqual("{\"event\":\"failed\"}", says.Said, "what it said is there before it is told that it ended");

            string text = Path.Combine(_folder, "no program");
            File.WriteAllText(text, "hello");
            var none = new ServiceProcess(text, "{}");
            yield return Until(() => none.Ended != null);

            // told to go before it was there
            var early = new ServiceProcess(Program("echo up; cat > /dev/null; exit 0"), "{}");
            early.LetGo();
            yield return Until(() => early.Ended != null);
        }

        // ------------------------------------------------------------------ and no frame waits for it

        [UnityTest]
        public IEnumerator NothingOfItHoldsUpAFrame()
        {
            _service.Start = hello => new ServiceProcess(Program("read -r hello; sleep 0.3; echo '" + "{\"event\":\"listening\",\"contract\":2,\"port\":" + _played.Port + ",\"world\":2,\"pid\":7,\"instance\":\"x\"}'; cat > /dev/null; sleep 0.3"), hello);
            _played.Http.Auto = null;       // every question hangs
            var watch = new Stopwatch();
            var clock = Stopwatch.StartNew();
            double longest = 0.0;
            void Frame()
            {
                watch.Restart();
                _service.Tick(clock.Elapsed.TotalSeconds);
                _service.Of(Part.Service);
                longest = Math.Max(longest, watch.Elapsed.TotalMilliseconds);
            }
            Frame();
            longest = 0.0;      // the first has code to compile
            while (clock.Elapsed.TotalSeconds < 2.0) { Frame(); yield return null; }
            Assert.IsTrue(_service.Runs);
            Assert.Greater(_played.Http.All.Count, 0);
            _service.Mend(Part.Speech);
            Frame();
            watch.Restart();
            _service.End();
            longest = Math.Max(longest, watch.Elapsed.TotalMilliseconds);
            while (!_service.Gone && clock.Elapsed.TotalSeconds < 8.0) { Frame(); yield return null; }
            Assert.IsTrue(_service.Gone);
            Assert.Less(longest, 12.0, "milliseconds, in a frame of 16");
        }

        [UnityTest]
        public IEnumerator OneThatTakesLongHoldsUpNoOtherAndNoProxyHearsOfIt()
        {
            IWebProxy before = WebRequest.DefaultWebProxy;
            using (var proxy = new FakeServer { Auto = r => r.Answer(200, "{}") })
                try
                {
                    WebRequest.DefaultWebProxy = new WebProxy(proxy.Url);
                    var door = new ServiceDoor(_played.Port, "a-secret");
                    _played.Http.Auto = r => { if (r.Path != "/slow") r.Answer(200, "{\"path\":\"" + r.Path + "\"}"); };
                    int slow = 0, quick = 0;
                    for (int i = 0; i < 5; i++) door.Ask("/slow", true, "{\"key\":\"sk-or-test\"}", 60f, answer => { Assert.AreEqual(0, answer.Status); Interlocked.Increment(ref slow); });
                    for (int i = 0; i < 4; i++) door.Ask("/quick", false, null, 5f, answer => { if (answer.Good && answer.Said.Text("path") == "/quick") Interlocked.Increment(ref quick); });
                    yield return Until(() => quick == 4 && _played.Http.To("/slow").Count == 5);
                    Assert.AreEqual(0, slow);
                    door.Shut();
                    yield return Until(() => slow == 5);
                    int none = 0;
                    door.Ask("/after", false, null, 5f, answer => { if (answer.Status == 0) Interlocked.Increment(ref none); });
                    yield return Until(() => none == 1);
                    var late = new ServiceDoor(_played.Port, "a-secret");
                    late.Ask("/slow", false, null, 0.2f, answer => { if (answer.Status == 0) Interlocked.Increment(ref none); });
                    yield return Until(() => none == 2);
                    Assert.AreEqual(0, proxy.All.Count);
                    Assert.IsFalse(_log.Any(line => line.Contains("sk-or-test") || line.Contains("a-secret")));
                }
                finally { WebRequest.DefaultWebProxy = before; }
        }
    }
}
