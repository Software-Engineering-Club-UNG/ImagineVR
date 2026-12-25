using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace ImagineVR
{
    /// <summary>
    /// What is heard of what somebody says: for who plays alone, and in a headset of the Mac's world. The lines of a story are heard in the order they were said and one at
    /// a time, whatever order their voices come in: a line has its place from the moment it is said, before its voice is asked for, and a voice that does not come is waited
    /// for only so long. Nothing else waits: the words are up at once, the world goes on, and what someone calls out in passing (Chatter) is heard as soon as it is there.
    /// </summary>
    public sealed class Lines : MonoBehaviour
    {
        /// <summary>A line of a story, from when it is said until it has been heard.</summary>
        public sealed class Line
        {
            internal string Text;
            internal Transform Speaker;
            internal bool Placed;           // said by someone who stands somewhere, not by the narrator
            internal Vector3 At;            // where they stand, or stood before they went
            internal float SaidAt, DueAt = -1f;
            internal AudioClip Clip;
            internal bool Unvoiced, Babbled;
            /// <summary>It was heard or given up, or went with its scene: a voice that comes for it now is not wanted.</summary>
            public bool Over { get; internal set; }
        }

        /// <summary>Asks for the voice of a line, `text` in the voice of that name, and says where it is to be had: null when there is nothing that can speak.</summary>
        public Func<string, string, Action<string>, IEnumerator> Asks = Nobody;
        /// <summary>Gets what is to be heard there, or null, in so many seconds, and as long as it is wanted: else nobody is told.</summary>
        public Func<string, int, Func<bool>, Action<AudioClip>, IEnumerator> Gets = Fetch;
        /// <summary>The world that is heard, of those that it was told of (`Of`).</summary>
        public Func<World> Where = () => null;

        /// <summary>Seconds a line's voice may take from when it was said, and how many it is given at least once its turn has come.</summary>
        public float VoiceWait = 8f, VoiceTurnWait = 3f;
        /// <summary>The most lines that wait to be heard, or a rule that keeps on talking would be heard ever later. Any more are only read.</summary>
        const int MostLines = 12;
        const float Breath = 0.2f;      // between one line and the next

        readonly List<Line> _said = new List<Line>();
        readonly List<GameObject> _speeches = new List<GameObject>();    // characters' voices, each a thing of its own where they stand
        AudioSource _heard;             // the line being heard now
        AudioSource _builder;           // the builder's own voice
        float _breathUntil;

        /// <summary>Goes up whenever what is being said is cut short: a voice asked for before then is not wanted when it comes.</summary>
        public int Hushed { get; private set; }

        void Awake()
        {
            var go = new GameObject("Voiceover");
            go.transform.SetParent(transform, false);
            _builder = go.AddComponent<AudioSource>();
            _builder.playOnAwake = false;
            _builder.spatialBlend = 0.6f;
        }

        /// <summary>What is said in this world is heard from now on, as long as it is the one that is; and nothing more of a scene once that is cleared.</summary>
        public void Of(World world)
        {
            world.Play.Spoke += (id, text, voice) => { if (world == Where()) Hears(id, text, voice); };
            world.Applying += s => { if (s.Op == "clear" && world == Where()) Unsay(); };
            world.Emptied += () => { if (world == Where()) Unsay(); };
        }

        /// <summary>
        /// A character or the narrator has said a line: its voice, at the speaker. A story's has its place among the others before anything is asked for,
        /// so that they are heard in the order they were said.
        /// </summary>
        void Hears(string id, string text, string voice)
        {
            PlaySystem play = Where().Play;
            Transform speaker = play.Speaker(id);
            // (a voice that was made with the answer comes as its address)
            string url = voice != null && voice.StartsWith("url:") ? voice.Substring(4) : null;
            if (url == null && ImagineApp.Quiet) return;
            if (!play.InPassing)
            {
                Line line = Say(speaker, text);
                if (line == null) return;
                if (url != null) Voiced(line, url);
                else StartCoroutine(Asks(text, voice, found => Voiced(line, found)));
                return;
            }
            if (url != null) { SpeakAs(speaker, url); return; }
            int hushed = Hushed;
            StartCoroutine(Asks(text, voice, found =>
            {
                if (hushed != Hushed || speaker == null) return;
                if (found != null) SpeakAs(speaker, found);
                else Sfx.Play("babble", Mouth(speaker), 0.5f, UnityEngine.Random.Range(0.9f, 1.2f));
            }));
        }

        /// <summary>Someone says a line of a story (null: the narrator). It has its place now, and its voice comes with `Voiced`. Null when it is only to be read.</summary>
        Line Say(Transform speaker, string text)
        {
            Line last = _said.Count > 0 ? _said[_said.Count - 1] : null;
            if (_said.Count >= MostLines || last != null && last.Text == text && last.Speaker == speaker) return null;
            var line = new Line { Text = text, Speaker = speaker, Placed = speaker != null, SaidAt = Time.unscaledTime };
            _said.Add(line);
            return line;
        }

        /// <summary>Where a line's voice is to be had; null when nothing can speak.</summary>
        void Voiced(Line line, string url)
        {
            if (line.Over) return;
            if (string.IsNullOrEmpty(url)) line.Unvoiced = line.Babbled = true;
            else StartCoroutine(Gets(url, 20, () => !line.Over, clip => { line.Clip = clip; line.Unvoiced = clip == null; }));
        }

        /// <summary>The scene has gone, and what was still to be heard of it with it.</summary>
        public void Unsay()
        {
            foreach (Line line in _said)
            {
                line.Over = true;
                if (line.Clip != null) Destroy(line.Clip);
            }
            _said.Clear();
            if (_heard != null)
            {
                _heard.Stop();
                Destroy(_heard.gameObject);
            }
            _heard = null;
        }

        /// <summary>Nothing more is heard of anything that has been said, by whomever.</summary>
        public void Hush()
        {
            Hushed++;       // (which is how a voice on its way finds that it is not wanted)
            _builder.Stop();
            Unsay();
            foreach (GameObject speech in _speeches)
            {
                if (speech == null) continue;
                speech.GetComponent<AudioSource>().Stop();
                Destroy(speech);
            }
            _speeches.Clear();
        }

        void Update()
        {
            if (_said.Count == 0) return;
            foreach (Line waiting in _said) if (waiting.Speaker != null) waiting.At = Mouth(waiting.Speaker);
            float now = Time.unscaledTime;
            if (_heard != null && _heard.isPlaying) { _breathUntil = now + Breath; return; }
            if (now < _breathUntil) return;
            Line line = _said[0];
            if (line.DueAt < 0f) line.DueAt = Mathf.Max(line.SaidAt + VoiceWait, now + VoiceTurnWait);
            if (line.Clip == null && !line.Unvoiced && now < line.DueAt) return;
            _said.RemoveAt(0);
            line.Over = true;
            if (line.Clip != null) _heard = Sound(line.Clip, line.Speaker, line.Placed, line.At);
            else if (line.Babbled && line.Placed) Sfx.Play("babble", line.At, 0.5f, UnityEngine.Random.Range(0.9f, 1.2f));
            else SessionLog.Write("speak", "result", "no voice came", "text", line.Text);
        }

        /// <summary>A character calls something out in passing: heard from where they stand as soon as it is there, whoever else is speaking.</summary>
        public void SpeakAs(Transform speaker, string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            bool placed = speaker != null;
            int hushed = Hushed;
            StartCoroutine(Gets(url, 20, () => hushed == Hushed, clip =>
            {
                if (clip == null) return;
                if (placed && speaker == null) Destroy(clip);       // they have gone since
                else Sound(clip, speaker, placed, placed ? Mouth(speaker) : Vector3.zero);
            }));
        }

        /// <summary>The builder's own voice, from there.</summary>
        public void Builder(string url, Transform from)
        {
            int hushed = Hushed;
            StartCoroutine(Gets(url, 15, () => hushed == Hushed, clip =>
            {
                if (clip == null) return;       // a missing voice is just silence
                if (_builder.clip != null) Destroy(_builder.clip);
                _builder.transform.position = from.position;
                _builder.clip = clip;
                _builder.Play();
            }));
        }

        static IEnumerator Nobody(string text, string voice, Action<string> says) { says(null); yield break; }

        /// <summary>Gets a voice, or null where there is none to be had. One that stops being wanted is let go of, and nobody is told.</summary>
        public static IEnumerator Fetch(string url, int seconds, Func<bool> wanted, Action<AudioClip> got)
        {
            AudioClip clip = null;
            using (UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(url, url.EndsWith(".wav") ? AudioType.WAV : AudioType.MPEG))
            {
                request.timeout = seconds;
                UnityWebRequestAsyncOperation op = request.SendWebRequest();
                while (!op.isDone && wanted()) yield return null;
                if (!wanted()) { request.Abort(); yield break; }
                if (request.result == UnityWebRequest.Result.Success) clip = DownloadHandlerAudioClip.GetContent(request);
            }
            got(clip);
        }

        static Vector3 Mouth(Transform speaker) => speaker.position + Vector3.up * 1.5f;

        /// <summary>A voice at a place, and with whoever it is the voice of; the narrator's is close by. It is gone, and its clip with it, once heard.</summary>
        AudioSource Sound(AudioClip clip, Transform speaker, bool placed, Vector3 at)
        {
            var go = new GameObject("Speech");
            Player near = Where().Player;
            go.transform.position = placed ? at : near.Eyes + near.Look * 0.6f;
            if (speaker != null) go.transform.SetParent(speaker, true);
            AudioSource source = go.AddComponent<AudioSource>();
            source.clip = clip;
            source.spatialBlend = placed ? 1f : 0.3f;
            source.minDistance = 2f;
            source.maxDistance = 30f;
            source.rolloffMode = AudioRolloffMode.Linear;
            go.AddComponent<Speech>().Clip = clip;
            source.Play();
            _speeches.RemoveAll(speech => speech == null);
            _speeches.Add(go);
            Destroy(go, clip.length + 0.5f);
            return source;
        }
    }

    /// <summary>A voice being heard. Its clip was fetched for this once, and goes when it does.</summary>
    public sealed class Speech : MonoBehaviour
    {
        public AudioClip Clip;
        void OnDestroy() { if (Clip != null) Destroy(Clip); }
    }
}
