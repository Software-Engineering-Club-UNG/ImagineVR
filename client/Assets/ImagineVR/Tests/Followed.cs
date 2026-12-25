using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>
    /// The world of the Mac and the one that the headset shows, both here, with the headset's own seat between them. What goes between may get lost, come twice or in
    /// another order (#280).
    /// </summary>
    public sealed class Followed : IDisposable
    {
        public readonly OwnWorld Mac = new OwnWorld();
        public readonly Follower Headset;
        public readonly PlainMac Link = new PlainMac { E = 1 };
        /// <summary>What was seen or heard in the headset once and isn't the world's to show; and where it was put.</summary>
        public readonly List<Dictionary<string, object>> Happened = new List<Dictionary<string, object>>();
        public readonly List<(Vector3 Feet, float Yaw)> Sent = new List<(Vector3, float)>();
        /// <summary>The Mac may go on while the headset is in it.</summary>
        public bool Goes = true;
        /// <summary>The line has broken: nothing that the Mac says arrives, and what it said by the time that they enter again is in the baseline alone.</summary>
        public bool Away { get; private set; }
        public int Asked, Came, Worlds;

        readonly System.Random _chance;
        readonly List<(int At, Action Does)> _under = new List<(int, Action)>();     // way, and in which frame it arrives
        int _frame;
        long _said;
        bool _active;

        /// <param name="loses">What to draw from whether something is lost, doubled or late. 0: nothing ever is.</param>
        public Followed(int loses = 0)
        {
            _chance = loses != 0 ? new System.Random(loses) : null;
            Headset = new Follower(Make);
            Headset.Happened += Happened.Add;
            Headset.Shown += _ => Worlds++;
            Mac.Told = _ => { };
            Mac.Moved = data => Carries(3, () => Link.Seat.Hears(data, data.Length, Link.Now));
            Mac.World.Shows();
        }

        World Make()
        {
            World world = new GameObject("TheHeadsetsWorld").AddComponent<World>();
            world.Init(null, null);
            world.Roads = new RoadSystem(world);
            world.Sent += (feet, yaw) => Sent.Add((feet, yaw));
            return world;
        }

        /// <summary>On its way. Every third comes at once, and the others twice, late, or so late that it is asked for again.</summary>
        void Carries(int late, Action comes)
        {
            if (_chance == null) { comes(); return; }
            int how = _chance.Next(6);
            if (how < 2) comes();
            if (how == 2) { comes(); comes(); }
            if (how == 3) _under.Add((_frame + 1 + _chance.Next(late), comes));
            if (how > 3) _under.Add((_frame + 30, comes));
        }

        void Says(long rev)
        {
            Came++;
            Dictionary<string, object> said = MiniJson.ParseObject(Mac.Commits[(int)rev - 1]);
            Link.Says(said);
        }

        public void Enters()
        {
            if (Link.Seat.State == null || !Link.Seat.Connected) Link.LetsIn();
            Link.Seat.Enter();
        }

        public void Breaks()
        {
            Away = true;
            Link.Seat.Lost(null, Link.Now);
        }

        /// <summary>What the service and the headset's app do in each frame. To be called when the frame's own updates are done.</summary>
        public void Frame(float dt)
        {
            _frame++;
            Link.Now += Math.Min(dt, 0.1f);
            Seat seat = Link.Seat;
            seat.Is(Link.Wearer, Link.Now);
            seat.Look(Link.Now);
            Link.Reads();
            foreach (Dictionary<string, object> heard in Link.Heard.ToList()) Service(heard);
            Link.Heard.Clear();
            if (_active && !Away)
            {
                while (_said < Mac.Commits.Count) { long rev = ++_said; Carries(6, () => Says(rev)); }
                foreach (var each in _under.Where(each => each.At <= _frame).ToList()) { _under.Remove(each); each.Does(); }
            }

            if (Headset.World != null) Headset.World.Shows();
            while (seat.Told.Count > 0 && !_building) Shows(seat.Told.Dequeue());
            HostedMotion moves = _moves;
            if (!_building && seat.Moves(ref _moves)) Headset.Moves(_moves);
            Headset.Tick(dt);
            Mac.World.Shows();
            // both are in one scene, where the headset's would stand in the way of the Mac's
            foreach (World world in Object.FindObjectsByType<World>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (world != Mac.World) foreach (Collider c in world.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            Mac.HasLease = _active && Goes;
        }

        HostedMotion _moves = new HostedMotion();
        bool _building;

        void Service(Dictionary<string, object> heard)
        {
            switch (heard.Text("k"))
            {
                case "enter":
                    Mac.HasLease = _active = Away = false;
                    _under.Clear();
                    byte[] all = Snapshot();
                    Link.Says("k", "snapshot", "id", "00112233aabb" + (++_pictures).ToString("x4"), "g", Mac.Authority.Generation, "rev", Mac.Authority.Revision, "tick", Mac.Authority.Tick,
                        "bytes", all.Length, "sha256", Crypto.Hex(Crypto.Sha256(all)));
                    Link.Fetches(all);
                    _said = Mac.Authority.Revision;
                    break;
                case "applied":
                    if (_active) break;
                    _active = true;
                    Link.Says("k", "room", "state", "active", "why", null, "left_ms", null, "g", Mac.Authority.Generation, "rev", Mac.Authority.Revision, "tick", Mac.Authority.Tick);
                    break;
                case "want":
                    Asked++;
                    for (long rev = Math.Max(1, (long)heard.Number("from")); rev <= _said; rev++) Says(rev);
                    break;
            }
        }

        int _pictures;
        /// <summary>What the Mac puts to the service: to be changed by whoever wants a bad one.</summary>
        public Func<byte[], byte[]> Picture = all => all;
        byte[] Snapshot()
        {
            Mac.Authority.Holding(null, null);
            return Picture(Mac.Authority.Snapshot());
        }

        void Shows(object told)
        {
            if (told is HostedCommit commit) { Headset.Commit(commit); Link.Seat.Shows(commit, Link.Now); }
            else if (told is HostedSnapshot whole)
            {
                _building = true;
                Headset.Whole(whole, good => { _building = false; Link.Seat.Stands(whole, good, Link.Now); });
            }
            else if (told == Seat.Gone) Headset.Gone();
        }

        /// <summary>Whether the headset has all that the Mac has said, and shows its last step.</summary>
        public bool InStep => _active && Headset.World != null && !_building && Link.Seat.Has.Rev == Mac.Authority.Revision && _under.Count == 0 && Headset.World.Terrain.Settling == false;

        public void Dispose()
        {
            Mac.World.Shows();
            Headset.Dispose();
            Mac.Dispose();
        }

        // ------------------------------------------------------------------ two worlds are the same

        /// <summary>Docs/hosted-play.md, "Snapshot": what is not the same in them, or nothing. `clock` is the step that the headset's clocks are at, and `tick` that of the Mac.</summary>
        public static string Differ(World mac, World headset, double tick, double clock)
        {
            var wrong = new List<string>();
            void Check(bool same, string what) { if (!same && wrong.Count < 12) wrong.Add(what); }
            List<HostedState.Thing> a = new List<HostedState.Thing>(), b = new List<HostedState.Thing>();
            HostedState.Things(mac, a);
            HostedState.Things(headset, b);
            string All(IEnumerable<int> numbers) => string.Join(" ", numbers);
            Check(a.Select(each => each.I).SequenceEqual(b.Select(each => each.I)), "things: " + All(a.Select(each => each.I)) + " | " + All(b.Select(each => each.I)));
            foreach (var pair in a.Join(b, each => each.I, each => each.I, (x, y) => (X: x, Y: y)))
            {
                string name = pair.X.As + " " + pair.X.I + " of " + pair.X.Of + ": ";
                Check((pair.X.As, pair.X.Of, pair.X.Asset, pair.X.Flags) == (pair.Y.As, pair.Y.Of, pair.Y.Asset, pair.Y.Flags), name + (pair.X.As, pair.X.Of, pair.X.Asset, pair.X.Flags) + " | " + (pair.Y.As, pair.Y.Of, pair.Y.Asset, pair.Y.Flags));
                Check(Mathf.Abs(pair.X.Hp - pair.Y.Hp) < 0.001f && Mathf.Abs(pair.X.Max - pair.Y.Max) < 0.001f, name + "health " + (pair.X.Hp, pair.X.Max) + " | " + (pair.Y.Hp, pair.Y.Max));
                Check((pair.X.At - pair.Y.At).magnitude < 0.01f, name + "at " + pair.X.At.ToString("F3") + " | " + pair.Y.At.ToString("F3"));
                Check(Quaternion.Angle(pair.X.Q, pair.Y.Q) < 1f, name + "turned " + Quaternion.Angle(pair.X.Q, pair.Y.Q));
                Check((pair.X.Size - pair.Y.Size).magnitude < 0.01f, name + "size " + pair.X.Size.ToString("F3") + " | " + pair.Y.Size.ToString("F3"));
                Check(HostedState.Hex(pair.X.Tint) == HostedState.Hex(pair.Y.Tint), name + "colour " + pair.X.Tint + " | " + pair.Y.Tint);
            }

            Dictionary<int, (string Of, string Asset, Placement P)> Stand(World world) =>
                world.Objects.Groups.Where(g => !HostedState.Covers(g)).SelectMany(g => g.Items.Select(p => (g, p))).ToDictionary(each => each.p.Number, each => (each.g.Id, each.g.Asset, each.p));
            var stand = Stand(mac);
            var shown = Stand(headset);
            Check(stand.Keys.OrderBy(i => i).SequenceEqual(shown.Keys.OrderBy(i => i)), "scenery: " + All(stand.Keys.Except(shown.Keys).Take(10)) + " is lacking and " + All(shown.Keys.Except(stand.Keys).Take(10)) + " too much, of " + stand.Count);
            foreach (int i in stand.Keys.Intersect(shown.Keys))
            {
                var (x, y) = (stand[i], shown[i]);
                Check((x.Of, x.Asset) == (y.Of, y.Asset), "scenery " + i + " " + (x.Of, x.Asset) + " | " + (y.Of, y.Asset));
                Check((x.P.Position - y.P.Position).magnitude < 0.01f && Quaternion.Angle(x.P.Rotation, y.P.Rotation) < 1f && (x.P.Scale - y.P.Scale).magnitude < 0.01f,
                    "scenery " + i + " of " + x.Of + " " + x.P.Position.ToString("F3") + " " + x.P.Rotation.eulerAngles + " " + x.P.Scale + " | " + y.P.Position.ToString("F3") + " " + y.P.Rotation.eulerAngles + " " + y.P.Scale);
            }
            Dictionary<int, (float, float)> hurt = new Dictionary<int, (float, float)>(), hurtShown = new Dictionary<int, (float, float)>();
            HostedState.Hurt(mac, hurt);
            HostedState.Hurt(headset, hurtShown);
            Check(hurt.OrderBy(each => each.Key).SequenceEqual(hurtShown.OrderBy(each => each.Key)), "hurt: " + string.Join(" ", hurt) + " | " + string.Join(" ", hurtShown));

            string Words(object value) => MiniJson.Serialize(Hosted.Said("v", value));
            string Doors(World world) => string.Join(" ", HostedState.Doors(world).OrderBy(each => each.Key, StringComparer.Ordinal));
            Check(Doors(mac) == Doors(headset), "doors: " + Doors(mac) + " | " + Doors(headset));
            string Joints(World world) => string.Join(" ", world.Joints.Holds().OrderBy(each => each.Key, StringComparer.Ordinal).Select(each => each.Key + Words(((List<object>)each.Value).OrderBy(n => (double)n).ToList())));
            Check(Joints(mac) == Joints(headset), "joints: " + Joints(mac) + " | " + Joints(headset));
            string Ground(World world) => string.Join(" ", world.Terrain.Changes.Select(edit => string.Join(",", edit.Select(n => n.ToString("F2")))));
            Check(Ground(mac) == Ground(headset), "ground: " + Ground(mac) + " | " + Ground(headset));
            Check(mac.Sky.IsDark == headset.Sky.IsDark, "dark: " + mac.Sky.IsDark + " | " + headset.Sky.IsDark);

            Dictionary<string, object> game = mac.Play.Progress(), gameShown = headset.Play.Progress();
            var vars = (Dictionary<string, object>)game["vars"];
            var varsShown = (Dictionary<string, object>)gameShown["vars"];
            game.Remove("vars");
            gameShown.Remove("vars");
            void Alike(Dictionary<string, object> x, Dictionary<string, object> y, Func<string, double> rate)
            {
                Check(x.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(y.Keys.OrderBy(k => k, StringComparer.Ordinal)), "game: " + string.Join(" ", x.Keys) + " | " + string.Join(" ", y.Keys));
                foreach (string name in x.Keys.Intersect(y.Keys))
                    Check(x[name] is double n && y[name] is double m ? Math.Abs(n - m - rate(name) * (tick - clock) / 90.0) <= Math.Abs(rate(name)) * 0.034 + 1e-3 : Words(x[name]) == Words(y[name]), name + ": " + Words(x[name]) + " | " + Words(y[name]) + " at " + tick + " | " + clock);
            }
            Alike(vars, varsShown, mac.Play.RateOf);
            Alike(game, gameShown, name => name == "elapsed" ? 1.0 : name == "down" ? -1.0 : 0.0);
            return string.Join("\n", wrong);
        }

        public string Differ() => Differ(Mac.World, Headset.World, Mac.Authority.Tick, Headset.Clock);
    }
}
