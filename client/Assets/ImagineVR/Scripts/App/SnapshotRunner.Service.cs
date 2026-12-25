using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// Pictures of setting up and of the settings, in the states that somebody can come to. The service is played: it answers at once and out of what
    /// is written here, all of it invented. No process, no network, no Keychain and no key.
    /// </summary>
    public sealed partial class SnapshotRunner
    {
        sealed class PlayedOne : IServiceProcess, IServiceDoor, IKeyStore
        {
            const string Problems = ",\"presets\":[{\"id\":\"fast\",\"about\":\"Quick, plain worlds. One request to the AI for most things you ask; say \\\"add detail\\\" where you want more.\"}," +
                "{\"id\":\"balanced\",\"about\":\"Detailed things, a dressed place and something to do in it.\"},{\"id\":\"quality\",\"about\":\"As Balanced, with more things modelled in detail. It takes longer and costs more.\"}]}";
            public const string Haiku = "{\"id\":\"anthropic/claude-haiku-5.5\",\"name\":\"Claude Haiku 5.5\",\"chosen\":false,\"context\":1000000,\"price\":{\"in\":0.1,\"out\":0.5,\"above\":[]},\"state\":\"offered\",\"why\":null,\"instead\":null}";

            public string Speech = "\"state\":\"ready\",\"copy\":\"app\"", Download = "\"state\":\"none\",\"done\":0,\"lacking\":0";
            public string Building = "\"key\":\"none\",\"state\":\"not_ready\",\"why\":\"no_key\",\"message\":\"There is no key for the AI provider.\"";
            public string Builder = Haiku, Detail = Haiku, Ceiling = "null", Wrong = "";
            public string Checked, Refused, Preset = "balanced";
            public string Later;        // how building is once it has been given a key
            public string By = "openrouter", Claude = "off";
            public bool Movable, NotesOn, VoicesOn = true;
            public string Notes = "\"state\":\"none\"";
            public string List = "\"state\":\"fresh\",\"fetched\":\"2026-12-24T09:30:00+00:00\",\"count\":400", Models = Many();
            public string Spent = "\"session\":{\"requests\":0,\"confirmed\":0,\"calculated\":0,\"estimated\":0,\"unpriced\":0},\"last_turn\":null,\"under_way\":{\"requests\":0,\"at_most\":0,\"unpriced\":0},\"unresolved_at_most\":0,\"ceiling\":null,\"left\":null";
            public KeyAnswer Keychain = KeyAnswer.NotThere;
            /// <summary>The room as its own page is told of it. The status goes on calling it closed, so that no world is made for a picture.</summary>
            public string Room = "\"state\":\"closed\"";
            public string Pairing, Devices = "", Reviews = "", Markers = "", Export = "";

            public string Said => "{\"event\":\"listening\",\"contract\":" + HostService.Contract + ",\"port\":1,\"world\":2,\"pid\":1,\"instance\":\"played\"}";
            public int? Ended { get; private set; }
            public void LetGo() { Ended = 0; }
            public void Kill() { }
            public void Shut() { }

            public KeyAnswer Read(out string key) { key = Keychain == KeyAnswer.Done ? "sk-or-test" : null; return Keychain; }
            public KeyAnswer Keep(string key) => Keychain == KeyAnswer.NotThere ? KeyAnswer.Done : Keychain;
            public KeyAnswer Forget() => Keychain == KeyAnswer.Done ? KeyAnswer.NotThere : Keychain;

            public HostService Service() => new HostService { Start = _ => this, Door = (port, secret) => this, Keys = this, Data = "/Users/ana/service" };

            string Of(string what)
            {
                switch (what)
                {
                    case "/control/status": return "{\"instance\":\"played\",\"state\":\"ready\",\"speech\":" + Of("speech") + ",\"generation\":{" + (By == "claude" ? Built() : Building) + "},\"builder\":{\"by\":\"" + By + "\",\"state\":\"" + Claude + "\"},\"room\":{\"state\":\"closed\"}}";
                    case "speech": case "/control/speech/download": case "/control/speech/cancel": case "/control/speech/check": return "{" + Speech + ",\"download\":{\"from\":\"huggingface.co\",\"licence\":\"MIT\",\"size\":147769510," + Download + "}}";
                    case "/control/key": Building = Later ?? "\"key\":\"set\",\"state\":\"unknown\",\"why\":\"not_asked\",\"message\":\"Nothing has been asked of the AI yet.\""; return "{" + Building + "}";
                    case "/control/key/check": return "{" + Checked + ",\"generation\":{" + Building + "}}";
                    case "/control/settings": return "{\"revision\":1,\"by\":\"" + By + "\",\"preset\":\"" + Preset + "\",\"voices\":" + (VoicesOn ? "true" : "false") + ",\"notes\":{\"on\":" + (NotesOn ? "true" : "false") + ",\"model\":\"anthropic/claude-haiku-5.5\",\"chosen\":false,\"price\":{\"in\":0.1,\"out\":0.5},\"at_most\":" + (By == "claude" ? "null" : "0.0012") + "},\"ceiling\":" + Ceiling + ",\"models\":{\"builder\":" + Builder + ",\"modelling\":" + Builder.Replace("\"chosen\":true", "\"chosen\":false") +
                        ",\"detail\":" + Detail + ",\"characters\":" + Builder.Replace("\"chosen\":true", "\"chosen\":false") + "},\"problems\":[" + Wrong + "]" + Problems;
                    case "/control/claude": return "{\"by\":\"" + By + "\",\"on\":" + (Claude == "off" ? "false" : "true") + ",\"state\":\"" + Claude + "\",\"line\":\"claude mcp add\",\"bundle\":\"/Applications/ImagineVR.app/Contents/Resources/ImagineVR.mcpb\",\"move_first\":" + (Movable ? "true" : "false") +
                        ",\"say\":\"Build for ImagineVR: use only ImagineVR's tools. Read how to build, then wait for wishes and build them one after another until I say stop.\"}";
                    case "/control/models": case "/control/models/refresh": return "{\"catalogue\":{" + List + "},\"models\":[" + Models + "]}";
                    case "/control/spending": return "{" + Spent + "}";
                    case "/control/room": return "{" + Room + "}";
                    case "/control/pairing": case "/control/pairing/open": return "{" + Pairing + "}";
                    case "/control/devices": return "[" + Devices + "]";
                    case "/control/reviews": return "{\"sessions\":[" + Reviews + "],\"more\":0}";
                    case "/control/review": return Reviewed;
                    case "/control/notes": return "{" + Notes + "}";
                    case "/control/review/events": return Events;
                    case "/control/feedback": return "{\"markers\":[" + Markers + "]}";
                    case "/control/export/preview": return "{" + Export + "}";
                    case "/control/export": return "{\"filename\":\"" + Zip + "\",\"path\":\"/Users/ana/service/exports/" + Zip + "\",\"bytes\":48213,\"sha256\":\"3f9a0c51d7e2b864\"}";
                    default: return "{}";
                }
            }

            public void Ask(string path, bool post, string body, float seconds, Action<ServiceAnswer> then)
            {
                if (post && path == "/control/settings") (Preset, By) = (MiniJson.ParseObject(body).Text("preset") ?? Preset, MiniJson.ParseObject(body).Text("by") ?? By);
                if (post && path == "/control/settings" && MiniJson.ParseObject(body).ContainsKey("notes")) NotesOn = MiniJson.ParseObject(body).Yes("notes");
                if (post && path == "/control/settings" && MiniJson.ParseObject(body).ContainsKey("voices")) VoicesOn = MiniJson.ParseObject(body).Yes("voices");
                if (post && path == "/control/claude") Claude = MiniJson.ParseObject(body).Yes("on") ? "waiting" : "off";
                if (post && path == "/control/settings" && Refused != null) then(new ServiceAnswer(422, MiniJson.ParseObject("{\"code\":\"refused\",\"message\":\"Nothing was changed.\",\"problems\":[" + Refused + "]}")));
                else then(Answer(Of(path.Split('?')[0])));
            }

            string Built() => "\"by\":\"claude\",\"key\":\"none\"," + (Claude == "listening" || Claude == "building" ? "\"state\":\"ready\",\"why\":null,\"message\":\"Claude is " + Claude + ".\"" :
                "\"state\":\"not_ready\",\"why\":\"" + (Claude == "off" ? "claude_off\",\"message\":\"Claude is switched off.\"" : "claude_not_listening\",\"message\":\"" + (Claude == "waiting" ? "No Claude is connected yet." : "Claude is connected and not waiting for wishes.") + "\""));

            static ServiceAnswer Answer(string said) => said[0] == '[' ? new ServiceAnswer(200, null, MiniJson.Parse(said) as List<object>) : new ServiceAnswer(200, MiniJson.ParseObject(said));

            static string Many()
            {
                var makers = new[] { "Northwind", "Bluebird", "Harbour", "Juniper", "Lantern" };
                var kinds = new[] { "Swift", "Scholar", "Mason", "Sketch", "Atlas", "Ember", "Willow", "Quill" };
                IEnumerable<string> all = Enumerable.Range(0, 398).Select(i =>
                {
                    string maker = makers[i % 5], kind = kinds[i / 5 % 8], number = (i / 40 + 1) + "." + i % 7;
                    double reads = new[] { 0.05, 0.25, 1.0, 3.0, 0.0, 15.0 }[i % 6];
                    string price = i % 11 == 4 ? "null" : "{\"in\":" + reads.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"out\":" + (reads * 5).ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"above\":[]}";
                    return One(maker.ToLowerInvariant() + "/" + kind.ToLowerInvariant() + "-" + number, maker + " " + kind + " " + number, price, new[] { 32000, 128000, 200000, 1000000 }[i % 4], i % 9 != 7);
                });
                return string.Join(",", new[]
                {
                    One("anthropic/claude-haiku-5.5", "Claude Haiku 5.5", "{\"in\":0.1,\"out\":0.5,\"above\":[]}", 1000000, true),
                    One("some-maker/a-model-with-a-remarkably-long-name-2026-preview", "Some Maker: A Model With a Remarkably Long Name (Preview of 2026)", "{\"in\":1.25,\"out\":10,\"above\":[{\"tokens\":200000,\"in\":2.5,\"out\":15}]}", 1048576, true)
                }.Concat(all));
            }

            static string One(string id, string name, string price, int reads, bool can) => "{\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"price\":" + price + ",\"context\":" + reads +
                ",\"thinks_first\":" + (id.Contains("remarkably") ? "true" : "false") + ",\"expires\":null,\"roles\":" + (can ? "[\"builder\",\"modelling\",\"detail\",\"characters\"]" : "[]") + ",\"why_not\":" + (can ? "null" : "\"batch_only\"") + "}";
        }

        /// <summary>One state: how the service is, where somebody goes, and what they do there.</summary>
        sealed class Setup
        {
            public readonly string Name;
            public readonly HostPage Page;
            public readonly Action<PlayedOne> Is;
            public readonly Action<HostScreens>[] Does;
            public Setup(string name, HostPage page, Action<PlayedOne> how, params Action<HostScreens>[] does) { Name = name; Page = page; Is = how; Does = does; }
        }

        static Action<HostScreens> Presses(string button) => screens =>
        {
            HostButton at = screens.Order.First(each => each.name == button);
            screens.Select(at);
            at.onClick.Invoke();
        };

        static Action<HostScreens> Types(string text) => screens =>
        {
            HostField field = screens.Order.OfType<HostField>().First();
            screens.Select(field);
            field.Set(text);
            field.Changed();
        };

        static Action<HostScreens> Goes(string button) => screens => screens.Select(screens.Order.First(each => each.name == button));

        static void Keyed(PlayedOne p) { p.Keychain = KeyAnswer.Done; p.Building = "\"key\":\"set\",\"state\":\"unknown\",\"why\":\"not_asked\",\"message\":\"Nothing has been asked of the AI yet.\""; }

        static Action<PlayedOne> Checking(string result, string message, string budget) => p =>
        {
            Keyed(p);
            p.Checked = "\"result\":\"" + result + "\",\"message\":\"" + message + "\",\"budget\":" + budget;
        };

        static Action<PlayedOne> Claudes(string state) => p => (p.By, p.Claude) = ("claude", state);

        static Action<PlayedOne> Unheard(string speech, string download) => p => { p.Speech = speech; p.Download = download; };
        const string NoWeights = "\"state\":\"missing\",\"code\":\"no_weights\",\"message\":\"The files for speech recognition are not on this computer yet.\"";
        const string Gone = "{\"id\":\"lantern/ember-1.0\",\"name\":null,\"chosen\":true,\"context\":null,\"price\":{\"in\":0.25,\"out\":1.25,\"above\":[]},\"state\":\"unusable\",\"why\":\"not_offered\"," +
            "\"instead\":{\"id\":\"anthropic/claude-haiku-5.5\",\"name\":\"Claude Haiku 5.5\",\"price\":{\"in\":0.1,\"out\":0.5,\"above\":[]},\"dearer\":false}}";
        const string Money = "\"session\":{\"requests\":41,\"confirmed\":0.1834,\"calculated\":0.0121,\"estimated\":0.0042,\"unpriced\":2},\"last_turn\":{\"requests\":4,\"confirmed\":0.0142,\"calculated\":0,\"estimated\":0.0008,\"unpriced\":0},\"under_way\":{\"requests\":1,\"at_most\":0.012,\"unpriced\":0},\"unresolved_at_most\":0.0031,";

        const string Trace = "5e1f7c0a94d24b6f";
        const string Zip = "ImagineVR-Feedback-" + Trace + "-20261224.zip";

        /// <summary>As a review of twenty minutes might be, with something of everything.</summary>
        const string Reviewed = "{\"session_id\":\"" + Trace + "\",\"ms\":1284000,\"sources\":{\"headset\":1,\"host\":1,\"service\":1},\"events\":4821," +
            "\"wishes\":{\"attempted\":14,\"accepted\":{\"n\":12,\"of\":14,\"unavailable\":0},\"usable\":{\"n\":9,\"of\":14,\"unavailable\":2},\"unverified\":{\"n\":3,\"of\":12,\"unavailable\":0},\"outcomes\":{\"done\":11,\"stopped\":1,\"failed\":2,\"unknown\":0}}," +
            "\"generation\":{\"asked_to_first_token_ms\":{\"n\":12,\"of\":14,\"median_ms\":[1210,1210]},\"asked_to_placed_ms\":{\"n\":12,\"of\":14,\"median_ms\":[2840,2905]},\"asked_to_shown_ms\":{\"n\":11,\"of\":14,\"median_ms\":[2890,3120]},\"asked_to_usable_ms\":{\"n\":0,\"of\":14,\"median_ms\":null}}," +
            "\"actions\":{\"total\":312},\"refused_actions\":{\"n\":7,\"of\":312,\"unavailable\":0},\"corrections\":{\"after_undo\":{\"n\":2,\"of\":14,\"unavailable\":0}},\"saves\":{\"durable\":18,\"failed\":1,\"unknown\":0},\"breaks\":{\"n\":2,\"recovered\":2,\"never_came_back\":0,\"app_left_ms\":1281000}," +
            "\"costs\":{\"confirmed\":0.1834,\"calculated\":0.0121,\"estimated\":0.0042,\"unpriced_requests\":2,\"beside\":1},\"feedback\":{\"markers\":3,\"rated\":1,\"notes\":2,\"partial\":0},\"missing\":{\"sources\":[],\"unreadable_lines\":0,\"unread_files\":0}}";

        static readonly string Events = "{\"session_id\":\"" + Trace + "\",\"total\":431,\"next\":\"200\",\"items\":[" + string.Join(",", Enumerable.Range(0, 40).Select(i => i % 9 == 4
            ? "{\"kind\":\"feedback\",\"id\":\"m" + i + "\",\"ms\":[" + i * 900 + "," + (i * 900 + 40) + "],\"source\":\"" + (i % 2 == 0 ? "headset" : "host") + "\",\"category\":\"incorrect_generation\",\"rating\":" + (i % 2 == 0 ? "4" : "null") + "}"
            : "{\"kind\":\"event\",\"id\":\"e" + i + "\",\"ms\":[" + i * 900 + "," + i * 900 + "],\"role\":\"" + new[] { "headset", "host", "service" }[i % 3] + "\",\"event\":\"" + new[] { "wish_asked", "first_placed", "provider_first_token" }[i % 3] +
                "\",\"request\":\"b7c2" + i + "d09e\",\"error\":" + (i % 11 == 3 ? "true" : "false") + ",\"slow\":" + (i % 7 == 2 ? "true" : "false") + "}")) + "]}";

        static string Noted(string title, string weight, string area, int seen, int times, int first, int last, string what, string likely, string next) =>
            "{\"title\":\"" + title + "\",\"weight\":\"" + weight + "\",\"area\":\"" + area + "\",\"seen\":" + seen + ",\"of\":5,\"times\":" + times + ",\"first_ms\":" + first + ",\"last_ms\":" + last +
            ",\"what\":\"" + what + "\",\"likely\":" + (likely == null ? "null" : "\"" + likely + "\"") + ",\"next\":" + (next == null ? "null" : "\"" + next + "\"") + ",\"evidence\":[\"e12\",\"e18\"]}";
        const string By = "\"session_id\":\"" + Trace + "\",\"state\":\"made\",\"by\":\"openrouter\",\"model\":\"anthropic/claude-haiku-5.5\",\"cost\":0.0008,\"why\":null,\"words\":false,\"liked\":2,\"page\":\"# Session\",\"notes\":[";
        static readonly string Three = By + Noted("A save was not written", "stopped", "saves", 1, 1, 902000, 902000, "The world could not be saved after the boat was added, and the session ended soon after.", null, "Read what the headset says of the save's place on its disk.") + "," +
            Noted("The door was there four seconds before it could be opened", "hurts", "hands and use", 3, 3, 184000, 188200, "Three tries were refused with not_ready before one worked.", "The door is shown when it is placed and not when it is ready.", "Compare first_shown and usable for that wish.") + "," +
            Noted("Frames came late while the forest grew", "odd", "frame rate", 2, 6, 60000, 95000, "Six samples in a row had more than ten slow frames.", null, null) + "]";
        static readonly string Longest = By + string.Join(",", Enumerable.Range(0, 5).Select(i => Noted("The bridge that was wished for over the river stood there for a long while before anybody could walk over it, and then fell", "hurts", "hands and use", 3, 12, 184000, 1188200,
            string.Concat(Enumerable.Repeat("It was refused again and again while it could be seen. ", 5)).Trim(), string.Concat(Enumerable.Repeat("It is shown when it is placed and not when it is ready. ", 5)).Trim(), string.Concat(Enumerable.Repeat("Compare first_shown and usable for that wish, and look at joints. ", 4)).Trim()))) + "]";

        static Action<PlayedOne> Noting(string notes, bool on = true) => p => { Keyed(p); p.Reviews = Sessions(8).Replace("\"now\":true", "\"now\":false"); p.Notes = notes; p.NotesOn = on; };

        static string Sessions(int many) => string.Join(",", Enumerable.Range(0, many).Select(i => "{\"session_id\":\"" + (i == 0 ? Trace : (i + 10) + Trace.Substring(2)) + "\",\"began_utc_ms\":" + (1798146000000L - i * 7500000L) + ",\"notes\":" + (i % 3 == 1 ? "true" : "false") + ",\"ms\":" + (i == 2 ? "null" : (1284000 - i * 90000).ToString()) + ",\"markers\":" + i % 4 + ",\"now\":" + (i == 0 ? "true" : "false") + "}"));

        const string Previewed = "\"session_id\":\"" + Trace + "\",\"export_mode\":\"redacted\",\"mac_only\":false,\"included_files\":[\"README.txt\",\"summary.txt\",\"manifest.json\",\"timeline.json\",\"performance.json\",\"usage.json\",\"feedback.json\"," +
            "\"diagnostics/service/trace-" + Trace + "-service-0b6e31f2c98a7d54.ndjson\",\"diagnostics/host/trace-" + Trace + "-host-7d20c4a1e93b5f68.ndjson\",\"diagnostics/headset/trace-" + Trace + "-headset-c51f0e8b2a6d9743.ndjson\"]," +
            "\"excluded_categories\":[\"raw_audio\",\"camera_frames\",\"saves\",\"credentials\",\"pairing_invitations\",\"unrelated_folders\",\"research_transcripts\",\"feedback_notes\"],\"estimated_bytes\":1948213,\"research_available\":false";

        static Action<PlayedOne> Rooming(string room) => p => { Keyed(p); p.Room = room; };
        const string Waits = "\"state\":\"waiting\",\"advertised\":\"on\",\"alias\":\"ImagineVR K7Q2\"";

        /// <summary>A code that no camera could read: only the look of one, 37 a side.</summary>
        static void Invites(PlayedOne p)
        {
            Rooming(Waits)(p);
            bool Eye(int x, int y) => x >= 0 && y >= 0 && x < 7 && y < 7 && (x == 0 || y == 0 || x == 6 || y == 6 || x > 1 && x < 5 && y > 1 && y < 5);
            bool Dark(int x, int y) => x < 8 && y < 8 ? Eye(x, y) : x > 28 && y < 8 ? Eye(x - 30, y) : x < 8 && y > 28 ? Eye(x, y - 30) : (x * 7 + y * 13 + x * y * 5) % 11 < 5;
            p.Pairing = "\"code\":\"061729\",\"left_ms\":174000,\"asking\":[\"Q3S7\"],\"qr\":[" +
                string.Join(",", Enumerable.Range(0, 37).Select(y => "\"" + string.Concat(Enumerable.Range(0, 37).Select(x => Dark(x, y) ? '1' : '0')) + "\"")) + "]";
        }

        const string Active = "\"state\":\"active\",\"label\":\"Q3S7\",\"research\":{\"enabled\":true,\"version\":2},\"save\":{\"state\":";

        static readonly Setup[] AllSetups =
        {
            new Setup("hosting-waiting", HostPage.Hosting, Rooming(Waits)),
            new Setup("hosting-no-permission", HostPage.Hosting, Rooming(Waits.Replace("\"on\"", "\"denied\""))),
            new Setup("hosting-code", HostPage.Hosting, Invites, Presses("Pair a headset")),
            new Setup("hosting-code-large", HostPage.Hosting, Invites, Presses("Pair a headset"), Presses("Enlarge QR")),
            new Setup("hosting-connected", HostPage.Hosting, Rooming("\"state\":\"connected\",\"label\":\"Q3S7\"")),
            new Setup("hosting-active", HostPage.Hosting, Rooming(Active + "\"saved\",\"ago_ms\":21000}")),
            new Setup("hosting-save-failed", HostPage.Hosting, Rooming(Active + "\"unsaved\",\"ago_ms\":260000,\"code\":\"not_whole\"}")),
            new Setup("hosting-reconnecting", HostPage.Hosting, Rooming("\"state\":\"suspended\",\"label\":\"Q3S7\",\"left_ms\":94000,\"save\":{\"state\":\"interrupted\"}")),
            new Setup("hosting-end", HostPage.Hosting, Rooming(Active + "\"saved\",\"ago_ms\":21000}"), Presses("End session")),
            new Setup("hosting-ending", HostPage.Hosting, Rooming("\"state\":\"ending\",\"label\":\"Q3S7\",\"save\":{\"state\":\"pending\"}")),
            new Setup("hosting-devices", HostPage.Hosting, p => { Rooming(Waits)(p); p.Devices = string.Join(",", Enumerable.Range(1, 6).Select(i => "{\"device\":\"d" + i + "\",\"label\":\"Q3S" + i + "\",\"here\":" + (i == 1 ? "true" : "false") + "}")); }, Presses("Remembered headsets")),
            new Setup("review", HostPage.Review, Noting(Three)),
            new Setup("review-second-note", HostPage.Review, Noting(Three), screens => ((ReviewSheet)screens.Sheet(HostPage.Review)).Marks(1)),
            new Setup("review-longest", HostPage.Review, Noting(Longest)),
            new Setup("review-to-its-place", HostPage.Review, Noting(Three), Presses("In the timeline")),
            new Setup("review-copied", HostPage.Review, Noting(Three), Presses("Copy for an agent")),
            new Setup("review-without-ai", HostPage.Review, Noting(By.Replace("\"why\":null", "\"why\":\"limit\"").Replace("openrouter", "nobody").Replace("0.0008", "0") + "{\"title\":\"Something done by hand was refused: it was not there any more\",\"weight\":\"hurts\",\"area\":\"hands and use\",\"seen\":3,\"of\":5,\"times\":3,\"first_ms\":184000,\"last_ms\":188200,\"measured\":\"3 times, first at 3:04.\",\"what\":null,\"likely\":null,\"next\":null,\"evidence\":[\"e12\"]}]")),
            new Setup("review-calm", HostPage.Review, Noting(By.Replace("openrouter", "nobody").Replace("0.0008", "0") + "]")),
            new Setup("review-no-notes", HostPage.Review, Noting("\"state\":\"none\"")),
            new Setup("review-no-notes-off", HostPage.Review, Noting("\"state\":\"none\"", false)),
            new Setup("review-making", HostPage.Review, Noting("\"state\":\"making\"")),
            new Setup("review-going-on", HostPage.Review, p => { Keyed(p); p.Reviews = Sessions(8); }),
            new Setup("review-overview", HostPage.Review, Noting(Three), Presses("Overview")),
            new Setup("review-timeline", HostPage.Review, p => { Keyed(p); p.Reviews = Sessions(8); }, Presses("Timeline")),
            new Setup("feedback-markers", HostPage.Feedback, p => { Keyed(p); p.Markers = string.Join(",", new[] { "bug", "incorrect_generation", "confusing_instructions", "liked", "difficult_interaction", "voice_recognition", "idea" }.Select((c, i) => "{\"category\":\"" + c + "\",\"source\":\"" + (i % 2 == 0 ? "headset" : "host") + "\",\"revision\":" + (i * 37 + 4) + "}")); }),
            new Setup("export", HostPage.Export, p => { Keyed(p); p.Reviews = Sessions(8); p.Export = Previewed; }),
            new Setup("export-made", HostPage.Export, p => { Keyed(p); p.Reviews = Sessions(8); p.Export = Previewed; }, Presses("Create export")),
            new Setup("home-first-start", HostPage.Home, p => p.Speech = NoWeights),
            new Setup("home-downloading", HostPage.Home, p => { Unheard(NoWeights, "\"state\":\"running\",\"done\":73000000,\"lacking\":0")(p); Keyed(p); }),
            new Setup("settings-hub", HostPage.Settings, p => { Keyed(p); p.Speech = NoWeights; }),
            new Setup("key-none", HostPage.Builder, p => { }),
            new Setup("key-typed", HostPage.Builder, p => { }, Types("sk-or-test")),
            new Setup("key-session", HostPage.Builder, p => p.Speech = NoWeights, Types("sk-or-test"), Presses("Use for this session")),
            new Setup("key-accepted", HostPage.Builder, Checking("accepted", "Key accepted, model selected.", "{\"limit\":20,\"left\":12.5,\"resets\":\"monthly\"}"), Presses("Check the key")),
            new Setup("key-rejected", HostPage.Builder, Checking("key_rejected", "The AI provider doesn't accept the key this server has. Put in another one.", "null"), Presses("Check the key")),
            new Setup("key-found-wrong", HostPage.Builder, p => { Keyed(p); p.Later = "\"key\":\"set\",\"state\":\"not_ready\",\"why\":\"key_rejected\",\"message\":\"The AI provider doesn't accept the key this server has. Put in another one.\""; }),
            new Setup("key-no-credit", HostPage.Builder, Checking("out_of_credit", "The AI account has no credit left, or its key has reached its limit. Add credit or raise the limit, then ask again.", "{\"limit\":5,\"left\":0,\"resets\":\"monthly\"}"), Presses("Check the key")),
            new Setup("key-offline", HostPage.Builder, Checking("no_network", "The AI can't be reached. Is this computer on the internet?", "null"), Presses("Check the key")),
            new Setup("key-forget", HostPage.Builder, Keyed, Presses("Forget")),
            new Setup("key-replace", HostPage.Builder, Keyed, Presses("Replace")),
            new Setup("key-keychain-locked", HostPage.Builder, p => p.Keychain = KeyAnswer.Locked, Types("sk-or-test"), Presses("Remember on this Mac")),
            new Setup("key-keychain-none", HostPage.Builder, p => p.Keychain = KeyAnswer.Unavailable),
            new Setup("claude-off", HostPage.Builder, p => { }, Presses("Claude")),
            new Setup("claude-waiting", HostPage.Builder, Claudes("off"), Presses("Switch on")),
            new Setup("claude-line-copied", HostPage.Builder, Claudes("waiting"), Presses("Copy the line for Claude Code")),
            new Setup("claude-connected", HostPage.Builder, Claudes("connected")),
            new Setup("claude-listening", HostPage.Builder, Claudes("listening")),
            new Setup("claude-building", HostPage.Builder, Claudes("building")),
            new Setup("claude-move-first", HostPage.Builder, p => { Claudes("off")(p); p.Movable = true; }),
            new Setup("claude-home", HostPage.Home, Claudes("connected")),
            new Setup("claude-home-ready", HostPage.Home, Claudes("listening")),
            new Setup("claude-settings", HostPage.Settings, Claudes("listening")),
            new Setup("claude-spending", HostPage.Spending, Claudes("listening")),
            new Setup("claude-choices", HostPage.Choices, Claudes("listening")),
            new Setup("speech-missing", HostPage.Speech, p => p.Speech = NoWeights),
            new Setup("speech-downloading", HostPage.Speech, Unheard(NoWeights, "\"state\":\"running\",\"done\":73000000,\"lacking\":0")),
            new Setup("speech-broken-off", HostPage.Speech, Unheard(NoWeights, "\"state\":\"failed\",\"code\":\"source_down\",\"message\":\"The download of the speech recognition files broke off. Try again to go on from there.\",\"done\":90000000,\"lacking\":0")),
            new Setup("speech-no-room", HostPage.Speech, Unheard(NoWeights, "\"state\":\"none\",\"done\":0,\"lacking\":121000000")),
            new Setup("speech-trying-it", HostPage.Speech, Unheard(NoWeights, "\"state\":\"checking\",\"done\":147769510,\"lacking\":0")),
            new Setup("speech-damaged", HostPage.Speech, Unheard("\"state\":\"missing\",\"code\":\"damaged\",\"message\":\"The files for speech recognition on this computer are damaged or not all there. Download them again.\"", "\"state\":\"none\",\"done\":0,\"lacking\":0")),
            new Setup("speech-failed", HostPage.Speech, Unheard("\"state\":\"failed\",\"code\":\"load_failed\",\"message\":\"The files for speech recognition are there and could not be opened. Try again.\"", "\"state\":\"none\",\"done\":0,\"lacking\":0")),
            new Setup("speech-ready", HostPage.Speech, p => { }),
            new Setup("choices", HostPage.Choices, Keyed),
            new Setup("choices-other-models", HostPage.Choices, p => p.Detail = PlayedOne.Haiku.Replace("Claude Haiku 5.5", "Northwind Mason 2.1").Replace("\"chosen\":false", "\"chosen\":true"), Presses("Fast")),
            new Setup("choices-gone", HostPage.Choices, p => { p.Builder = Gone; p.Wrong = "{\"field\":\"models.builder\",\"code\":\"not_offered\",\"message\":\"OpenRouter doesn't offer this model any more.\"}"; }),
            new Setup("choices-price-unknown", HostPage.Choices, p => { p.Ceiling = "5"; p.Builder = PlayedOne.Haiku.Replace("{\"in\":0.1,\"out\":0.5,\"above\":[]}", "null"); p.Wrong = "{\"field\":\"models.builder\",\"code\":\"price_unknown\",\"message\":\"Nobody has said what this model costs, so with a spending limit it is not asked.\"}"; }),
            new Setup("models", HostPage.Models, Keyed),
            new Setup("models-dearer", HostPage.Models, Keyed, Types("remarkably"), Goes("The list")),
            new Setup("models-price-unknown", HostPage.Models, Keyed, Types("lantern swift 1.4"), Goes("The list")),
            new Setup("models-cannot-be-used", HostPage.Models, Keyed, Types("harbour scholar 1.0"), Goes("The list")),
            new Setup("models-many", HostPage.Models, Keyed, Types("scholar"), Goes("The list")),
            new Setup("models-nothing-found", HostPage.Models, Keyed, Types("no such model")),
            new Setup("models-gone", HostPage.Models, p => { p.Builder = Gone; p.List = p.List.Replace("fresh", "stale").Replace("12-24", "12-19"); p.Wrong = "{\"field\":\"models.builder\",\"code\":\"not_offered\",\"message\":\"OpenRouter doesn't offer this model any more.\"}"; }),
            new Setup("models-none", HostPage.Models, p => { p.List = "\"state\":\"none\",\"fetched\":null,\"count\":0"; p.Models = ""; }, Presses("Fetch the list")),
            new Setup("spending-nothing-yet", HostPage.Spending, Keyed),
            new Setup("spending", HostPage.Spending, p => p.Spent = Money + "\"ceiling\":5,\"left\":4.8003"),
            new Setup("spending-limit-near", HostPage.Spending, p => p.Spent = Money + "\"ceiling\":0.25,\"left\":0.0372"),
            new Setup("spending-limit-reached", HostPage.Spending, p => p.Spent = Money + "\"ceiling\":0.2,\"left\":0"),
            new Setup("spending-refused", HostPage.Spending, p => { p.Spent = Money + "\"ceiling\":null,\"left\":null"; p.Refused = "{\"field\":\"ceiling\",\"code\":\"not_an_amount\",\"message\":\"The limit is an amount in US dollars, at most 10000, or none.\"}"; }, Types("20000"), Presses("Set the limit")),
            new Setup("review-empty", HostPage.Review, Keyed),
            new Setup("feedback-ready", HostPage.Feedback, Keyed),
            new Setup("export-empty", HostPage.Export, Keyed),
            new Setup("watch-host-only", HostPage.Watch, Keyed),
        };

        /// <summary>Every state in the smallest window, and one of each page in the others.</summary>
        IEnumerator Setups(string at, bool all)
        {
            Func<HostService> made = HostApp.Made;
            HostWords.Today = () => new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
            HostWords.Here = at => at;
            foreach (Setup each in AllSetups)
            {
                if (!all && !new[] { "key-typed", "claude-line-copied", "speech-downloading", "choices-gone", "models-dearer", "spending-limit-near", "settings-hub", "hosting-code", "hosting-active", "review", "review-timeline", "feedback-markers", "export-made", "watch-host-only" }.Contains(each.Name)) continue;
                var played = new PlayedOne();
                each.Is(played);
                HostApp.Made = played.Service;
                HostApp host = Open();
                float wait = Time.realtimeSinceStartup + 0.4f;       // (the Keychain is asked on another thread)
                while (Time.realtimeSinceStartup < wait) { _hostTime += 0.05; yield return null; }
                if (each.Page == HostPage.Models) host.Screens.Models("builder");
                else host.Screens.Go(each.Page);
                foreach (Action<HostScreens> does in each.Does)
                {
                    for (int i = 0; i < 6; i++) { _hostTime += 0.05; yield return null; }
                    does(host.Screens);
                }
                wait = Time.realtimeSinceStartup + 0.2f;
                while (Time.realtimeSinceStartup < wait) { _hostTime += 0.05; yield return null; }
                yield return Picture(host, at + each.Name, _hostTime);
                yield return Close(host);
            }
            HostApp.Made = made;
        }
    }
}
