using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The service as a test plays it (docs/desktop-service.md): its process, started as often as the app sees fit, says and does what the
    /// test tells it to, and its door is a real one on this machine. No python, no weights, and nobody else on the network.
    /// </summary>
    public sealed class PlayedService : IDisposable
    {
        public sealed class Run : IServiceProcess
        {
            public readonly Dictionary<string, object> Hello;
            public readonly string Line;
            public string Said { get; set; }
            public int? Ended { get; set; }
            /// <summary>It goes as soon as it is told to.</summary>
            public bool Goes = true;
            public bool Told, Killed;

            public Run(string line) { Line = line; Hello = MiniJson.ParseObject(line); }
            public string Secret => (string)Hello["secret"];
            public void LetGo() { Told = true; if (Goes && Ended == null) Ended = 0; }
            public void Kill() { Killed = true; }
        }

        public readonly List<Run> Runs = new List<Run>();
        public Run Last => Runs[Runs.Count - 1];
        public readonly FakeServer Http = new FakeServer();
        /// <summary>"POST /control/key" and what is answered to it: a status and the JSON, or null to leave it unanswered.</summary>
        public readonly Dictionary<string, Func<FakeServer.Request, (int, string)?>> Answers = new Dictionary<string, Func<FakeServer.Request, (int, string)?>>();
        /// <summary>What the status says, to be changed by the test.</summary>
        public readonly Dictionary<string, object> Status, Speech, Download, Building;
        /// <summary>It says that it listens as soon as it is started.</summary>
        public bool Listens = true;
        /// <summary>What it gets to see of a run before the app does.</summary>
        public Action<Run> Begun;

        public PlayedService()
        {
            Status = MiniJson.ParseObject("{\"contract\":2,\"pid\":7,\"state\":\"ready\",\"catalog\":\"c\",\"language\":3," +
                "\"speech\":{\"state\":\"ready\",\"code\":null,\"message\":null,\"model\":\"base.en\",\"copy\":\"app\"," +
                "\"download\":{\"state\":\"none\",\"code\":null,\"message\":null,\"from\":\"huggingface.co\",\"licence\":\"MIT\",\"size\":147769510,\"done\":0,\"lacking\":0}}," +
                "\"generation\":{\"key\":\"none\",\"model\":\"anthropic/claude-haiku-5.5\",\"preset\":\"balanced\",\"revision\":0,\"state\":\"not_ready\",\"why\":\"no_key\",\"message\":\"There is no key for the AI provider.\",\"seconds\":null}," +
                "\"room\":{\"state\":\"closed\",\"why\":null,\"left_ms\":null,\"port\":null,\"world\":false}}");
            Speech = (Dictionary<string, object>)Status["speech"];
            Download = (Dictionary<string, object>)Speech["download"];
            Building = (Dictionary<string, object>)Status["generation"];
            Answers["GET /control/status"] = _ => (200, MiniJson.Serialize(Status));
            Answers["POST /control/key"] = request =>
            {
                string key = MiniJson.ParseObject(request.Body).Text("key") ?? "";
                if (key.Trim().Length < 8) return (422, "{\"code\":\"not_a_key\",\"message\":\"That doesn't look like a key. Copy it from OpenRouter once more.\"}");
                Given.Add(key);
                return (200, Builds("set", "unknown", "not_asked", "Nothing has been asked of the AI yet."));
            };
            Answers["POST /control/key/forget"] = _ => (200, Builds("none", "not_ready", "no_key", "There is no key for the AI provider."));
            Http.Auto = request =>
            {
                if (Runs.Count == 0 || request.Header("X-App-Token") != Last.Secret) { request.Answer(401, "{\"code\":\"not_allowed\",\"message\":\"bad app token\"}"); return; }
                if (!Answers.TryGetValue(request.Method + " " + request.Path, out var how) && !Answers.TryGetValue(request.Method + " " + request.Path.Split('?')[0], out how)) { request.Answer(404, "{\"code\":\"not_here\",\"message\":\"There is nothing here.\"}"); return; }
                (int Status, string Said)? answer;
                lock (Status) answer = how(request);
                if (answer.HasValue) request.Answer(answer.Value.Status, answer.Value.Said);
            };
        }

        /// <summary>Every key that it was given, oldest first.</summary>
        public readonly List<string> Given = new List<string>();

        /// <summary>What the status says of building from now on, as it is answered.</summary>
        public string Builds(string key, string state, string why, string message)
        {
            Building["key"] = key;
            Building["state"] = state;
            Building["why"] = why;
            Building["message"] = message;
            return MiniJson.Serialize(Building);
        }

        /// <summary>Changes what it says, while nobody is being answered.</summary>
        public void Now(Action change) { lock (Status) change(); }

        /// <summary>The port for the app's world, where nobody listens.</summary>
        public const int World = 53790;
        public int Port => new Uri(Http.Url).Port;

        public string Listening(Run run) =>
            "{\"event\":\"listening\",\"contract\":" + HostService.Contract + ",\"port\":" + Port + ",\"world\":" + World + ",\"pid\":7,\"instance\":\"" + Instance(run) + "\"}";

        string Instance(Run run) => "run-" + Runs.IndexOf(run);

        public static string Failed(string code, string message, bool retry) =>
            MiniJson.Serialize(new Dictionary<string, object> { ["event"] = "failed", ["code"] = code, ["message"] = message, ["retry"] = retry });

        /// <summary>The app's side of it, which starts this one.</summary>
        public HostService Service() => new HostService { Start = Begin, Data = "/Users/ana/Library/Application Support/ImagineVR/service", Keys = Keys };
        public IKeyStore Keys = new NoKeychain();

        IServiceProcess Begin(string hello)
        {
            var run = new Run(hello);
            Runs.Add(run);
            lock (Status)
            {
                Status["instance"] = Instance(run);
                Builds("none", "not_ready", "no_key", "There is no key for the AI provider.");       // no service has the key of the one before it
            }
            if (Listens) run.Said = Listening(run);
            Begun?.Invoke(run);
            return run;
        }

        /// <summary>Frames until it is so, for ten seconds at most.</summary>
        public static IEnumerator Until(Func<bool> so, string what)
        {
            var watch = Stopwatch.StartNew();
            while (!so())
            {
                Assert.Less(watch.Elapsed.TotalSeconds, 10.0, what);
                yield return null;
            }
        }

        public void Dispose() { Http.Dispose(); }
    }
}
