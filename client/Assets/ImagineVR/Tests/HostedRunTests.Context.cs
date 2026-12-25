using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    public sealed partial class HostedRunTests
    {
        bool _hasContextLog;

        [TearDown]
        public void CloseContextLog()
        {
            if (_hasContextLog) SessionLog.Close();
            _hasContextLog = false;
        }

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator ARelativeBuildUsesThePlaceWhereTheWearerAsked([Values(false, true)] bool spare, [Values(false, true)] bool check)
        {
            Dictionary<string, object> fixture = Hosted.Shared("hosted-context");
            Statement scene = Statement.Wrap(fixture);
            yield return Meets(spare, fixture.Each("world").Select(each => MiniJson.Serialize(each)).ToArray(), fixture.Text("says"));
            _provider.Auto = request =>
            {
                if (request.Path == "/chat/completions") request.Answer(200, Writes(MiniJson.Serialize(fixture.Under("answer"))));
                else request.Answer(404, "{}");
            };

            SessionLog.Open();
            _hasContextLog = true;
            Assert.IsNotNull(SessionLog.Path);
            Vector3 spoken = scene.Vec("speaking", Vector3.zero);
            float yaw = scene.Num("yaw");
            Vector2 Map(Vector3 at) => new Vector2(at.x, at.z);
            IEnumerator Here(Vector3 at) => Until(() => Vector2.Distance(Map(_real.Authority.Wearer.Head.position), Map(at)) < 0.1f &&
                Mathf.Abs(Mathf.DeltaAngle(_real.Authority.Wearer.Head.eulerAngles.y, yaw)) < 1f, "the Mac did not see the wearer arrive and turn");
            _rig.transform.position = spoken;
            _rig.DesktopLookAt(yaw, 0f);
            yield return Here(spoken);

            if (check)
            {
                _link.ChecksWords = true;
                _play.Say(Voice.EncodeWav(new float[16000], 1, 16000));
                yield return Until(() => _link.Draft != null, "the recording was not shown");
                Vector3 approval = scene.Vec("approval", Vector3.zero);
                yield return Until(() =>
                {
                    _rig.transform.position = Vector3.MoveTowards(_rig.transform.position, approval, Mathf.Min(Time.unscaledDeltaTime * 3f, 0.08f));
                    return _rig.transform.position == approval;
                }, "the wearer did not walk");
                float snap = scene.Num("approval_turn");
                _rig.transform.Rotate(Vector3.up, snap, Space.World);
                yaw += snap;
                yield return Here(approval);
                Assert.IsNotNull(_link.Build(_link.Draft), "the draft could not be approved");
            }
            else Assert.IsTrue(_play.Type(fixture.Text("says")));

            string id = fixture.Under("answer").Text("id");
            yield return Until(() => _real.World.Objects.Get(id)?.Items.Count == 1 && _follower.World.Objects.Get(id)?.Items.Count == 1,
                "the tree did not reach both worlds", 40.0);
            var logged = File.ReadLines(SessionLog.Path).Select(line => MiniJson.ParseObject(line)).Where(line => line?.Text("kind") == "play" && line.Text("op") == "spawn")
                .Select(line => MiniJson.ParseObject(line.Text("statement"))).Last(fields => fields?.Text("id") == id);
            Assert.IsFalse(logged.ContainsKey("frame"), "the wearer’s position stays out of ordinary logs");

            // Let the scene's initial fade and the tree's appearance finish before taking evidence.
            double shownAt = Time.realtimeSinceStartupAsDouble + 1.0;
            yield return Until(() => Time.realtimeSinceStartupAsDouble >= shownAt, "the scene did not finish drawing");
            _play.Terminal.SetCollapsed(true);
            double foldedAt = Time.realtimeSinceStartupAsDouble + 0.4;
            yield return Until(() => Time.realtimeSinceStartupAsDouble >= foldedAt, "the terminal did not tuck away");
            HostedPlayTests.Photo(_rig, (spare ? "spare" : "websocket") + (check ? "-checked" : "-typed"), "builder-context");
            Vector2 expected = Map(scene.Vec("lands", Vector3.zero));
            foreach (ImagineVR.World world in new[] { _real.World, _follower.World })
            {
                Vector2 placed = Map(world.Objects.Get(id).Items.Single().Position);
                Assert.Less(Vector2.Distance(placed, expected), 0.25f, $"tree at {placed}, expected {expected} from {fixture.Text("pose")}");
            }
        }

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator TheWearerCanAskToUndoAndRedoWithoutABuilder([Values(false, true)] bool spare)
        {
            Dictionary<string, object> fixture = Hosted.Shared("hosted-context");
            yield return Meets(spare, fixture.Each("world").Select(each => MiniJson.Serialize(each)).ToArray());
            Dictionary<string, object> answer = fixture.Under("answer");
            string id = answer.Text("id");
            int asked = 0;
            _provider.Auto = request =>
            {
                if (request.Path != "/chat/completions") { request.Answer(404, "{}"); return; }
                int call = Interlocked.Increment(ref asked);
                request.Answer(200, call == 1 ? Writes(MiniJson.Serialize(answer)) : Writes("{'op':'say','text':'The builder heard it.'}"));
            };
            var ended = new List<WishNotice>();
            _link.WishChanged += notice => { if (notice.State is "done" or "stopped" or "failed") ended.Add(notice); };
            IEnumerator Says(string words, int many)
            {
                Assert.IsTrue(_play.Type(words));
                yield return Until(() => ended.Count >= many, "the wish did not end", 40.0);
                Assert.AreEqual("done", ended.Last().State, ended.Last().Message);
            }
            bool BothHave(bool should) => (_real.World.Objects.Get(id) != null) == should && (_follower.World.Objects.Get(id) != null) == should;
            yield return Says(fixture.Text("says"), 1);
            yield return Until(() => BothHave(true), "the first build is missing");
            Assert.AreEqual(1, Volatile.Read(ref asked));

            long g = _real.Authority.Generation;
            yield return Says("undo that", 2);
            Assert.AreEqual(1, Volatile.Read(ref asked), "undo asked a builder");
            yield return Until(() => _real.Authority.Generation == g + 1 && _link.State == LinkState.Playing && BothHave(false), "undo did not reach both worlds");
            yield return Says("redo that", 3);
            Assert.AreEqual(1, Volatile.Read(ref asked), "redo asked a builder");
            yield return Until(() => _real.Authority.Generation == g + 2 && _link.State == LinkState.Playing && BothHave(true), "redo did not reach both worlds");
            yield return Same("after redo");
        }

        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator ThisRoomMeansTheRoomWhereTheWordsWereSpoken([Values(false, true)] bool spare)
        {
            const string words = "add a table only in this room";
            string scene = Path.Combine(Application.dataPath, "..", "..", "shared", "interior-examples", "house.ndjson");
            yield return Meets(spare, File.ReadLines(scene).Take(2).Concat(new[] { "{'op':'door','id':'house_door_1_hall','state':'open'}" }).ToArray(), words);
            _provider.Auto = request =>
            {
                if (request.Path != "/chat/completions") { request.Answer(404, "{}"); return; }
                string room = request.Body.Contains("; room entry;") ? "entry" : "hall";
                request.Answer(200, Writes("{'op':'spawn','id':'room_table','asset':'table','room':'" + room + "','at':[1,0,1]}"));
            };
            bool In(string room) => _real.World.Structures.CurrentRoom(_real.Authority.Wearer.Head.position) == room;
            yield return Until(() => In("entry"), "there is nobody in the first room");
            Vector3 entry = _rig.transform.position;
            _link.ChecksWords = true;
            _play.Say(Voice.EncodeWav(new float[16000], 1, 16000));
            yield return Until(() => _link.Draft != null, "the recording was not shown");
            Vector3 hall = _rig.transform.position + Vector3.forward * 12f;
            yield return Until(() =>
            {
                _rig.transform.position = Vector3.MoveTowards(_rig.transform.position, hall, Mathf.Min(Time.unscaledDeltaTime * 6f, 0.10f));
                return _rig.transform.position == hall;
            }, "the wearer did not walk into the hall");
            yield return Until(() => In("hall"), "the Mac did not see them reach the hall");
            Assert.IsNotNull(_link.Build(_link.Draft));
            yield return Until(() => _real.World.Objects.Get("room_table") != null && _follower.World.Objects.Get("room_table") != null,
                "the table did not reach the two worlds", 40.0);
            foreach (ImagineVR.World world in new[] { _real.World, _follower.World })
                Assert.AreEqual("entry", world.Structures.CurrentRoom(world.Objects.Get("room_table").Items.Single().Position));

            // Step back in for the picture, once the placed table has faded in.
            _rig.transform.position = entry + new Vector3(-1.5f, 0f, -1.5f);
            Vector3 table = _follower.World.Objects.Get("room_table").Items.Single().Position;
            Vector3 to = table - _rig.Head.position;
            _rig.DesktopLookAt(Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg, 8f);
            _play.Terminal.SetCollapsed(true);
            double at = Time.realtimeSinceStartupAsDouble + 1.8;
            yield return Until(() => Time.realtimeSinceStartupAsDouble >= at, "the table was not drawn");
            HostedPlayTests.Photo(_rig, (spare ? "spare" : "websocket") + "-room", "builder-context");
        }
    }
}
