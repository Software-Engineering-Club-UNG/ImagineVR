namespace ImagineVR
{
    /// <summary>What has to be ready before somebody can play, each by itself (docs/desktop-service.md, "How it is").</summary>
    public enum Part { Service, Speech, Provider, Headset }

    /// <summary>How one of them is, in the words of docs/desktop-service.md.</summary>
    public struct Standing
    {
        /// <summary>
        /// Service: `starting` and `failed` before it has said that it listens, then its `state`. Speech: `speech.state`. Provider: `generation.state`.
        /// Headset: `hosting.state`. `absent` where this version has no such thing, and null as long as nothing has been heard of it.
        /// (Three are the app's own: a service that is `starting` with the code `again` fell over before, speech is `fetching` while its files come, and a
        /// provider that is `unknown` with `reading` waits for the Keychain. With `claude_connected` Claude is there, and waits for no wish.)
        /// </summary>
        public string State;
        /// <summary>The `code` or `why` that goes with it.</summary>
        public string Code;
        /// <summary>The sentence that came with it, to be shown as it is, or null.</summary>
        public string Message;
        /// <summary>Trying again may help, with nothing changed. The screen then offers it.</summary>
        public bool Retry;
        /// <summary>Headset: how many seconds ago it was last heard from, if ever.</summary>
        public float? Seen;
    }

    /// <summary>
    /// Where the home screen gets it from. It is asked in every frame, so it answers from what it knows already, and never waits.
    /// </summary>
    public interface IReadiness
    {
        Standing Of(Part part);
        /// <summary>The button beside that part was pressed: set it up, or try it again.</summary>
        void Mend(Part part);
    }

    /// <summary>What a row of the home screen says of a part. The word says it; the mark and the colour only repeat it.</summary>
    public struct Told
    {
        public enum Kind { Absent, Busy, Good, Waiting, Setup, Wrong }

        public Kind Is;
        public string Word, Message, Button;

        /// <summary>How long nothing may be heard of a part before that is said.</summary>
        public const float Patience = 10f;

        public static string Name(Part part) => part == Part.Service ? "Service" : part == Part.Speech ? "Speech" : part == Part.Provider ? "AI provider" : "Headset";

        public static readonly Told Later = As(Kind.Waiting, "Not known yet", "The service has to run first.");

        /// <summary>`waited`: how long nothing has been heard of it.</summary>
        public static Told Of(Part part, Standing s, float waited)
        {
            Told t = Say(part, s, waited);
            if (!string.IsNullOrEmpty(s.Message)) t.Message = s.Message;
            t.Button = t.Is == Kind.Setup ? "Set up" : s.Retry ? "Try again" : null;
            return t;
        }

        static Told As(Kind kind, string word, string message = "") => new Told { Is = kind, Word = word, Message = message };

        static Told Say(Part part, Standing s, float waited)
        {
            if (s.State == null)
                return waited < Patience ? As(Kind.Busy, "Checking", "Waiting for an answer.")
                    : As(Kind.Wrong, "No answer", "Nothing has been heard of it yet. Everything else here still works.");
            if (s.State == "absent") return As(Kind.Absent, "Not in this version");
            switch (part)
            {
                case Part.Service:
                    switch (s.State)
                    {
                        case "starting": return As(Kind.Busy, s.Code == "again" ? "Starting again" : "Starting", "The first start after an installation can take a minute.");
                        // it runs, and that is all: what it still loads, or does without, is told beside it
                        case "loading_speech": case "ready": case "degraded": return As(Kind.Good, "Running", "It runs on this Mac.");
                        case "stopping": return As(Kind.Busy, "Stopping");
                        case "failed": return As(Kind.Wrong, s.Code == "already_running" ? "Already open" : s.Retry ? "Stopped" : "Can't start", "It ended without saying why.");
                    }
                    break;
                case Part.Speech:
                    switch (s.State)
                    {
                        case "loading": return As(Kind.Busy, "Loading", "Typing works already.");
                        case "ready": return As(Kind.Good, "Ready", "What is said in the headset is understood on this Mac.");
                        case "fetching": return As(Kind.Busy, "Downloading", "Its files are on their way.");
                        case "missing": return As(Kind.Setup, "Needs setup", "What it needs has not been downloaded. Typing works without it.");
                        case "failed": return As(Kind.Wrong, "Not working", "Speech can't be understood. Typing works without it.");
                    }
                    break;
                case Part.Provider:
                    switch (s.State)
                    {
                        case "ready": return As(Kind.Good, "Ready to build", "The last request was built.");
                        case "unknown": return s.Code == "reading" ? As(Kind.Busy, "Checking", "Waiting for this Mac's Keychain.") : s.Code == "key_accepted" ? As(Kind.Waiting, "Key accepted", "Key accepted, model selected.") : As(Kind.Waiting, "Not tried yet", "Nothing has been asked of the AI yet.");
                        case "not_ready":
                            switch (s.Code)
                            {
                                case "no_key": return As(Kind.Setup, "Needs setup", "There is no key for it yet.");
                                case "key_rejected": return As(Kind.Setup, "Needs setup", "The key was refused.");
                                case "out_of_credit": return As(Kind.Setup, "Needs setup", "The account has no credit left.");
                                case "claude_off": return As(Kind.Setup, "Switched off", "Claude is switched off.");
                                case "claude_not_listening": return As(Kind.Setup, "Waiting for Claude", "No Claude is connected yet.");
                                case "claude_connected": return As(Kind.Setup, "Tell Claude to build", "Claude is connected and not waiting for wishes.");
                                case "model_unavailable": return As(Kind.Setup, "Needs setup", "The chosen model can't be used.");
                                default: return As(Kind.Wrong, "Not working", "The last request got no answer.");
                            }
                    }
                    break;
                case Part.Headset:
                    switch (s.State)
                    {
                        case "closed": return As(Kind.Absent, "Not connected", "One can connect once you host.");
                        case "waiting": return As(Kind.Waiting, "Waiting", "Open pairing to show an invitation.");
                        case "connected": return As(Kind.Good, "Connected", "The wearer can enter from their headset.");
                        case "active": return As(Kind.Good, "Playing");
                        case "suspended": case "recovering": return As(Kind.Waiting, "Reconnecting");
                        case "open":
                            if (s.Seen == null) return As(Kind.Waiting, "Waiting", "None has connected yet.");
                            return s.Seen < 5f ? As(Kind.Good, "Connected") : As(Kind.Wrong, "Not heard from", "Last heard from " + Ago(s.Seen.Value) + " ago.");
                    }
                    break;
            }
            // a later service may have more to say than this app knows of
            return As(Kind.Waiting, "Not known", "It says \"" + s.State + "\", which this version doesn't know.");
        }

        static string Ago(float seconds) => seconds < 90f ? Fives(seconds) + " seconds" : (int)(seconds / 60f) + " minutes";

        /// <summary>In steps of five, so that the line doesn't change all the time.</summary>
        static int Fives(float seconds) => (int)(seconds / 5f) * 5;
    }
}
