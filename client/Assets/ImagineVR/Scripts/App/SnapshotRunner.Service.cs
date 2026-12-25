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
            public string List = "\"state\":\"fresh\",\"fetched\":\"2026-12-24T09:30:00+00:00\",\"count\":400", Models = Many();
            public string Spent = "\"session\":{\"requests\":0,\"confirmed\":0,\"calculated\":0,\"estimated\":0,\"unpriced\":0},\"last_turn\":null,\"under_way\":{\"requests\":0,\"at_most\":0,\"unpriced\":0},\"unresolved_at_most\":0,\"ceiling\":null,\"left\":null";
            public KeyAnswer Keychain = KeyAnswer.NotThere;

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
                    case "/control/status": return "{\"instance\":\"played\",\"state\":\"ready\",\"speech\":" + Of("speech") + ",\"generation\":{" + Building + "},\"room\":{\"state\":\"closed\"}}";
                    case "speech": case "/control/speech/download": case "/control/speech/cancel": case "/control/speech/check": return "{" + Speech + ",\"download\":{\"from\":\"huggingface.co\",\"licence\":\"MIT\",\"size\":147769510," + Download + "}}";
                    case "/control/key": Building = Later ?? "\"key\":\"set\",\"state\":\"unknown\",\"why\":\"not_asked\",\"message\":\"Nothing has been asked of the AI yet.\""; return "{" + Building + "}";
                    case "/control/key/check": return "{" + Checked + ",\"generation\":{" + Building + "}}";
                    case "/control/settings": return "{\"revision\":1,\"preset\":\"" + Preset + "\",\"ceiling\":" + Ceiling + ",\"models\":{\"builder\":" + Builder + ",\"modelling\":" + Builder.Replace("\"chosen\":true", "\"chosen\":false") +
                        ",\"detail\":" + Detail + ",\"characters\":" + Builder.Replace("\"chosen\":true", "\"chosen\":false") + "},\"problems\":[" + Wrong + "]" + Problems;
                    case "/control/models": case "/control/models/refresh": return "{\"catalogue\":{" + List + "},\"models\":[" + Models + "]}";
                    case "/control/spending": return "{" + Spent + "}";
                    default: return "{}";
                }
            }

            public void Ask(string path, bool post, string body, float seconds, Action<ServiceAnswer> then)
            {
                if (post && path == "/control/settings") Preset = MiniJson.ParseObject(body).Text("preset") ?? Preset;
                if (post && path == "/control/settings" && Refused != null) then(new ServiceAnswer(422, MiniJson.ParseObject("{\"code\":\"refused\",\"message\":\"Nothing was changed.\",\"problems\":[" + Refused + "]}")));
                else then(new ServiceAnswer(200, MiniJson.ParseObject(Of(path))));
            }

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

        static Action<PlayedOne> Unheard(string speech, string download) => p => { p.Speech = speech; p.Download = download; };
        const string NoWeights = "\"state\":\"missing\",\"code\":\"no_weights\",\"message\":\"The files for speech recognition are not on this computer yet.\"";
        const string Gone = "{\"id\":\"lantern/ember-1.0\",\"name\":null,\"chosen\":true,\"context\":null,\"price\":{\"in\":0.25,\"out\":1.25,\"above\":[]},\"state\":\"unusable\",\"why\":\"not_offered\"," +
            "\"instead\":{\"id\":\"anthropic/claude-haiku-5.5\",\"name\":\"Claude Haiku 5.5\",\"price\":{\"in\":0.1,\"out\":0.5,\"above\":[]},\"dearer\":false}}";
        const string Money = "\"session\":{\"requests\":41,\"confirmed\":0.1834,\"calculated\":0.0121,\"estimated\":0.0042,\"unpriced\":2},\"last_turn\":{\"requests\":4,\"confirmed\":0.0142,\"calculated\":0,\"estimated\":0.0008,\"unpriced\":0},\"under_way\":{\"requests\":1,\"at_most\":0.012,\"unpriced\":0},\"unresolved_at_most\":0.0031,";

        static readonly Setup[] AllSetups =
        {
            new Setup("home-first-start", HostPage.Home, p => p.Speech = NoWeights),
            new Setup("home-downloading", HostPage.Home, p => { Unheard(NoWeights, "\"state\":\"running\",\"done\":73000000,\"lacking\":0")(p); Keyed(p); }),
            new Setup("settings-hub", HostPage.Settings, p => { Keyed(p); p.Speech = NoWeights; }),
            new Setup("key-none", HostPage.Key, p => { }),
            new Setup("key-typed", HostPage.Key, p => { }, Types("sk-or-test")),
            new Setup("key-session", HostPage.Key, p => p.Speech = NoWeights, Types("sk-or-test"), Presses("Use for this session")),
            new Setup("key-accepted", HostPage.Key, Checking("accepted", "Key accepted, model selected.", "{\"limit\":20,\"left\":12.5,\"resets\":\"monthly\"}"), Presses("Check the key")),
            new Setup("key-rejected", HostPage.Key, Checking("key_rejected", "The AI provider doesn't accept the key this server has. Put in another one.", "null"), Presses("Check the key")),
            new Setup("key-found-wrong", HostPage.Key, p => { Keyed(p); p.Later = "\"key\":\"set\",\"state\":\"not_ready\",\"why\":\"key_rejected\",\"message\":\"The AI provider doesn't accept the key this server has. Put in another one.\""; }),
            new Setup("key-no-credit", HostPage.Key, Checking("out_of_credit", "The AI account has no credit left, or its key has reached its limit. Add credit or raise the limit, then ask again.", "{\"limit\":5,\"left\":0,\"resets\":\"monthly\"}"), Presses("Check the key")),
            new Setup("key-offline", HostPage.Key, Checking("no_network", "The AI can't be reached. Is this computer on the internet?", "null"), Presses("Check the key")),
            new Setup("key-forget", HostPage.Key, Keyed, Presses("Forget")),
            new Setup("key-replace", HostPage.Key, Keyed, Presses("Replace")),
            new Setup("key-keychain-locked", HostPage.Key, p => p.Keychain = KeyAnswer.Locked, Types("sk-or-test"), Presses("Remember on this Mac")),
            new Setup("key-keychain-none", HostPage.Key, p => p.Keychain = KeyAnswer.Unavailable),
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
            foreach (Setup each in AllSetups)
            {
                if (!all && !new[] { "key-typed", "speech-downloading", "choices-gone", "models-dearer", "spending-limit-near", "settings-hub" }.Contains(each.Name)) continue;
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
