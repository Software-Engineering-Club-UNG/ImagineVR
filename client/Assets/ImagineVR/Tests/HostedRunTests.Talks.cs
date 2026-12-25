using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The characters of the Mac's world and whoever wears the headset, from what they say to the answer, with the real service between them. Whoever writes the answers
    /// is this test: the service is told of no other address (openrouter-api/tests/desktop_stand_in.py), and hears the same words in every recording.
    /// </summary>
    public sealed partial class HostedRunTests
    {
        const string Always = "put a red ball in front of me";      // what the stand-in for speech hears

        FakeServer _provider;
        HostedPlay _play;
        Rig _rig;
        Keyboard _keys;
        InputSettings.EditorInputBehaviorInPlayMode _focus;
        InputSettings.BackgroundBehavior _behind;

        [TearDown]
        public void NobodyWearsIt()
        {
            if (_play != null) UnityEngine.Object.DestroyImmediate(_play.gameObject);
            if (_rig != null) UnityEngine.Object.DestroyImmediate(_rig.gameObject);
            if (_keys != null)
            {
                InputSystem.RemoveDevice(_keys);
                (InputSystem.settings.editorInputBehaviorInPlayMode, InputSystem.settings.backgroundBehavior) = (_focus, _behind);
            }
            _provider?.Dispose();
            (_play, _rig, _keys, _provider) = (null, null, null, null);
        }

        /// <summary>A program for the app to start: this repository's service, for which that address is everybody outside.</summary>
        static string Scripted(string folder, string provider, string spoken, bool voiceSample)
        {
            string service = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "openrouter-api")), program = Path.Combine(folder, "scripted.sh");
            Directory.CreateDirectory(folder);
            string settings = MiniJson.Serialize(new Dictionary<string, object> { ["provider"] = provider, ["key"] = "scripted", ["speech_data"] = Path.Combine(folder, "service"), ["spoken"] = spoken, ["voice_sample"] = voiceSample });
            File.WriteAllText(program, "#!/bin/bash\ncd '" + service + "' || exit 1\nPATH=\"$PATH:/opt/homebrew/bin:/usr/local/bin:$HOME/.local/bin\"\n" +
                "exec uv run --no-project --quiet --python 3.13 --with-requirements requirements.txt python tests/desktop_stand_in.py '" + settings.Replace("'", "'\"'\"'") + "'\n");
            using (var may = System.Diagnostics.Process.Start("/bin/chmod", "+x \"" + program + "\"")) may.WaitForExit();
            return program;
        }

        /// <summary>An answer as a provider streams it.</summary>
        static string Writes(params string[] lines)
        {
            var said = new StringBuilder();
            foreach (string line in lines)
                said.Append("data: {\"choices\":[{\"delta\":{\"content\":").Append(MiniJson.Serialize(line.Replace('\'', '"') + "\n")).Append("}}]}\n\n");
            return said + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: {\"choices\":[],\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":20,\"cost\":0.001}}\n\ndata: [DONE]\n\n";
        }

        /// <summary>The app on the Mac and the one in the headset, with all that whoever wears it has before them, and a place of those lines.</summary>
        IEnumerator Meets(bool spare, string[] lines, string spoken = Always, bool voiceSample = false, Func<string, IHostedSaveDisk> saves = null)
        {
            _provider = new FakeServer();
            yield return Begins(small: false, folder => Scripted(folder, _provider.Url, spoken, voiceSample));
            _real = HostWorld.Of(null, _service.Speaks);
            yield return Until(() => _real.Connected && _real.RoomState == "waiting", "the world is not let in");
            (_focus, _behind) = (InputSystem.settings.editorInputBehaviorInPlayMode, InputSystem.settings.backgroundBehavior);
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            _keys = InputSystem.AddDevice<Keyboard>();
            _rig = new GameObject("Rig").AddComponent<Rig>();
            _rig.Build();
            _play = HostedPlay.Of(null, _rig);
            _follower = _play.Follower;
            Opens(_folder, null, spare, _follower, saves?.Invoke(_folder));
            _play.Types = (text, to) => _link.Wish(text, to);
            _play.Speaks = (wav, to) => _link.Wish(wav, to);
            _play.Acts = _link.Act;
            _link.WishChanged += _play.Hears;
            yield return Asks("/control/pairing/open", "{}");
            string code = _said.Text("code");
            _link.Choose(_mac);
            yield return Until(LinkState.WantsCode);
            _link.Type(code);
            yield return Until(LinkState.Lobby);
            _link.Enter();
            yield return Until(LinkState.Playing);
            Assert.AreEqual(spare ? CarrierKind.Spare : CarrierKind.WebSocket, _link.Carrier.By);
            int line = 0;
            foreach (string each in lines)
            {
                yield return Until(() => _real.Authority.Stands, "the ground is not made");
                Assert.IsTrue(Statement.TryParse(each.Replace('\'', '"'), out Statement s), each);
                _real.Authority.Play(s, OwnWorld.Wish, ++line);
            }
            yield return Same("when it is built");
        }

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator WhoeverTheyLookAtHearsThemAndAnswersInBothWorldsAndElseItIsBuilt([Values(false, true)] bool spare)
        {
            yield return Meets(spare, new[] { "{'op':'sky','preset':'morning','t':0.1}", "{'op':'terrain','type':'flat','material':'grass','t':0.1}",
                "{'op':'spawn','id':'ann','asset':'knight','name':'Ann','persona':'She keeps the mill.','behavior':'still','at':[0,0,3]}" });
            var toAnn = new List<string>();
            var toBuild = new List<string>();
            _provider.Auto = request =>
            {
                if (request.Path != "/chat/completions") { request.Answer(404, "{}"); return; }
                bool hers = request.Body.Contains("THEY SAY TO YOU");
                lock (toAnn) (hers ? toAnn : toBuild).Add(request.Body);
                request.Answer(200, hers ? Writes("{'op':'speak','id':'ann','text':'Straight on, past the mill.'}")
                    : Writes("{'op':'spawn','id':'pine','asset':'pine_tree','at':[-2,0,-5]}", "{'op':'say','text':'There is your tree.'}"));
            };
            var heard = new Dictionary<string, List<string>> { ["mac"] = new List<string>(), ["headset"] = new List<string>() };
            _real.World.Play.Spoke += (id, text, voice) => heard["mac"].Add(id + ": " + text);
            _follower.World.Play.Spoke += (id, text, voice) => heard["headset"].Add(id + ": " + text);
            var ended = new List<WishNotice>();
            _link.WishChanged += notice => { if (notice.State is "done" or "stopped" or "failed") ended.Add(notice); };
            IEnumerator Ends(int many)
            {
                yield return Until(() => ended.Count >= many, "it never ends", 40.0);
                Assert.AreEqual(("done", (string)null), (ended.Last().State, ended.Last().Code), ended.Last().Message);
            }

            Assert.AreEqual("ann", Creature.Addressed(_follower.World, _rig.Head), "the character must be in view in the headset");
            Assert.IsTrue(_play.Type("which way to the sea"));
            yield return Ends(1);
            Assert.AreEqual((1, 0), (toAnn.Count, toBuild.Count));
            StringAssert.Contains("which way to the sea", toAnn[0]);
            StringAssert.Contains("She keeps the mill.", toAnn[0]);
            yield return Until(() => heard.Values.All(each => each.Count == 1), "her answer is not in both worlds");
            CollectionAssert.AreEqual(new[] { "ann: Straight on, past the mill." }, heard["headset"]);

            _play.Say(Voice.EncodeWav(new float[16000], 1, 16000));
            yield return Ends(2);
            Assert.AreEqual((2, 0), (toAnn.Count, toBuild.Count), "what is said goes to her as what is typed does");
            StringAssert.Contains(Always, toAnn[1]);
            yield return Until(() => heard.Values.All(each => each.Count == 2), "her answer is not in both worlds");
            Assert.IsNull(_real.World.Objects.Get("pine"));

            // she is behind them now
            _rig.DesktopLookAt(180f, 0f);
            yield return Until(() => Mathf.Abs(Mathf.DeltaAngle(_real.Authority.Wearer.Head.eulerAngles.y, 180f)) < 1f, "the Mac doesn't see them turn");
            Assert.IsTrue(_play.Type("a pine over there"));
            yield return Ends(3);
            Assert.AreEqual(2, toAnn.Count, "she hears what is said behind her");
            Assert.GreaterOrEqual(toBuild.Count, 1);
            yield return Until(() => _follower.World.Objects.Get("pine") != null, "it is not built");
            Assert.IsTrue(heard.Values.All(each => each.Count == 2));
            yield return Same("after it");
            Note("two answers of a character and a tree, on " + _link.Carrier.By);

            // A confirmed draft stays addressed to the same person, even if that person has gone.
            _link.ChecksWords = true;
            _rig.DesktopLookAt(0f, 0f);
            _play.Say(Voice.EncodeWav(new float[16000], 1, 16000));
            yield return Until(() => _link.Draft != null, "the recording was not shown for confirmation");
            HostedDraft draft = _link.Draft;
            Assert.AreEqual("ann", draft.To);
            Assert.IsTrue(Statement.TryParse("{\"op\":\"remove\",\"id\":\"ann\"}", out Statement gone));
            _real.Authority.Play(gone, OwnWorld.Wish, 1);
            yield return Until(() => !Creature.Listens(_follower.World, "ann"), "Ann is still visible in the headset");
            int asked = toAnn.Count + toBuild.Count;
            string finished = _link.Build(draft);
            Assert.IsNotNull(finished, "approval was not sent");
            yield return Until(() => ended.Any(one => one.Request == finished), "the approval never ended");
            WishNotice unheard = ended.Single(one => one.Request == finished);
            Assert.AreEqual(("failed", "nobody_there"), (unheard.State, unheard.Code));
            Assert.AreEqual(asked, toAnn.Count + toBuild.Count, "the missing recipient does not send the words to a builder");

            // and what they ride there has guns
            int felt = 0;
            _follower.Happened += once => { if (once.Text("act") == "haptic" && once.Text("hand") == "r") felt++; };
            foreach (string each in new[] { HostedPlayTests.Armour, "{'op':'ride','asset':'test_tank'}" })
            {
                Assert.IsTrue(Statement.TryParse(each.Replace('\'', '"'), out Statement s), each);
                _real.Authority.Play(s, OwnWorld.Wish, 1);
            }
            yield return Until(() => _follower.Riding.HasValue && _real.Authority.Wearer.Is.In == _follower.Riding.Value.I, "they are not in it");
            felt = 0;
            int Shots(ImagineVR.World world) => world.Props.All.Count(p => p != null && p.GroupId == "shot");
            InputSystem.QueueStateEvent(_keys, new KeyboardState(Key.B));
            yield return Until(() => Shots(_real.World) > 0 && Shots(_follower.World) > 0 && felt > 0, "no shot is seen and felt");
            InputSystem.QueueStateEvent(_keys, new KeyboardState());
            double still = Time.realtimeSinceStartupAsDouble + 0.7;
            yield return Until(() => Time.realtimeSinceStartupAsDouble > still, "", 2.0);
            Assert.AreEqual((1, 1, 1), (Shots(_real.World), Shots(_follower.World), felt), "one press is one shot");
            Note("one press of B in a tank, one shot in both, on " + _link.Carrier.By);
        }
    }
}
