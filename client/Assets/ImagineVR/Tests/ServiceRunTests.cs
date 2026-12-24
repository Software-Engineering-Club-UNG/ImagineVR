using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The host's app and the real service of this repository (#275): `scripts/check.sh service`. It is started by hand, as it takes the weights for
    /// speech, which have to be in this user's Hugging Face cache and are only read. There is no key in it, and nothing is asked of any network.
    /// </summary>
    public sealed class ServiceRunTests
    {
        static bool Answers(int port)
        {
            try { using (new TcpClient("127.0.0.1", port)) return true; }
            catch (SocketException) { return false; }
        }

        [UnityTest, Explicit("started by hand: scripts/check.sh service")]
        [Timeout(300000)]
        public IEnumerator TheAppStartsTheRealServiceHearsThatSpeechIsReadyAndLeavesNothingRunning()
        {
            string folderBefore = ImagineApp.DataFolder, folder = Path.Combine(Path.GetTempPath(), "imaginevr service run é " + Guid.NewGuid().ToString("N"));
            string program = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "scripts", "service.sh"));
            Func<HostService> madeBefore = HostApp.Made;
            ImagineApp.DataFolder = folder;
            HostApp host = null;
            HostService service = null;
            try
            {
                HostApp.Made = () =>
                {
                    service = HostService.OfThisMac();
                    service.Start = hello => new ServiceProcess(program, hello);
                    return service;
                };
                for (int run = 0; run < 2; run++)      // the second is closed while speech is still loading
                {
                    var clock = Stopwatch.StartNew();
                    host = new GameObject("Host").AddComponent<HostApp>();
                    while (clock.Elapsed.TotalSeconds < 120.0)
                    {
                        Standing now = host.Readiness.Of(Part.Service), speech = host.Readiness.Of(Part.Speech);
                        Assert.AreNotEqual("failed", now.State, now.Code + ": " + now.Message);
                        Assert.AreNotEqual("missing", speech.State, "the weights are not on this computer");
                        if (run == 0 ? speech.State == "ready" : speech.State == "loading") break;
                        yield return null;
                    }
                    Assert.AreEqual(run == 0 ? "ready" : "loading", host.Readiness.Of(Part.Speech).State);
                    Assert.AreEqual("absent", host.Readiness.Of(Part.Headset).State);
                    Standing building = host.Readiness.Of(Part.Provider);
                    Assert.AreEqual("not_ready|no_key", building.State + "|" + building.Code);
                    double up = clock.Elapsed.TotalSeconds;
                    var told = MiniJson.ParseObject(File.ReadAllText(Path.Combine(folder, "service", "service.json")));
                    int pid = Convert.ToInt32(told["pid"]), port = service.Port;
                    Assert.IsTrue(LiveServer.Running(pid) && Answers(port));
                    Assert.IsTrue(service.World != port && Answers(service.World), "the way in for the world");
                    if (run == 0) yield return Settings(service);

                    clock.Restart();
                    while (!host.MayClose() && clock.Elapsed.TotalSeconds < HostService.Leaving + 2.0) yield return null;
                    double gone = clock.Elapsed.TotalSeconds;
                    Assert.IsTrue(service.Gone);
                    Assert.IsFalse(LiveServer.Running(pid), "the service itself, which uv had started");
                    Assert.IsFalse(Answers(port));
                    Assert.IsFalse(File.Exists(Path.Combine(folder, "service", "service.json")), "it went by itself, and was not ended");
                    Object.DestroyImmediate(host.gameObject);
                    TestContext.WriteLine("run " + run + ": " + up.ToString("0.0") + " s until " + (run == 0 ? "speech was ready" : "speech was loading") + ", gone in " + gone.ToString("0.00") + " s");
                }
                string log = string.Join("\n", Directory.GetFiles(Path.Combine(folder, "service", "logs")).Select(File.ReadAllText));
                StringAssert.Contains("speech: ready", log);
            }
            finally
            {
                if (host != null) Object.DestroyImmediate(host.gameObject);
                HostApp.Made = madeBefore;
                ImagineApp.DataFolder = folderBefore;
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        /// <summary>What the settings go by is as the real one says it. None of this asks anybody but the service.</summary>
        static IEnumerator Settings(HostService service)
        {
            yield return PlayedService.Until(() => service.Choices != null, "what is chosen");
            CollectionAssert.AreEqual(new[] { "fast", "balanced", "quality" }, service.Choices.Each("presets").Select(each => each.Text("id")));
            Assert.IsTrue(service.Choices.Each("presets").All(each => !string.IsNullOrEmpty(each.Text("about"))));
            foreach (var each in ChoicesSheet.Roles) Assert.IsNotEmpty(ChoicesSheet.Name(service.Choices.Under("models").Under(each.Role)), each.Role);
            ServiceAnswer? said = null;
            service.Choose(new Dictionary<string, object> { ["preset"] = "quality", ["ceiling"] = 2.5 }, answer => said = answer);
            yield return PlayedService.Until(() => said != null, "a choice");
            Assert.IsTrue(said.Value.Good, said.Value.Message);
            Assert.AreEqual("quality|2.5", service.Choices.Text("preset") + "|" + service.Choices.Number("ceiling"));
            said = null;
            service.Choose(new Dictionary<string, object> { ["ceiling"] = 20000.0 }, answer => said = answer);
            yield return PlayedService.Until(() => said != null, "a refusal");
            Assert.AreEqual("422|ceiling", said.Value.Status + "|" + said.Value.Said.Each("problems").Single().Text("field"));
            service.ReadModels();
            service.ReadSpending();
            yield return PlayedService.Until(() => service.Models != null && service.Spent != null, "the list and the amounts");
            Assert.AreEqual("none|0", service.Catalogue.Text("state") + "|" + service.Models.Count, "nobody has had it fetched");
            Assert.AreEqual("0|2.5", service.Spent.Under("session").Number("requests") + "|" + service.Spent.Number("left"));
        }
    }
}
