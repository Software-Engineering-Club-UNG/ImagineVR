using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ImagineVR
{
    /// <summary>
    /// What whoever wears the headset sees, hears and says in the Mac's world (docs/hosted-play.md): the world is the Follower's, and here are the terminal, the microphone
    /// and what the game draws before the eyes. What they do there with their hands and feet is #281's.
    /// </summary>
    public sealed class HostedPlay : MonoBehaviour
    {
        /// <summary>Sends what was typed or said, and gives the name of that request or null.</summary>
        public Func<string, string> Types = _ => null;
        public Func<byte[], string> Speaks = _ => null;
        public Action Stops = () => { };

        public Follower Follower { get; private set; }
        public Terminal Terminal { get; private set; }
        public Voice Voice { get; private set; }
        public Hud Hud { get; private set; }

        readonly HostedWishView _view = new HostedWishView();
        readonly Dictionary<string, object> _open = new Dictionary<string, object>();       // what has had no end yet, and its place in the terminal
        readonly Worn _worn = new Worn();
        Rig _rig;
        TMP_FontAsset _font;
        TypeBox _box;
        bool _plays, _told, _stood;       // `_stood`: they have been in the place of this seat, and stand where they do in it by their own feet

        public static HostedPlay Of(Transform parent, Rig rig)
        {
            HostedPlay it = new GameObject("Hosted play").AddComponent<HostedPlay>();
            it.transform.SetParent(parent, false);
            it.Init(rig);
            return it;
        }

        void Init(Rig rig)
        {
            _rig = rig;
            _font = Resources.Load<TMP_FontAsset>("Fonts/ImagineMono");
            if (_font == null) _font = TMP_Settings.defaultFontAsset;
            Library.EnsureLoaded();
            Sfx.Init(transform);

            Terminal = new GameObject("Terminal").AddComponent<Terminal>();
            Terminal.transform.SetParent(transform, false);
            Terminal.Build(_font, rig.Head);

            Voice = gameObject.AddComponent<Voice>();
            Voice.Rig = rig;
            Voice.Terminal = Terminal;
            Voice.Busy = () => _open.Count > 0;
            Voice.Send = Say;
            _box = gameObject.AddComponent<TypeBox>();
            _box.Init(rig, Type);

            // the hands don't do anything yet to what is the Mac's
            rig.LeftGrabber.enabled = rig.RightGrabber.enabled = false;
            Follower = new Follower(Make);
            Follower.Shown += Shows;
            Follower.Happened += once =>
            {
                Statement s = Statement.Wrap(once);
                if (once.Text("act") == "haptic") rig.Haptic(once.Text("hand") == "r", s.Num("strength", 0.5f), s.Num("seconds", 0.05f));
            };
            Play(false);
        }

        World Make()
        {
            World world = new GameObject("World").AddComponent<World>();
            world.transform.SetParent(transform, false);
            world.Init(_rig.Head, _font);
            world.Player.Tracked = () => _rig.Tracked;
            world.Roads = new RoadSystem(world);
            world.Music = new Music(world);
            world.Sent += Goes;
            world.Noted += Terminal.Note;
            return world;
        }

        void Shows(World world)
        {
            if (Hud != null) Destroy(Hud.gameObject);
            Hud = new GameObject("Hud").AddComponent<Hud>();
            Hud.transform.SetParent(transform, false);
            Hud.Build(_rig.Head, _font, world.Play, world);
            world.Play.Hud = Hud;
            // an app that has been closed since doesn't know where they stood, and the Mac may have put them elsewhere while it could not say so
            if (Follower.Wearer is (Vector3 feet, float yaw, bool put) && (put || !_stood)) Goes(feet, yaw);
            _stood = true;
        }

        /// <summary>How they are now, for the Mac. `head`, `left` and `right`: whether the headset knows where that is.</summary>
        public Wearer Wearing(bool ready, bool focus, bool head, bool left, bool right) => _worn.Of(_rig, ready, focus, head, left, right, Time.unscaledDeltaTime);

        /// <summary>Somebody else decides that the wearer stands there: their head is over it, and looks that way.</summary>
        void Goes(Vector3 feet, float yaw)
        {
            Transform rig = _rig.transform;
            Vector3 old = rig.position;
            float turn = float.IsNaN(yaw) ? 0f : Mathf.DeltaAngle(rig.eulerAngles.y, yaw);
            rig.RotateAround(_rig.Head.position, Vector3.up, turn);
            Vector3 head = _rig.Head.position;
            rig.position += new Vector3(feet.x - head.x, feet.y - rig.position.y, feet.z - head.z);
            Terminal.Carry(rig.position - old, turn, feet);
            _worn.Leaps();
        }

        /// <summary>
        /// Once a frame, after the link has told what there is to tell. `plays`: they are in the world and nothing is before it, so that what they say is for the Mac.
        /// </summary>
        public void Tick(float dt, bool plays)
        {
            Follower.Tick(dt);
            World world = Follower.World;
            if (world == null && Hud != null) { Destroy(Hud.gameObject); Hud = null; }
            if (plays != _plays) Play(plays);
            if (!plays) return;

            Terminal.StopKey = _open.Count > 0 ? Controls.Halt.Name(_rig.XrActive) : null;
            Terminal.SetFoldKey(Controls.Fold.Name(_rig.XrActive));
            if (_rig.HaltPressed) { Voice.Cancel(); Stops(); }
            if (_rig.FoldPressed) Terminal.Toggle();
            if (world == null || world.Terrain.Settling) return;
            // they stand on what is there, whatever has become of it
            Transform rig = _rig.transform;
            Vector3 at = _rig.Head.position;
            rig.position = new Vector3(rig.position.x, world.Footing(new Vector3(at.x, rig.position.y, at.z), world.SurfaceHeight(at.x, at.z)), rig.position.z);
        }

        void Play(bool plays)
        {
            _plays = plays;
            if (!plays) Voice.Cancel();
            Voice.enabled = _box.enabled = plays;
            Terminal.gameObject.SetActive(plays);
            if (!plays) return;
            Terminal.SetHint(Voice.HintText());
            Terminal.Recenter(true);
            if (_told) return;
            _told = true;
            bool xr = _rig.XrActive;
            Terminal.Note(Controls.Halt.Name(xr) + " stops what is being built. " + Controls.Menu.Name(xr) + " opens the connection, where you can leave.");
        }

        /// <summary>Another place, or none: nothing of what was said in the last is there any more.</summary>
        public void Forget()
        {
            _view.Clear();
            _open.Clear();
            _told = _stood = false;
            Terminal.Clear();
            Terminal.SetState(TerminalState.Ready);
        }

        // ------------------------------------------------------------------ what they ask for

        public void Type(string text) => Asked(Types(text), text);
        public void Say(byte[] wav) => Asked(Speaks(wav), Terminal.Ellipsis);

        void Asked(string request, string text)
        {
            object line = Terminal.Prompt(text);
            if (request != null) _open[request] = line;
            else Terminal.Error("That could not be sent just now. Say it again in a moment.");
            Now(request == null ? "Not sent." : null);
        }

        /// <summary>What the status line says: how it is with the last that is still open, or what went wrong with the one before.</summary>
        void Now(string wrong = null)
        {
            if (Terminal.State == TerminalState.Listening) return;
            HostedWishView.Entry entry = _view.HasActive ? _view.Current : null;
            if (entry == null) foreach (string request in _open.Keys) entry = _view.Find(request) ?? entry;
            if (wrong != null) Terminal.SetState(TerminalState.Problem, wrong);
            else if (_open.Count == 0) Terminal.SetState(TerminalState.Ready);
            else Terminal.SetState(entry?.State == "building" ? TerminalState.Building : TerminalState.Thinking, HostedWishView.StatusLabel(entry).TrimEnd('…'));
        }

        /// <summary>What has become of a request, or a line of the answer to it.</summary>
        public void Hears(WishNotice notice)
        {
            _view.Apply(notice);
            HostedWishView.Entry entry = _view.Find(notice.Request);
            if (entry == null) return;
            if (notice.Line != null) { Reads(notice.Request, notice.Line); return; }
            if (!entry.Final)
            {
                if (!_open.ContainsKey(entry.Request)) _open[entry.Request] = null;     // a story's, for which nobody said anything
                Now();
                return;
            }
            _open.Remove(entry.Request);
            bool wrong = entry.State is "failed" or "unknown" or "not_sent";
            string status = HostedWishView.StatusLabel(entry);
            if (wrong) Terminal.Error(status);
            else if (entry.State == "stopped") Terminal.Note(status);
            if (entry.CostNote != null && entry.CostNote != status) Terminal.Note(entry.CostNote);
            Now(wrong ? status : null);
        }

        void Reads(string request, Dictionary<string, object> line)
        {
            string text = line.Text("text") ?? "";
            switch (line.Text("op"))
            {
                case "transcript":
                    if (text.Length == 0) text = "(nothing heard)";
                    if (_open.TryGetValue(request, out object prompt) && prompt != null) Terminal.FillPrompt(prompt, text);
                    else Terminal.Prompt(text);
                    break;
                case "think": Terminal.Think(text); break;
                case "say": if (text.Length > 0) Terminal.Say(text); break;
                case "ready": if (text.Length > 0) Terminal.Note(text); break;
            }
        }

        void OnDestroy()
        {
            Follower?.Dispose();
            if (_rig != null && _rig.LeftGrabber != null) _rig.LeftGrabber.enabled = _rig.RightGrabber.enabled = true;
        }
    }
}
