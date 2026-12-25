using System;
using System.Collections.Generic;
using System.Linq;

namespace ImagineVR
{
    /// <summary>One of the models that the provider offers, as docs/desktop-service.md has them. Prices are in US dollars for a million tokens, and null is not known.</summary>
    public sealed class HostModel
    {
        public readonly string Id, Name, WhyNot, Expires;
        public readonly double? In, Out, Context;
        public readonly bool ThinksFirst, Recommended;
        public readonly IReadOnlyList<Dictionary<string, object>> Above;
        readonly string[] _roles;
        readonly string _found;

        public HostModel(Dictionary<string, object> said)
        {
            Id = said.Text("id") ?? "";
            Name = said.Text("name") ?? Id;
            WhyNot = said.Text("why_not");
            Expires = said.Text("expires");
            Dictionary<string, object> price = said.Under("price");
            In = price.Number("in");
            Out = price.Number("out");
            Above = price.Each("above").ToArray();
            Context = said.Number("context");
            ThinksFirst = said.Yes("thinks_first");
            Recommended = said.Yes("recommended");
            _roles = said.Get("roles") is List<object> roles ? roles.OfType<string>().ToArray() : new string[0];
            _found = (Name + " " + Id).ToLowerInvariant();
        }

        public bool For(string role) => Array.IndexOf(_roles, role == ChoicesSheet.Notes ? "characters" : role) >= 0;        // (notes are as little to write as what a character says)

        /// <summary>What a build costs with it, more or less, to compare two: it reads some ten times what it writes (offered.py). Null: nobody knows.</summary>
        public double? Worth => WorthOf(In, Out);
        public static double? WorthOf(double? reads, double? writes) => 10.0 * reads + writes;

        /// <summary>Every one of these words is in its name.</summary>
        public bool Has(string[] words)
        {
            foreach (string word in words) if (_found.IndexOf(word, StringComparison.Ordinal) < 0) return false;
            return true;
        }
    }

    /// <summary>What the setup and the settings ask of the service. None of it costs anything, and all of it is asked because somebody is looking or pressed something.</summary>
    public sealed partial class HostService
    {
        /// <summary>Goes up whenever something is known that wasn't before, so that a page is laid out anew only then.</summary>
        public int News { get; private set; }

        /// <summary>What is chosen, as `/control/settings` has it, or null as long as that is not known.</summary>
        public Dictionary<string, object> Choices { get; private set; }
        /// <summary>The list of models, or null as long as it hasn't been asked for, and how old it is.</summary>
        public IReadOnlyList<HostModel> Models { get; private set; }
        public Dictionary<string, object> Catalogue { get; private set; }
        /// <summary>What was spent since this service was started, as `/control/spending` has it.</summary>
        public Dictionary<string, object> Spent { get; private set; }

        public Dictionary<string, object> Speech => Known.Under("speech");
        public Dictionary<string, object> Building => Known.Under("generation");

        void Up()
        {
            GiveKey();
            ReadChoices();
        }

        void Down()
        {
            Key = KeyPlace.None;
            Choices = Catalogue = Spent = Claude = null;
            Models = null;
            News++;
        }

        /// <summary>A part of the status that came as an answer to something else.</summary>
        void Heard(string part, ServiceAnswer answer)
        {
            if (answer.Good && _status != null) _status[part] = answer.Said;
            _ask = _now;
            News++;
        }

        // ------------------------------------------------------------------ speech

        /// <summary>Begins to fetch the weights for speech, or goes on with it. Only because somebody pressed for it.</summary>
        public void FetchSpeech(Action<ServiceAnswer> then) => OfSpeech("download", 30f, then);
        /// <summary>Stops that, and removes what came.</summary>
        public void StopFetching(Action<ServiceAnswer> then) => OfSpeech("cancel", 30f, then);
        public void TrySpeech(Action<ServiceAnswer> then) => OfSpeech("check", 90f, then);

        void OfSpeech(string what, float seconds, Action<ServiceAnswer> then)
        {
            Ask("/control/speech/" + what, true, null, seconds, answer =>
            {
                Heard("speech", answer);
                then?.Invoke(answer);
            });
        }

