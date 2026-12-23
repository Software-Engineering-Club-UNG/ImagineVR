using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Every worked example as someone in a headset has it: asked for, streamed, built at its own pace by the whole
    /// app, played to what it is for, and then spoken about again ("make it bigger", "again").
    ///
    /// The examples are whatever is in shared/playbook, so a new one is played as soon as it is there, and fails until
    /// it has a case (shared/playbook-cases.json: what it must come to) and somebody to play it (PlaybookTests.Plays.cs).
    /// The server's part is in PlaybooksSent.txt, which test_playbooks.py holds to what it sends today.
    ///
    /// A failure starts with where it lies: AUTHORED LINE, STREAMED OPERATION, RUNTIME OUTCOME or NEXT-TURN CONTEXT.
    /// What was sent and said, and that failure, are left in $CHECK_OUT/playbooks, with a line for each in report.txt.
    /// </summary>
    public sealed partial class PlaybookTests : PlayedWorld
    {
        const string Authored = "AUTHORED LINE", Streamed = "STREAMED OPERATION", Outcome = "RUNTIME OUTCOME", Context = "NEXT-TURN CONTEXT";

        static string Shared(string name) => Path.Combine(Application.dataPath, "..", "..", "shared", name);
        static string Left => Path.Combine(Environment.GetEnvironmentVariable("CHECK_OUT") ?? Path.Combine(Path.GetTempPath(), "imaginevr-check"), "playbooks");

        static List<string> Examples()
        {
            var names = new List<string>();
            foreach (string file in Directory.GetFiles(Shared("playbook"), "*.ndjson")) names.Add(Path.GetFileNameWithoutExtension(file));
            names.Sort(StringComparer.Ordinal);
            return names;
        }

        /// <summary>What each came to in this run.</summary>
        static readonly Dictionary<string, string> Report = new Dictionary<string, string>();

        ImagineApp _app;
        GameObject _holder;
        FakeServer _server;
        string _data, _dataBefore;
        float _fixedBefore;
        int _rateBefore;

        // the turns this run has answered, and with what
        string _asked;
        Sent.Answer _sent;
        readonly List<string> _told = new List<string>();
        volatile string _unknown;

        [SetUp]
        public void SetUp()
        {
            _fixedBefore = Time.fixedDeltaTime;
            _rateBefore = Application.targetFrameRate;
            _asked = _unknown = null;
            Random.InitState(92);       // the dice of the rules fall the same way each time
            _sent = null;
            _told.Clear();
            _instead.Clear();
            Sfx.Init(null);      // kept outside the app, which is destroyed after each test
            _server = new FakeServer { Auto = Reply };
            ImagineApp.Quiet = true;
            _dataBefore = ImagineApp.DataFolder;
            _data = Path.Combine(Path.GetTempPath(), "imaginevr-playbooks-" + Guid.NewGuid().ToString("N"));
            ImagineApp.DataFolder = _data;      // never the player's own saves
            _holder = new GameObject("App");
            _app = _holder.AddComponent<ImagineApp>();
            StringAssert.StartsWith(_data, SessionLog.Path);
            _app.Client.Settings.ServerUrl = _server.Url;
            _app.Client.Settings.AppToken = "t";
            _world = _app.World;
            _rig = _app.Rig;
            _rigObject = _rig.gameObject;
            _vehicle = _world.Vehicle;
            _pointer = new GameObject("Pointer");
            Controllers();
            Application.targetFrameRate = -1;       // each frame is a full one to the game, however fast they go by
            Time.captureDeltaTime = Frame;
        }

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = 1f;
            Sweep();
            Object.DestroyImmediate(_holder);
            ImagineApp.DataFolder = _dataBefore;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
            ImagineApp.Quiet = false;
            _server.Dispose();
            Time.fixedDeltaTime = _fixedBefore;
            Application.targetFrameRate = _rateBefore;
        }

        /// <summary>The server's side, on its own threads: the kept answers, to exactly what they are kept for.</summary>
        void Reply(FakeServer.Request request)
        {
            if (request.Path != "/v1/turn") { request.Answer(204); return; }
            Dictionary<string, object> said = MiniJson.ParseObject(request.Body);
            if (said != null && said.TryGetValue("event", out object note))
            {
                lock (_told) _told.Add((string)note);
                request.Answer(200, "{\"op\":\"done\",\"outcome\":\"answered\"}\n");
                return;
            }
            string text = said != null && said.TryGetValue("text", out object t) ? t as string : null;
            List<string> lines = text == null ? null : text == _asked ? _sent.First : text == _sent.Asks ? _sent.Next : null;
            if (lines == null) _unknown = request.Body;
            request.Answer(lines != null ? 200 : 400, lines != null ? string.Join("\n", lines) + "\n" : "");
        }

        // ------------------------------------------------------------------ one example, from its lines to the next turn

        /// <summary>What an example must come to: a row of shared/playbook-cases.json.</summary>
        sealed class Case
        {
            public readonly List<string> Then, User;
            public readonly string Told, Main;

            Case(Statement s)
            {
                Then = s.StrList("then") ?? new List<string>();
                User = s.StrList("user") ?? new List<string>();
                Told = s.Str("told");
                Main = s.Str("main");
            }

            public static Case Of(string name)
            {
                Dictionary<string, object> table = MiniJson.ParseObject(File.ReadAllText(Shared("playbook-cases.json")));
                Dictionary<string, object> row = Statement.Wrap(Statement.Wrap(table).Obj("cases")).Obj(name);
                return row == null ? null : new Case(Statement.Wrap(row));
            }
        }

        string _where, _failed;

        /// <summary>
        /// Goes through all of it, and stops at the first thing wrong, which is then in `_failed` with the step it lies in.
        /// (It walks the steps itself: thrown inside a coroutine of the test's, nobody could say how far it had got.)
        /// </summary>
        IEnumerator Through(string title, Sent.Answer sent)
        {
            _failed = _otherwise = null;
            _where = Authored;
            var steps = new Stack<IEnumerator>();
            steps.Push(Whole(title, sent));
            while (steps.Count > 0)
            {
                bool more;
                try { more = steps.Peek().MoveNext(); }
                catch (Exception e)
                {
                    // the line of the play it was found on, and not the assertion's own
                    Match line = Regex.Match(e.StackTrace ?? "", @"(PlaybookTests[.\w]*|PlayedWorld)\.cs:\d+");
                    _failed = _where + ": " + (e is AssertionException ? e.Message.Trim() : e.GetType().Name + ": " + e.Message) + "\n(" + (line.Success ? line.Value : e.StackTrace) + ")";
                    break;
                }
                if (!more) steps.Pop();
                else if (steps.Peek().Current is IEnumerator inner) steps.Push(inner);
                else yield return steps.Peek().Current;
            }
            Keep(title, sent);
        }

        void Keep(string title, Sent.Answer sent)
        {
            if (sent != null) title = sent.Title;       // which is another when it was changed on purpose
            Report[title] = _failed != null ? "FAILED " + _failed : string.IsNullOrEmpty(_otherwise) ? "ok" : "ok, with " + _otherwise;
            Directory.CreateDirectory(Left);
            var text = new System.Text.StringBuilder(Report[title]).Append('\n');
            foreach (FakeServer.Request turn in _server.To("/v1/turn"))
                text.Append("\n> ").Append(turn.Body).Append("\nX-Play-State: ").Append(turn.Header("X-Play-State")).Append("\nX-User-State: ").Append(turn.Header("X-User-State")).Append('\n');
            text.Append("\nnow: ").Append(_world.Play.Header()).Append("\nthe user is at ").Append(_rig.Head.position.ToString("F2")).Append('\n');
            if (sent != null) text.Append('\n').Append(string.Join("\n", sent.First)).Append("\n> ").Append(sent.Asks).Append('\n').Append(string.Join("\n", sent.Next)).Append('\n');
            string file = Path.Combine(Left, title.Replace(':', ',').Replace(' ', '_'));
            File.WriteAllText(file + ".txt", text.ToString());
            File.Copy(SessionLog.Path, file + ".log", true);        // which rules fired, what was pressed and thrown
        }

        IEnumerator Whole(string title, Sent.Answer sent)
        {
            string name = title.Split(':')[0];
            Statement.TryParse(File.ReadAllLines(Shared("playbook/" + name + ".ndjson"))[0].Replace("{\"playbook\"", "{\"op\":\"playbook\",\"playbook\""), out Statement head);
            Assert.IsNotNull(head, "line 1 is not a header, so the server skips this example");
            Case it = Case.Of(title) ?? Case.Of(name);
            Assert.IsNotNull(it, "nothing says what this example must come to: it needs a case in shared/playbook-cases.json");
            Assert.IsNotNull(sent, "what the server sends for it is not kept: python tests/test_playbooks.py writes PlaybooksSent.txt");
            IEnumerator play = Play(name);
            Assert.IsNotNull(play, "nobody plays this example: it needs a play in PlaybookTests.Plays.cs");
            _asked = head.Str("ask");
            _sent = sent;

            _where = Streamed;
            yield return Turn(_asked, sent.First);
            foreach (string line in sent.First)
            {
                Assert.IsTrue(Statement.TryParse(line, out Statement s), "the headset cannot read " + line);
                string wrong = NotThere(s);
                Assert.IsNull(wrong, wrong + ", after " + line);
            }

            _where = Outcome;
            yield return play;
            Pull(0f);
            Push(Vector2.zero, Vector2.zero);
            // what is won stays won, and is not won again by standing there
            yield return Seconds(8f);
            yield return Until(() => !_app.Conductor.Busy, 5f);
            List<string> then = it.Then.ConvertAll(item => _instead.TryGetValue(item, out string came) ? came : item);
            Holds(then, _world.Play.Header(), "the game");
            if (it.Told != null)
            {
                int told;
                lock (_told) told = _told.FindAll(n => n.StartsWith(it.Told, StringComparison.Ordinal)).Count;
                Assert.AreEqual(1, told, "the story tells the director once that " + it.Told + "; it said: " + string.Join(" | ", _told));
            }

            _where = Context;
            LookPast(it.Main);
            var sizes = Sizes();
            float top = Top;
            int before = _server.To("/v1/turn").Count;
            yield return Turn(sent.Asks, sent.Next);
            FakeServer.Request next = _server.To("/v1/turn")[before];
            Holds(then, next.Header("X-Play-State"), "X-Play-State");
            Holds(it.User, next.Header("X-User-State"), "X-User-State");
            Assert.IsNull(next.Header("X-Talk-To"), "it was said to the builder");
            _otherwise = Otherwise(next.Header("X-Outcomes"), out bool missing);
            Assert.IsFalse(missing && !title.Contains(":"), "not all of it is there as it was written: " + _otherwise);
            yield return Seconds(1f);       // a door takes a moment to swing
            var meant = new List<string>();
            foreach (string line in sent.Next)
            {
                Statement.TryParse(line, out Statement s);
                string wrong = NotThere(s) ?? NotDone(s, sizes, top);
                Assert.IsNull(wrong, "\"" + sent.Asks + "\": " + wrong + ", after " + line);
                meant.AddRange(Meant(s.Str("id")));
            }
            foreach (KeyValuePair<string, Vector3> now in Sizes())
                if (!meant.Contains(now.Key) && sizes.TryGetValue(now.Key, out Vector3 was))
                    Assert.Less((now.Value - was).magnitude, 0.01f * was.magnitude + 0.001f, "\"" + sent.Asks + "\" also changed " + now.Key);
        }

        string _otherwise;
        /// <summary>What a play came to that is as good as what its case says: a goal more than were asked for.</summary>
        readonly Dictionary<string, string> _instead = new Dictionary<string, string>();

        /// <summary>What does not stand as it was written, by the headset's own account (Outcomes). `missing`: some of it not at all, or as something else.</summary>
        static string Otherwise(string header, out bool missing)
        {
            var all = new List<string>();
            missing = false;
            if (!string.IsNullOrEmpty(header))
                foreach (Dictionary<string, object> one in Statement.Wrap(MiniJson.ParseObject(header)).ObjList("of"))
                {
                    missing |= (string)one["did"] != "placed";
                    one.Remove("by");
                    all.Add(MiniJson.Serialize(one));
                }
            return string.Join(" ", all);
        }

        static void Holds(List<string> items, string header, string what)
        {
            var parts = new List<string>((header ?? "").Split(new[] { "; ", "," }, StringSplitOptions.None));
            foreach (string item in items) Assert.IsTrue(parts.Exists(p => p.Trim() == item || p.Trim() == "doors " + item), what + " does not say \"" + item + "\" but: " + header);
        }

        /// <summary>Said as the user says it, and watched until it has all been built.</summary>
        IEnumerator Turn(string text, List<string> lines)
        {
            bool changed = false, ended = false;
            void Ended(bool c) { changed = c; ended = true; }
            _app.Conductor.TurnEnded += Ended;
            int statements = lines.FindAll(l => Statement.TryParse(l, out Statement s) && s.IsWorld && s.Op != "say").Count;
            float began = Time.time, real = Time.realtimeSinceStartup;
            _app.Conductor.SubmitText(text);
            // the ground and the reply come in real time: see Ground
            while (!ended && Time.realtimeSinceStartup - real < 30f && Time.time - began < 120f)
            {
                if (Unsettled) System.Threading.Thread.Sleep((int)(Frame * 1000f) + 1);
                yield return null;
            }
            _app.Conductor.TurnEnded -= Ended;
            Assert.IsNull(_unknown, "asked for something else than was said");
            Assert.IsTrue(ended, "the turn was never finished");
            Assert.IsTrue(changed, "the turn changed nothing, or ended in an error");
            Assert.GreaterOrEqual(Time.time - began, (statements - 1) * _app.Conductor.Pace, "built all at once and not a thing at a time");
            yield return Ground();
        }

        // ------------------------------------------------------------------ what a statement leaves behind

        T Kept<T>(object of, string field) => (T)of.GetType().GetField(field, Hidden).GetValue(of);

        bool Things(string id)
        {
            if (_world.Objects.Get(id) != null) return true;
            return Find(p => p.GroupId == id) != null || Who(id) != null;
        }

        /// <summary>What is not as a statement just played says it is, or null. A kind that is not here has to be added: none is passed over.</summary>
        string NotThere(Statement s)
        {
            string id = s.Str("id"), name = s.Str("name");
            string Unless(bool there, string what) => there ? null : what;
            switch (s.Op)
            {
                case "status": case "done": case "think": case "note": case "say": case "clear": case "story": return null;   // only said
                case "sky": return Unless(!_world.IsDark, "it is still dark");
                case "terrain": return Unless(_world.Terrain.HasGround == (s.Str("type") != "none"), "the ground is not there");
                case "sculpt": return Unless(_world.Terrain.Sculpted, "the ground is as it was");
                case "road": return Unless(Kept<IDictionary>(_world.Roads, "_roads").Contains(id), "there is no road " + id);
                case "structure": return Unless(_world.Structures.Id == id && _world.Structures.ZoneCount == s.ObjList("zones").Count, "the building is not there, or not all of it");
                case "door":
                {
                    foreach (StructureDoor door in _world.Structures.Doors) if (door.Id == id) return Unless(door.Open == (s.Str("state") == "open"), "the door " + id + " is " + (door.Open ? "open" : "closed"));
                    return "there is no door " + id;
                }
                case "make": { AssetDef made = Library.FindAsset(name); return Unless(made != null && made.Made, name + " was not made"); }
                case "spawn": case "scatter": return Unless(Things(id), "nothing called " + id + " stands there");
                case "modify": return Unless(id == "ride" ? _vehicle.Riding : Meant(id).Count > 0, "there is no " + id + " to change, but " + string.Join(", ", Sizes().Keys));
                case "give": return Unless(Given(s.Str("asset")) != null, "nobody was given a " + s.Str("asset"));
                case "ride": return Unless(_vehicle.Asset == s.Str("asset"), "they ride " + (_vehicle.Asset ?? "nothing"));
                case "player": return Unless(!s.Has("health") || _world.Play.PlayerMax == s.Num("health"), "the user's health is not kept");
                case "physics": return Unless(Mathf.Abs(_world.Props.Gravity - s.Num("gravity")) < 0.01f, "gravity is " + _world.Props.Gravity);
                case "weather": return Unless(_world.Weather.IsActive == (s.Str("type") != "none"), "the weather is not so");
                case "ambience": return Unless(_world.Ambience.Current == s.Str("loop"), "what is heard is " + _world.Ambience.Current);
                case "music": return Unless(_world.Music != null, "there is no music");
                case "fx": return Unless(GameObject.Find("Fx_" + id) != null, "nothing comes off " + id);
                case "var": return Unless(Kept<IDictionary>(_world.Play, "_vars").Contains(name), "nothing counts " + name);
                case "hud": return Unless(!s.Has("objective") || _world.Play.Objective.Length > 0, "nobody is told what to do");
                case "zone": return Unless(_world.Play.ZoneCentre(id, out _), "there is no zone " + id);
                case "stage": return Unless(s.Has("id") ? Kept<IDictionary>(_world.Play, "_stages").Contains(id) : _world.Play.Stage == s.Str("go"), "the stage is " + _world.Play.Stage);
                case "joint": return Unless(_world.Joints.Holding(id) > 0, "the joint " + id + " holds nothing");
                case "when":
                {
                    foreach (object rule in Kept<IEnumerable>(_world.Rules, "_rules")) if ((string)rule.GetType().GetField("Id").GetValue(rule) == id) return null;
                    return "there is no rule " + id;
                }
            }
            return "nothing here knows how to look for a \"" + s.Op + "\"";
        }

        // ------------------------------------------------------------------ what the next turn changed

        float Top => _vehicle.Model != null ? _vehicle.Model.Top : (float)typeof(Vehicle).GetField("_top", Hidden).GetValue(_vehicle);

        /// <summary>How big everything is, by its id.</summary>
        Dictionary<string, Vector3> Sizes()
        {
            var sizes = new Dictionary<string, Vector3>();
            foreach (Group g in _world.Objects.Groups) if (g.Items.Count > 0 && !g.Id.StartsWith(World.Cover, StringComparison.Ordinal)) sizes[g.Id] = g.Items[0].Scale;
            foreach (Prop p in _world.Props.All) if (p != null && p.GroupId != "shot") sizes[p.GroupId] = p.transform.localScale;
            return sizes;
        }

        List<string> Meant(string id)
        {
            var ids = new List<string>();
            if (string.IsNullOrEmpty(id)) return ids;
            foreach (string known in Sizes().Keys) if (known == id || known.StartsWith(id + "_", StringComparison.Ordinal) || known.StartsWith(id + ".", StringComparison.Ordinal)) ids.Add(known);
            if (ids.Count == 0) { Prop named = Find(p => p.Def.Id == id); if (named != null) ids.Add(named.GroupId); }
            if (ids.Count == 0) foreach (Group g in _world.Objects.Groups) if (g.Asset == id) ids.Add(g.Id);
            return ids;
        }

        /// <summary>What a statement of the answer to the next request has not brought about, or null.</summary>
        string NotDone(Statement s, Dictionary<string, Vector3> before, float top)
        {
            string id = s.Str("id");
            switch (s.Op)
            {
                case "modify" when id == "ride":
                    return Top > top * 1.05f ? null : "the ride goes no faster: " + Top + " after " + top;
                case "modify":
                {
                    Dictionary<string, Vector3> now = Sizes();
                    foreach (string which in Meant(id))
                        if (!before.TryGetValue(which, out Vector3 was) || now[which].magnitude < was.magnitude * 1.05f) return which + " is no bigger";
                    return null;
                }
                case "var":
                {
                    float value = s.Num("value"), is_ = (float)_world.Play.Number(s.Str("name"));
                    return Mathf.Abs(is_ - value) <= (s.Has("rate") ? 12f : 0.01f) ? null : s.Str("name") + " is " + is_;
                }
                case "spawn": case "when": return SamePlace(s);
            }
            return null;
        }

        /// <summary>What is said again was read where the user had walked to, and still means where it was: the frame it comes back with says so.</summary>
        string SamePlace(Statement again)
        {
            Statement first = null;
            foreach (string line in _sent.First)
                if (Statement.TryParse(line, out Statement s) && s.Op == again.Op && s.Str("id") == again.Str("id")) first = s;
            if (first == null || again.Op != "spawn") return null;
            string Off(Vector3 was, Vector3 now) => (was - now).magnitude < 0.1f ? null : again.Str("id") + " was at " + was.ToString("F1") + " and is put at " + now.ToString("F1");
            if (first.TryPath("path", out List<Vector3> path) && again.TryPath("path", out List<Vector3> to)) return Off(path[0], to[0]);
            return Off(Statement.InWorld(first.Frame(), first.Vec("at", Vector3.zero)), Statement.InWorld(again.Frame(), again.Vec("at", Vector3.zero)));
        }

        /// <summary>Looks at what is to be spoken of, or past it where a character stands in the way: said to one, it would be theirs to answer.</summary>
        void LookPast(string main)
        {
            Vector3 at = _world.Rules.Nearest(main, out bool found).Position;
            if (!found) at = _rig.Head.position + _rigObject.transform.forward * 5f;
            Look(new Vector3(at.x, _rig.Head.position.y, at.z));
            for (int i = 0; i < 12 && _app.Client.TalkTo() != null; i++) _rig.Head.Rotate(0f, 30f, 0f, UnityEngine.Space.World);
        }

        // ------------------------------------------------------------------ the tests

        [UnityTest]
        public IEnumerator PlayedFromItsLinesToTheNextTurn([ValueSource(nameof(Examples))] string example)
        {
            yield return Through(example, Sent.Of(example));
            if (_failed != null) Assert.Fail(example + ": " + _failed);
        }

        // broken in a way that nothing written shows: its net is a zone, and stands two metres from the hoop
        const string Beside = "hoops: the net beside the hoop";

        static List<string> Altered()
        {
            var titles = new List<string>();
            foreach (Sent.Answer a in Sent.All) if (a.Title.Contains(":") && a.Title != Beside) titles.Add(a.Title);
            return titles;
        }

        /// <summary>Something in it has to be made first, or is nowhere to be had; or its goal was past what it can count to. It is the same game.</summary>
        [UnityTest]
        public IEnumerator PlayedWithSomethingMissingOrMended([ValueSource(nameof(Altered))] string title)
        {
            yield return Through(title, Sent.Of(title));
            if (_failed != null) Assert.Fail(title + ": " + _failed);
        }

        // what these tests are for is to say so, and where. Each of the headset's three steps, broken on purpose

        [UnityTest]
        public IEnumerator AnInteractionThatDoesNotWorkIsFoundByPlayingIt()
        {
            yield return Through(Beside, Sent.Of(Beside));
            Assert.IsNotNull(_failed, "nobody noticed");
            StringAssert.StartsWith(Outcome + ": ", _failed);
            StringAssert.IsMatch("[1-9] went through the ring", _failed, "or it was only badly thrown");
            string kept = File.ReadAllText(Path.Combine(Left, "hoops,_the_net_beside_the_hoop.txt"));
            StringAssert.StartsWith("FAILED " + Outcome, kept);
            StringAssert.Contains("\"id\":\"net\"", kept, "with the stream it failed on");
        }

        [UnityTest]
        public IEnumerator AStatementThatLeavesNothingBehindIsFound()
        {
            Sent.Answer real = Sent.Of("playground"), garbled = new Sent.Answer { Title = "playground (a line garbled on purpose)", Asks = real.Asks };
            foreach (string line in real.First) garbled.First.Add(line.Contains("\"id\":\"lever\"") && line.Contains("\"spawn\"") ? line.Replace("\"id\":\"lever\"", "\"id\":\"leever\"").Replace("\"spawn\"", "\"spwan\"") : line);
            garbled.Next.AddRange(real.Next);
            yield return Through("playground", garbled);
            Assert.IsNotNull(_failed, "nobody noticed");
            StringAssert.StartsWith(Streamed + ": ", _failed);
            StringAssert.Contains("leever", _failed);
        }

        [UnityTest]
        public IEnumerator AnAnswerAboutSomethingElseIsFound()
        {
            Sent.Answer real = Sent.Of("playground"), wrong = new Sent.Answer { Title = "playground (the wrong thing made bigger on purpose)", Asks = real.Asks };
            wrong.First.AddRange(real.First);
            foreach (string line in real.Next) wrong.Next.Add(line.Replace("\"id\":\"ball\"", "\"id\":\"wrecking_ball\""));
            yield return Through("playground", wrong);
            Assert.IsNotNull(_failed, "nobody noticed");
            StringAssert.StartsWith(Context + ": ", _failed);
            StringAssert.Contains("wrecking_ball", _failed);
        }

        [OneTimeTearDown]
        public void WriteTheReport()
        {
            var text = new System.Text.StringBuilder();
            foreach (string name in Examples()) if (!Report.ContainsKey(name)) Report[name] = "NOT PLAYED";
            var names = new List<string>(Report.Keys);
            names.Sort(StringComparer.Ordinal);
            foreach (string name in names) text.Append(name).Append(": ").Append(Report[name].Split('\n')[0]).Append('\n');
            Directory.CreateDirectory(Left);
            File.WriteAllText(Path.Combine(Left, "report.txt"), text.ToString());
            Debug.Log("the worked examples, played:\n" + text);
        }
    }
}
