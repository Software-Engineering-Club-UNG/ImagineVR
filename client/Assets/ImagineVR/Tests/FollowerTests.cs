using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The Mac's world as the headset shows it: the same one, whatever happens on the way (#280).</summary>
    public sealed class FollowerTests
    {
        Followed _two;
        GameObject _camera;

        [TearDown]
        public void TearDown()
        {
            _two?.Dispose();
            _two = null;
            if (_camera != null) Object.DestroyImmediate(_camera);
        }

        IEnumerator Until(Func<bool> so, string what, float most = 20f)
        {
            var watch = Stopwatch.StartNew();
            while (!so())
            {
                if (watch.Elapsed.TotalSeconds > most) Assert.Fail("never: " + what);
                yield return null;
                _two.Frame(Time.unscaledDeltaTime);
            }
        }

        IEnumerator Plays(params string[] lines)
        {
            foreach (string line in lines)
            {
                yield return Until(() => _two.Mac.Authority.Stands, "the ground");
                _two.Mac.Play(line);
            }
        }

        /// <summary>The Mac stands, and the headset has all of it.</summary>
        IEnumerator Same(string when)
        {
            _two.Goes = false;
            yield return Until(() => _two.InStep && !_two.Mac.World.Terrain.Settling, "in step " + when);
            var watch = Stopwatch.StartNew();
            yield return Until(() => watch.Elapsed.TotalSeconds > 0.8, "it has settled");
            string differ = _two.Differ();
            if (differ.Length > 0) Assert.Fail(when + "\n" + differ);
            _two.Goes = true;
        }

        [UnityTest]
        public IEnumerator ABallThroughTheGoalCountsOnceInBothWorlds([Values(false, true)] bool drawn, [Values(0, 1, 2)] int loses)
        {
            _two = new Followed(loses);
            if (drawn) _camera = new GameObject("Camera", typeof(Camera));
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            yield return Plays(OwnWorld.Goal);
            yield return Same("when it is built");
            Assert.AreEqual(12, _two.Headset.World.Objects.Get("wood").Items.Count, "precondition: there is a wood");

            OwnWorld mac = _two.Mac;
            yield return Until(() => mac.HasLease, "it goes");
            int before = mac.Commits.Count;
            Prop shown = _two.Headset.World.Props.All.Single(p => p.GroupId == "ball");
            float furthest = 0f;
            mac.Kick("ball", new Vector3(0f, 1f, -9f));
            yield return Until(() => { furthest = Mathf.Min(furthest, shown.transform.position.z); return mac.Changes("game", before).Any(each => each.Under("vars") != null); }, "the goal");
            yield return Until(() => { furthest = Mathf.Min(furthest, shown.transform.position.z); return mac.Changes("door", before).Count > 0; }, "the door");
            Assert.Less(furthest, -8f, "the headset saw it fly");
            yield return Same("when the door is open");
            World world = _two.Headset.World;
            Assert.AreEqual(1.0, world.Play.Progress().Under("vars")["score"]);
            Assert.AreEqual((true, false), HostedState.Doors(world)["way"]);
            Assert.AreEqual(1, world.Objects.Groups.Where(g => g.Id == "cup").Sum(g => g.Items.Count) + world.Props.All.Count(p => p.GroupId == "cup"));
            Assert.AreEqual(1, _two.Worlds, "nothing was built anew");
            if (loses != 0) Assert.Greater(_two.Asked, 0, "precondition: something was lost");

            // it is over, and a headset that has nothing gets what this one has
            var all = new HostedSnapshot { Id = "0", G = 1, Rev = mac.Authority.Revision, Tick = mac.Authority.Tick, Lines = mac.Authority.Snapshot() };
            bool? stands = null;
            _two.Headset.Whole(all, good => stands = good);
            yield return Until(() => stands != null, "it stands");
            Assert.IsTrue(stands.Value);
            Assert.AreNotSame(world, _two.Headset.World);
            yield return Same("built anew");
        }

        static readonly string[] Rich =
        {
            "{'op':'sky','preset':'morning','cycle':600,'t':0.1}",
            "{'op':'terrain','type':'hills','height':0.4,'t':0.1,'seed':3}",
            "{'op':'road','id':'street','kind':'street','points':[[-60,0,40],[60,0,40]],'traffic':{'count':3}}",
            "{'op':'scatter','asset':'pine_tree','count':40,'radius':[15,60]}",
            "{'op':'scatter','id':'rocks','asset':'rock','count':8,'radius':[4,9],'solid':true,'health':3,'tint':'#8080FF'}",
            "{'op':'spawn','id':'crates','asset':'crate','at':[3,0,5],'physics':true,'repeat':4,'step':[0,1,0],'health':2}",
            "{'op':'spawn','id':'dogs','asset':'dog','at':[-5,0,9],'behavior':'wander','repeat':2,'step':[2,0,0]}",
            "{'op':'spawn','id':'mill','asset':'windmill','at':[-20,0,25],'rot_y':40,'label':'Mill'}",
            "{'op':'spawn','id':'lamp','asset':'street_lamp','at':[6,0,8]}",
            "{'op':'structure','id':'home','theme':'house','entry':'hall','at':[-14,0,-6],'zones':[{'id':'hall','center':[0,0,0],'size':[8,3,8],'openings':[{'side':'south','door':'way'}]}],'doors':[{'id':'way'}]}",
            "{'op':'door','id':'way','state':'lock'}",
            "{'op':'var','name':'left','value':90,'rate':-1,'as':'time','label':'Left'}",
            "{'op':'stage','id':'one','goal':'Find the mill','first':true}",
            "{'op':'sculpt','mode':'crater','at':[12,0,-12],'radius':4,'depth':1.5}",
            "{'op':'modify','id':'lamp','at':[8,0,9],'scale':1.5}",
        };

        [UnityTest]
        public IEnumerator WhateverIsInItItIsTheSameWorldFromCommitsAndFromASnapshot([Values(false, true)] bool later)
        {
            _two = new Followed(later ? 0 : 3);
            if (!later) { _two.Enters(); yield return Until(() => _two.InStep, "it is in"); }
            yield return Plays(Rich);
            if (later) _two.Enters();
            yield return Same("when it is built");
            World world = _two.Headset.World;
            Assert.AreEqual(2, Creature.All.Count(c => c.GroupId == "dogs" && HostedState.Of(world, c)));
            yield return Until(() => _two.Mac.Authority.Tick > 180, "it goes on for a while");
            // something is hurt, something goes, something is taken out of the middle
            World mac = _two.Mac.World;
            Rules.Subject rock = Rules.Of(Hittable.All.First(h => h.Group == "rocks" && HostedState.Of(mac, h)));
            rock.Amount = 1f;
            Health.Strike(mac, rock);
            mac.Props.Destroy(mac.Props.All.First(p => p.GroupId == "crates"));
            mac.Objects.Take(mac.Objects.Get("rocks"), 5);
            Object.FindObjectsByType<Mover>(FindObjectsSortMode.InstanceID).First(m => HostedState.Of(mac, m)).SetTint(Color.red);
            yield return Plays("{'op':'spawn','id':'lamp','asset':'street_lamp','at':[7,0,-8]}", "{'op':'remove','id':'mill'}");
            yield return Until(() => _two.Mac.Authority.Tick > 400, "and a while more");
            yield return Same("after all that");
            // and one that comes to it now, with what is built again from the statements and what is not there any more
            var all = new HostedSnapshot { Id = "0", G = 1, Rev = _two.Mac.Authority.Revision, Tick = _two.Mac.Authority.Tick, Lines = _two.Mac.Authority.Snapshot() };
            bool? stands = null;
            _two.Goes = false;
            _two.Headset.Whole(all, good => stands = good);
            yield return Until(() => stands != null, "it stands");
            Assert.AreNotSame(world, _two.Headset.World);
            yield return Same("built anew");
            world = _two.Headset.World;
            Assert.AreEqual(7, world.Objects.Get("rocks").Items.Count);
        }

        [UnityTest]
        public IEnumerator WhatIsShownStaysUntilTheNextStandsAndIfThatIsBroken()
        {
            _two = new Followed();
            yield return Plays("{'op':'sky','preset':'morning','t':0.1}", "{'op':'terrain','type':'hills','t':0.1}", "{'op':'scatter','id':'wood','asset':'pine_tree','count':200,'radius':[10,60]}",
                "{'op':'spawn','id':'crates','asset':'crate','at':[3,0,5],'physics':true,'repeat':20,'step':[0,0,1.5]}");
            for (int i = 0; i < 6; i++) yield return Plays("{'op':'scatter','asset':'rock','count':300,'radius':[10,90],'seed':" + i + "}");
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            World world = _two.Headset.World;
            byte[] lines = _two.Mac.Authority.Snapshot();
            HostedSnapshot All(byte[] data) => new HostedSnapshot { Id = "0", G = 1, Rev = _two.Mac.Authority.Revision, Tick = _two.Mac.Authority.Tick, Lines = data };

            bool? stands = null;
            _two.Headset.Whole(All(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(lines) + "nonsense\n")), good => stands = good);
            yield return Until(() => { if (stands == null) Assert.AreSame(world, _two.Headset.World); return stands != null; }, "it is given up");
            Assert.IsFalse(stands.Value);
            Assert.AreSame(world, _two.Headset.World);
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("not_understood"));

            // it is read bit by bit, and not all of it in the frame in which it comes, nor in the next: one that is broken since then is found to be so
            byte[] torn = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("{\"op\":\"state\",\"k\":\"hurt\",\"list\":[[1,1,2],[2,1,2],[3,1,2],[4,1,2],[5,1,2],[6,1,2],[7,1,2],[8,1,2]]}\n", 20000)));
            stands = null;
            _two.Headset.Whole(All(torn), good => stands = good);
            _two.Headset.Tick(1f / 90f);
            Assert.IsNull(stands, "all of it was read in one frame");
            torn[torn.Length - 2] = (byte)'!';
            LogAssert.ignoreFailingMessages = true;
            yield return Until(() => stands != null, "it is given up as well");
            LogAssert.ignoreFailingMessages = false;
            Assert.IsFalse(stands.Value);

            stands = null;
            int hidden = 0;
            _two.Headset.Whole(All(_two.Mac.Authority.Snapshot()), good => stands = good);       // as it is by now: the crates have settled since
            yield return Until(() =>
            {
                if (stands != null) return true;
                Assert.IsTrue(world != null && world.gameObject.activeInHierarchy, "it went before the other was there");
                foreach (World other in Object.FindObjectsByType<World>(FindObjectsSortMode.None))
                    if (other != world && other != _two.Mac.World) foreach (Renderer r in other.GetComponentsInChildren<Renderer>()) { Assert.IsTrue(r.forceRenderingOff, r.name + " is seen before all of it stands"); hidden++; }
                return false;
            }, "it stands");
            Assert.Greater(hidden, 0, "precondition: it took some frames");
            Assert.IsTrue(_two.Headset.World.GetComponentsInChildren<Renderer>().All(r => !r.forceRenderingOff));
            yield return null;
            Assert.IsTrue(world == null, "the one before is gone");
            yield return Same("built anew");
        }

        [UnityTest]
        public IEnumerator WhatMovesIsShownATenthOfASecondLateAndGoesOnForAnother()
        {
            _two = new Followed();
            yield return Plays("{'op':'sky','preset':'morning'}", "{'op':'spawn','id':'ball','asset':'ball','at':[0,1,4],'physics':true}");
            _two.Goes = false;
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            Prop ball = _two.Headset.World.Props.All.Single();
            long from = _two.Mac.Authority.Tick, rev = _two.Mac.Authority.Revision;
            var moves = new HostedMotion { G = 1, Rev = rev, Rate = 1f, Count = 1 };
            for (int step = 0; step < 30; step++) _two.Headset.Tick(1f / 90f);      // the world has stood for a while
            // 9 m/s to the right, 30 times a second: so 0.1 m in each step
            for (int step = 0; step <= 90; step++)
            {
                if (step % 3 == 0)
                {
                    moves.Tick = from + step;
                    moves.Things[0] = new HostedMotion.Thing { I = ball.Number, At = new Vector3(step * 0.1f, 1f, 4f), Turn = Quaternion.identity, Speed = new Vector3(9f, 0f, 0f) };
                    _two.Headset.Moves(moves);
                }
                _two.Headset.Tick(1f / 90f);
                if (step > 12) Assert.AreEqual((step - 9) * 0.1f, ball.transform.position.x, 0.15f, "at step " + step + " of " + from + ", shown " + _two.Headset.Clock + " " + string.Join(" ", _two.Headset.World.Props.All.Select(p => p.Number + "@" + p.transform.position)) + " for " + ball.Number);
            }
            // nothing more is heard: it goes on by its speed for a tenth of a second behind what was the last, and then stays
            for (int step = 0; step < 60; step++) _two.Headset.Tick(1f / 90f);
            Assert.AreEqual(9.9f, ball.transform.position.x, 0.05f);
            // a commit that it has come to rest further back counts, and an older place that comes late doesn't
            _two.Headset.Commit(new HostedCommit
            {
                G = 1, Rev = rev + 1, Tick = from + 120, Events = new List<object>(), Acts = new List<object>(),
                Changes = new List<object> { Hosted.Said("c", "set", "i", ball.Number, "at", new List<object> { 7.0, 1.0, 4.0 }, "v", null) }
            });
            moves.Tick = from + 111;
            _two.Headset.Moves(moves);
            for (int step = 0; step < 60; step++) _two.Headset.Tick(1f / 90f);
            Assert.AreEqual(7f, ball.transform.position.x, 0.001f);
        }

        [UnityTest]
        public IEnumerator EverythingIsLookedAtOnlyWhenSomethingWasBuiltHereAndNoMoreIsKeptOfWhatNothingShows()
        {
            _two = new Followed();
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            yield return Plays("{'op':'sky','preset':'morning','t':0.1}", "{'op':'spawn','id':'ball','asset':'ball','at':[0,1,4],'physics':true}");
            yield return Same("when it is built");
            _two.Goes = false;
            World world = _two.Headset.World;
            Prop ball = world.Props.All.Single();
            // something that the Mac knows nothing of
            Prop odd = world.Props.SpawnLoose("odd", ball.Def, new Vector3(3f, 1f, 4f), Quaternion.identity, Vector3.one, Color.white);
            long rev = _two.Mac.Authority.Revision, tick = _two.Mac.Authority.Tick;
            void Commit(params Dictionary<string, object>[] changes) => _two.Headset.Commit(new HostedCommit
            {
                G = 1, Rev = ++rev, Tick = ++tick, Events = new List<object>(), Acts = new List<object>(), Changes = changes.ToList<object>()
            });
            var moves = new HostedMotion { G = 1, Rate = 1f };
            void Moves() { (moves.Tick, moves.Rev) = (tick, rev); _two.Headset.Moves(moves); _two.Headset.Tick(1f / 90f); }

            Commit(Hosted.Said("c", "set", "i", (double)ball.Number, "hp", new List<object> { 2.0, 3.0 }));
            Moves();
            Assert.AreEqual(2f, ball.GetComponent<Health>().Hp);
            CollectionAssert.Contains(world.Props.All, odd, "all of it was looked at for a change that builds nothing");
            Commit(Hosted.Said("c", "put", "s", Hosted.Said("op", "var", "name", "n", "value", 1.0), "by", null));
            Moves();
            CollectionAssert.DoesNotContain(world.Props.All, odd);
            CollectionAssert.Contains(world.Props.All, ball);

            // one of which this app has no picture goes about for a long time
            Commit(Hosted.Said("c", "made", "list", new List<object> { Hosted.Said("i", 999999.0, "as", "prop", "of", "x", "asset", "no_such_thing", "at", new List<object> { 0.0, 1.0, 0.0 }, "q", new List<object> { 0.0, 0.0, 0.0, 1.0 }) }));
            moves.Count = 1;
            for (int i = 0; i < 300; i++)
            {
                tick += 3;
                moves.Things[0] = new HostedMotion.Thing { I = 999999, At = new Vector3(i, 1f, 0f), Turn = Quaternion.identity };
                Moves();
                _two.Headset.Tick(2f / 90f);
            }
            object Of(object it, string field) => it.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(it);
            object known = ((IDictionary)Of(Of(_two.Headset, "_shown"), "_things"))[999999];
            Assert.IsNull(Of(known, "Shown"));
            Assert.Less(((ICollection)Of(known, "Was")).Count, 20);
        }

        /// <summary>The headset runs no rule, and says all the same what a press would come to (#261): the Mac tells it of each time that this is another.</summary>
        [UnityTest]
        public IEnumerator WhatAPressWouldComeToIsKnownInTheHeadset([Values(0, 2)] int loses)
        {
            _two = new Followed(loses);
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            yield return Plays("{'op':'terrain','type':'flat','t':0.1}", "{'op':'var','name':'coins','value':0}", "{'op':'spawn','id':'gate','asset':'push_button','at':[0,0,4]}",
                "{'op':'spawn','id':'bell','asset':'push_button','at':[3,0,4]}", "{'op':'spawn','id':'lever','asset':'lever','at':[6,0,4]}", "{'op':'spawn','id':'spare','asset':'lever','at':[9,0,4]}",
                "{'op':'when','id':'opens','event':'press','target':'gate','if':'coins >= 3','do':[{'act':'sound','name':'bell'}]}",
                "{'op':'when','id':'rings','event':'press','target':'bell','cooldown':1,'do':[{'act':'sound','name':'bell'}]}",
                "{'op':'when','id':'pulls','event':'press','target':'lever','once':true,'do':[{'act':'sound','name':'bell'}]}",
                "{'op':'when','id':'never','event':'press','target':'spare','do':[{'act':'sound','name':'bell'}]}");
            OwnWorld mac = _two.Mac;
            mac.World.Rules.Enable("never", false);
            Rules.Press Would(World world, string id) => world.Rules.PressOf(new Rules.Subject { Group = id });
            string Says(World world) => string.Join(" ", new[] { "gate", "bell", "lever", "spare" }.Select(id => Would(world, id)));
            IEnumerator Both(string what, string when)
            {
                yield return Until(() => Says(_two.Headset.World) == what, when + ", and not " + Says(_two.Headset.World));
                Assert.AreEqual(what, Says(mac.World), when);
            }
            yield return Both("Locked Works Works None", "as it is built");

            mac.World.Play.Set("coins", 3.0);
            mac.World.Rules.Fire("press", new Rules.Subject { Group = "lever" });
            mac.World.Rules.Enable("never", true);
            yield return Both("Works Works Used Works", "the coins are there, and the lever has been pulled");
            int before = mac.Commits.Count;
            mac.World.Rules.Fire("press", new Rules.Subject { Group = "bell" });
            yield return Until(() => Would(_two.Headset.World, "bell") == Rules.Press.Soon, "it has just rung");
            yield return Until(() => Would(_two.Headset.World, "bell") == Rules.Press.Works, "it can ring again");
            yield return Until(() => _two.InStep, "in step");
            Assert.AreEqual(2, mac.Changes("press", before).Count, "it is told when it is another, and not as long as it is the same");

            // and to one that comes later
            var all = new HostedSnapshot { Id = "0", G = 1, Rev = mac.Authority.Revision, Tick = mac.Authority.Tick, Lines = mac.Authority.Snapshot() };
            bool? stands = null;
            _two.Headset.Whole(all, good => stands = good);
            yield return Until(() => stands != null, "it stands");
            Assert.AreEqual("Works Works Used Works", Says(_two.Headset.World));
        }

        /// <summary>What an objective is about is told by its name. Where that is the headset sees by itself, in the world that it shows, and no message is spent on it (#262).</summary>
        [UnityTest]
        public IEnumerator TheHeadsetLooksForTheGoalInItsOwnWorld([Values(0, 2)] int loses)
        {
            _two = new Followed(loses);
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            OwnWorld mac = _two.Mac;
            World headset() => _two.Headset.World;
            yield return Plays("{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'ball','asset':'ball','at':[0,0.2,6],'physics':true}", "{'op':'zone','id':'cup','at':[0,0.1,20],'radius':1}",
                "{'op':'hud','objective':'Bring the ball','at':'ball'}");
            yield return Until(() => headset().Play.Mark == "ball" && headset().Play.Goal.Find(out _), "it knows what it is about");
            Prop there = mac.World.Props.All.Single();
            int before = mac.Commits.Count;
            there.Body.AddForce(new Vector3(0f, 1f, 4f), ForceMode.VelocityChange);
            yield return Until(() => there.transform.position.z > 8f, "it rolls");
            Assert.IsTrue(headset().Play.Goal.Find(out Bounds at));
            Assert.Less(Vector3.Distance(at.center, headset().Props.All.Single().transform.position), 0.05f, "it is where the headset shows the ball");
            CollectionAssert.IsEmpty(mac.Changes("game", before), "nothing is told of where it is");

            mac.Play("{'op':'hud','objective':'Now the cup','at':'cup'}");
            yield return Until(() => headset().Play.Mark == "cup" && headset().Play.Goal.Find(out _) && headset().Play.Goal.Zone, "another objective, another mark");
            yield return Until(() => _two.InStep, "in step");
            var all = new HostedSnapshot { Id = "0", G = 1, Rev = mac.Authority.Revision, Tick = mac.Authority.Tick, Lines = mac.Authority.Snapshot() };
            bool? stands = null;
            _two.Headset.Whole(all, good => stands = good);
            yield return Until(() => stands != null, "it stands");
            Assert.AreEqual(("Now the cup", "cup"), (headset().Play.Objective, headset().Play.Mark), "one that comes later knows it");
            mac.Play("{'op':'hud','objective':'Well done'}");
            yield return Until(() => headset().Play.Objective == "Well done", "these are about nothing");
            Assert.IsNull(headset().Play.Mark);
        }

        /// <summary>They get into what the objective is about: from the frame in which they ride it there, it is marked no more. What was the car goes by the same number and is something else to look at.</summary>
        [UnityTest]
        public IEnumerator WhatTheyRideIsNotMarkedInTheHeadset()
        {
            _two = new Followed();
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            OwnWorld mac = _two.Mac;
            yield return Plays("{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'cart','asset':'golf_cart','at':[0,0,5]}", "{'op':'hud','objective':'Get into the cart','at':'cart'}");
            Goal seen() => _two.Headset.World.Play.Goal;
            yield return Until(() => seen().Find(out _), "it is marked");
            Placement cart = mac.World.Objects.Get("cart").Items.Single();
            Wearer wearer = Hosted.Wearing();
            wearer.Left = wearer.Right;
            Vector3 reach = cart.Position + Vector3.up * 0.65f - Vector3.forward * 2f;
            wearer.Rig = new Vector3(reach.x, 0f, reach.z - 0.3f);
            wearer.Right.At = reach - wearer.Rig;
            mac.Authority.Posed(wearer, 1000);
            Assert.AreEqual("done", mac.Authority.Acted(Hosted.Said("k", "act", "g", 1, "a", 1, "do", "board", "hand", "r", "in", 0, "jump", 0,
                "i", cart.Number, "at", HostedState.Numbers(reach.x, reach.y, reach.z, 0, 0, 0, 1))).Text("code"));
            int frames = 0;
            yield return Until(() =>
            {
                bool rides = _two.Headset.Riding != null, marked = seen().Find(out _);
                Assert.IsFalse(rides && marked, "marked in frame " + frames + " of the ride");
                return rides && ++frames > 40;
            }, "they ride");
            Assert.IsFalse(mac.World.Play.Goal.Find(out _), "nor on the Mac");
        }

        /// <summary>What was said of a press belongs to the world that it was said in. A baseline stands for all, and says nothing of what would fire.</summary>
        [UnityTest]
        public IEnumerator WhatWasSaidOfAPressIsNotKeptForAnotherWorld([Values("unlocked while they are away", "another world with a rule of that name")] string how)
        {
            _two = new Followed();
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            OwnWorld mac = _two.Mac;
            const string gate = "{'op':'spawn','id':'gate','asset':'push_button','at':[0,0,4]}", rule = "{'op':'when','id':'win','event':'press','target':'gate',WHEN'do':[{'act':'sound','name':'bell'}]}";
            Rules.Press Would() => _two.Headset.World.Rules.PressOf(new Rules.Subject { Group = "gate" });
            bool Told() => System.Text.Encoding.UTF8.GetString(mac.Authority.Snapshot()).Contains("\"k\":\"press\"");
            yield return Plays("{'op':'terrain','type':'flat','t':0.1}", "{'op':'var','name':'coins','value':0}", gate, rule.Replace("WHEN", "'if':'coins >= 3',"));
            yield return Until(() => Would() == Rules.Press.Locked, "the gate is locked");
            Assert.IsTrue(Told());

            _two.Breaks();
            if (how.StartsWith("unlocked")) mac.World.Play.Set("coins", 3.0);
            else yield return Plays("{'op':'clear','everything':true}", "{'op':'terrain','type':'flat','t':0.1}", gate, rule.Replace("WHEN", ""));
            yield return Until(() => mac.Authority.Stands && !Told(), "the Mac has nothing to say of it any more");
            Assert.AreEqual(Rules.Press.Locked, Would(), "they are away");
            World was = _two.Headset.World;
            _two.Enters();
            yield return Until(() => _two.Headset.World != was && _two.InStep, "they are back");
            Assert.AreEqual(Rules.Press.Works, Would());
        }

        /// <summary>The place is cleared and built again in one go, with a rule of the same name that is as locked as the one before: the Mac has nothing to tell of it.</summary>
        [UnityTest]
        public IEnumerator ARuleThatIsBuiltAgainIsAsLockedAsBefore()
        {
            _two = new Followed();
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            const string gate = "{'op':'spawn','id':'gate','asset':'push_button','at':[0,0,4]}", locked = "{'op':'when','id':'win','event':'press','target':'gate','if':'coins >= 3','do':[{'act':'sound','name':'bell'}]}";
            Rules.Press Would() => _two.Headset.World.Rules.PressOf(new Rules.Subject { Group = "gate" });
            yield return Plays("{'op':'terrain','type':'flat','t':0.1}", "{'op':'var','name':'coins','value':0}", gate, locked);
            yield return Until(() => Would() == Rules.Press.Locked, "the gate is locked");
            foreach (string line in new[] { "{'op':'clear','keep':['terrain']}", "{'op':'var','name':'coins','value':0}", gate, locked }) _two.Mac.Play(line);
            yield return Until(() => _two.InStep && _two.Headset.World.Rules.Count == 1, "it is built again");
            var watch = Stopwatch.StartNew();
            yield return Until(() => watch.Elapsed.TotalSeconds > 0.6, "and some time goes by");
            Assert.AreEqual(Rules.Press.Locked, _two.Mac.World.Rules.PressOf(new Rules.Subject { Group = "gate" }));
            Assert.AreEqual(Rules.Press.Locked, Would());
        }

        /// <summary>A condition near its limit can change many times a second, and one with chance in it whenever it is asked. A commit isn't spent on each.</summary>
        [UnityTest]
        public IEnumerator WhatChangesAllTheTimeIsNotToldEachTime()
        {
            _two = new Followed();
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            yield return Plays("{'op':'terrain','type':'flat','t':0.1}", "{'op':'spawn','id':'gate','asset':'push_button','at':[0,0,4]}", "{'op':'spawn','id':'bell','asset':'push_button','at':[3,0,4]}", "{'op':'spawn','id':'lever','asset':'lever','at':[6,0,4]}",
                "{'op':'when','id':'luck','event':'press','target':'gate','if':'rand(0,1) < 0.5','do':[{'act':'sound','name':'bell'}]}",
                "{'op':'when','id':'lucks','event':'press','target':'bell','do':[{'act':'sound','name':'bell','if':'rand(0,1) < 0.5'}]}",
                "{'op':'when','id':'blinks','event':'press','target':'lever','if':'time % 0.0667 < 0.0333','do':[{'act':'sound','name':'bell'}]}");
            OwnWorld mac = _two.Mac;
            yield return Until(() => _two.InStep, "all is told");
            int before = mac.Commits.Count;
            long tick = mac.Authority.Tick;
            yield return Until(() => mac.Authority.Tick - tick >= 270, "three seconds");
            Assert.AreEqual(0, mac.Changes("press", before).Count, "commits in three seconds");
            Assert.AreEqual(Rules.Press.Works, _two.Headset.World.Rules.PressOf(new Rules.Subject { Group = "gate" }));
        }

        [UnityTest]
        public IEnumerator NothingFallsThinksOrIsDecidedInTheHeadset()
        {
            _two = new Followed();
            _two.Enters();
            yield return Until(() => _two.InStep, "it is in");
            yield return Plays("{'op':'sky','preset':'morning','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}", "{'op':'var','name':'n','value':0}",
                "{'op':'spawn','id':'ball','asset':'ball','at':[0,6,4],'physics':true,'health':3}", "{'op':'when','id':'blow','event':'hit','target':'ball','do':[{'act':'add','var':'n','by':1000}]}", "{'op':'spawn','id':'dog','asset':'dog','at':[4,0,4],'behavior':'wander'}",
                "{'op':'when','id':'always','event':'every','seconds':0.1,'do':[{'act':'add','var':'n'}]}", "{'op':'zone','id':'all','at':[0,0,0],'size':[90,90,90]}",
                "{'op':'when','id':'in','event':'enter','zone':'all','do':[{'act':'add','var':'n','by':100}]}");
            _two.Goes = false;
            yield return Until(() => _two.InStep, "it has it");
            var watch = Stopwatch.StartNew();
            yield return Until(() => watch.Elapsed.TotalSeconds > 0.4, "it has drawn it to the last step");
            // the Mac's world stands, and the clock of the headset's app doesn't
            _two.Mac.World.gameObject.SetActive(false);
            Object.DestroyImmediate(_two.Mac.Authority);
            World world = _two.Headset.World;
            Time.timeScale = 1f;
            var began = world.Props.All.Single().transform.position;
            Vector3 dog = Creature.All.Single(c => HostedState.Of(world, c)).transform.position;
            Assert.IsFalse(Creature.All.Single(c => HostedState.Of(world, c)).enabled, "it has a mind of its own");
            for (float t = 0f; t < 1.5f; t += Time.deltaTime)
            {
                yield return null;
                Assert.AreEqual(dog, Creature.All.Single(c => HostedState.Of(world, c)).transform.position, "it walks by itself");
                world.Shows();
                _two.Headset.Tick(Time.deltaTime);
            }
            Prop ball = world.Props.All.Single();
            Assert.IsFalse(world.Rules.Fire("hit", Rules.Of(ball)));
            Assert.AreEqual(3f, ball.GetComponent<Health>().Hp, "what hurts it is the Mac's to say");
            Assert.AreEqual(began, world.Props.All.Single().transform.position);
            Assert.AreEqual(dog, Creature.All.Single(c => HostedState.Of(world, c)).transform.position);
            Assert.AreEqual(0.0, world.Play.Progress().Under("vars")["n"]);
        }
    }
}