        // ------------------------------------------------------------------ what is chosen, offered and spent

        public void ReadChoices()
        {
            Ask("/control/settings", false, null, 10f, answer =>
            {
                if (answer.Good) Choices = answer.Said;
                News++;
            });
        }

        /// <summary>
        /// Changes what is given and nothing else. If somebody else has changed the settings since they were read, nothing is changed, they are read again,
        /// and `then` is told.
        /// </summary>
        public void Choose(Dictionary<string, object> what, Action<ServiceAnswer> then)
        {
            if (Choices.Number("revision") is double seen) what["revision"] = seen;
            Ask("/control/settings", true, what, 15f, answer =>
            {
                if (answer.Good) Choices = answer.Said;
                else ReadChoices();
                Heard("", ServiceAnswer.Lost);
                then(answer);
            });
        }

        // ------------------------------------------------------------------ Claude, who may build in the place of OpenRouter (#325)

        /// <summary>It is Claude who is chosen. Whether it is let in is another matter.</summary>
        public bool ByClaude => Choices.Text("by") == "claude";
        /// <summary>How it stands, as the last status had it, or null.</summary>
        public string ClaudeIs => Known.Under("builder").Text("state");
        /// <summary>The same with what it takes to let it in, as `/control/claude` has it, or null as long as nobody has asked.</summary>
        public Dictionary<string, object> Claude { get; private set; }

        public void ReadClaude() => OfClaude(null, null);
        /// <summary>Opens its door, or shuts it at once, also halfway through a wish. Only because somebody pressed for it.</summary>
        public void LetClaudeIn(bool on, Action<ServiceAnswer> then) => OfClaude(new Dictionary<string, object> { ["on"] = on }, then);

        void OfClaude(Dictionary<string, object> said, Action<ServiceAnswer> then)
        {
            Ask("/control/claude", said != null, said, 10f, answer =>
            {
                if (answer.Good)
                {
                    bool news = Claude.Text("state") != answer.Said.Text("state") || Claude.Text("line") != answer.Said.Text("line");
                    Claude = answer.Said;
                    if (news) Heard("", ServiceAnswer.Lost);        // the other pages go by the status
                }
                then?.Invoke(answer);
            });
        }

        public void ReadModels() => OfModels("/control/models", false, 15f, null);
        /// <summary>Has the list fetched from the provider, which is free and takes no key.</summary>
        public void FetchModels(Action<ServiceAnswer> then) => OfModels("/control/models/refresh", true, 60f, then);

        void OfModels(string path, bool post, float seconds, Action<ServiceAnswer> then)
        {
            Ask(path, post, null, seconds, answer =>
            {
                if (answer.Good)
                {
                    Catalogue = answer.Said.Under("catalogue");
                    Models = answer.Said.Each("models").Select(each => new HostModel(each)).ToArray();
                }
                if (post) ReadChoices();        // a price may be known now, or a model be gone
                News++;
                then?.Invoke(answer);
            });
        }

        public void ReadSpending()
        {
            Ask("/control/spending", false, null, 10f, answer =>
            {
                if (answer.Good) Spent = answer.Said;
                News++;
            });
        }

        // ------------------------------------------------------------------ research, feedback, review and export (#306 #308 #309 #310)

        public void DeleteResearch(Action<ServiceAnswer> then) =>
            Ask("/control/research/delete", true, null, 10f, answer => then?.Invoke(answer));

        public void ListFeedback(string sessionId, Action<ServiceAnswer> then) =>
            Ask("/control/feedback" + (string.IsNullOrEmpty(sessionId) ? "" : "?session_id=" + Uri.EscapeDataString(sessionId)), false, null, 10f, answer => then?.Invoke(answer));

        public void RecordFeedback(Dictionary<string, object> payload, Action<ServiceAnswer> then) =>
            Ask("/control/feedback", true, payload, 15f, answer => then?.Invoke(answer));

        public void ReadReviews(Action<ServiceAnswer> then) =>
            Ask("/control/reviews", false, null, 15f, answer => then?.Invoke(answer));

