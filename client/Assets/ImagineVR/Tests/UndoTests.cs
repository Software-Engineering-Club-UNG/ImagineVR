using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Taking back the last turn that changed the place (#84): all of it and only it, with everything that
    /// had happened there, without a server, and with the server told before it is asked anything more.
    /// </summary>
    public sealed class UndoTests
    {
        const string Done = "{\"op\":\"done\",\"outcome\":\"world_changed\"}\n";
        const float Frame = 1f / 72f;
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

        GameObject _root, _rigObject, _app;
        World _world;
        Rig _rig;
        Terminal _terminal;
        TurnClient _client;
        Conductor _conductor;
        Saves _saves;
        Halt _halt;
        FakeServer _server;
        string _folder;
        Gamepad _pad;
        InputAction _grip;

        [SetUp]
        public void SetUp()
        {
            Time.captureDeltaTime = Frame;
            _folder = Path.Combine(Application.temporaryCachePath, "undo-test-" + Guid.NewGuid().ToString("N"));
            _server = new FakeServer { Auto = r => { if (r.Path == "/v1/session/reset") r.Answer(204); } };
            _rigObject = new GameObject("Rig");
            _rig = _rigObject.AddComponent<Rig>();
            _rig.Build();
            _root = new GameObject("TestWorld");
            _world = _root.AddComponent<World>();
            _world.Init(_rig.Head, null);
            _terminal = new GameObject("TestTerminal").AddComponent<Terminal>();
            _terminal.transform.SetParent(_rigObject.transform, false);
            _terminal.Build(null, _rig.Head);
            Vehicle vehicle = _rigObject.AddComponent<Vehicle>();
            vehicle.Init(_rig, _world, _terminal);
            _world.Vehicle = vehicle;
            _app = new GameObject("TestApp");
            _client = _app.AddComponent<TurnClient>();
            _client.Settings = ScriptableObject.CreateInstance<ImagineSettings>();
            _client.Settings.ServerUrl = _server.Url;
            _client.RetryFirst = 60f;
            _conductor = _app.AddComponent<Conductor>();
            _conductor.World = _world;
            _conductor.Terminal = _terminal;
            _conductor.Client = _client;
            _conductor.Pace = 0f;
            _saves = _app.AddComponent<Saves>();
            _saves.Init(_world, _client, _folder);
            _conductor.Saves = _saves;
            _client.Outcomes = _world.Outcomes.Header;
            _halt = _app.AddComponent<Halt>();
            _halt.Init(_rig, _terminal, _conductor, _saves);
            _world.Noted += _terminal.Note;     // as the app does
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = 0f;
            _grip?.Dispose();
            _grip = null;
            if (_pad != null) InputSystem.RemoveDevice(_pad);
            _pad = null;
            _world.Props.SetGravity(1f);
            Library.ForgetMade();
            Object.DestroyImmediate(_app);
            Object.DestroyImmediate(_root);
            Object.DestroyImmediate(_rigObject);
            foreach (ParticleSystem particles in Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None)) Object.DestroyImmediate(particles.gameObject);
            _server.Dispose();
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        List<FakeServer.Request> Turns => _server.To("/v1/turn");
        List<FakeServer.Request> Restores => _server.To("/v1/session/restore");

        static IEnumerator Until(Func<bool> met, string what, float most = 10f)
        {
            float end = Time.realtimeSinceStartup + most;
            while (!met())
            {
                Assert.Less(Time.realtimeSinceStartup, end, "waited too long for " + what);
                yield return null;
            }
        }

        static IEnumerator Seconds(float seconds) { for (float t = 0f; t < seconds; t += Frame) yield return null; }
        static IEnumerator Wait(float seconds) { for (float end = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < end;) yield return null; }

        /// <summary>A turn that needs no server, played to its end.</summary>
        IEnumerator Turned(string asked, params string[] lines)
        {
            _conductor.SubmitScript(string.Join("\n", lines), asked);
            yield return Until(() => !_conductor.Busy, "\"" + asked + "\" to be played");
        }

        IEnumerator Ground()
        {
            yield return Turned("a field", "{\"op\":\"sky\",\"preset\":\"clear_noon\",\"t\":0.2}", "{\"op\":\"terrain\",\"type\":\"hills\",\"material\":\"grass\",\"t\":0.2}");
            while (_world.Terrain.Generating) { System.Threading.Thread.Sleep(5); yield return null; }
            yield return Seconds(1f);
        }

        IEnumerator Undone()
        {
            Assert.IsTrue(_halt.Undo(), "there is something to undo");
            yield return Until(() => { if (_world.Terrain.Generating) System.Threading.Thread.Sleep(5); return !_saves.Loading; }, "the place to be back", 30f);
            Assert.IsFalse(_world.Restoring);
        }

        static string Rock(string id, float x = 0f) => "{\"op\":\"spawn\",\"id\":\"" + id + "\",\"asset\":\"rock\",\"at\":[" + x + ",0,8]}";
        bool There(string id) => _world.Objects.Get(id) != null && !_world.Objects.Get(id).Removing;
        List<Prop> Loose(string id) => _world.Props.All.Where(p => p != null && p.GroupId == id).ToList();

        bool Printed(string text)
        {
            var all = new StringBuilder();
            foreach (var row in _terminal.GetComponentsInChildren<TMPro.TextMeshPro>(true)) if (row.name.StartsWith("Row")) all.Insert(0, row.text + " ");
            return Regex.Replace(Regex.Replace(all.ToString(), "<[^>]*>", ""), "\\s+", " ").Contains(text);
        }

        /// <summary>The place in words, as a save has it, without what goes on by itself: the clock.</summary>
        List<string> Written(string name)
        {
            Assert.IsTrue(_saves.Save(name));
            _saves.Flush();
            return File.ReadAllLines(Path.Combine(_folder, "w-" + name + ".ndjson")).Skip(1).Select(line => Regex.Replace(line, "\"(time|elapsed)\":[-0-9.eE]+", "\"$1\":0")).OrderBy(line => line, StringComparer.Ordinal).ToList();
        }

        /// <summary>The same words, and numbers that are the same but for how things settle.</summary>
        static void Same(List<string> before, List<string> after, double by = 0.06)
        {
            const string number = "-?[0-9]+(\\.[0-9]+)?([eE][-+]?[0-9]+)?";
            string All(List<string> lines) => string.Join("\n", lines);
            Assert.AreEqual(before.Count, after.Count, All(before) + "\n\nand\n\n" + All(after));
            for (int i = 0; i < before.Count; i++)
            {
                Assert.AreEqual(Regex.Replace(before[i], number, "#"), Regex.Replace(after[i], number, "#"));
                MatchCollection a = Regex.Matches(before[i], number), b = Regex.Matches(after[i], number);
                for (int k = 0; k < a.Count; k++)
                    Assert.AreEqual(double.Parse(a[k].Value, System.Globalization.CultureInfo.InvariantCulture), double.Parse(b[k].Value, System.Globalization.CultureInfo.InvariantCulture), by, before[i] + "\n" + after[i]);
            }
        }

        /// <summary>The right hand closes on something, as if the grip was squeezed there.</summary>
        IEnumerator Hold(Prop prop)
        {
            _pad = InputSystem.AddDevice<Gamepad>();
            _grip = new InputAction("TestGrip", InputActionType.Value, "<Gamepad>/leftTrigger");
            _grip.Enable();
            typeof(Rig).GetField("_gripR", Hidden).SetValue(_rig, _grip);
            Squeeze(1f);
            prop.Body.position = prop.transform.position = _rig.RightHand.position;
            Physics.SyncTransforms();
            yield return null;
            yield return null;
            Assert.AreSame(prop, _rig.RightGrabber.Held, "precondition");
        }

        void Squeeze(float how) { InputSystem.QueueDeltaStateEvent(_pad.leftTrigger, how); InputSystem.Update(); }

        [UnityTest]
        public IEnumerator AWholeTurnIsTakenBackHoweverFarItGotWithAllThatHadHappenedBefore([Values(false, true)] bool stopped, [Values(false, true)] bool holding)
        {
            yield return Ground();
            yield return Turned("a room, and a game",
                "{\"op\":\"structure\",\"id\":\"house\",\"at\":[0,0,14],\"entry\":\"entry\",\"zones\":[{\"id\":\"entry\",\"x\":0,\"z\":0,\"width\":6,\"depth\":6,\"openings\":[{\"side\":\"north\",\"door\":\"way\"}]}],\"doors\":[{\"id\":\"way\"}]}",
                "{\"op\":\"var\",\"name\":\"score\",\"value\":0,\"label\":\"Score\"}", "{\"op\":\"player\",\"health\":100}",
                "{\"op\":\"give\",\"id\":\"key\",\"asset\":\"key\"}",
                "{\"op\":\"when\",\"id\":\"took\",\"event\":\"grab\",\"target\":\"key\",\"do\":[{\"act\":\"add\",\"var\":\"score\"}]}",
                "{\"op\":\"spawn\",\"id\":\"crates\",\"asset\":\"crate\",\"at\":[-5,0,6],\"physics\":true,\"repeat\":2,\"step\":[2,0,0]}",
                "{\"op\":\"spawn\",\"id\":\"posts\",\"asset\":\"rock\",\"at\":[6,0,9],\"health\":5,\"repeat\":3,\"step\":[3,0,0]}",
                "{\"op\":\"make\",\"name\":\"kiosk\",\"parts\":[{\"shape\":\"cube\"}]}", "{\"op\":\"spawn\",\"id\":\"kiosk\",\"asset\":\"kiosk\",\"at\":[-9,0,9]}");
            yield return Seconds(1.5f);
            // what has happened there since
            yield return Hold(Loose("key")[0]);
            Assert.AreEqual(1.0, _world.Play.Number("score"), "a point, for the key");
            _world.Play.HurtPlayer(30f, Vector3.zero);
            _world.Terrain.Sculpt(GroundEdit.Dig, 15f, 12f, 4f, 1.5f);
            StructureDoor door = _world.Structures.Doors.First();
            door.Set("open");
            _world.Objects.Take(_world.Objects.Get("posts"), 1);
            _world.Vehicle.Resume(Statement.Make("user", "at", new List<object> { 2.0, 0.0, -3.0 }, "yaw", 30.0));
            yield return Seconds(3f);
            float hole = _world.Terrain.HeightAt(15f, 12f);
            Vector3 stood = _rig.Head.position;
            int vertices = Library.FindAsset("kiosk").Mesh.vertexCount;
            List<string> before = Written("kept");
            byte[] file = File.ReadAllBytes(Path.Combine(_folder, "w-kept.ndjson"));

            // a turn that changes all of it, and one that is stopped before it is done
            string[] change =
            {
                "{\"op\":\"remove\",\"id\":\"house\"}", "{\"op\":\"remove\",\"id\":\"key\"}", "{\"op\":\"var\",\"name\":\"score\",\"value\":50}", "{\"op\":\"player\",\"health\":10}",
                "{\"op\":\"modify\",\"id\":\"posts\",\"tint\":\"#FF0000\",\"scale\":2}", "{\"op\":\"remove\",\"id\":\"crates\"}", "{\"op\":\"make\",\"name\":\"kiosk\",\"parts\":[{\"shape\":\"cube\"},{\"shape\":\"sphere\"}]}",
                "{\"op\":\"sculpt\",\"mode\":\"raise\",\"at\":[15,0,12],\"radius\":6,\"depth\":3}", "{\"op\":\"sky\",\"preset\":\"night_stars\"}", Rock("new"),
                "{\"op\":\"clear\",\"keep\":[\"sky\"]}", "{\"op\":\"terrain\",\"type\":\"flat\",\"material\":\"sand\"}", Rock("newer"),
            };
            if (stopped)
            {
                _conductor.SubmitText("something else");
                yield return Until(() => Turns.Count == 1, "the turn");
                Turns[0].Send(string.Join("\n", change.Take(10)) + "\n");
                yield return Until(() => There("new"), "most of it");
                yield return Seconds(0.5f);
            }
            else
            {
                yield return Turned("something else", change);
                yield return Seconds(1f);
                Assert.IsTrue(There("newer"));
            }
            Assert.IsNull(_rig.RightGrabber.Held, "precondition: the key is gone");
            if (!holding) Squeeze(0f);

            yield return Undone();
            Assert.IsFalse(_conductor.Busy);
            yield return Until(() => Printed("undone: \"something else\""), "it to be said");
            Assert.IsFalse(There("new") || There("newer"));
            Assert.AreEqual(1.0, _world.Play.Number("score"), "and no second point for having it back");
            Assert.AreEqual(70f, _world.Play.PlayerHealth, 0.01f);
            Assert.AreEqual(hole, _world.Terrain.HeightAt(15f, 12f), 0.05f, "the hole");
            Assert.IsTrue(_world.Structures.Doors.First().Open, "the door");
            Assert.AreEqual(2, _world.Objects.Get("posts").Items.Count);
            Assert.AreEqual(vertices, Library.FindAsset("kiosk").Mesh.vertexCount, "made as it was");
            Assert.Less(Vector2.Distance(new Vector2(stood.x, stood.z), new Vector2(_rig.Head.position.x, _rig.Head.position.z)), 0.2f, "and they stand where they stood");
            Prop key = Loose("key").Single();
            if (holding) Assert.AreSame(key, _rig.RightGrabber.Held, "they never let go of it");
            else Assert.IsTrue(key.Floating && _world.Props.WithinReach(key), "within reach");
            CollectionAssert.AreEqual(file, File.ReadAllBytes(Path.Combine(_folder, "w-kept.ndjson")), "the save is nobody's to change");
            if (!holding) yield break;
            yield return Seconds(1f);
            Same(before, Written("after"));
        }

        [UnityTest]
        public IEnumerator WhatIsOnlySaidOrComesToNothingLeavesTheLastChangeToBeUndone()
        {
            yield return Turned("a rock", Rock("a"));
            yield return Turned("another", Rock("b", 3f));
            yield return Turned("who are you", "{\"op\":\"think\",\"text\":\"hm\"}", "{\"op\":\"say\",\"text\":\"I build.\"}", "{\"op\":\"narrate\",\"text\":\"Night fell.\"}",
                "{\"op\":\"speak\",\"id\":\"a\",\"text\":\"Hello.\"}", "{\"op\":\"saves\",\"act\":\"list\"}", "{\"op\":\"saves\",\"act\":\"save\",\"name\":\"here\"}");
            yield return Turned("a dragon", "{\"op\":\"error\",\"message\":\"no\"}", "{\"op\":\"done\",\"outcome\":\"failed\"}");
            _conductor.SubmitText("and a castle");      // on its way, and nothing of it is here yet
            yield return Until(() => Turns.Count == 1, "the turn");

            yield return Undone();
            Assert.IsTrue(There("a"));
            Assert.IsFalse(There("b"));
            yield return Until(() => Printed("undone: \"another\""), "it to be said");
            yield return Until(() => Turns[0].HungUp, "the castle to be called off");
            Turns[0].Answer(200, Rock("castle") + "\n" + Done);
            yield return Wait(0.2f);
            Assert.IsFalse(There("castle"));
            Assert.Contains("here", _saves.Names(), "saves are not undone");

            yield return Undone();
            Assert.IsFalse(There("a"), "the one before it");
            Assert.IsFalse(_halt.Undo(), "and there are no more");
            yield return Until(() => Printed("there is nothing to undo"), "that to be said");
        }

        IEnumerator Redone()
        {
            Assert.IsTrue(_halt.Redo(), "there is something to redo");
            yield return Until(() => { if (_world.Terrain.Generating) System.Threading.Thread.Sleep(5); return !_saves.Loading; }, "the place to be back", 30f);
        }

        /// <summary>What stands, how the game goes and whether the door is open, in one line.</summary>
        string Now() => string.Join(" ", new[] { "a", "b", "c" }.Where(There)) + " score " + _world.Play.Number("score") + (_world.Structures.Doors.First().Open ? " open" : " shut");

        [UnityTest]
        public IEnumerator SmallEditsAreUndoneAndRedoneOneByOneWithNobodyThere()
        {
            _client.Settings.ServerUrl = "http://127.0.0.1:1";
            yield return Turned("a house and a game",
                "{\"op\":\"structure\",\"id\":\"house\",\"at\":[0,0,14],\"entry\":\"entry\",\"zones\":[{\"id\":\"entry\",\"x\":0,\"z\":0,\"width\":6,\"depth\":6,\"openings\":[{\"side\":\"north\",\"door\":\"way\"}]}],\"doors\":[{\"id\":\"way\"}]}",
                "{\"op\":\"var\",\"name\":\"score\",\"value\":0,\"label\":\"Score\"}");
            Assert.IsTrue(_saves.Save("mine"));
            _saves.Flush();
            byte[] file = File.ReadAllBytes(Path.Combine(_folder, "w-mine.ndjson"));
            yield return Turned("one", Rock("a", -6f));
            _world.Play.Add("score", 1);
            yield return Turned("two", Rock("b", -9f));
            _world.Play.Add("score", 1);
            _world.Structures.Doors.First().Set("open");
            yield return Seconds(2f);
            yield return Turned("three", Rock("c", -12f), "{\"op\":\"var\",\"name\":\"score\",\"value\":50}");
            yield return Seconds(0.2f);

            string[] before = { " score 0 shut", "a score 1 shut", "a b score 2 open" };
            const string last = "a b c score 50 open";
            Assert.AreEqual(last, Now(), "precondition");
            for (int goes = 0; goes < 2; goes++)
            {
                for (int i = 2; i >= 0; i--)
                {
                    yield return Undone();
                    Assert.AreEqual(before[i], Now(), "undone to before " + (i + 1));
                }
                for (int i = 1; i <= 3; i++)
                {
                    yield return Redone();
                    Assert.AreEqual(i < 3 ? before[i] : last, Now(), "redone " + i);
                }
                Assert.IsFalse(_halt.Redo());
            }
            yield return Until(() => Printed("redone: \"three\" (4 more to undo)"), "it to be said");
            CollectionAssert.AreEqual(file, File.ReadAllBytes(Path.Combine(_folder, "w-mine.ndjson")), "the save is nobody's to change");

            // and somebody is there again: they are told of the place as it is now, before anything is asked
            yield return Undone();
            _client.Settings.ServerUrl = _server.Url;
            _conductor.SubmitText("what is here?");
            yield return Until(() => Restores.Count > 0, "the server to be told");
            StringAssert.Contains("\"b\"", Restores.Last().Body);
            StringAssert.DoesNotContain("\"c\"", Restores.Last().Body);
            Restores.Last().Answer(204);
            yield return Until(() => Turns.Count == 1, "the question");
            Turns[0].Answer(200, "{\"op\":\"say\",\"text\":\"Two rocks.\"}\n{\"op\":\"done\",\"outcome\":\"answered\"}\n");
            yield return Until(() => !_conductor.Busy, "the answer");
            yield return Redone();
            Assert.AreEqual(last, Now(), "a word about it changes nothing");
        }

        [UnityTest]
        public IEnumerator APreviewIsNoChangeAndWhatIsBuiltOfItIsOne()
        {
            yield return Ground();
            yield return Turned("a barrel", "{\"op\":\"spawn\",\"id\":\"keg\",\"asset\":\"barrel\",\"at\":[0,0,6]}");
            string Place() => string.Join("\n", _saves.Ledger.Lines());
            string there = Place(), history = _saves.History();
            // as the server sends them (imagine/preview.py)
            yield return Turned("preview a beach", "{\"op\":\"note\",\"text\":\"a preview: nothing is changed until you say so\"}", "{\"op\":\"status\",\"state\":\"thinking\"}",
                "{\"op\":\"note\",\"text\":\"CLEARS THE PLACE: everything here goes, keg\"}", "{\"op\":\"say\",\"text\":\"Nothing is changed yet.\"}", "{\"op\":\"done\",\"outcome\":\"answered\"}");
            Assert.AreEqual(there, Place());
            Assert.AreEqual(history, _saves.History());
            yield return Turned("apply it", "{\"op\":\"clear\"}", "{\"op\":\"sky\",\"preset\":\"dusk\",\"t\":0.2}", "{\"op\":\"spawn\",\"id\":\"boat\",\"asset\":\"barrel\",\"at\":[0,0,6]}", Done.Trim());
            Assert.AreNotEqual(there, Place());
            yield return Undone();
            Assert.AreEqual(there, Place());
        }

        [UnityTest]
        public IEnumerator OnlyWhatChangesThePlaceCountsAndAStoppedTurnCountsOnce()
        {
            _server.Auto = r => { if (r.Path != "/v1/turn") r.Answer(204); };
            yield return Turned("a rock", Rock("a"));
            yield return Turned("another", Rock("b", 3f));
            yield return Undone();
            // talk, and edits that come to nothing here
            yield return Turned("who are you", "{\"op\":\"say\",\"text\":\"I build.\"}", "{\"op\":\"think\",\"text\":\"hm\"}");
            yield return Turned("no dragon", "{\"op\":\"remove\",\"id\":\"dragon\"}");
            yield return Turned("the dragon red", "{\"op\":\"modify\",\"id\":\"dragon\",\"tint\":\"#FF0000\"}");
            yield return Turned("move the dragon", "{\"op\":\"modify\",\"id\":\"dragon\",\"move\":[1,0,0]}", "{\"op\":\"arrange\",\"ids\":[\"a\",\"x\",\"y\"]}");
            Assert.IsTrue(_saves.CanRedo);
            yield return Redone();
            Assert.IsTrue(There("a") && There("b"));
            yield return Undone();
            // one that is stopped before anything of it is here
            _conductor.SubmitText("a castle");
            yield return Until(() => Turns.Count == 1, "the turn");
            Turns[0].Send("{\"op\":\"modify\",\"id\":\"dragon\",\"scale\":2}\n");
            yield return Wait(0.3f);
            Assert.IsTrue(_halt.Stop());
            Assert.IsTrue(_saves.CanRedo, "nothing came of it");

            // and one that is stopped halfway: a change, and one of them
            _conductor.SubmitText("a castle");
            yield return Until(() => Turns.Count == 2, "the turn");
            Turns[1].Send(Rock("c", 6f) + "\n" + Rock("d", 9f) + "\n");
            yield return Until(() => There("d"), "two of it");
            Assert.IsTrue(_halt.Stop());
            Assert.IsFalse(_saves.CanRedo, "the place went on from here");
            Assert.IsFalse(_halt.Redo());
            yield return Until(() => Printed("nothing to redo: something has been changed since the last undo"), "why not");
            yield return Undone();
            Assert.IsTrue(There("a") && !There("c") && !There("d") && !There("b"), "all of the stopped one, and no more");
            yield return Redone();
            Assert.IsTrue(There("c") && There("d"));
        }

        [UnityTest]
        public IEnumerator PressedAgainWhileItIsAtWorkItGoesOneStep()
        {
            for (int i = 0; i < 3; i++) yield return Turned("rock " + i, Rock("r" + i, i * 3f));
            Assert.IsTrue(_halt.Undo());
            for (int i = 0; i < 5; i++) { Assert.IsFalse(_halt.Undo()); Assert.IsFalse(_halt.Redo()); yield return null; }
            yield return Until(() => !_saves.Loading, "the place");
            Assert.IsTrue(There("r0") && There("r1") && !There("r2"));
            yield return Redone();
            Assert.IsTrue(There("r2"));
            Assert.AreEqual("3,0", _saves.History());
        }

        [UnityTest]
        public IEnumerator OnlySoManyAreKeptAndOnlySoMuchAndTheOldestGoFirst()
        {
            for (int i = 0; i < Saves.MostSteps + 2; i++) yield return Turned("sky " + i, "{\"op\":\"var\",\"name\":\"n\",\"value\":" + i + "}");
            yield return null;
            Assert.AreEqual(Saves.MostSteps + ",0", _saves.History());
            Assert.IsTrue(_saves.Undo(Saves.MostSteps));
            yield return Until(() => !_saves.Loading, "the oldest there is");
            Assert.AreEqual(1.0, _world.Play.Number("n"), "before the third");
            Assert.IsFalse(_halt.Undo());
            yield return Until(() => Printed("only the last 20 changes are kept"), "why");
            Assert.AreEqual("0," + Saves.MostSteps, _saves.History());

            // a place of a megabyte and more: three of those, and what is before them has gone
            _saves.ForgetUndo();
            _saves.Record(Statement.Make("sfx", "name", "noise", "of", new string('x', 1300 * 1024)));
            for (int i = 0; i < 5; i++) yield return Turned("sky " + i, "{\"op\":\"var\",\"name\":\"n\",\"value\":" + i + "}");
            yield return Until(() => _saves.History() == "3,0", "the oldest to go");
            Assert.Less(_saves.BytesHeld, Saves.MostHeld);
            Assert.Greater(_saves.BytesHeld, 3 * 1300 * 1024);
            // one that is more than all of it by itself is not kept, nor what came before it
            _saves.Record(Statement.Make("sfx", "name", "roar", "of", new string('x', Saves.MostHeld)));
            yield return Turned("night", "{\"op\":\"var\",\"name\":\"n\",\"value\":9}");
            yield return Until(() => _saves.History() == "0,0", "all of them to go");
            Assert.AreEqual(0, _saves.BytesHeld);
            Assert.IsFalse(_halt.Undo());
            yield return Until(() => Printed("the place was too big to note first"), "why");
        }

        [UnityTest]
        public IEnumerator OneThatCannotBeReadChangesNothingAndTheOthersAreStillThere()
        {
            for (int i = 0; i < 3; i++) yield return Turned("rock " + i, Rock("r" + i, i * 3f));
            var past = (IList)typeof(Saves).GetField("_past", Hidden).GetValue(_saves);
            object place = past[2].GetType().GetField("Place").GetValue(past[2]);
            place.GetType().GetField("Words").SetValue(place, System.Threading.Tasks.Task.FromException<byte[]>(new IOException("gone")));
            Assert.IsTrue(_halt.Undo());
            yield return Until(() => !_saves.Loading, "it to give up");
            Assert.IsTrue(There("r0") && There("r1") && There("r2"));
            yield return Until(() => Printed("that could not be undone"), "it to be said");
            Assert.AreEqual("2,0", _saves.History());
            yield return Undone();
            Assert.IsTrue(There("r0") && !There("r1") && !There("r2"));
        }

        [UnityTest]
        public IEnumerator SaidInWordsItIsDoneByTheHeadsetAndWhatWaitsBehindItGoesOn()
        {
            _client.History = _saves.History;
            for (int i = 0; i < 3; i++) yield return Turned("rock " + i, Rock("r" + i, i * 3f));
            _conductor.SubmitText("undo the last two");
            _conductor.SubmitText("a tree");
            yield return Until(() => Turns.Count == 1, "the request");
            Assert.AreEqual("3,0", Turns[0].Header("X-History"));
            Turns[0].Answer(200, "{\"op\":\"history\",\"act\":\"undo\",\"steps\":2}\n{\"op\":\"done\",\"outcome\":\"answered\"}\n");
            yield return Until(() => Restores.Count == 1, "the server to be told");
            Restores[0].Answer(204);
            yield return Until(() => Turns.Count == 2, "what was asked after it");
            Assert.IsTrue(There("r0") && !There("r1") && !There("r2"));
            Assert.AreEqual("1,2", Turns[1].Header("X-History"));
            Assert.AreEqual(Restores[0].Header("X-Session-Id"), Turns[1].Header("X-Session-Id"));
            yield return Until(() => Printed("undone: 2 changes, back to before \"rock 1\" (1 more to undo, 2 to redo)"), "it to be said");
            Turns[1].Answer(200, Done);
            yield return Until(() => !_conductor.Busy, "that");
            _conductor.SubmitScript("{\"op\":\"history\",\"act\":\"redo\",\"steps\":5}", "redo five");
            yield return Until(() => !_conductor.Busy, "that");
            Assert.IsTrue(There("r1") && There("r2"));
            yield return Until(() => Printed("only 2 changes can be redone"), "that there were fewer");
            _conductor.SubmitScript("{\"op\":\"history\",\"act\":\"redo\"}", "redo");
            yield return Until(() => !_conductor.Busy, "that");
            yield return Until(() => Printed("there is nothing to redo"), "that to be said");
        }

        [UnityTest]
        public IEnumerator TheServerIsToldBeforeItIsAskedAboutThePlaceThatIsBack([Values(false, true)] bool offline)
        {
            yield return Turned("a rock", Rock("a"));
            _conductor.SubmitText("another");
            yield return Until(() => Turns.Count == 1, "the turn");
            Turns[0].Answer(200, Rock("b", 3f) + "\n{\"op\":\"spawn\",\"id\":\"odd\",\"asset\":\"no_such_thing\",\"at\":[5,0,8]}\n" + Done);
            yield return Until(() => !_conductor.Busy, "it to be played");
            StringAssert.Contains("thing:odd", _world.Outcomes.Header(2, _client.SessionId), "precondition: something stands in for it");
            string session = _client.SessionId;
            if (offline) _client.Settings.ServerUrl = "http://127.0.0.1:1";

            yield return Undone();
            Assert.IsTrue(There("a") && !There("b"), "whatever the server does");
            if (offline)
            {
                yield return Until(() => _client.Restored == RestoreState.Behind, "the telling to fail");
                _client.Settings.ServerUrl = _server.Url;
            }
            else
            {
                yield return Until(() => Restores.Count == 1, "the server to be told");
                Restores[0].Answer(500);        // and it cannot take it
                yield return Until(() => _client.Restored == RestoreState.Behind, "that to be seen");
            }
            int told = Restores.Count;
            _conductor.SubmitText("what is here?");
            yield return Until(() => Restores.Count == told + 1, "it to be told again, as something was asked");
            yield return Wait(0.2f);
            Assert.AreEqual(1, Turns.Count, "asked while the server remembers what was undone");
            FakeServer.Request last = Restores[told];
            StringAssert.Contains("\"a\"", last.Body);
            StringAssert.DoesNotContain("\"b\"", last.Body);
            StringAssert.DoesNotContain("\"state\"", last.Body);
            Assert.IsNull(last.Header("X-Continues-Session"), "what was said was about what is not so any more");
            last.Answer(204);
            yield return Until(() => Turns.Count == 2, "the question");
            Assert.AreEqual(last.Header("X-Session-Id"), Turns[1].Header("X-Session-Id"));
            Assert.AreNotEqual(session, Turns[1].Header("X-Session-Id"));
            StringAssert.Contains("\"of\":[]", Turns[1].Header("X-Outcomes"), "nor is what became of it told");
        }

        [UnityTest]
        public IEnumerator WhereThereIsNothingToUndoItSaysSoAndChangesNothing()
        {
            Assert.IsFalse(_halt.Undo());
            yield return Until(() => Printed("there is nothing to undo"), "that to be said");
            yield return Turned("a rock", Rock("a"));
            Assert.IsTrue(_saves.CanUndo);
            yield return Undone();      // back to the dark room
            Assert.IsFalse(There("a"));
            Assert.IsTrue(_world.Unbuilt);

            // starting over is for the next person: nothing of this one's comes back
            yield return Turned("a rock", Rock("a"));
            yield return Turned("another", Rock("b", 3f));
            yield return Undone();
            _conductor.Abort();
            _saves.ForgetUndo();
            _world.ResetEverything(0f);
            Assert.IsFalse(_halt.Undo());
            Assert.IsFalse(_halt.Redo());

            // more than can be noted is not noted, and what was noted before it is not what undoing would mean
            yield return Turned("a rock", Rock("a"));
            for (int i = 0; i <= Saves.MaxNoted; i++) _saves.Record(Statement.Make("var", "name", "v" + i, "value", 1.0));
            yield return Turned("another", Rock("b", 3f));
            Assert.IsFalse(_halt.Undo());
            yield return Until(() => Printed("the place was too big to note first"), "why");
            Assert.IsTrue(There("a") && There("b"));
        }

        [UnityTest]
        public IEnumerator WhatTheStoryDidByItselfIsTheLastChangeWhenItIs()
        {
            yield return Turned("a rock", Rock("a"));
            _conductor.SubmitEvent("the gate fell");
            yield return Until(() => Turns.Count == 1, "the event");
            Turns[0].Answer(200, "{\"op\":\"narrate\",\"text\":\"They are here.\"}\n" + Rock("wolf", 3f) + "\n" + Rock("wolf_2", 5f) + "\n" + Done);
            yield return Until(() => !_conductor.Busy, "it to be played");
            yield return Undone();
            Assert.IsTrue(There("a"), "what they asked for themselves");
            Assert.IsFalse(There("wolf") || There("wolf_2"));
            yield return Until(() => Printed("undone: what the story changed last"), "whose it was to be said");
            _conductor.SubmitEvent("the gate fell again");
            yield return Until(() => Restores.Count == 1, "the telling");
            Restores[0].Answer(204);
            yield return Until(() => Turns.Count == 2, "the story to go on");
        }

        [UnityTest]
        public IEnumerator ALoadOrStartingAfreshByAskingIsTakenBackLikeAnyChangeAndThePlaceKeepsItsName()
        {
            yield return Turned("a rock", Rock("a"));
            Assert.IsTrue(_saves.Save("rocks"));
            _saves.Flush();
            yield return Turned("empty it", "{\"op\":\"clear\",\"everything\":true}", Rock("b"));
            Assert.IsNull(_saves.Current);
            yield return Undone();
            Assert.IsTrue(There("a") && !There("b"));
            Assert.AreEqual("rocks", _saves.Current, "\"save it\" means the same save again");

            yield return Turned("another", Rock("c", 3f));
            _conductor.SubmitScript("{\"op\":\"saves\",\"act\":\"load\",\"name\":\"rocks\"}", "load rocks");
            yield return Until(() => !_conductor.Busy && !_saves.Loading && !There("c"), "the load");
            yield return Undone();
            Assert.IsTrue(There("a") && There("c"), "where they were before it");
            // one that comes to nothing is no change
            yield return Turned("another", Rock("d", 6f));
            yield return Turned("load it", "{\"op\":\"saves\",\"act\":\"load\",\"name\":\"nowhere\"}");
            yield return Undone();
            Assert.IsTrue(There("c") && !There("d"));
        }

        [UnityTest]
        public IEnumerator NotingAFullPlaceTakesNoTimeAnyoneCouldSee()
        {
            yield return Ground();
            var lines = new List<string>();
            for (int i = 0; i < 60; i++) lines.Add("{\"op\":\"spawn\",\"id\":\"loose_" + i + "\",\"asset\":\"crate\",\"at\":[" + (i % 10 * 2 - 9) + ",0," + (4 + i / 10 * 2) + "],\"physics\":true,\"health\":3}");
            for (int i = 0; i < 40; i++) lines.Add("{\"op\":\"scatter\",\"id\":\"wood_" + i + "\",\"asset\":\"pine_tree\",\"count\":40,\"radius\":[20,70],\"seed\":" + i + "}");
            for (int i = 0; i < 20; i++) lines.Add("{\"op\":\"scatter\",\"id\":\"herd_" + i + "\",\"asset\":\"sheep\",\"count\":3,\"behavior\":\"wander\",\"health\":3,\"radius\":[10,30],\"seed\":" + i + "}");
            for (int i = 0; i < 80; i++) lines.Add("{\"op\":\"spawn\",\"id\":\"house_" + i + "\",\"asset\":\"rock\",\"at\":[" + (i % 10 * 6 - 30) + ",0," + (20 + i / 10 * 6) + "],\"repeat\":4,\"step\":[1.2,0,0],\"health\":4}");
            for (int i = 0; i < 200; i++) lines.Add("{\"op\":\"var\",\"name\":\"v_" + i + "\",\"value\":" + i + "}");
            for (int i = 0; lines.Count < 598; i++) lines.Add("{\"op\":\"when\",\"id\":\"rule_" + i + "\",\"event\":\"hit\",\"target\":\"house_" + i % 80 + "\",\"do\":[{\"act\":\"add\",\"var\":\"v_" + i % 200 + "\"},{\"act\":\"sound\",\"sound\":\"chime\"}]}");
            _conductor.SubmitScript(string.Join("\n", lines), "everything");
            yield return Until(() => !_conductor.Busy, "all of it", 60f);
            Assert.AreEqual(600, _saves.Ledger.Count, "a full place");
            for (int i = 0; i < 80; i++) _world.Objects.Take(_world.Objects.Get("house_" + i), 1);
            yield return Seconds(0.5f);

            var watch = new System.Diagnostics.Stopwatch();
            var took = new List<double>();
            for (int i = 0; i < 20; i++)
            {
                _saves.BeginTurn("again");
                watch.Restart();
                _saves.Mark();
                took.Add(watch.Elapsed.TotalMilliseconds);
                yield return null;
            }
            double first = took[0];
            took.Sort();
            MethodInfo words = typeof(Saves).GetMethod("InWords", Hidden);
            words.Invoke(_saves, new object[] { "x" });
            watch.Restart();
            words.Invoke(_saves, new object[] { "x" });
            double save = watch.Elapsed.TotalMilliseconds;
            Debug.Log("NOTING 600 statements: first " + first.ToString("0.00") + " ms, median " + took[10].ToString("0.00") + " ms, best " + took[0].ToString("0.00") + " ms, worst " + took[19].ToString("0.00") +
                " ms; putting the same into words, as after every turn: " + save.ToString("0.00") + " ms; loose " + _world.Props.All.Count + ", alive " + Creature.All.Count);
            Assert.Less(took[0], save * 0.5, "nothing is put into words before it is wanted");
        }
    }
}
