using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Somebody to play each of the examples: with the sticks, triggers and grips of a headset, to what
    /// shared/playbook-cases.json says it comes to. A game is won by what wins it, never by setting its counters.
    /// </summary>
    public sealed partial class PlaybookTests
    {
        /// <summary>The play of an example, or null when nobody plays it.</summary>
        IEnumerator Play(string example)
        {
            switch (example)
            {
                case "bowling": return PlayBowling();
                case "city": return PlayCity();
                case "coaster": return PlayCoaster();
                case "dogfight": return PlayDogfight();
                case "escape": return PlayEscape();
                case "farm": return PlayFarm();
                case "flight": return PlayFlight();
                case "gallery": return PlayGallery();
                case "gentle": return PlayGentle();
                case "golf": return PlayGolf();
                case "hockey": return PlayHockey();
                case "hoops": return PlayHoops();
                case "learn": return PlayLearn();
                case "mini_golf": return PlayMiniGolf();
                case "playground": return PlayPlayground();
                case "quest": return PlayQuest();
                case "race": return PlayRace();
                case "rescue": return PlayRescue();
                case "siege": return PlaySiege();
                case "storm": return PlayStorm();
                case "surprise": return PlaySurprise();
                case "tanks": return PlayTanks();
                case "treasure": return PlayTreasure();
                case "zombies": return PlayZombies();
            }
            return null;
        }

        IEnumerator Win(float within)
        {
            yield return Until(() => Number("wins") > 0, within);
            Assert.AreEqual(1, Number("wins"), "the goal was not reached");
        }

        // ------------------------------------------------------------------ hands

        /// <summary>Walks up to something and presses it: an empty hand pointed at it, and the trigger.</summary>
        IEnumerator WalkUpAndPress(string id, float near = 1.6f)
        {
            yield return WalkTo(Middle(id), near);
            Vector3 at = Middle(id);
            Hand(_rig.Head.position + Vector3.down * 0.25f + (at - _rig.Head.position).normalized * 0.35f, at);
            yield return Click();
        }

        /// <summary>Something loose picked up where it lies, carried on foot, and let go over `to`.</summary>
        IEnumerator Carry(Prop prop, Vector3 to, float near = 0.7f)
        {
            yield return WalkTo(prop.transform.position, 0.8f);
            yield return Take(prop);
            yield return Bring(_rig.Head.position + _rig.Head.forward * 0.45f + Vector3.down * 0.35f, _rig.Head.position + _rig.Head.forward * 5f + Vector3.down * 0.35f);
            yield return WalkTo(to, near);
            yield return Bring(new Vector3(to.x, to.y + 0.5f, to.z), new Vector3(to.x, to.y + 0.5f, to.z + 1f));
            Grip(false);
            yield return Seconds(0.8f);
        }

        /// <summary>What is held, let go of at `from` going `way` metres a second.</summary>
        IEnumerator Throw(Vector3 from, Vector3 way)
        {
            Vector3 hand = way / 1.2f;      // a throw goes a little faster than the hand that threw it
            // The palm behind it, along the way it is to go: the hand is solid, and what leaves it any other way is knocked aside by it.
            Quaternion facing = Quaternion.LookRotation(way);
            // drawn back first, and held there: a hand that has only just got there is still moving fast the other way
            Vector3 back = from - hand * (14 * Frame);
            yield return Bring(back, facing);
            // it is the thing that is to go from there, and it lies a little off the hand
            Vector3 lies = _rig.RightGrabber.Held.Shape.bounds.center - _rig.RightHand.position;
            yield return Bring(back - lies, facing);
            for (int i = 14; i >= 0; i--)
            {
                _right.Put(from - lies - hand * (i * Frame), facing);
                if (i == 0) Grip(false);
                yield return null;
            }
            yield return null;
        }

        /// <summary>The velocity that takes something from one place to another in `seconds`, with the air slowing it.</summary>
        static Vector3 Lob(Vector3 from, Vector3 to, float seconds, float drag = 0.05f)
        {
            float gone = (1f - Mathf.Exp(-drag * seconds)) / drag;      // how far it gets for each m/s it starts with
            return (to - from - Physics.gravity * ((seconds - gone) / drag)) / gone;
        }

        /// <summary>A club, a stick, a putter swung through a ball on the ground, its head moving `speed` along `way`.</summary>
        IEnumerator Swing(Prop ball, Vector3 way, float speed, Func<bool> now = null)
        {
            Prop club = _rig.RightGrabber.Held;
            Assert.IsNotNull(club, "nothing to swing");
            way.y = 0f;
            way.Normalize();
            Vector3 over = ball.Shape.bounds.center + Vector3.up * (club.Length - 0.02f);
            float run = 0.35f;
            // over it first and then down behind it, so as not to touch it on the way
            Quaternion held = Quaternion.LookRotation(Vector3.down, way);
            yield return Bring(over - way * run + Vector3.up * 0.4f, held);
            yield return Bring(over - way * run, held);
            if (now != null) yield return Until(now, 6f);       // drawn back, and waiting for the moment
            for (float d = -run; d < run; d += speed * Frame)
            {
                Vector3 at = over + way * d;
                _right.Put(at, held);
                yield return null;
                if (d < -run + speed * Frame * 1.5f) yield return Seconds(0.15f);     // drawn back, and held there a moment
            }
            Hand(over + way * run + Vector3.up * 1.2f, over + way * run + Vector3.up * 3f);
            yield return null;
        }

        // ------------------------------------------------------------------ guns

        /// <summary>Where to point for a shot to arrive as something moving does.</summary>
        static Vector3 Lead(Vector3 from, Vector3 at, Vector3 moving, AssetDef gun, float faster = 0f)
        {
            if (gun.Hitscan) return at;
            float drag = Library.Asset("energy_ball").Drag;     // what a shot is, unless the gun throws something else
            Vector3 aim = at;
            for (int i = 0; i < 5; i++)
            {
                // the air slows it: it has gone (1 - e^-kt) v / k after t seconds
                float t = Vector3.Distance(from, aim) / Mathf.Max(gun.ShotSpeed + faster, 1f);
                t = -Mathf.Log(Mathf.Max(1f - drag * t, 0.05f)) / drag;
                aim = at + moving * t - 0.5f * Physics.gravity * t * t;
            }
            return aim;
        }

        float _nearest;     // how close the last shots came to it

        /// <summary>The held gun fired at `target` (null: nothing to shoot at just now) until `done`.</summary>
        IEnumerator Shoot(Func<Vector3?> target, Func<bool> done, float within, float every = 0.3f)
        {
            AssetDef gun = _rig.RightGrabber.Held.Def;
            var pace = new Pace();
            float next = Time.time + 0.4f, until = Time.time + within;
            _nearest = float.MaxValue;
            while (!done() && Time.time < until)
            {
                Vector3? now = target();
                Vector3 moving = now.HasValue ? pace.Of(now.Value) : Vector3.zero;
                if (now.HasValue)
                    foreach (Prop p in _world.Props.All) if (p != null && p.GroupId == "shot") _nearest = Mathf.Min(_nearest, Vector3.Distance(p.transform.position, now.Value));
                if (now.HasValue)
                {
                    Look(now.Value);
                    Vector3 hand = _rig.Head.position + _rig.Head.right * 0.15f + Vector3.down * 0.2f + _rig.Head.forward * 0.3f;
                    Hand(hand, Lead(hand, now.Value, moving, gun));
                }
                bool fire = now.HasValue && Time.time >= next;
                if (fire) next = Time.time + every;
                Pull(fire ? 1f : 0f);
                yield return null;
            }
            Pull(0f);
            yield return null;
        }

        // ------------------------------------------------------------------ rides

        static Vector3 Level(Vector3 v) { v.y = 0f; return v; }

        /// <summary>Degrees to the right of where the ride points.</summary>
        float Off(Vector3 to) => Vector3.SignedAngle(Level(_rigObject.transform.forward), Level(to - _rigObject.transform.position), Vector3.up);
        float Away(Vector3 to) => Level(to - _rigObject.transform.position).magnitude;

        /// <summary>One frame at the wheel of something on the ground: towards `to`, no faster than `fastest`.</summary>
        void Steer(Vector3 to, float fastest)
        {
            float off = Off(to), wanted = Mathf.Abs(off) > 50f ? Mathf.Min(4f, fastest) : Mathf.Abs(off) > 18f ? Mathf.Min(8f, fastest) : fastest;
            Push(new Vector2(Mathf.Clamp(off / 22f, -1f, 1f), 0f), Vector2.zero);
            float speed = _vehicle.Model.Speed;
            Pull(speed < wanted ? 1f : 0f, speed > wanted + 1.5f ? 0.7f : 0f);
        }

        IEnumerator DriveTo(Vector3 to, float near, float fastest, float within = 90f, Func<bool> done = null)
        {
            for (float t = 0f; t < within && Away(to) > near && (done == null || !done()); t += Frame)
            {
                Steer(to, fastest);
                yield return null;
            }
            Assert.IsTrue(Away(to) <= near || done != null && done(), "could not drive to " + to.ToString("F0") + ", and stands at " + _rigObject.transform.position.ToString("F1"));
        }

        IEnumerator Brake()
        {
            Push(Vector2.zero, Vector2.zero);
            for (int i = 0; i < 1500 && _vehicle.Model.Speed > 0.5f; i++) { Pull(0f, 0.8f); yield return null; }
            Pull(0f);
            yield return Seconds(0.3f);
        }

        /// <summary>
        /// One frame of flying a plane towards a place, at so many metres a second: banked round to it, the nose up or
        /// down to its height. What is inside the circle it can turn is flown away from first, as any pilot would.
        /// </summary>
        void Pilot(Vector3 to, float speed, float steepest = 20f)
        {
            Vector3 at = _rigObject.transform.position;
            DriveModel plane = _vehicle.Model;
            float off = Off(to), circle = plane.Speed * plane.Speed / (9.81f * Mathf.Tan(55f * Mathf.Deg2Rad));
            Vector3 middle = at + _rigObject.transform.right * (Mathf.Sign(off) * circle);
            if (Mathf.Abs(off) > 12f && Level(to - middle).magnitude < circle * 0.95f) off = 0f;
            float bank = Mathf.Clamp(off * 3f, -60f, 60f), nose = Mathf.Clamp(Mathf.Atan2(to.y - at.y, Mathf.Max(Away(to), 1f)) * Mathf.Rad2Deg, -steepest, steepest);
            float roll = Mathf.Clamp((bank + plane.VisualRoll) / 10f, -1f, 1f), pull = Mathf.Clamp((nose + plane.VisualPitch) / 4f, -1f, 1f);
            float lever = Mathf.Clamp01(plane.ThrottleLever + (speed - plane.Speed) * 0.1f);
            // back on the stick is up
            Push(new Vector2(0f, Mathf.Clamp((lever - plane.ThrottleLever) * 20f, -1f, 1f)), new Vector2(roll, -pull));
        }

        IEnumerator FlyTo(Vector3 to, float speed, Func<bool> done, float within, string what)
        {
            float nearest = float.MaxValue;
            for (float t = 0f; t < within && !done(); t += Frame)
            {
                Pilot(to, speed);
                nearest = Mathf.Min(nearest, Vector3.Distance(to, _rigObject.transform.position));
                yield return null;
            }
            Assert.IsTrue(done(), what + ": at " + _rigObject.transform.position.ToString("F0") + ", bound for " + to.ToString("F0") + ", and no nearer than " + nearest.ToString("0") + " m");
        }

        // ------------------------------------------------------------------ games of balls

        IEnumerator PlayBowling()
        {
            Assert.AreEqual(1, Number("frame"));
            Assert.AreEqual(0, Number("throws"));
            var down = new List<int>();
            int completed = 0;
            // ten goes and more, at pins that physics decides about
            float[] aim = { 0f, 0.08f, -0.08f, 0.16f, -0.16f };
            for (int go = 0; completed < 9 && go < 20; go++)
            {
                int frame = Number("frame");
                yield return Bowl(aim[go % aim.Length], 8f, down);
                Assert.AreEqual(0, Number("wins"), "won after only " + completed + " frames");
                if (Number("frame") != frame) { completed++; Assert.AreEqual(frame + 1, Number("frame")); }
            }
            Debug.Log("bowling: " + down.Count + " balls, pins down " + string.Join(",", down));
            Assert.AreEqual(9, completed);
            Assert.AreEqual(10, Number("frame"), "the tenth frame is the last the board shows");
            int before = Number("score");
            Fell("pins");
            yield return Seconds(0.5f);
            Assert.AreEqual(0, Number("wins"), "not until a ball of the tenth frame is in");
            Prop ball = null;
            yield return Until(() => (ball = GivenBall()) != null, 8f);
            Roll(ball, 0f, 8f);
            yield return Until(() => Number("wins") > 0, 10f);
            Assert.AreEqual(1, Number("wins"), "a strike in the tenth ends the game");
            Assert.AreEqual(before + 20, Number("score"), "the last frame is in the score shown");
            Assert.AreEqual(1, Number("frame"), "a new game");
            yield return Seconds(6f);
            Assert.AreEqual(1, Number("wins"));
            Assert.AreEqual(0, Number("score"));
            yield return Bowl(0f, 8f, null);
            Assert.AreEqual(1, Number("wins"), "the next game is not won by its first ball");
        }

        /// <summary>
        /// The course as it is played: from the tee, under the windmill and into the cup, and where a putt
        /// stops short the next is from there. Harder the further it is, and always straight at the cup.
        /// </summary>
        IEnumerator PlayMiniGolf()
        {
            var cup = new Vector3(0f, 0f, 12.4f);
            var played = new System.Text.StringBuilder();
            for (int go = 1; go <= 3; go++)
            {
                Prop ball = null;
                yield return Until(() => (ball = GolfBall()) != null && ball.transform.position.z < 2f, 6f);
                Assert.IsNotNull(ball, "no ball at the tee: " + played);
                played.Append("\nhole ").Append(go).Append(" from ").Append(ball.transform.position.ToString("0.00"));
                int strokes = 0, hole = Number("hole");
                for (; strokes < 6 && Number("hole") == hole; strokes++)
                {
                    Vector3 to = Level(cup - ball.transform.position);
                    _world.Rules.Fire("strike", Rules.Of(ball));
                    ball.Unpark();
                    ball.Body.linearVelocity = to.normalized * Mathf.Clamp(1f + to.magnitude * 0.55f, 1.2f, 8f);
                    // until it is in, or has as good as stopped
                    yield return Seconds(0.5f);
                    yield return Until(() => Number("hole") != hole || ball == null || ball.Body.linearVelocity.magnitude < 0.05f, 12f);
                    played.Append("; ").Append(Number("hole") != hole ? "in" : ball != null ? ball.transform.position.ToString("0.00") : "gone");
                }
                Assert.AreNotEqual(hole, Number("hole"), "never in the cup: " + played);
                yield return Seconds(1f);
                Assert.AreEqual(go / 3, Number("wins"), "after hole " + go);
            }
            Debug.Log("mini golf: " + played);
        }

        IEnumerator PlayGolf()
        {
            yield return Take(Given("golf_club"));
            Prop ball = Only("golf_ball");
            Vector3 pin = Middle("flag");
            yield return Swing(ball, pin - ball.transform.position, 6f);
            Assert.AreEqual(1, Number("strokes"), "the club never met the ball");
            yield return Until(() => ball.transform.position.z > 10f, 5f);
            Assert.Greater(ball.transform.position.z, 10f, "it goes down the fairway");
            yield return Until(() => ball.Body.linearVelocity.magnitude < 0.1f, 40f);
            Debug.Log("golf: the first stroke lies at " + ball.transform.position.ToString("F1"));
            // wherever it lies, the next is played from the edge of the green: the way there is not what is tried here
            ball.Unpark();
            Vector3 lie = new Vector3(pin.x, 0f, pin.z - 2.5f);
            ball.Body.position = ball.transform.position = new Vector3(lie.x, _world.SurfaceHeight(lie.x, lie.z) + 0.03f, lie.z);
            ball.Body.linearVelocity = ball.Body.angularVelocity = Vector3.zero;
            _vehicle.PlaceAt(new Vector3(lie.x - 0.6f, _world.SurfaceHeight(lie.x, lie.z), lie.z), 90f);
            yield return Seconds(1.5f);
            Assert.AreEqual(0, Number("wins"));
            yield return Swing(ball, pin - ball.transform.position, 0.9f);
            Assert.AreEqual(2, Number("strokes"));
            yield return Win(10f);
        }

        IEnumerator PlayHockey()
        {
            yield return Take(Given("hockey_stick"));
            // one that is struck may send another in with it, and that is two goals: what is not to be is one puck counted twice
            var went = new HashSet<Prop>();
            Assert.IsTrue(_world.Play.ZoneCentre("goal", out Vector3 net));
            IEnumerator Watch()
            {
                while (true)
                {
                    foreach (Prop p in _world.Props.All)
                        if (p != null && p.Def.Id == "hockey_puck" && Mathf.Abs(p.transform.position.x - net.x) < 1.95f && Mathf.Abs(p.transform.position.z - net.z) < 0.55f) went.Add(p);
                    yield return null;
                }
            }
            Coroutine watch = _app.StartCoroutine(Watch());
            for (int shot = 0; shot < 14 && Number("goals") < 3; shot++)
            {
                Prop puck = null;
                // the last one has come to rest: one that rolls in while the next is on its way is a goal as well
                yield return Until(() => Find(p => p.Def.Id == "hockey_puck" && p.Body.linearVelocity.magnitude > 0.3f) == null, 6f);
                yield return Until(() => (puck = Find(p => p.Def.Id == "hockey_puck" && p.transform.position.z < 3f)) != null, 12f);
                Assert.IsNotNull(puck, "no puck to shoot, with " + Number("goals") + " in");
                int goals = Number("goals");
                _vehicle.PlaceAt(new Vector3(puck.transform.position.x - 0.7f, 0f, puck.transform.position.z - 0.5f), 0f);
                yield return Seconds(0.3f);
                if (puck == null) continue;     // they had all come to rest, and were set out again
                // one corner and then the other, when he will be over at the far side by the time the puck is there: he goes
                // to and fro between 1.1 metres either side of the middle, and it takes less than a second. Aimed at where
                // he was not when it was struck, one shot after another could meet him
                float side = shot % 2 == 0 ? 1f : -1f, last = Him();
                bool Away()
                {
                    float at = Him(), then = at + (at - last) / Frame * 0.87f;
                    last = at;
                    if (Mathf.Abs(then) > 1.1f) then = Mathf.Sign(then) * 2.2f - then;
                    return then * side < -0.45f;
                }
                yield return Swing(puck, new Vector3(0.6f * side, 0f, 13.5f) - puck.transform.position, 6f, Away);
                yield return Until(() => Number("goals") > goals, 3f);
            }
            float Him() { Creature goalie = Who("goalie"); return goalie != null ? goalie.transform.position.x : Middle("goalie").x; }
            Debug.Log("hockey: " + Number("goals") + " goals");
            yield return Win(1f);
            yield return Seconds(1.5f);     // the puck comes back off the net: that is not another goal
            _app.StopCoroutine(watch);
            Assert.GreaterOrEqual(Number("goals"), 3);
            Assert.LessOrEqual(Number("goals"), went.Count, "a puck was counted twice");
            _instead["goals 3"] = "goals " + Number("goals");
        }

        IEnumerator PlayHoops()
        {
            Assert.IsTrue(_world.Play.ZoneCentre("net", out Vector3 _));
            Vector3 hoop = Middle("hoop");
            var ring = new Vector3(0f, 3.05f, 5.92f);       // where the ring of the library's hoop is, whatever the net says
            var went = new System.Text.StringBuilder();
            int through = 0;
            Vector3 off = Vector3.zero;     // how far the last one went wide: the next is aimed that much the other way
            for (int go = 0; go < 8 && Number("baskets") < 2 && Number("clock") > 4; go++)
            {
                Prop ball = null;
                foreach (Prop p in Every("balls")) if (ball == null || Away(p.transform.position) < Away(ball.transform.position)) ball = p;
                int baskets = Number("baskets");
                yield return WalkTo(ball.transform.position, 1.2f, 3f);
                yield return Take(ball);
                // clear of the table and the other balls, and near enough for a high one: it comes down through the ring, not at it
                yield return WalkTo(new Vector3(0.6f, 0f, 2.8f), 0.3f);
                Vector3 from = new Vector3(_rig.Head.position.x, 2f, _rig.Head.position.z) + Level(ring - _rig.Head.position).normalized * 0.4f;
                yield return Throw(from, Lob(from, ring - off, 1.4f));
                float nearest = 99f;
                bool seen = false;
                for (float t = 0f; t < 1.8f && ball != null; t += Frame)
                {
                    Vector3 at = ball.Shape.bounds.center - ring, v = ball.Body.linearVelocity;
                    nearest = Mathf.Min(nearest, at.magnitude);
                    // on its way down and about to be there: where it will be when it is level with the ring
                    if (!seen && v.y < -1f && at.y < 0.45f) { seen = true; off += Level(at + v * (at.y / -v.y)); }
                    yield return null;
                }
                if (nearest < 0.1f) through++;
                went.Append(Number("baskets") > baskets ? " in, by " : " not in, by ").Append(nearest.ToString("0.00"));
            }
            Debug.Log("hoops, " + hoop.ToString("F1") + ":" + went);
            Assert.AreEqual(2, Number("baskets"), through + " went through the ring:" + went);
            yield return Win(31f);
        }

        // ------------------------------------------------------------------ places to walk and carry in

        IEnumerator PlayEscape()
        {
            yield return Solve();
            // once solved, the levers cannot take it back and lock them out of the key
            Press("lever_crown");
            Press("lever_raven");
            yield return Seconds(0.3f);
            Assert.AreEqual(2, Number("step"));
            yield return TakeKey();
            Assert.AreEqual(3, Number("step"));
            yield return LeaveByTheFront();
            Assert.Less(_rig.Head.position.z, -8.75f, "outside");
            Assert.AreEqual(1, Number("wins"));
            yield return Walk(_rigObject.transform.position, 0f, 3f);
            yield return Walk(_rigObject.transform.position, 180f, 3f);
            Assert.AreEqual(1, Number("wins"), "going out again is not escaping again");
            // the clock is left to run out in the test of losing: here only that it cannot take back what is won
            _world.Play.Set("clock", 0.2);
            yield return Seconds(1f);
            Assert.AreEqual(0, Number("losses"), "the clock cannot lose what is won");
            // and shut behind them
            StructureDoor door = null;
            foreach (StructureDoor d in _world.Structures.Doors) if (d.Id == "manor_exit") door = d;
            _vehicle.PlaceAt(new Vector3(0f, 0f, door.transform.position.z - 2.1f), 0f);      // clear of it as it swings
            yield return Seconds(0.3f);
            Vector3 leaf = door.GetComponent<Collider>().bounds.center;
            Hand(_rig.Head.position + (leaf - _rig.Head.position).normalized * 0.5f, leaf);
            yield return Click();
            yield return Seconds(1.5f);
            Assert.IsFalse(door.Open, "shut behind them");
        }

        IEnumerator PlayFarm()
        {
            Assert.Greater(Creature.All.Count, 10, "the herds");
            List<Prop> bales = Every("hay");
            Assert.AreEqual(4, bales.Count);
            for (int i = 0; i < bales.Count; i++)
            {
                Assert.AreEqual(i, Number("fed"));
                yield return Carry(bales[i], new Vector3(1.8f, 0.7f, 6f), 1.3f);
            }
            yield return Win(2f);
        }

        IEnumerator PlayGentle()
        {
            Vector3 basket = Middle("basket");
            List<Prop> shells = Every("shells");
            Assert.AreEqual(12, shells.Count);
            for (int i = 0; i < shells.Count; i++)
            {
                yield return Carry(shells[i], basket + Vector3.up * 0.4f, 1.1f);
                Assert.AreEqual(i + 1, Number("shells"), "shell " + (i + 1) + " let go over the basket");
            }
        }

        IEnumerator PlayLearn()
        {
            int seen = 0;
            foreach (string planet in new[] { "mercury", "venus", "earth", "mars", "jupiter", "saturn" })
            {
                yield return WalkUpAndPress(planet, planet == "jupiter" || planet == "saturn" ? 4.2f : 2.6f);
                Assert.AreEqual(++seen, Number("visited"), planet);
            }
            yield return Win(1f);
            yield return Click();
            Assert.AreEqual(6, Number("visited"), "once each");
        }

        IEnumerator PlayPlayground()
        {
            Assert.AreEqual(0, Tipped("blocks"), "the latch holds the ball until it is let go");
            Assert.AreEqual(0, Number("wins"));
            Assert.Greater(Only("seat").transform.position.y, 0.4f, "the swing hangs");
            Vector3 hung = Only("ball").transform.position;
            yield return WalkUpAndPress("lever");
            yield return Until(() => Number("wins") > 0, 8f);
            Assert.AreEqual(1, Number("wins"), "let go from " + hung.ToString("F2") + " the ball knocked over " + Tipped("blocks") + " of the blocks");
            yield return Seconds(4f);
            Assert.AreEqual(1, Number("wins"));
        }

        IEnumerator PlayTreasure()
        {
            yield return Take(Given("shovel"));
            Prop shovel = _rig.RightGrabber.Held;
            IEnumerator Dig(Vector3 to)
            {
                yield return WalkTo(to, 0.6f);
                Vector3 at = _rig.Head.position + _rig.Head.forward * 0.4f + Vector3.down * 0.4f;
                Hand(at, at + Vector3.down);
                yield return Seconds(0.3f);
                yield return Click();
                yield return Seconds(1.2f);
            }
            yield return Dig(new Vector3(-5f, 0f, 8f));
            Assert.IsNotNull(shovel);
            Assert.Less(_world.Terrain.HeightAt(shovel.transform.position.x, shovel.transform.position.z), -0.1f, "it digs wherever it is used");
            Assert.AreEqual(0, Number("found"));
            for (int i = 0; i < 3; i++) yield return Dig(new Vector3(4f, 0f, 11f));
            Assert.AreEqual(3, Number("found"));
            yield return Win(3f);
            Assert.Greater(Count("treasure_chest"), 0);
        }

        IEnumerator PlayStorm()
        {
            yield return Seconds(4f);
            Assert.Less(_world.Play.PlayerHealth, 100f, "out in the storm it wears them down");
            Vector3 ladder = Middle("ladder_up");
            yield return WalkTo(new Vector3(ladder.x, 0f, ladder.z - 0.55f), 0.15f);
            Look(ladder + Vector3.up * (_rig.Head.position.y - ladder.y));
            yield return ClimbUp(ladder.x, 6.95f);      // the ladder first, and the cliff behind it above that
            Assert.AreEqual(4f, _rigObject.transform.position.y, 0.3f, "standing on the cliff");
            yield return WalkTo(new Vector3(0f, 0f, 9.2f), 0.8f);
            yield return Win(2f);
        }

        // ------------------------------------------------------------------ guns

        IEnumerator PlayGallery()
        {
            yield return Take(Given("target_pistol"));
            string[] targets = { "row_near", "duck_a", "duck_b", "bullseye_far" };
            foreach (string target in targets)
            {
                int score = Number("score");
                float began = Time.time;
                yield return Shoot(() => Middle(target), () => Number("score") > score, 13f);
                Debug.Log("gallery: " + target + ", " + (Number("score") - score) + " points after " + (Time.time - began).ToString("0.0") + " s");
                Assert.Greater(Number("score"), score, target + " can be hit; the nearest shot was " + _nearest.ToString("0.00") + " m off");
                yield return Seconds(0.3f);
            }
            Assert.AreEqual(0, Number("wins"), "not until the time is up");
            yield return Win(61f);
            int last = Number("score");
            yield return Shoot(() => Middle("row_near"), () => false, 3f);
            Assert.AreEqual(last, Number("score"), "after the bell nothing counts");
        }

        IEnumerator PlayZombies()
        {
            yield return Take(Given("pump_shotgun"));
            Vector3? Nearest()
            {
                Creature best = null;
                float d = float.MaxValue;
                foreach (Creature c in Creature.All)
                {
                    if (c == null || !c.Up || Health.IsDead(c.gameObject) || c.Def.Id != "zombie") continue;
                    float away = Away(c.transform.position);
                    if (away < d) { d = away; best = c; }
                }
                return best != null && d < 14f ? best.transform.position + Vector3.up * (best.Height * 0.6f) : (Vector3?)null;
            }
            foreach (string wave in new[] { "wave_1", "wave_2", "wave_3" })
            {
                Assert.AreEqual(wave, _world.Play.Stage);
                yield return Shoot(Nearest, () => _world.Play.Stage != wave, 150f, 0.6f);
                Assert.AreEqual(0, Number("losses"), "overrun in " + wave);
            }
            Assert.AreEqual("dawn", _world.Play.Stage, "with " + Number("kills") + " down");
            Assert.AreEqual(24, Number("kills"), "six, nine, eight and the brute");
            yield return Win(1f);
        }

        // ------------------------------------------------------------------ rides

        IEnumerator PlayCity()
        {
            Debug.Log("city: from " + _rigObject.transform.position.ToString("F1") + " facing " + _rigObject.transform.eulerAngles.y);
            Assert.IsTrue(_world.Play.ZoneCentre("pickup", out Vector3 pickup));
            Assert.IsTrue(_world.Play.ZoneCentre("dropoff", out Vector3 dropoff));
            yield return DriveTo(pickup, 3f, 10f);
            Assert.Greater(Number("meter"), 0, "the meter runs");
            yield return Brake();
            yield return Until(() => Living("fare") == 0, 4f);
            Assert.AreEqual(0, Living("fare"), "she got in");
            // up this street, and along the one the beam is on
            yield return DriveTo(new Vector3(_rigObject.transform.position.x, 0f, dropoff.z - 6f), 8f, 14f);
            yield return DriveTo(dropoff, 5f, 14f, 90f, () => Number("fares") > 0);
            yield return Brake();
            Assert.AreEqual(1, Number("fares"));
        }

        IEnumerator PlayCoaster()
        {
            float highest = 0f;
            Assert.IsTrue(_world.Play.ZoneCentre("station", out Vector3 station));
            int laps = Number("laps");
            for (float t = 0f; t < 120f && Number("laps") == laps; t += Frame)
            {
                highest = Mathf.Max(highest, _rigObject.transform.position.y);
                yield return null;
            }
            Assert.Greater(highest, 24f, "over the top");
            Assert.AreEqual(laps + 1, Number("laps"), "and back at the station");
            Assert.Less(Away(station), 5f);
        }

        IEnumerator PlayRace()
        {
            var road = Kept<IDictionary>(_world.Roads, "_roads")["track"];
            var line = ((List<List<Vector3>>)road.GetType().GetField("Lines").GetValue(road))[0];
            int Nearest()
            {
                int best = 0;
                for (int i = 1; i < line.Count; i++) if (Away(line[i]) < Away(line[best])) best = i;
                return best;
            }
            // the way they are facing
            int at = Nearest(), way = Mathf.Abs(Off(line[(at + 4) % line.Count])) < 90f ? 1 : -1;
            float began = Time.time;
            for (int lap = 1; lap <= 3; lap++)
            {
                for (float t = 0f; t < 120f && Number("lap") < lap; t += Frame)
                {
                    if ((int)(t / Frame) % 6 == 0) at = Nearest();
                    int ahead = at;
                    while (Away(line[ahead]) < 14f) ahead = (ahead + way + line.Count) % line.Count;
                    Steer(line[ahead], 20f);
                    yield return null;
                }
                Assert.AreEqual(lap, Number("lap"), "round the circuit, and stands at " + _rigObject.transform.position.ToString("F1"));
                if (lap < 3) Assert.AreEqual(0, Number("wins"), "after lap " + lap);
            }
            yield return Win(1f);
            Debug.Log("race: three laps in " + (Time.time - began).ToString("0") + " s, the best " + _world.Play.Number("best_lap"));
            yield return Brake();
        }

        IEnumerator PlayRescue()
        {
            Assert.IsNotNull(_vehicle.Model, "flying the helicopter");

            // straight through without slowing: nobody comes up
            Vector3 dara = Climber("climber_a");
            yield return LineUp(dara, 30f);
            float fastest = 0f;
            bool wasIn = false;
            yield return Level(dara, Vector2.up, 8f, () =>
            {
                if (Ask("inside", "ledge_a") > 0f) { wasIn = true; fastest = Mathf.Max(fastest, _vehicle.Speed); }
                return _vehicle.transform.position.z > dara.z + 12f;
            });
            Assert.IsTrue(wasIn, "flew through the beam");
            Assert.Greater(fastest, 5f);
            Assert.AreEqual(0, Number("aboard"), "too fast");

            yield return Winch("climber_a", "ledge_a");
            Assert.AreEqual(1, Number("aboard"));
            yield return Seconds(1f);
            Assert.AreEqual(1, Number("aboard"), "once");
            yield return Land();
            Assert.AreEqual(1, Number("saved"));
            Assert.AreEqual(0, Number("aboard"));
            Assert.AreEqual(0, Number("wins"));
            yield return Land();
            Assert.AreEqual(1, Number("saved"), "an empty helicopter saves no one");

            yield return Winch("climber_b", "ledge_b");
            Assert.AreEqual(1, Number("aboard"));
            yield return Land();
            Assert.AreEqual(2, Number("saved"));
            Assert.AreEqual(1, Number("wins"));
            yield return Land();
            Assert.AreEqual(1, Number("wins"));
            Assert.AreEqual(0, Number("losses"));
        }

        IEnumerator PlayFlight()
        {
            // full throttle down the runway, and off
            Vector3 far = _rigObject.transform.position + _rigObject.transform.forward * 400f + Vector3.up * 60f;
            for (float t = 0f; t < 60f && _vehicle.Model.Altitude < 15f; t += Frame) { Pilot(far, 60f); yield return null; }
            Assert.Greater(_vehicle.Model.Altitude, 14f, "never took off, at " + _vehicle.Speed + " m/s");
            for (int ring = 1; ring <= 4; ring++)
            {
                Assert.IsTrue(_world.Play.ZoneCentre("gate_" + ring, out Vector3 gate));
                yield return FlyTo(gate, 48f, () => Number("rings") >= ring, 90f, "ring " + ring);
                Assert.AreEqual(ring, Number("rings"));
            }
            Assert.AreEqual(0, Number("wins"), "not before she is down");
            // out past the far end of the runway, round, and down it
            var way = new[] { new Vector3(250f, 70f, 760f), new Vector3(0f, 55f, 720f), new Vector3(0f, 22f, 480f) };
            foreach (Vector3 to in way) yield return FlyTo(to, 45f, () => Away(to) < 45f, 90f, "the approach");
            for (float t = 0f; t < 40f && _vehicle.Model.Airborne; t += Frame)
            {
                Vector3 at = _rigObject.transform.position;
                Pilot(new Vector3(0f, at.y - 9f, at.z - 100f), 38f, 6f);
                yield return null;
            }
            Assert.IsFalse(_vehicle.Model.Airborne, "not down");
            yield return Brake();
            yield return Win(2f);
            // she is taxied to the hangar, and stopped again: that is not another landing
            Push(Vector2.up, Vector2.zero);
            yield return Seconds(3f);
            Assert.Greater(_vehicle.Speed, 4f, "taxiing");
            Push(Vector2.down, Vector2.zero);
            yield return Seconds(2f);
            yield return Brake();
            yield return Seconds(1f);
        }

        IEnumerator PlayDogfight()
        {
            float began = Time.time;
            foreach (string bandit in new[] { "bandit_1", "bandit_2", "bandit_3", "ace" })
            {
                int kills = Number("kills");
                float t = 0f, closest = 9999f;
                AssetDef jet = Library.FindAsset("fighter_jet");
                for (int pass = 0; pass < 10 && Number("kills") == kills; pass++)
                {
                    var pace = new Pace(20f);
                    Pull(0f);
                    for (float s = 0f; s < 0.6f && Number("kills") == kills; s += Frame) { pace.Of(Middle(bandit)); yield return null; }
                    if (Number("kills") != kills) break;       // by what was still in the air from the last pass
                    // up behind him: how to get there is flying, and that is played in the flight through the rings
                    Vector3 there = Middle(bandit), goes = Level(pace.Of(there)).normalized;
                    Assert.Greater(goes.magnitude, 0.9f, bandit + " flies");
                    there -= goes * 240f;
                    _rigObject.transform.SetPositionAndRotation(there, Quaternion.LookRotation(goes));
                    _vehicle.Model.Altitude = there.y - _world.SurfaceHeight(there.x, there.z);
                    // and a pass is over when he has been overtaken, or has turned away
                    for (float left = 12f; left > 0f && Number("kills") == kills; left -= Frame, t += Frame)
                    {
                        Assert.AreEqual("fighter_jet", _vehicle.Asset, "out of the jet, with health " + _world.Play.PlayerHealth);
                        Vector3 him = Middle(bandit), at = _rigObject.transform.position, moving = pace.Of(him);
                        float away = Vector3.Distance(him, at), speed = _vehicle.Model.Speed;
                        closest = Mathf.Min(closest, away);
                        Vector3 aim = Lead(at, him, moving, jet, speed);
                        // slowly, for the tightest circle; and never faster than it takes to stay behind him
                        Pilot(aim, Mathf.Clamp(moving.magnitude + (away - 80f) * 0.1f, 45f, 55f));
                        Vector3 nose = Quaternion.AngleAxis(_vehicle.Model.VisualPitch, _rigObject.transform.right) * _rigObject.transform.forward;
                        Pull(away < 260f && Vector3.Angle(nose, aim - at) < 4f ? 1f : 0f);
                        yield return null;
                    }
                }
                Assert.AreEqual(kills + 1, Number("kills"), bandit + " was not shot down in " + t.ToString("0") + " s; as near as " + closest.ToString("0") + " m");
                Debug.Log("dogfight: " + bandit + " down after " + t.ToString("0") + " s");
            }
            Debug.Log("dogfight: all in " + (Time.time - began).ToString("0") + " s, with health " + _world.Play.PlayerHealth);
            yield return Win(1f);
        }

        IEnumerator PlaySurprise()
        {
            Assert.IsTrue(_world.Play.ZoneCentre("at_beacon", out Vector3 beacon));
            var way = new List<Vector3>();
            for (int i = 0; i < 8; i++) way.Add(new Vector3(2f * i, 4f + 1.5f * i, 20f + 14f * i));
            for (int i = 0; i < 8; i++) way.Add(new Vector3(40f - 10f * i, 18f + 0.5f * i, 150f + 10f * i));
            way.Add(beacon);
            foreach (Vector3 to in way)
            {
                float height = to.y;
                for (float t = 0f; t < 40f && Away(to) > 2.5f && Number("wins") == 0; t += Frame)
                {
                    Hover(to, height);
                    yield return null;
                }
            }
            Debug.Log("surprise: " + Number("coins") + " coins");
            yield return Win(1f);
            Assert.Greater(Number("coins"), 8, "the trail leads through the coins");
            // round the far side of it and back: they have been there
            Vector3 past = beacon + Vector3.forward * 40f;
            for (float t = 0f; t < 20f && Away(past) > 4f; t += Frame) { Hover(past, beacon.y); yield return null; }
            for (float t = 0f; t < 20f && Away(beacon) > 4f; t += Frame) { Hover(beacon, beacon.y); yield return null; }
        }

        /// <summary>One frame on something that hovers: turned towards a place, and forward when it is ahead.</summary>
        void Hover(Vector3 to, float height)
        {
            float off = Off(to), up = height - _rigObject.transform.position.y;
            Push(new Vector2(0f, Mathf.Abs(off) < 30f ? Mathf.Clamp(Away(to) / 8f, 0.4f, 1f) : 0f), new Vector2(Mathf.Clamp(off / 20f, -1f, 1f), Mathf.Clamp(up / 3f, -1f, 1f)));
        }

        /// <summary>The gun of what they ride pointed with the right hand, and B.</summary>
        IEnumerator Bombard(Func<Vector3?> target, Func<bool> done, float within, float every, Action drive = null)
        {
            Vector3? last = null;
            Vector3 moving = Vector3.zero;
            float next = Time.time + 1f, until = Time.time + within;
            while (!done() && Time.time < until)
            {
                Vector3? now = target();
                if (now.HasValue && last.HasValue) moving = Vector3.Lerp(moving, Vector3.ClampMagnitude((now.Value - last.Value) / Frame, 20f), 0.1f);
                last = now;
                if (now.HasValue)
                {
                    Vector3 hand = _rig.Head.position + _rigObject.transform.rotation * new Vector3(0.25f, -0.2f, 0.4f);
                    float flight = Vector3.Distance(hand, now.Value) / Mathf.Max(_vehicle.Def.ShotSpeed, 1f);
                    Hand(hand, now.Value + moving * flight);
                }
                drive?.Invoke();
                if (now.HasValue && Time.time >= next) { next = Time.time + every; yield return PressB(); }
                else yield return null;
            }
        }

        IEnumerator PlayTanks()
        {
            foreach (string foe in new[] { "foe_1", "foe_2" })
            {
                bool Down() => Ask("alive", foe) == 0f;
                // round and round it, near enough to hit something that moves: what stands still is hit itself
                void Circle()
                {
                    Vector3 him = Middle(foe), out_ = Level(_rigObject.transform.position - him);
                    Steer(him + Quaternion.Euler(0f, 35f, 0f) * out_.normalized * 48f, 9f);
                }
                yield return Bombard(() => Middle(foe), Down, 150f, 1.2f, Circle);
                Assert.AreEqual(0, Number("losses"), "knocked out by " + foe);
                Assert.IsTrue(Down(), foe + " still fights, " + Away(Middle(foe)).ToString("0") + " m off");
            }
            yield return Win(2f);
        }

        IEnumerator PlaySiege()
        {
            Assert.AreEqual(4, Living("foes"), "nobody fights through a shut gate");
            Assert.AreEqual("breach", _world.Play.Stage);
            yield return Bombard(() => Count("gate") > 0 ? Middle("gate") : (Vector3?)null, () => _world.Play.Stage != "breach", 40f, 1.8f);
            Assert.AreEqual("charge", _world.Play.Stage, "the gate did not fall");
            yield return Win(40f);
        }

        // ------------------------------------------------------------------ the story

        IEnumerator PlayQuest()
        {
            Assert.AreEqual("find_key", _world.Play.Stage);
            yield return WalkTo(new Vector3(7f, 0f, 9f), 1.4f);
            yield return Take(Only("gate_key"));
            Assert.AreEqual("open_gate", _world.Play.Stage);
            Hand(_rig.Head.position + _rig.Head.forward * 0.45f + Vector3.down * 0.35f, _rig.Head.position + _rig.Head.forward * 5f + Vector3.down * 0.35f);
            yield return WalkTo(new Vector3(4f, 0f, 20f), 1f);
            yield return WalkTo(new Vector3(4f, 0f, 28f), 2.5f);
            Assert.AreEqual("dragon", _world.Play.Stage, "the gate opens to its key");
            Assert.AreEqual(0, Count("gate"));
            yield return Seconds(0.5f);
            Grip(false);
            yield return null;
            Prop sword = Given("broadsword");
            yield return Until(() => sword.Floating && _world.Props.WithinReach(sword), 6f);
            yield return Take(sword);
            Assert.AreEqual(1, Living("vharn"));
            // it comes to them: each time it is near enough, a cut from the right and one from the left
            float falls = 0f;
            for (float t = 0f; t < 120f && Living("vharn") > 0; t += 0.4f)
            {
                Creature him = Who("vharn");
                Look(new Vector3(him.transform.position.x, _rig.Head.position.y, him.transform.position.z));
                Vector3 to = Level(him.transform.position - _rig.Head.position), side = Vector3.Cross(Vector3.up, to.normalized);
                Vector3 mid = _rig.Head.position + Vector3.down * 0.4f + to.normalized * 0.5f;
                float from = (int)(t / 0.4f) % 2 == 0 ? 0.6f : -0.6f;
                for (int i = 0; i <= 14; i++) { Hand(mid + side * Mathf.Lerp(from, -from, i / 14f), mid + to * 3f + side * Mathf.Lerp(from, -from, i / 14f)); yield return null; }
                yield return Seconds(0.2f);
                falls = Mathf.Max(falls, 100f - _world.Play.PlayerHealth);
            }
            Assert.AreEqual(0, Living("vharn"), "Vharn still lives; he took " + falls + " off them");
        }
    }
}