        public void ReadReview(string sessionId, Action<ServiceAnswer> then) =>
            Ask("/control/review" + (string.IsNullOrEmpty(sessionId) ? "" : "?session=" + Uri.EscapeDataString(sessionId)), false, null, 30f, answer => then?.Invoke(answer));

        public void ReadReviewEvents(string sessionId, string show, string after, bool includeResearch, bool includeNotes, Action<ServiceAnswer> then, string at = null)
        {
            var query = new List<string>();
            if (!string.IsNullOrEmpty(sessionId)) query.Add("session=" + Uri.EscapeDataString(sessionId));
            if (!string.IsNullOrEmpty(show)) query.Add("show=" + Uri.EscapeDataString(show));
            if (!string.IsNullOrEmpty(after)) query.Add("after=" + Uri.EscapeDataString(after));
            else if (!string.IsNullOrEmpty(at)) query.Add("at=" + Uri.EscapeDataString(at));
            if (includeResearch) query.Add("include_research=1");
            if (includeNotes) query.Add("include_notes=1");
            Ask("/control/review/events" + (query.Count > 0 ? "?" + string.Join("&", query) : ""), false, null, 30f, answer => then?.Invoke(answer));
        }

        /// <summary>The notes of that session (#324), if there are any. This only reads them.</summary>
        public void ReadNotes(string sessionId, Action<ServiceAnswer> then) => Ask("/control/notes?session_id=" + Uri.EscapeDataString(sessionId), false, null, 15f, then);
        /// <summary>Has them made, or made again. With the switch on that asks an AI once, so it is only done because somebody pressed for it.</summary>
        public void MakeNotes(string sessionId, Action<ServiceAnswer> then) => Ask("/control/notes", true, new Dictionary<string, object> { ["session_id"] = sessionId }, 15f, then);

        /// <summary>Whether an AI is asked for notes after each session, or null as long as that isn't known.</summary>
        public bool? NotesByAi => Choices.Under("notes") is Dictionary<string, object> notes ? notes.Yes("on") : (bool?)null;
        /// <summary>What that may cost, which is beside every place where it is switched on.</summary>
        public string NotesCost => ByClaude ? "No bill: it uses your Claude plan." : Choices.Under("notes").Number("at_most") is double most ? "At most " + HostWords.Dollars(most) + " for each session." : "What it costs isn't known.";
        public void SwitchNotes(Action<ServiceAnswer> then) => Choose(new Dictionary<string, object> { ["notes"] = NotesByAi != true }, then);

        /// <summary>Whether characters speak with this Mac's own voices, or null as long as that isn't known.</summary>
        public bool? CharacterVoices => Choices != null && Choices.ContainsKey("voices") ? Choices.Yes("voices") : (bool?)null;
        public void SwitchVoices(Action<ServiceAnswer> then) => Choose(new Dictionary<string, object> { ["voices"] = CharacterVoices != true }, then);

        public void PreviewExport(string sessionId, bool includeResearch, bool includeNotes, Action<ServiceAnswer> then)
        {
            var query = new List<string>();
            if (!string.IsNullOrEmpty(sessionId)) query.Add("session_id=" + Uri.EscapeDataString(sessionId));
            if (includeResearch) query.Add("include_research=1");
            if (includeNotes) query.Add("include_notes=1");
            Ask("/control/export/preview" + (query.Count > 0 ? "?" + string.Join("&", query) : ""), false, null, 20f, answer => then?.Invoke(answer));
        }

        public void CreateExport(string sessionId, bool includeResearch, bool includeNotes, Action<ServiceAnswer> then)
        {
            var body = new Dictionary<string, object> { ["include_research"] = includeResearch, ["include_notes"] = includeNotes };
            if (!string.IsNullOrEmpty(sessionId)) body["session_id"] = sessionId;
            Ask("/control/export", true, body, 60f, answer => then?.Invoke(answer));
        }

        public void DeleteExport(string filename, Action<ServiceAnswer> then) =>
            Ask("/control/export/delete", true, new Dictionary<string, object> { ["filename"] = filename }, 15f, answer => then?.Invoke(answer));
    }
}
