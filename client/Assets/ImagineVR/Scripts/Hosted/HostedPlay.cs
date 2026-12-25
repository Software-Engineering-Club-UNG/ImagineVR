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
        /// <summary>Sends what was typed or said, to the character of that id or with null to the builder, and gives the name of that request or null.</summary>
        public Func<string, string, string> Types = (_, _) => null;
        public Func<byte[], string, string> Speaks = (_, _) => null;
        public Action Stops = () => { };
        public Func<string, Dictionary<string, object>, HostedAct> Acts = (_, _) => null;
        /// <summary>Keeps this place on the headset under that name, in place of what is there under it if they said so. Null: not now.</summary>
        public Func<string, bool, string> Keeps = (_, __) => null;
        /// <summary>Puts up a saved place in the Mac's world. Null: not now.</summary>
        public Func<string, string> Brings = _ => null;
        /// <summary>The names of what is saved on this headset.</summary>
        public Func<List<string>> Saved = () => new List<string>();
        public Func<string> LastSaveLabel = () => null;
        public bool Workshop;
        /// <summary>Persistent unobtrusive Quest badge text while Watch/Help/Mischief is active (#286 #315). Never hidden by Mac Clean View.</summary>
        public string WatchLabel;
        /// <summary>What the friend at the Mac has sent to be seen, in the world that is shown; and what tells the Mac that the wearer sent all of it away (#288).</summary>
        public PlayAlong Along { get; private set; }
        public Action SendsAway = () => { };
        /// <summary>What was heard and waits for their yes, or null; what builds it, which gives the name of the new request, or null if it can't be sent just now; and what lets go of it (#185).</summary>
        public Func<HostedDraft> Draft = () => null;
        public Func<HostedDraft, string> Builds = _ => null;
        public Action<HostedDraft> LetsGo = _ => { };
        int _sentAway = -1;
        /// <summary>Raised once when the workshop reaches step 6 so the lobby can show next choices.</summary>
        public event Action WorkshopFinished;

        public Follower Follower { get; private set; }
        public Terminal Terminal { get; private set; }
        public Voice Voice { get; private set; }
        public Hud Hud { get; private set; }
        /// <summary>What they prefer in every place: the same list as when they play alone, and it stays on this headset.</summary>
        public Preferences Preferences { get; private set; }
        /// <summary>What is heard of what somebody says there, and of what the builder does.</summary>
        public Lines Lines { get; private set; }
        /// <summary>What a newcomer is shown, once by itself and again when they ask for it (#165).</summary>
        public FirstBuild First { get; private set; }
        const string Costs = "This goes to the AI set up on your Mac, which may cost something.";
        /// <summary>So long whoever has just come in may have come for something else.</summary>
        const float Settled = 1.5f;
        float _firstAt = -1f;

        readonly HostedWishView _view = new HostedWishView();
        readonly Dictionary<string, object> _open = new Dictionary<string, object>();       // what has had no end yet, and its place in the terminal
        readonly Dictionary<string, object> _drafted = new Dictionary<string, object>();    // what waits for a yes, and the same
        readonly bool[] _took = new bool[2];        // the trigger of that hand was pulled at the card
        readonly Worn _worn = new Worn();
        readonly Folding _folding = new Folding();
        readonly Ideas _ideas = new Ideas();
        readonly Dictionary<string, Recap> _recaps = new Dictionary<string, Recap>();     // of what is being built for them, by the name of the request
        readonly HashSet<string> _landed = new HashSet<string>();                         // and which of those have put something there
        readonly List<(string Request, bool Partial, float At)> _ended = new List<(string, bool, float)>();   // that are over, and whose recap waits for the last of it
        bool _lights, _landsLit;    // the statement being played lets light into the dark room; and so does the one that waits to be heard
        Statement _lands;           // what has landed and is heard once the commit is played: while it is, the world makes no sound
        float _rideSpeed;
        Hints _hints;
        HeldHelp _help;
        HeardCard _card;
        Photos _photos;
        HostedDraft _over, _rang;       // the one that was before them as they began to speak; and the last that was heard to come
        Rig _rig;
        Vehicle _walk;
        (int I, Transform Frame, Vector3 Seat)? _ride;
        Gunnery _aims;                  // the ring of the turret that they ride, and what that is
        Articulated _aimed;
        AssetDef _armour;
        Wearer _wearer;
        TMP_FontAsset _font;
        TypeBox _box;
        ReadBack _readBack;
        float _haltAt = -1f;
        long _heard;                    // the world whose lines are heard
        bool _plays, _told, _stood, _workshopHinted, _workshopDone;
        GameObject _workshopRing;
        TextMeshPro _workshopLabel, _watchBadge;
        Transform _watchPlate;
        Material _watchPanel;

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

            Preferences = new Preferences(System.IO.Path.Combine(ImagineApp.Data, "preferences.json"), text => Terminal.Note(text));

            _card = new HeardCard(Terminal.transform);

            Voice = gameObject.AddComponent<Voice>();
            Voice.Rig = rig;
            Voice.Terminal = Terminal;
            Voice.Busy = () => _open.Count > 0;
            Voice.Send = Say;
            _box = gameObject.AddComponent<TypeBox>();
            _box.Init(rig, text => Type(text));

            Lines = gameObject.AddComponent<Lines>();
            Lines.Where = () => Follower.World;

            rig.Elsewhere = this;
            Follower = new Follower(Make, rig);
            Follower.Refused += action =>
            {
                if (action.Do == "fire") return;        // they have got off since
                Terminal.Note(action.Code == "no_such" && action.Do is "undo" or "redo" ? "There is nothing to " + action.Do + "." : Refusal(action.Code));
            };
            Follower.Shown += Shows;
            First = new FirstBuild(Terminal, rig, () => Follower.World, true)
            {
                Again = () => "To see it again: " + Controls.Menu.Name(_rig.XrActive) + ", then Help & voice."
            };
            First.Went += NextIdea;
            First.Went += () => _folding.Told(Terminal);
            Follower.Built += First.Built;
            Follower.Wished += Wished;
            Follower.Happened += once =>
            {
                Statement s = Statement.Wrap(once);
                if (once.Text("act") == "haptic") rig.Haptic(once.Text("hand") == "r", s.Num("strength", 0.5f), s.Num("seconds", 0.05f));
                else if (once.Text("act") == "note") BuildFeel.News(Terminal, rig, s.Str("text", ""));
            };
            gameObject.AddComponent<PressHint>().Init(rig, right => _ride == null && HandReady(right));
            _photos = gameObject.AddComponent<Photos>();
            _photos.Init(rig, Terminal, () => Follower.World);
            gameObject.AddComponent<GoalMark>().Init(rig, () => _plays);
            _readBack = gameObject.AddComponent<ReadBack>();
            _readBack.Init(rig, Terminal, () => _ride.HasValue);
            _help = gameObject.AddComponent<HeldHelp>();
            _help.Init(rig);
            _hints = gameObject.AddComponent<Hints>();
            _hints.Rig = rig;
            _hints.Terminal = Terminal;
            _hints.World = () => Follower.World;
            _hints.Busy = () => _open.Count > 0;
            _hints.Silent = () => !_plays || Workshop || First.On || _firstAt >= 0f;
            _hints.Ride = () => _ride is { } ride && ride.Frame.GetComponent<Mover>() is Mover on
                ? new Hints.Ridden(on.Def.Id, Follower.RideDrive == "simple" ? null : Follower.RideDrive, Follower.RideFlies, Follower.RideOnRails || Follower.RideDrive == null, _rideSpeed)
                : (Hints.Ridden?)null;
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
            world.Emptied += () => Terminal.SetRecap(null);
            world.Given += prop => { if (!world.Aside) _hints.Given(prop); };
            Lines.Of(world);
            world.Photographed += _photos.Take;
            return world;
        }

        void Shows(World world)
        {
            // (the same one once more, after the connection was lost, goes on with what was being said)
            if (_heard != Follower.G)
            {
                Lines.Hush();
                NoRecap();
            }
            _heard = Follower.G;
            if (Hud != null) Destroy(Hud.gameObject);
            Hud = new GameObject("Hud").AddComponent<Hud>();
            Hud.transform.SetParent(transform, false);
            Hud.Build(_rig.Head, _font, world.Play, world);
            world.Play.Hud = Hud;
            Along?.Dispose();
            Along = new PlayAlong(world);
            if (_walk == null)
            {
                _walk = _rig.gameObject.AddComponent<Vehicle>();
                _walk.Init(_rig, world, Terminal, true);
                _walk.enabled = false;
            }
            else _walk.Follows(world);
            world.Walks(_walk);
            // an app that has been closed since doesn't know where they stood, and the Mac may have put them elsewhere while it could not say so
            if (Follower.Wearer is (Vector3 feet, float yaw, bool put) && (put || !_stood)) Goes(feet, yaw);
            _stood = true;
            NextIdea();
        }

        void NextIdea()
        {
            World world = Follower.World;
            if (world == null) return;
            Voice.Idea = First.Idea ?? _ideas.Next(world, _rig, _ride.HasValue);
            if (!Voice.Recording) Terminal.SetHint(Voice.HintText());
        }

        // ------------------------------------------------------------------ what is built for them: heard, felt and counted

        void Wished(World world, Statement s, string request, bool done)
        {
            if (!done)
            {
                _lights = s.Op == "sky" && world.IsDark;
                if (!_recaps.TryGetValue(request, out Recap recap)) _recaps[request] = recap = new Recap(world, amiss: false);
                recap.Before(s);
                return;
            }
            if (_recaps.TryGetValue(request, out Recap counts)) counts.After(s, true);
            _landed.Add(request);
            _folding.Showing(Terminal);
            // (many that come at once, after a gap, are not heard one by one)
            if (_landsLit) return;
            (_lands, _landsLit) = (s, _lights);
        }

        void Feels()
        {
            if (_lands != null && Follower.World != null) BuildFeel.Landed(_lands, _landsLit, Follower.World, _rig, Terminal.transform.position);
            (_lands, _landsLit) = (null, false);
        }

        void Recounts()
        {
            // (the last of what was built may come after the word that it is over, and is put in its place a moment later)
            if (_ended.Count == 0 || !Follower.CaughtUp || Time.unscaledTime < _ended[0].At) return;
            var (request, partial, _) = _ended[0];
            _ended.RemoveAt(0);
            if (!_recaps.Remove(request, out Recap recap)) return;
            recap.Close(partial);
            SessionLog.Write("recap", "partial", partial, "of", string.Join("; ", recap.Whole()));
            if (!recap.Idle) Terminal.SetRecap(recap);
        }

        void NoRecap()
        {
            _lands = null;
            _landsLit = false;
            _recaps.Clear();
            _landed.Clear();
            _ended.Clear();
            Terminal.SetRecap(null);
        }

        /// <summary>How they are now, for the Mac. `head`, `left` and `right`: whether the headset knows where that is.</summary>
        public Wearer Wearing(bool ready, bool focus, bool head, bool left, bool right)
        {
            _wearer = _worn.Of(_rig, ready, focus, head, left, right, Time.unscaledDeltaTime, _ride?.Frame, _ride?.I ?? 0);
            if (!focus || !head) _wearer.Left.Holds = _wearer.Right.Holds = 0;
            // (it is also what a ride goes by)
            if (_took[0]) _wearer.Left.Trigger = 0f;
            if (_took[1]) _wearer.Right.Trigger = 0f;
            return _wearer;
        }

        internal bool HandReady(bool right) => _plays && Tracks(right);
        bool Tracks(bool right) => _wearer.Focus && _wearer.Tracked && (right ? _wearer.Right.Tracked : _wearer.Left.Tracked);
        internal bool MustDrop(bool right) => !Tracks(right) || _rig.Grip(right) <= 0.55f;

        internal void Take(Grabber hand, Prop prop, bool touch)
        {
            _rig.ActedAt = Time.time;
            Dictionary<string, object> fields = HandFields(hand, prop.Number);
            fields["how"] = touch ? "touch" : "point";
            HostedAct act = Acts("grab", fields);
            if (act != null) Follower.Takes(act, hand, prop);
        }

        internal void Drop(Grabber hand, bool voluntary)
        {
            Prop prop = hand.Held;
            if (prop == null) return;
            Vector3 speed = hand.ThrowVelocity();
            bool thrown = voluntary && speed.magnitude >= Grabber.ThrowSpeed;
            speed = thrown ? Vector3.ClampMagnitude(speed, 30f) : voluntary ? Vector3.ClampMagnitude(hand.Velocity, Grabber.ThrowSpeed) : Vector3.zero;
            Vector3 spin = Vector3.ClampMagnitude(hand.Angular, 25f);
            Dictionary<string, object> fields = HandFields(hand, prop.Number);
            fields["thrown"] = thrown;
            fields["v"] = HostedState.Numbers(speed.x, speed.y, speed.z);
            fields["spin"] = HostedState.Numbers(spin.x, spin.y, spin.z);
            fields["lost"] = !voluntary;
            hand.SeatHeld();
            HostedAct act = Acts("release", fields);
            Follower.Drops(act, hand, prop, thrown, thrown ? hand.LaunchVelocity(prop, speed, spin) : speed, spin);
        }

        void DropsOwed(Grabber hand)
        {
            int number = Follower.OwesDrop(hand.Right);
            if (number == 0) return;
            var fields = HandFields(hand, number);
            fields["lost"] = true;
            fields["thrown"] = false;
            fields["v"] = HostedState.Numbers(0, 0, 0);
            fields["spin"] = HostedState.Numbers(0, 0, 0);
            HostedAct act = Acts("release", fields);
            if (act != null) Follower.SentDrop(act, hand, number);
        }

        internal bool Interact(Grabber hand)
        {
            if (Answers(hand)) return true;
            if (Terminal.RecapAt(hand.transform.position, hand.transform.forward))
            {
                Terminal.TellRecap();
                _rig.Haptic(hand.Right, 0.3f, 0.04f);
                return true;
            }
            World world = Follower.World;
            if (world == null) return false;
            StructureDoor door = world.Structures.PointedDoor(hand.transform);
            if (door != null)
            {
                var fields = HandFields(hand, 0);
                fields["id"] = door.Id;
                return Acts("door", fields) != null;
            }
            int number = world.PointedSwitch(hand.transform);
            if (number != 0) return Acts("press", HandFields(hand, number)) != null;
            if (_ride.HasValue) return false;
            number = world.PointedRide(hand.transform);
            return number != 0 && Acts("board", HandFields(hand, number)) != null;
        }

        internal void Use(Grabber hand, bool on)
        {
            ref bool took = ref _took[hand.Right ? 1 : 0];
            if (on ? Answers(hand) : took) { took = on; return; }       // the pull was for the card, and so is letting go
            if (hand.Held.Number == Rover.Number) return;       // (the horn is the friend's)
            var fields = HandFields(hand, hand.Held.Number);
            fields["on"] = on;
            fields["amount"] = (double)_rig.Trigger(hand.Right);
            Acts("use", fields);
        }

        internal void Colour(Grabber hand)
        {
            if (_card.Listens || Armed || Along != null && Along.Count > 0 || _sentAway == Time.frameCount) return;      // the button is for that first
            Acts("colour", HandFields(hand, hand.Held.Number));
        }

        /// <summary>Of the friend at the Mac: one to be seen, which began so many seconds ago; or one that is over; or all of them are.</summary>
        public void Sees(Effect effect, float late, string over) => Along?.Hears(effect, late, over);

        /// <summary>The friend has set a toy car down, or there is none any more (#289).</summary>
        public void Drives(Rover.Call call)
        {
            Follower.Drives(call);
            _hadRover = false;
        }

        bool _hadRover;     // they have had it in a hand, and need not be told that it can be

        Dictionary<string, object> HandFields(Grabber hand, int number)
        {
            Vector3 at = hand.transform.position;
            Quaternion q = hand.transform.rotation;
            if (_ride is { } ride && ride.Frame != null)
            {
                at = ride.Frame.InverseTransformPoint(at);
                q = Quaternion.Inverse(ride.Frame.rotation) * q;
            }
            return new Dictionary<string, object>
            {
                ["hand"] = hand.Right ? "r" : "l", ["i"] = (double)number,
                ["at"] = HostedState.Numbers(at.x, at.y, at.z, q.x, q.y, q.z, q.w), ["in"] = (double)(_ride?.I ?? 0), ["jump"] = (double)_worn.Jump
            };
        }

        static string Refusal(string code) => code switch
        {
            "held" => "That is already held.",
            "too_far" => "That is out of reach.",
            "not_tracked" => "The Mac lost track of your hand.",
            "no_such" => "That is gone.",
            "not_yours" => "Your hand no longer holds that.",
            "locked" => "That door is locked.",
            "aloft" => "Land before getting off.",
            _ => "The Mac could not do that just now."
        };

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
            if (_walk != null) _walk.PutHere();
            _worn.Leaps();
            _rig.LeftGrabber.Leaps();
            _rig.RightGrabber.Leaps();
        }

        /// <summary>
        /// Once a frame, after the link has told what there is to tell. `plays`: they are in the world and nothing is before it, so that what they say is for the Mac.
        /// </summary>
        public void Tick(float dt, bool plays)
        {
            Follower.Tick(dt);
            Feels();
            Rides(dt);
            TurnsTurret(dt);
            World world = Follower.World;
            if (world == null && Hud != null) { Destroy(Hud.gameObject); Hud = null; }
            if (plays != _plays) Play(plays);
            if (world != null) UpdateWorkshopGuides(world, plays);
            else HideWorkshopGuides();
            if (world == null && Along != null) { Along.Dispose(); Along = null; }
            Along?.Tick(PlayAlong.Passed);
            // B does one thing: what was heard comes first, then what they ride, and then what was sent
            bool pressed = !Asks(plays) && plays && _rig.AltPressed;
            if (pressed && Armed)
            {
                // A visible confirmation card owns the button even during the short time before it accepts input.
                if (_card.Shown == null) Acts("fire", new Dictionary<string, object> { ["i"] = (double)_ride.Value.I });
            }
            else if (pressed && Along != null && Along.Count > 0)
            {
                _sentAway = Time.frameCount;
                Along.Clear();
                SendsAway();
            }
            Firsts(plays);
            Recounts();
            UpdateWatchBadge();
            if (!plays)
            {
                if (_walk != null && !_ride.HasValue) _walk.HoldWalking();
                _haltAt = -1f;
                return;
            }

            DropsOwed(_rig.LeftGrabber);
            DropsOwed(_rig.RightGrabber);
            Terminal.StopKey = _open.Count > 0 ? Controls.Halt.Name(_rig.XrActive) : null;
            Terminal.SetFoldKey(Controls.Fold.Name(_rig.XrActive));
            Terminal.SetRecapKey(_rig.XrActive ? Controls.Uses(true, true) : Controls.Recap.Name(false));
            if (!_rig.XrActive && !ImagineApp.Typing && Controls.Recap.Struck) Terminal.TellRecap();
            if (_rig.HaltPressed)
            {
                Voice.Cancel();
                if (_open.Count > 0) Lines.Hush();
                Stops();
                _haltAt = Time.unscaledTime;
            }
            if (_rig.RedoHeld || _rig.RedoPressed) History("redo");
            else if (_rig.UndoPressed || _haltAt >= 0f && _rig.HaltHeld && Time.unscaledTime - _haltAt >= Halt.UndoHold) History("undo");
            else if (!_rig.HaltHeld) _haltAt = -1f;
            _folding.Tick(Terminal, _rig, _open.Count > 0, world == null || world.IsDark, holds: _card.Shown != null);
            if (world == null || world.Terrain.Settling || _rig.XrActive && !_wearer.Tracked) return;
            if (_ride.HasValue)
            {
                if (_rig.StickClicked)
                {
                    var fields = HandFields(_rig.RightGrabber, 0);
                    fields["i"] = null;
                    Acts("board", fields);
                }
                return;
            }
            float yaw = _rig.transform.eulerAngles.y;
            _walk.WalkHere();
            if (Mathf.Abs(Mathf.DeltaAngle(yaw, _rig.transform.eulerAngles.y)) > 20f)
            {
                _worn.Leaps();
                _rig.LeftGrabber.Leaps();
                _rig.RightGrabber.Leaps();
            }
        }

        /// <summary>What they ride has guns that B fires, a press at a time.</summary>
        bool Armed => _ride.HasValue && Follower.Guns == "b";

        /// <summary>
        /// The Mac turns a turret by where their hand and eyes are, and fires it. Here it is turned by the same, so that it is seen to follow them at once, and with the
        /// ring that says where a shot would land.
        /// </summary>
        void TurnsTurret(float dt)
        {
            Mover on = _ride is { } ride && Follower.Guns != null ? ride.Frame.GetComponent<Mover>() : null;
            Articulated parts = on != null ? on.GetComponent<Articulated>() : null;
            if (_aims != null && (parts != _aimed || on.Def != _armour))
            {
                _aims.Dispose();
                _aims = null;
                if (_aimed != null) _aimed.Aiming = false;
            }
            if (_aims == null && parts != null) (_aims, _aimed, _armour) = (Gunnery.For(_rig, Follower.World, on.Def, parts), parts, on.Def);
            _aims?.Aim(dt, Follower.Guns == "trigger");
        }

        void Rides(float dt)
        {
            int before = _ride?.I ?? 0;
            _ride = Follower.Riding;
            if (Follower.World != null) Follower.World.Play.Gauge = Follower.Gauge;
            if (_ride is not { } ride) return;
            Transform rig = _rig.transform;
            Vector3 old = rig.position;
            float yaw = ride.Frame.eulerAngles.y;
            float turn = Mathf.DeltaAngle(rig.eulerAngles.y, yaw);
            Vector3 now = ride.Frame.TransformPoint(ride.Seat);
            rig.SetPositionAndRotation(now, Quaternion.Euler(0f, yaw, 0f));
            if (now != old || turn != 0f) Terminal.Carry(now - old, turn, now);
            if (before != ride.I)
            {
                _walk.PutHere();
                _worn.Leaps();
                _rig.LeftGrabber.Leaps();
                _rig.RightGrabber.Leaps();
                _hints.Mounted(Follower.RideFlies);
            }
            float seconds = Mathf.Max(dt, 0.001f);
            _rideSpeed = (now - old).magnitude / seconds;
            _walk.ShowsRide((now - old).magnitude / seconds, Mathf.Abs(turn) / seconds, dt);
        }

        void History(string what)
        {
            _haltAt = -1f;
            Acts(what, null);
        }

        void Play(bool plays)
        {
            _plays = plays;
            if (!plays) { Voice.Cancel(); _photos.Away(); }
            Voice.enabled = _box.enabled = _readBack.enabled = _help.enabled = plays;
            if (!plays) _hints.Away();
            Terminal.gameObject.SetActive(plays);
            if (!plays) return;
            Terminal.SetHint(Voice.HintText());
            Terminal.Recenter(true);
            if (_told) return;
            _told = true;
            _hints.Arm();
            if (!FirstBuild.Known) _firstAt = Time.unscaledTime + Settled;
            bool xr = _rig.XrActive;
            Terminal.Note(Controls.Halt.Name(xr) + " stops what is being built. " + Controls.Menu.Name(xr) + " opens the panel, where you can type instead of speaking, save, or leave.");
            Preferences.Offer();
        }

        /// <summary>Another place, or none: nothing of what was said in the last is there any more.</summary>
        public void Forget()
        {
            _view.Clear();
            _open.Clear();
            _drafted.Clear();
            _over = _rang = null;
            _card.Show(null, false);
            Lines.Hush();
            NoRecap();
            _folding.Reset();
            _hints.Away();
            _told = _stood = _workshopHinted = _workshopDone = false;
            Workshop = false;
            _firstAt = -1f;
            First.End();
            HideWorkshopGuides();
            Terminal.Clear();
            Terminal.SetState(TerminalState.Ready);
        }

        public void ShowFirstRequestGuide()
        {
            Terminal.gameObject.SetActive(true);
            Terminal.Recenter(true);
            _firstAt = -1f;
            First.Begin(Costs);
        }

        /// <summary>
        /// The first build goes on, or begins: by itself only for who has never been through it, comes to a place with nothing in it, and does nothing else yet.
        /// B is for that when it is for nothing else.
        /// </summary>
        void Firsts(bool plays)
        {
            if (Workshop) First.End();      // (its own signs show the way)
            if (!plays) return;
            if (_firstAt >= 0f && Time.unscaledTime > _firstAt)
            {
                _firstAt = -1f;
                if (!Workshop && _open.Count == 0 && _drafted.Count == 0 && Follower.World != null && Follower.World.Unbuilt) First.Begin(Costs);
            }
            bool free = _sentAway != Time.frameCount && _card.Shown == null && !_ride.HasValue && _rig.LeftGrabber.Held == null && _rig.RightGrabber.Held == null;
            if (First.Tick(free && _rig.AltPressed)) _sentAway = Time.frameCount;
        }

        /// <summary>What helps a newcomer when that has gone wrong. The Mac's own words are there already.</summary>
        string Helps(string code) => code switch
        {
            "not_heard" or "not_made_out" => "Hold " + Controls.Talk.Name(_rig.XrActive) + " as long as you speak. Whether it hears you: " + Controls.Menu.Name(_rig.XrActive) + ", Help & voice, Try the microphone.",
            "no_key" or "key_rejected" or "out_of_credit" or "model_unavailable" or "spending_limit" or "price_unknown" or "claude_off" or "claude_not_listening"
                => "Until then the local workshop is there, and free: " + Controls.Menu.Name(_rig.XrActive) + ", Start over, Try local workshop.",
            _ => First.Once
        };

        void UpdateWorkshopGuides(World world, bool plays)
        {
            if (!Workshop)
            {
                _workshopHinted = _workshopDone = false;
                HideWorkshopGuides();
                return;
            }
            if (_workshopLabel == null)
            {
                var go = new GameObject("Workshop badge");
                go.transform.SetParent(Terminal.transform, false);
                go.transform.localPosition = new Vector3(0f, 0.42f, 0f);
                _workshopLabel = go.AddComponent<TextMeshPro>();
                _workshopLabel.font = _font;
                _workshopLabel.fontSize = 0.7f;
                _workshopLabel.alignment = TextAlignmentOptions.Center;
                _workshopLabel.color = Pal.Hex("#7FD8BE");
                _workshopLabel.text = "LOCAL WORKSHOP · Free practice · Not saved over your world";
                _workshopLabel.rectTransform.sizeDelta = new Vector2(2.4f, 0.25f);
            }
            _workshopLabel.gameObject.SetActive(plays);

            double step = world.Play.Number("step");
            Prop ball = world.Props.All.Find(p => p != null && p.GroupId == "ball");
            if (step == 1 && ball != null)
            {
                if (_workshopRing == null)
                {
                    _workshopRing = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    _workshopRing.name = "Workshop ball outline";
                    Destroy(_workshopRing.GetComponent<Collider>());
                    var renderer = _workshopRing.GetComponent<Renderer>();
                    var shader = Shader.Find("ImagineVR/Unlit");
                    if (shader != null)
                        renderer.sharedMaterial = new Material(shader) { color = new Color(0.35f, 0.95f, 0.75f, 0.35f) };
                }
                _workshopRing.transform.SetParent(ball.transform, false);
                _workshopRing.transform.localPosition = Vector3.zero;
                _workshopRing.transform.localRotation = Quaternion.identity;
                _workshopRing.transform.localScale = Vector3.one * 1.18f;
                _workshopRing.SetActive(true);
                if (!_workshopHinted && plays)
                {
                    _workshopHinted = true;
                    Terminal.Note("Local workshop: hold " + Controls.GripR.Name(_rig.XrActive) + " to pick up the ball. No AI is called.");
                }
            }
            else if (_workshopRing != null) _workshopRing.SetActive(false);

            if (step >= 6 && !_workshopDone)
            {
                _workshopDone = true;
                RecordWorkshopDone();
                WorkshopFinished?.Invoke();
            }
        }

        void HideWorkshopGuides()
        {
            if (_workshopLabel != null) _workshopLabel.gameObject.SetActive(false);
            if (_workshopRing != null) _workshopRing.SetActive(false);
        }

        static void RecordWorkshopDone()
        {
            try
            {
                string folder = ImagineApp.Data;
                string path = System.IO.Path.Combine(folder, "workshop.json");
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes("{\"completed\":true}");
                ImagineVR.Saves.WriteBytesAtomic(folder, path, bytes, keepBefore: false);
            }
            catch (Exception) { /* purely local preference */ }
        }

        // ------------------------------------------------------------------ what they ask for

        /// <summary>False if it could not be sent, and whoever wrote it had better keep it.</summary>
        public bool Type(string text)
        {
            string to = Addressed;
            return Asked(Types(text, to), text, to);
        }

        public void Say(byte[] wav)
        {
            if (_over != null) NotBuilt(_over);     // they have said it again
            _over = null;
            string to = Addressed;
            Asked(Speaks(wav, to), Terminal.Ellipsis, to);
        }

        /// <summary>Whom they speak to, by what is before them here as they let go of the button or send what they typed: as for who plays alone.</summary>
        string Addressed => Creature.Addressed(Follower.World, _rig.Head);

        bool Asked(string request, string text, string to)
        {
            object line = Terminal.Prompt(text);
            if (request != null) _open[request] = line;
            else Terminal.Error("That could not be sent just now. Say it again in a moment.");
            if (request != null && to != null) Terminal.Note("to " + TurnClient.NameOf(to));
            Now(request == null ? "Not sent." : null);
            return request != null;
        }

        // ------------------------------------------------------------------ what was heard, before anything is built of it (#185)

        /// <summary>
        /// Has what waits for their yes before them, but not while they speak. True: B was pressed for it. As long as the card is there B is for that and for nothing
        /// else, whatever they hold, sit on or have been sent: so it does one thing, which can be read.
        /// </summary>
        bool Asks(bool plays)
        {
            // (one that holds something is told when it is let go of: Use)
            if (_rig.LeftGrabber.Held == null && _rig.Trigger(false) < 0.3f) _took[0] = false;
            if (_rig.RightGrabber.Held == null && _rig.Trigger(true) < 0.3f) _took[1] = false;
            if (!Voice.Recording) _over = null;
            else if (_card.Shown != null) _over = _card.Shown;
            HostedDraft draft = plays && !Voice.Recording ? Draft() : null;
            _card.Show(draft, _rig.XrActive);
            if (draft == null) return false;
            if (_rang != draft)
            {
                _rang = draft;
                Sfx.Play("blip", Terminal.transform.position, 0.4f);
                _rig.Haptic(true, 0.3f, 0.05f);
                SessionLog.Write("hosted", "what", "shown_first", "why", draft.Unsure ? "unsure" : "always", "letters", draft.Text.Length);
            }
            for (int side = 0; side < 2; side++)
                if (_card.Points(side == 1, Aims(side == 1))) _rig.Haptic(side == 1, 0.15f, 0.015f);
            if (!_card.Listens || !_rig.AltPressed) return false;
            NotBuilt(draft);
            _sentAway = Time.frameCount;
            return true;
        }

        /// <summary>Where that hand points, or where they look if they wear no headset. Null: nobody knows.</summary>
        Ray? Aims(bool right)
        {
            if (!_rig.XrActive) return right ? new Ray(_rig.Head.position, _rig.Head.forward) : (Ray?)null;
            if (!Tracks(right)) return null;
            Transform hand = right ? _rig.RightHand : _rig.LeftHand;
            return new Ray(hand.position, hand.rotation * _rig.AimOffset(right) * Vector3.forward);
        }

        /// <summary>That hand's trigger was pulled. True: at the card, and it does nothing else.</summary>
        bool Answers(Grabber hand)
        {
            HostedDraft draft = _card.Shown;
            HeardCard.Choice choice = _card.At(Aims(hand.Right));
            if (choice == HeardCard.Choice.None) return false;
            _took[hand.Right ? 1 : 0] = true;
            if (choice == HeardCard.Choice.Card || !_card.Listens || Draft() != draft) return true;
            _rig.Haptic(hand.Right, 0.4f, 0.03f);
            Sfx.Play("tap", Terminal.transform.position, 0.5f);
            if (choice != HeardCard.Choice.Build) { NotBuilt(draft); return true; }
            string request = Builds(draft);
            if (request == null)
            {
                Terminal.Error("That could not be sent just now. Try again in a moment.");      // (it is still there)
                return true;
            }
            _card.Show(null, false);
            _drafted.Remove(draft.Request, out object line);
            _open[request] = line ?? Terminal.Prompt(draft.Text);
            Now();
            return true;
        }

        void NotBuilt(HostedDraft draft)
        {
            LetsGo(draft);
            _card.Show(null, false);
            if (_drafted.Remove(draft.Request)) Terminal.Note(draft.To == null ? "Not built." : "Not said.");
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
            _open.Remove(entry.Request, out object line);
            if (entry.State == "stopped" && entry.Code is "check" or "unsure")
            {
                _drafted[entry.Request] = line;
                Now();
                return;
            }
            _drafted.Remove(entry.Request);
            bool wrong = !entry.World && entry.State is ("failed" or "unknown" or "not_sent");      // of a story one quiet note is enough: they asked for nothing
            string status = HostedWishView.StatusLabel(entry);
            if (wrong) { _folding.Showing(Terminal); Terminal.Error(status); }
            else if (entry.State != "done") Terminal.Note(status);
            if (entry.CostNote != null && entry.CostNote != status) Terminal.Note(entry.CostNote);
            if (!entry.World) First.Ended(wrong ? Helps(entry.Code) : entry.State == "stopped" ? "" : null);
            Now(wrong ? status : null);
            if (_landed.Remove(entry.Request) && entry.State == "done") Sfx.Play("done", Terminal.transform.position, 0.5f);
            _ended.Add((entry.Request, entry.State != "done", Time.unscaledTime + 0.7f));
            _folding.Ended();
            NextIdea();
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
                case "think": _folding.Showing(Terminal); Terminal.Think(text); break;
                case "say":
                    _folding.Showing(Terminal);
                    if (text.Length > 0) Terminal.Say(text);
                    if (line.Text("audio") != null) Lines.Builder(line.Text("audio"), Terminal.transform);
                    break;
                case "ready": case "note": if (text.Length > 0) { _folding.Showing(Terminal); Terminal.Note(text); } break;
                case "prefs": _folding.Showing(Terminal); Preferences.Handle(Statement.Wrap(line)); break;
                case "saves": _folding.Showing(Terminal); Shelves(Statement.Wrap(line)); break;
            }
        }

        /// <summary>They have asked for something to do with their saves, which are on this headset. What becomes of it is told by SaveNote.</summary>
        void Shelves(Statement s)
        {
            string name = (s.Str("name") ?? "").Trim(), key = ImagineVR.Saves.Key(name), act = s.Str("act", "list");
            List<string> all = Saved();
            string there = key.Length == 0 ? null : all.Find(each => ImagineVR.Saves.Key(each) == key);
            switch (act)
            {
                case "save":
                    if (key.Length == 0 || key is "it" or "this" or "this world" or "this place") (name, there) = ("Hosted " + DateTime.Now.ToString("yyyy-MM-dd HH-mm"), null);
                    if (Keeps(there ?? (name.Length > 40 ? name.Substring(0, 40).Trim() : name), there != null) == null) Terminal.Note("That can't be saved just now. Try again in a moment.");
                    break;
                case "load" when there != null:
                    if (Brings(there) == null) Terminal.Note("That can't be brought here just now. Try again in a moment.");
                    else Terminal.Note("Bringing \"" + there + "\" to the Mac…");
                    break;
                case "load": case "list":
                    Terminal.Note((act == "load" && key.Length > 0 ? "There is no save called \"" + name + "\". " : "")
                        + (all.Count == 0 ? "Nothing is saved on this headset yet." : "Saved on this headset (" + all.Count + "): " + string.Join(", ", all) + "."));
                    break;
                default: Terminal.Note("With the Mac you can save and load. Renaming and deleting saves is done when you play alone."); break;
            }
        }

        public void SaveNote(string name, string code)
        {
            Terminal.Note(SaveMessage(name, code));
        }

        public static string SaveMessage(string name, string code) => code switch
        {
            "saved" => "Saved \"" + name + "\" on this headset.",
            "loaded" => "Loaded \"" + name + "\" on the Mac.",
            "no_space" => "Could not save \"" + name + "\": this headset is out of storage space.",
            "cannot_write" => "Could not save \"" + name + "\": this headset could not write the file.",
            "not_whole" => "Could not finish \"" + name + "\": the transfer was incomplete.",
            "old_world" => "That save belonged to an earlier world and was skipped.",
            "cannot_load" => "This world can't be opened on the Mac.",
            "too_big" => "That world is too large to save on this headset.",
            "too_slow" => "The save took too long. Try again.",
            "broke" => "The Mac could not prepare that save.",
            "not_saved" => "The connection ended before \"" + name + "\" was saved.",
            "not_loaded" => "The connection ended before \"" + name + "\" finished loading.",
            _ => "Could not finish \"" + name + "\" (" + code + ")."
        };

        /// <summary>Who sent what is to be seen there, and what sends it away.</summary>
        string FromTheMac()
        {
            RoverSeen rover = Follower.Rover;
            _hadRover |= rover != null && rover.Prop.Held;
            string car = rover != null && !_hadRover ? "A toy car from the Mac" + (_plays ? " · " + Controls.Grip(true).Name(_rig.XrActive) + " picks it up" : "") + "\n" : "";
            if (Along == null || Along.Count == 0) return car;
            string what = "";
            for (int i = 0; i < Along.Count; i++)
            {
                string one = Along.At(i).Kind switch { Effect.Fireflies => "fireflies", Effect.Ducks => "ducks", _ => "a silly hat" };
                if (!what.Contains(one)) what += (what.Length > 0 ? " and " : "") + one;
            }
            return char.ToUpperInvariant(what[0]) + what.Substring(1) + " from the Mac" + (_plays && _card.Shown == null && !Armed ? " · " + Controls.Alt.Name(_rig.XrActive) + " sends that away" : "") + "\n" + car;
        }

        void UpdateWatchBadge()
        {
            if (string.IsNullOrEmpty(WatchLabel))
            {
                if (_watchBadge != null) _watchBadge.gameObject.SetActive(false);
                return;
            }
            if (_watchBadge == null && _rig?.Head != null)
            {
                var go = new GameObject("Watch indicator");
                go.transform.SetParent(_rig.Head, false);
                go.transform.localPosition = new Vector3(-0.34f, 0.24f, 1.0f);
                go.transform.localRotation = Quaternion.identity;
                _watchBadge = go.AddComponent<TextMeshPro>();
                _watchBadge.font = _font;
                _watchBadge.fontSize = 0.28f;
                _watchBadge.color = Pal.Hex(Terminal.Yellow);
                _watchBadge.alignment = TextAlignmentOptions.BottomLeft;       // what is sent stands over the rest: below it the terminal begins
                _watchBadge.rectTransform.sizeDelta = new Vector2(0.8f, 0.14f);
                _watchBadge.textWrappingMode = TextWrappingModes.NoWrap;
                GameObject plate = GameObject.CreatePrimitive(PrimitiveType.Quad);
                plate.name = "Back";
                DestroyImmediate(plate.GetComponent<Collider>());
                _watchPlate = plate.transform;
                _watchPlate.SetParent(go.transform, false);
                _watchPanel = new Material(Shader.Find("ImagineVR/Panel")) { name = "Watch indicator" };
                _watchPanel.SetColor("_Color", new Color(0.035f, 0.04f, 0.055f, 0.8f));
                _watchPanel.SetFloat("_TitleHeight", 0f);
                _watchPanel.SetFloat("_Radius", 0.012f);
                _watchPanel.SetFloat("_Border", 0f);
                var back = plate.GetComponent<MeshRenderer>();
                back.sharedMaterial = _watchPanel;
                back.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
            if (_watchBadge != null)
            {
                _watchBadge.gameObject.SetActive(true);
                string said = FromTheMac() + WatchLabel;
                if (_watchBadge.text == said) return;
                _watchBadge.text = said;
                // dark behind it, or nobody reads it before a bright sky
                Vector2 size = _watchBadge.GetPreferredValues(said) + new Vector2(0.028f, 0.018f), room = _watchBadge.rectTransform.sizeDelta;
                _watchPlate.localPosition = new Vector3((size.x - room.x) * 0.5f - 0.014f, (size.y - room.y) * 0.5f - 0.009f, 0.004f);
                _watchPlate.localScale = new Vector3(size.x, size.y, 1f);
                _watchPanel.SetVector("_Size", new Vector4(size.x, size.y, 0f, 0f));
            }
        }

        void OnDestroy()
        {
            if (_watchBadge != null) Destroy(_watchBadge.gameObject);
            if (_watchPanel != null) Destroy(_watchPanel);
            if (_workshopRing != null)
            {
                Renderer r = _workshopRing.GetComponent<Renderer>();
                if (r != null && r.sharedMaterial != null) Destroy(r.sharedMaterial);
                Destroy(_workshopRing);
            }
            Follower?.Dispose();
            if (_walk != null) _walk.HoldWalking();
            if (_rig != null && _rig.Elsewhere == this) _rig.Elsewhere = null;
        }
    }
}
