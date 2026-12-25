using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Quality, models and spending in the Mac app (#297), against a service that the test plays: it keeps what is chosen and turns away what the
    /// real one would, by its revision, and has a list of invented models.
    /// </summary>
    public sealed class SettingsTests : OnHost
    {
        PlayedService _played;
        Dictionary<string, object> _choices;
        readonly List<Dictionary<string, object>> _asked = new List<Dictionary<string, object>>();
        List<object> _models;
        Dictionary<string, object> _list, _spent;
        DateTimeOffset _today = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        Func<DateTimeOffset> _todayBefore;

        static Dictionary<string, object> Of(string json) => MiniJson.ParseObject(json);

        static string Model(string id, string name, string price, bool can = true, string more = "") =>
            "{\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"price\":" + price + ",\"context\":200000,\"writes\":64000,\"thinks_first\":false,\"expires\":null," +
            "\"roles\":" + (can ? "[\"builder\",\"modelling\",\"detail\",\"characters\"]" : "[]") + ",\"why_not\":" + (can ? "null" : "\"batch_only\"") + ",\"recommended\":false" + more + "}";

        static string Price(string reads, string writes) => "{\"in\":" + reads + ",\"out\":" + writes + ",\"cached_in\":null,\"each_request\":0,\"above\":[]}";

        static Dictionary<string, object> Chosen(string id, string name, string price, bool chosen = false) =>
            Of("{\"id\":\"" + id + "\",\"name\":" + (name == null ? "null" : "\"" + name + "\"") + ",\"chosen\":" + (chosen ? "true" : "false") + ",\"context\":200000,\"price\":" + price + ",\"state\":\"offered\",\"why\":null,\"instead\":null}");

        Dictionary<string, object> Models => _choices.Under("models");

        [SetUp]
        public void Play()
        {
            _todayBefore = HostWords.Today;
            HostWords.Today = () => _today;
            _asked.Clear();
            _played = new PlayedService();
            _choices = Of("{\"revision\":3,\"preset\":\"balanced\",\"ceiling\":null,\"models\":{},\"problems\":[],\"presets\":[" +
                "{\"id\":\"fast\",\"about\":\"Quick, plain worlds.\",\"modelled_in_detail\":4},{\"id\":\"balanced\",\"about\":\"Detailed things.\",\"modelled_in_detail\":4},{\"id\":\"quality\",\"about\":\"As Balanced, with more.\",\"modelled_in_detail\":6}]}");
            foreach (string role in new[] { "builder", "modelling", "detail", "characters" }) Models[role] = Chosen("near/plain-1", "Plain One", Price("1", "5"));
            _choices["voices"] = true;
            _choices["notes"] = Of("{\"on\":false,\"model\":\"far/small-3\",\"chosen\":false,\"price\":{\"in\":0.1,\"out\":0.4},\"at_most\":0.012}");
            _models = Of("{\"all\":[" + string.Join(",", new[]
            {
                Model("near/plain-1", "Plain One", Price("1", "5")), Model("near/grand-2", "Grand Two", Price("5", "25")), Model("far/small-3", "Small Three", Price("0.1", "0.4")),
                Model("far/gift-4", "Gift Four", Price("0", "0")), Model("far/riddle-5", "Riddle Five", "null"), Model("far/slow-6", "Slow Six", Price("0.1", "0.4"), false)
            }.Concat(Enumerable.Range(0, 394).Select(i => Model("many/m-" + i, "Many " + i, Price("2", "10"))))) + "]}").Get("all") as List<object>;
            _list = Of("{\"state\":\"fresh\",\"fetched\":\"2026-12-24T09:30:00+00:00\",\"why\":null,\"count\":400}");
            _spent = Of("{\"since\":\"2026-12-24T09:00:00+00:00\",\"session\":{\"requests\":9,\"in\":51200,\"out\":8100,\"confirmed\":0.0091,\"calculated\":0.002,\"estimated\":0.0004,\"unpriced\":2}," +
                "\"last_turn\":{\"requests\":4,\"in\":1,\"out\":1,\"confirmed\":0.0042,\"calculated\":0,\"estimated\":0.0001,\"unpriced\":1},\"under_way\":{\"requests\":1,\"at_most\":0.012,\"unpriced\":0},\"unresolved_at_most\":0.0031,\"ceiling\":null,\"left\":null}");
            _played.Answers["GET /control/settings"] = _ => (200, MiniJson.Serialize(_choices));
            _played.Answers["POST /control/settings"] = Change;
            _played.Answers["GET /control/models"] = _ => (200, MiniJson.Serialize(new Dictionary<string, object> { ["catalogue"] = _list, ["models"] = _models }));
            _played.Answers["GET /control/spending"] = _ => (200, MiniJson.Serialize(_spent));
            HostApp.Made = _played.Service;
        }

        [TearDown]
        public void Stop()
        {
            HostWords.Today = _todayBefore;
            Close();
            _played.Dispose();
        }

        (int, string)? Change(FakeServer.Request request)
        {
            Dictionary<string, object> said = MiniJson.ParseObject(request.Body);
            _asked.Add(said);
            (int, string)? No(int status, string field, string code, string message) =>
                (status, "{\"code\":\"refused\",\"message\":\"Nothing was changed.\",\"problems\":[{\"field\":\"" + field + "\",\"code\":\"" + code + "\",\"message\":\"" + message + "\"}]}");
            if (said.Number("revision") != _choices.Number("revision")) return No(409, "revision", "changed_since", "Read them again.");
            if (said.Number("ceiling") > 10000.0) return No(422, "ceiling", "not_an_amount", "The limit is an amount in US dollars, at most 10000, or none.");
            if (said.ContainsKey("ceiling")) { _choices["ceiling"] = said["ceiling"]; _spent["ceiling"] = said["ceiling"]; _spent["left"] = said["ceiling"]; }
            if (said.Text("preset") != null) _choices["preset"] = said["preset"];
            if (said.ContainsKey("voices")) _choices["voices"] = said["voices"];
            foreach (var each in said.Under("models") ?? new Dictionary<string, object>())
            {
                if (each.Key == "notes") { (_choices.Under("notes")["model"], _choices.Under("notes")["chosen"]) = (each.Value ?? "far/small-3", each.Value != null); continue; }
                Dictionary<string, object> model = each.Value == null ? null : _models.Cast<Dictionary<string, object>>().Single(m => m.Text("id") == (string)each.Value);
                Models[each.Key] = model == null ? Models["builder"] : Chosen(model.Text("id"), model.Text("name"), MiniJson.Serialize(model.Get("price")), true);
                (_choices.Get("problems") as List<object>).Clear();
            }
            _choices["revision"] = _choices.Number("revision") + 1.0;
            return (200, MiniJson.Serialize(_choices));
        }

        IEnumerator At(HostPage page, string role = "builder")
        {
            yield return OpenAtHome();
            yield return Until(() => _host.Service.Choices != null, "it is up");
            if (page == HostPage.Models) Screens.Models(role);
            else Screens.Go(page);
            yield return Frames(2);
            if (page == HostPage.Models) yield return Until(() => _host.Service.Models != null, "the list");
            if (page == HostPage.Spending) yield return Until(() => _host.Service.Spent != null, "the amounts");
            yield return Frames(2);
        }

        IEnumerator Choose(string button)
        {
            for (int i = 0; Screens.Focus != Button(button); i++)
            {
                Assert.Less(i, 20, button + " can't be reached");
                yield return Press(Key.Tab);
                Assert.IsTrue(Screens.Focus.Marked);
            }
            yield return Press(Key.Enter);
        }

        string LastAsked => MiniJson.Serialize(_asked.Last());
        HostList List => Screens.Order.OfType<HostList>().Single();
        HostField Field => Screens.Order.OfType<HostField>().Single();
        bool There(string button) => Screens.Order.Any(b => b.name == button);

        // ------------------------------------------------------------------ quality and model

        [UnityTest]
        public IEnumerator APresetIsChosenAndHoldsFromTheNextThingThatIsAskedFor()
        {
            yield return OpenAtHome();
            Screens.Go(HostPage.Settings);
            yield return UntilRead("Quality and model.*Balanced, with Plain One.*Spending.*There is no limit");
            yield return Choose("Quality and model");
            foreach (string about in new[] { "Quick, plain worlds.", "Detailed things.", "As Balanced, with more." }) StringAssert.Contains(about, Read());
            StringAssert.Contains("(•) Balanced", Read());
            Assert.AreEqual("Balanced", Screens.Focus.name, "it begins at the one that is chosen");
            yield return Press(Key.Enter);
            Assert.IsEmpty(_asked, "it is chosen already");
            yield return Choose("Quality");
            yield return UntilRead(@"\( \) Balanced.*\(•\) Quality.*applies to the next thing you ask for");
            Assert.AreEqual("{\"preset\":\"quality\",\"revision\":3}", LastAsked);
            Assert.IsFalse(There("Modelling"), "folded away");
            yield return Choose("Other models");
            StringAssert.Contains("as above", Read());
            Assert.IsTrue(There("Modelling") && There("Detail") && There("Characters"));
            Assert.AreEqual(1, _asked.Count);
        }

        [UnityTest]
        public IEnumerator CharactersSpeakWithTheVoicesOfThisMacUntilThatIsSwitchedOff()
        {
            yield return At(HostPage.Settings);
            yield return UntilRead("Speech.*Character voices are on");
            yield return Choose("Speech");
            yield return UntilRead(@"That is free, and nothing is sent anywhere.*\[x\] Character voices  on");
            Whole("the voices");
            yield return Choose("Character voices");
            yield return UntilRead(@"\[ \] Character voices  off");
            Assert.AreEqual("{\"voices\":false,\"revision\":3}", LastAsked);
            yield return Choose("Character voices");
            yield return UntilRead(@"\[x\] Character voices  on");
            Assert.AreEqual("{\"voices\":true,\"revision\":4}", LastAsked);
            _choices["revision"] = 9.0;
            yield return Choose("Character voices");
            yield return UntilRead("Something was changed elsewhere meanwhile");
        }

        [UnityTest]
        public IEnumerator WhatElseWouldSendSomethingOutIsSaid()
        {
            yield return At(HostPage.Choices);
            StringAssert.Contains("Nothing goes to other services", Read());
            _choices["optional"] = Of("{\"pictures\":true,\"paid_voices\":false,\"thinks_first\":false}");
            yield return At(HostPage.Choices);
            StringAssert.Contains("! Pictures are made by other services too", Read());
        }

        [UnityTest]
        public IEnumerator WhatWasChangedElsewhereIsReadAgainAndNothingIsOverwritten()
        {
            yield return At(HostPage.Choices);
            _played.Now(() => { _choices["revision"] = 4.0; _choices["preset"] = "fast"; });
            yield return Choose("Quality");
            yield return UntilRead(@"\(•\) Fast.*changed elsewhere meanwhile");
            Assert.AreEqual("fast", _choices["preset"]);
            yield return Choose("Quality");
            yield return UntilRead(@"\(•\) Quality");
            Assert.AreEqual(2, _asked.Count);
        }

        [UnityTest]
        public IEnumerator AModelThatIsGoneStaysAndWhatCouldTakeItsPlaceIsOnlyOffered()
        {
            Dictionary<string, object> gone = Chosen("near/old-0", null, Price("1", "5"), true);
            gone["state"] = "unusable";
            gone["why"] = "not_offered";
            gone["instead"] = Of("{\"id\":\"near/plain-1\",\"name\":\"Plain One\",\"price\":" + Price("1", "5") + ",\"dearer\":false}");
            Models["builder"] = gone;
            foreach (string role in new[] { "modelling", "detail", "characters" }) Models[role] = Chosen("near/old-0", null, Price("1", "5"));
            _choices["problems"] = Of("{\"p\":[{\"field\":\"models.builder\",\"code\":\"not_offered\",\"message\":\"OpenRouter doesn't offer this model any more.\"}]}").Get("p");
            yield return OpenAtHome();
            _played.Now(() => _played.Builds("set", "not_ready", "model_unavailable", "The model can't be used with this key."));
            yield return UntilRead("AI provider.*Needs setup.*can't be used with this key");
            yield return Choose("AI provider button");
            Assert.AreEqual(HostPage.Choices, Screens.Page);
            yield return UntilRead("near/old-0.*! OpenRouter doesn't offer this model any more.*Use Plain One.*It is no dearer");
            yield return Choose("Building");
            yield return UntilRead("near/old-0: OpenRouter doesn't offer this model any more");
            yield return Press(Key.Escape);
            for (int i = 0; i < 20; i++) { _time += 1.0; yield return null; }
            Assert.IsEmpty(_asked, "nothing is chosen for anybody");
            yield return Choose("Use another");
            yield return UntilRead("It builds with.*Plain One.*1.00 to read");
            Assert.AreEqual("{\"models\":{\"builder\":\"near/plain-1\"},\"revision\":3}", LastAsked);
            Assert.IsFalse(There("Use another"));

            // when the list comes later than that, the focus stays where somebody may be about to press
            yield return OpenAtHome();
            yield return Until(() => _host.Service.Choices != null, "it is up");
            var models = _played.Answers["GET /control/models"];
            _played.Answers["GET /control/models"] = _ => null;
            int before = _played.Http.To("/control/models").Count;
            Screens.Models("builder");
            yield return Until(() => _played.Http.To("/control/models").Count > before, "the list to be asked for");      // (the older one has had its answer)
            yield return Frames(2);
            Assert.AreEqual("Back", Screens.Focus.name);
            _time += 2.0;
            _played.Http.To("/control/models").Last().Answer(models(null).Value.Item1, models(null).Value.Item2);
            yield return Until(() => _host.Service.Models != null, "the list");
            yield return Frames(3);
            Assert.AreEqual("Back", Screens.Focus.name);
        }

        [UnityTest]
        public IEnumerator AnotherModelForAPartOfTheWorkLeavesTheOthersAsTheyAre()
        {
            yield return At(HostPage.Models, "detail");
            StringAssert.Contains("A model for detail and games", Read());
            Assert.IsFalse(There("As for building"));
            yield return Type("small");
            yield return Press(Key.Enter);
            Assert.AreSame(List, Screens.Focus);
            yield return Press(Key.Enter);
            yield return UntilRead("Chosen. It applies to the next thing you ask for");
            Assert.AreEqual("{\"models\":{\"detail\":\"far/small-3\"},\"revision\":3}", LastAsked);
            yield return Choose("As for building");
            yield return Until(() => _asked.Count == 2, "asked");
            Assert.AreEqual("{\"models\":{\"detail\":null},\"revision\":4}", LastAsked);
        }

        /// <summary>Whoever writes the notes of a session builds nothing: it doesn't go with the model that does, and nothing given is the usual one.</summary>
        [UnityTest]
        public IEnumerator AnotherModelForTheNotesIsChosenBesideThem()
        {
            yield return At(HostPage.Choices);
            StringAssert.Contains("Notes by small-3", Read());
            yield return Choose("Notes by");
            yield return Until(() => _host.Service.Models != null, "the list");
            yield return UntilRead("A model for the notes of a session");
            Assert.IsFalse(There("As for building"));
            Assert.AreEqual("Small Three", ((ModelsSheet)Screens.Sheet(HostPage.Models)).Marked.Name, "the one that writes them now");
            yield return Type("grand");
            yield return Press(Key.Enter);
            yield return Press(Key.Enter);
            yield return UntilRead("The usual one.*Chosen. It applies to the next thing you ask for");
            Assert.AreEqual("{\"models\":{\"notes\":\"near/grand-2\"},\"revision\":3}", LastAsked);
            yield return Choose("As for building");        // (as the button is called, whatever is on it)
            yield return Until(() => _asked.Count == 2, "asked");
            Assert.AreEqual("{\"models\":{\"notes\":null},\"revision\":4}", LastAsked);
        }

        // ------------------------------------------------------------------ the list

        [UnityTest]
        public IEnumerator FourHundredModelsAreFoundByTypingWithWhatTheyCostAndWhetherTheyCanBeUsed()
        {
            yield return At(HostPage.Models);
            Assert.AreEqual(400, List.Count);
            Assert.LessOrEqual(List.Made, 9, "rows only for what is seen");
            Assert.AreSame(Field, Screens.Focus);
            StringAssert.Contains("✓ Plain One", Read());
            Assert.AreEqual("Plain One", ((ModelsSheet)Screens.Sheet(HostPage.Models)).Marked.Name);
            StringAssert.Contains("Fetched 2 hours ago", Read());
            StringAssert.Contains("This one is chosen", Read());
            StringAssert.Contains("Reads up to 200,000 tokens at once", Read());

            foreach (var (typed, words, can) in new[]
            {
                ("GRAND two", "$5.00 to read and $25.00 to write a million tokens.*Dearer than Plain One, about 5 times", true),
                ("far small", "$0.10 to read.*Costs less than Plain One", true),
                ("gift", "It is free.*Costs less than Plain One", true),
                ("riddle", "What it costs isn't known.*may cost more than Plain One", true),
                ("slow", "can't be used.*only answers in batches", false)
            })
            {
                Screens.Select(Field);
                if (!Field.Empty) yield return Press(Key.Escape);
                Assert.AreEqual(400, List.Count, "Esc takes away what was looked for");
                foreach (string word in typed.Split(' '))
                {
                    yield return Type(word);
                    InputSystem.QueueTextEvent(_keys, ' ');
                    yield return Press(Key.Space);
                }
                Assert.AreEqual(1, List.Count, typed);
                Assert.That(Read(), Does.Match("(?s)" + words.Replace("$", "\\$").Replace("'", "'")));
                Assert.AreEqual(can, There("Use this model"));
                yield return Press(Key.Enter);
                if (can) continue;
                yield return Press(Key.Enter);
                Assert.IsEmpty(_asked, "what can't be used isn't chosen");
            }
            Screens.Select(Field);
            yield return Press(Key.Escape);
            yield return Type("nothing like it");
            Assert.IsFalse(Screens.Order.OfType<HostList>().Any());
            StringAssert.Contains("No model has all of these words", Read());
            yield return Press(Key.Enter);
            Assert.AreSame(Field, Screens.Focus);
        }

        [UnityTest]
        public IEnumerator TheListGoesByTheKeyboardAndByTheWheel()
        {
            yield return At(HostPage.Models);
            var sheet = (ModelsSheet)Screens.Sheet(HostPage.Models);
            yield return Press(Key.DownArrow);
            Assert.AreSame(List, Screens.Focus);
            string Shown() => string.Join("\n", List.GetComponentsInChildren<TMPro.TextMeshProUGUI>().Select(t => t.text));
            IEnumerator Settle() { for (int i = 0; i < 40; i++) { _time += 0.05; yield return null; } }
            yield return Press(Key.DownArrow);
            Assert.AreEqual("Grand Two", sheet.Marked.Name);
            yield return Press(Key.End);
            yield return Settle();
            Assert.AreEqual("Many 393", sheet.Marked.Name);
            StringAssert.Contains("Many 393", Shown());
            StringAssert.DoesNotContain("Plain One", Shown());
            yield return Press(Key.DownArrow);
            Assert.AreNotSame(List, Screens.Focus, "it leads out at the end");
            yield return Press(Key.UpArrow);
            Assert.AreSame(List, Screens.Focus);
            yield return Press(Key.PageUp);
            yield return Settle();
            Assert.AreEqual("Many 388", sheet.Marked.Name);
            StringAssert.Contains("Many 388", Shown());
            yield return Press(Key.Home);
            yield return Settle();
            Assert.AreEqual("Plain One", sheet.Marked.Name);
            yield return Press(Key.UpArrow);
            Assert.AreSame(Field, Screens.Focus);

            // the wheel looks around, and marks nothing
            InputSystem.QueueStateEvent(_mouse, new MouseState { position = On(_host.Camera, (RectTransform)List.transform).center, scroll = new Vector2(0f, -120f) });
            yield return Settle();
            StringAssert.DoesNotContain("Plain One", Shown());
            Assert.AreEqual("Plain One", sheet.Marked.Name);
            InputSystem.QueueStateEvent(_mouse, new MouseState { position = On(_host.Camera, (RectTransform)List.transform).center });
            yield return Mouse(List, true);
            yield return Mouse(List, false);
            Assert.AreNotEqual("Plain One", sheet.Marked.Name, "a click marks the row under it");
            Assert.IsEmpty(_asked, "and chooses nothing");
        }

        [UnityTest]
        public IEnumerator TheListIsFetchedOnlyWhenSomebodySaysSo()
        {
            _models = new List<object>();
            _list = Of("{\"state\":\"none\",\"fetched\":null,\"why\":null,\"count\":0}");
            bool works = false;
            _played.Answers["POST /control/models/refresh"] = _ =>
            {
                if (works) _list = Of("{\"state\":\"fresh\",\"fetched\":\"2026-12-24T11:59:00+00:00\",\"why\":null,\"count\":1}");
                if (works) _models = Of("{\"all\":[" + Model("near/plain-1", "Plain One", Price("1", "5")) + "]}").Get("all") as List<object>;
                return (200, MiniJson.Serialize(new Dictionary<string, object> { ["catalogue"] = _list, ["models"] = _models }));
            };
            yield return At(HostPage.Models);
            StringAssert.Contains("There is no list of models here yet. Fetching it is free and takes no key", Read());
            for (int i = 0; i < 20; i++) { _time += 1.0; yield return null; }
            Assert.IsEmpty(_played.Http.To("/control/models/refresh"));
            Assert.AreEqual("Fetch the list", Screens.Focus.name);
            yield return Press(Key.Enter);
            yield return UntilRead("couldn't be fetched. Try it again later");
            works = true;
            yield return Press(Key.Enter);
            yield return UntilRead("Fetched less than an hour ago");
            Assert.AreEqual(1, List.Count);
            _list["state"] = "stale";
            _list["fetched"] = "2026-12-20T09:30:00+00:00";
            yield return At(HostPage.Models);
            StringAssert.Contains("Fetched 4 days ago. It may be out of date", Read());
        }

        // ------------------------------------------------------------------ spending

        [UnityTest]
        public IEnumerator WhatWasSpentIsShownByKindAndNeverAsOneNumber()
        {
            yield return At(HostPage.Spending);
            foreach (string said in new[] { "Since ImagineVR was opened, for 9 requests", "Confirmed by OpenRouter\n$0.0091", "Worked out from its prices\n$0.0020", "Guessed, and up to $0.0031 more\n$0.0004", "Nobody knows the price\n2 requests",
                "The last thing you asked for: $0.0042 confirmed, $0.0001 guessed, 1 request without a known price. 1 request under way, for $0.012 at most", "There is no limit" })
                StringAssert.Contains(said, Read());
            foreach (string sum in new[] { "0.0115", "0.0111", "0.0095", "0.0043" }) StringAssert.DoesNotContain(sum, Read());

            // it is kept up to date while somebody looks, and only then
            _played.Now(() => _spent.Under("session")["confirmed"] = 0.25);
            yield return UntilRead(@"\$0\.25");
            Screens.Go(HostPage.Home);
            yield return Frames(3);
            int before = _played.Http.To("/control/spending").Count();
            for (int i = 0; i < 20; i++) { _time += 1.0; yield return null; }
            Assert.AreEqual(before, _played.Http.To("/control/spending").Count());

            // a service that was started again has counted from there
            _played.Last.Ended = 1;
            yield return Until(() => _played.Runs.Count == 2 && _host.Service.Choices != null, "another");
            Screens.Go(HostPage.Spending);
            yield return UntilRead("Since the service was last started");
        }

        [UnityTest]
        public IEnumerator ALimitIsSetInDollarsAndSaysHowNearItIs()
        {
            yield return At(HostPage.Spending);
            foreach (string wrong in new[] { "", "much", "1,000", "0", "-2", "2.5.1" })
            {
                Screens.Select(Field);
                yield return Press(Key.Escape);
                if (Screens.Page != HostPage.Spending) { Screens.Go(HostPage.Spending); yield return Frames(2); Screens.Select(Field); }
                yield return Type(wrong);
                yield return Press(Key.Enter);
                StringAssert.IsMatch(wrong == "0" ? "more than nothing" : "That is no amount", Read());
                Assert.IsEmpty(_asked, wrong);
            }
            yield return Press(Key.Escape);
            yield return Type("20000");
            yield return Press(Key.Enter);
            yield return UntilRead("at most 10000, or none");
            Assert.AreEqual(1, _asked.Count);
            Assert.AreSame(Field, Screens.Focus, "it can be put right");
            yield return Press(Key.Escape);
            yield return Type("$2,50");
            yield return Press(Key.Enter);
            yield return UntilRead(@"The limit is \$2\.50, and \$2\.50 of it is left.*applies to the next");
            Assert.AreEqual("{\"ceiling\":2.5,\"revision\":3}", LastAsked);
            StringAssert.DoesNotContain("Only $", Read());
            _played.Now(() => _spent["left"] = 0.4);
            yield return UntilRead(@"Only \$0\.40 is left of the limit of \$2\.50. What could go over it isn't built");
            _played.Now(() => _spent["left"] = 0.0);
            yield return UntilRead(@"The limit of \$2\.50 is reached. Raise it to go on building");
            yield return Choose("No limit");
            yield return UntilRead("There is no limit");
            Assert.AreEqual("{\"ceiling\":null,\"revision\":4}", LastAsked);
        }

        [UnityTest]
        public IEnumerator NothingOfTheSettingsIsCutOffWithTheLongestNamesAndMessages([Values("openrouter", "claude")] string by)
        {
            _choices["by"] = by;
            string name = "A Model With a Remarkably Long Name, Preview of the Year 2026 (experimental)", id = "some-maker/a-model-with-a-remarkably-long-name-2026-preview:extended";
            string[] about = { "Quick, plain worlds. One request to the AI for most things you ask; say \"add detail\" where you want more.", "Detailed things, a dressed place and something to do in it.", "As Balanced, with more things modelled in detail. It takes longer and costs more." };
            foreach (var (each, i) in _choices.Each("presets").Select((each, i) => (each, i))) each["about"] = about[i];
            Dictionary<string, object> gone = Chosen(id, null, Price("1", "5"), true);
            gone["instead"] = Of("{\"id\":\"x/y\",\"name\":\"" + name + "\",\"price\":" + Price("0.1234", "10.5") + ",\"dearer\":null}");
            foreach (string role in new[] { "builder", "modelling", "detail", "characters" }) Models[role] = role == "builder" ? gone : Chosen(id, name, "null", true);
            _choices["problems"] = Of("{\"p\":[" + string.Join(",", new[] { "builder", "detail", "notes" }.Select(r => "{\"field\":\"models." + r + "\",\"code\":\"x\",\"message\":\"This model can't read as much as ImagineVR has to tell it.\"}")) +
                ",{\"field\":\"\",\"code\":\"not_saved\",\"message\":\"These settings could not be saved and last until ImagineVR is closed.\"}]}").Get("p");
            _models.Insert(0, MiniJson.ParseObject(Model(id, name, "{\"in\":12.3456,\"out\":123.4567,\"above\":[{\"tokens\":200000,\"in\":24.6912,\"out\":246.9134}]}", true, "").Replace("\"thinks_first\":false,\"expires\":null", "\"thinks_first\":true,\"expires\":\"2027-01-31\"")));
            (_choices.Under("notes")["model"], _choices.Under("notes")["chosen"]) = (id, true);
            yield return At(HostPage.Choices);
            Assert.IsTrue(There("Detail"), "it isn't folded away when one is chosen");
            Whole("choices: ");
            Models["characters"] = Chosen("near/plain-1", "Plain One", Price("1", "5"), true);
            yield return At(HostPage.Models, "characters");
            yield return Type("remarkably");
            Whole("a model: ");
            StringAssert.Contains("times as much", Read());
            yield return Press(Key.Escape);
            yield return Type("remarkablyremarkablyremarkablyremarkablyremarkablyremarkablyremarkablyremarkably");
            Whole("nothing found: ");

            foreach (string money in new[] { "confirmed", "calculated", "estimated" }) { _spent.Under("session")[money] = 1234.5678; _spent.Under("last_turn")[money] = 0.1234; }
            _spent["notes"] = Of("{\"requests\":12,\"in\":1,\"out\":1,\"confirmed\":0.1234,\"calculated\":0.1234,\"estimated\":0.1234,\"unpriced\":3}");
            _choices["ceiling"] = _spent["ceiling"] = 9999.99;
            _spent["left"] = 0.0;
            _spent["unresolved_at_most"] = 123.4567;
            _spent.Under("under_way")["requests"] = 12.0;
            _spent.Under("under_way")["unpriced"] = 3.0;
            _choices["problems"] = Of("{\"p\":[{\"field\":\"ceiling\",\"code\":\"media_off\",\"message\":\"What pictures and voices cost is not known beforehand, so with a spending limit none are made.\"}]}").Get("p");
            foreach (var size in new[] { new Vector2Int(1280, 720), new Vector2Int(960, 540), new Vector2Int(1440, 1080) })
            {
                yield return At(HostPage.Spending);
                RenderTexture before = _host.Camera.targetTexture;
                _host.Camera.targetTexture = new RenderTexture(size.x, size.y, 24);
                if (before != null) UnityEngine.Object.DestroyImmediate(before);
                yield return Frames(3);
                Whole("spending at " + size + ": ");
                StringAssert.IsMatch(@"(?s)For the notes of sessions: \$0\.1234 confirmed.*counted above", Read());
            }
        }

        [Test]
        public void AmountsAreWrittenAndReadAsTheyAreMeant()
        {
            Assert.AreEqual("$0.00", HostWords.Dollars(0.0));
            Assert.AreEqual("under $0.0001", HostWords.Dollars(0.00001));
            Assert.AreEqual("$0.0004", HostWords.Dollars(0.0004));
            Assert.AreEqual("$1,234.57", HostWords.Dollars(1234.5678));
            Assert.AreEqual("free", HostWords.Price(0.0));
            Assert.AreEqual("not known", HostWords.Price(null));
            foreach (var (text, amount) in new[] { ("2.5", 2.5), (" $ 2,50 ", 2.5), (".5", 0.5), ("10", 10.0), ("0.125", 0.125) })
            {
                Assert.IsTrue(HostWords.Amount(text, out double read), text);
                Assert.AreEqual(amount, read, 1e-9, text);
            }
            foreach (string text in new[] { "", "1,000", "1e3", "NaN", "2.5.", "two", "-1", "99999999999" }) Assert.IsFalse(HostWords.Amount(text, out _), text);
        }
    }
}
