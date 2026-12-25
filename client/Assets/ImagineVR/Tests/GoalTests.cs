using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Where the goal is (#262): what an objective is about, by the cases that the service is held to as well, and how the headset shows it.</summary>
    public sealed class GoalTests : PlayedWorld
    {
        GoalMark _shown;
        static readonly Vector3 Eyes = new Vector3(0f, 1.65f, 0f);

        [SetUp]
        public void SetUp()
        {
            Bare();
            Controllers();
            if (_world.Font == null) _world.Font = Resources.Load<TMP_FontAsset>("Fonts/ImagineMono");
            _rigObject.GetComponentInChildren<Terminal>().gameObject.SetActive(false);
            _shown = _rigObject.AddComponent<GoalMark>();
            _shown.Init(_rig);
        }

        [TearDown] public void TearDown() => Sweep();

        void Play(params string[] lines)
        {
            foreach (string line in lines)
            {
                Assert.IsTrue(Statement.TryParse(line.Replace('\'', '"'), out Statement s), line);
                _world.Apply(s);
            }
        }

        IEnumerator Built(params string[] lines)
        {
            Play("{'op':'sky','preset':'clear_noon','t':0.1}", "{'op':'terrain','type':'flat','material':'grass','t':0.2}");
            yield return Ground();
            Play(lines);
            yield return Seconds(0.6f);
        }

        /// <summary>They look that way for so long, from there; `also`: what else is so in each frame.</summary>
        IEnumerator Looks(float yaw, float pitch, float seconds, float roll = 0f, Vector3? from = null, System.Action also = null)
        {
            void Look() => _rig.Head.SetPositionAndRotation(from ?? Eyes, Quaternion.Euler(pitch, yaw, roll));
            for (float t = 0f; t < seconds; t += Frame)
            {
                yield return null;
                if (t > 0f) also?.Invoke();     // what came of the frame before: WaitForEndOfFrame never fires in batch mode
                Look();
            }
            yield return null;
            also?.Invoke();
            Look();
        }

        int Metres => int.Parse(Regex.Match(_shown.Shown ?? "", @"^\d+").Value);
        Vector3 Way => (_shown.Mark.position - Eyes).normalized;
        /// <summary>Where the arrow is in the view, in degrees to the right and up.</summary>
        Vector2 At
        {
            get
            {
                Vector3 at = _shown.Arrow.localPosition;
                return new Vector2(Mathf.Atan2(at.x, at.z), Mathf.Atan2(at.y, new Vector2(at.x, at.z).magnitude)) * Mathf.Rad2Deg;
            }
        }
        float Points => Mathf.DeltaAngle(0f, _shown.Points.Value);
        Bounds Goal { get { Assert.IsTrue(_world.Play.Goal.Find(out Bounds at)); return at; } }

        [UnityTest]
        public IEnumerator EveryCaseIsMarkedAsBothEndsAreHeldTo()
        {
            yield return Built();
            foreach (Dictionary<string, object> each in ((List<object>)Hosted.Shared("goal-cases")["cases"]).Cast<Dictionary<string, object>>())
            {
                Play("{'op':'clear','everything':true}");
                yield return Seconds(0.5f);
                int n = 0;
                foreach (Dictionary<string, object> step in ((List<object>)each["steps"]).Cast<Dictionary<string, object>>())
                {
                    Play(MiniJson.Serialize(step["send"]));
                    string words = _world.Play.Objective, where = each.Text("why") + ", step " + ++n;
                    Assert.AreEqual(step.Text("mark"), _world.Play.Mark, where);
                    yield return Seconds(0.5f);
                    bool found = _world.Play.Goal.Find(out _);
                    Assert.AreEqual(step.Text("shows"), !found ? null : _world.Play.Goal.Zone ? "zone" : "thing", where);
                    Assert.AreEqual(words, _world.Play.Objective, where + ": the words stay");
                }
            }
        }

        [UnityTest]
        public IEnumerator InViewItStandsStillOverTheGoalAndSaysHowFarItIs()
        {
            yield return Built("{'op':'spawn','id':'barrel','asset':'barrel','at':[0,0,12]}", "{'op':'hud','objective':'Reach the barrel','at':'barrel'}");
            yield return Looks(0f, 0f, 0.6f);
            Bounds barrel = Goal;
            Assert.AreEqual(Vector3.Distance(barrel.ClosestPoint(Eyes), Eyes), Metres, 0.6f);
            Assert.IsNull(_shown.Points);
            Vector3 way = Way, top = new Vector3(barrel.center.x, barrel.max.y, barrel.center.z) - Eyes;
            Assert.Greater(way.y, top.normalized.y + 0.05f, "it covers nothing of it, and isn't in the middle of the view of who looks at it");
            Assert.AreEqual(0f, Mathf.DeltaAngle(Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg, Mathf.Atan2(top.x, top.z) * Mathf.Rad2Deg), 0.1f);

            Vector3 stood = _shown.Mark.position;
            float swung = 0f;
            for (int k = 0; k <= 24; k++) yield return Looks(Mathf.Sin(k * 0.5f) * 14f, Mathf.Sin(k * 0.8f) * 8f, Frame * 2f, Mathf.Sin(k * 0.6f) * 12f, null, () => swung = Mathf.Max(swung, Vector3.Distance(stood, _shown.Mark.position)));
            Assert.Less(swung, 0.02f, "it moves when they turn their head");
            Assert.IsNull(_shown.Points);

            // near enough it isn't needed, and a step back brings nothing yet
            yield return Looks(0f, 20f, 0.8f, 0f, new Vector3(0f, 1.65f, barrel.min.z - 0.6f));
            Assert.IsNull(_shown.Shown);
            Assert.IsNull(_shown.Points);
            yield return Looks(0f, 20f, 0.8f, 0f, new Vector3(0f, 1.65f, barrel.min.z - 1.5f));
            Assert.IsNull(_shown.Shown);
            yield return Looks(0f, 0f, 0.8f, 0f, new Vector3(0f, 1.65f, barrel.min.z - 4f));
            Assert.IsNotNull(_shown.Shown);
        }

        [UnityTest]
        public IEnumerator OutOfViewAnArrowStandsStillAtThatEdgeOfIt()
        {
            yield return Built("{'op':'spawn','id':'barrel','asset':'barrel','at':[0,0,12]}", "{'op':'hud','objective':'Reach the barrel','at':'barrel'}");
            yield return Looks(0f, 0f, 0.6f);
            yield return Looks(-90f, 0f, 0.35f);
            Assert.IsNull(_shown.Points, "a look aside brings nothing yet");
            yield return Looks(-90f, 0f, 0.8f);
            Assert.IsNull(_shown.Shown);
            Assert.AreEqual(0f, Points, 12f, "it is on the right");
            Assert.AreEqual(30f, At.x, 1f);

            // they turn, look up and down a little and tilt their head: it is where it was in the view
            Vector2 was = At;
            float swung = 0f, leaps = 0f;
            Vector3 last = _shown.Arrow.localPosition;
            void Swings()
            {
                (swung, leaps) = (Mathf.Max(swung, Vector2.Distance(was, At)), Mathf.Max(leaps, Vector3.Distance(last, _shown.Arrow.localPosition)));
                last = _shown.Arrow.localPosition;
            }
            for (int k = 0; k <= 30; k++) yield return Looks(-90f - k, Mathf.Sin(k * 0.4f) * 6f, Frame, 0f, null, Swings);
            Assert.Less(swung, 5f);
            Assert.Less(leaps, 0.05f);

            // behind them it doesn't jump from one side to the other
            yield return Looks(-170f, 0f, 0.3f);
            Assert.AreEqual(0f, Points, 12f);
            yield return Looks(-190f, 0f, 0.3f);
            Assert.AreEqual(0f, Points, 12f, "the same way round");
            yield return Looks(-250f, 0f, 0.3f);
            Assert.AreEqual(180f, Mathf.Abs(Points), 12f, "now the other way is much shorter");
            Assert.AreEqual(-30f, At.x, 1f);

            yield return Looks(0f, -60f, 0.6f);
            Assert.AreEqual(-90f, Points, 5f, "it is below");
            yield return Looks(0f, 60f, 0.6f);
            Assert.AreEqual(90f, Points, 5f, "it is above");
            Assert.AreEqual(21f, At.y, 1f);
            yield return Looks(0f, 0f, 0.6f);
            Assert.IsNull(_shown.Points);
            Assert.IsNotNull(_shown.Shown);
        }

        [UnityTest]
        public IEnumerator ItGoesWithWhatItIsAboutAndComesBeforeWhatHidesIt()
        {
            yield return Built("{'op':'spawn','id':'ball','asset':'ball','at':[0,0,12],'physics':true}", "{'op':'hud','objective':'Catch the ball','at':'ball'}");
            yield return Looks(0f, 0f, 0.6f);
            Prop ball = Only("ball");
            ball.Body.isKinematic = true;
            for (int k = 0; k < 30; k++)
            {
                ball.transform.position += new Vector3(0.1f, 0.02f, 0f);
                Physics.SyncTransforms();
                yield return Looks(0f, 0f, Frame);
                Vector3 to = ball.transform.position - Eyes, way = Way;
                Assert.AreEqual(Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg, Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg, 0.7f, "it goes along with it");
            }

            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.position = new Vector3(0f, 2f, 5f);
            wall.transform.localScale = new Vector3(20f, 8f, 0.2f);
            try
            {
                yield return Looks(0f, 0f, 1.5f);
                Assert.IsNotNull(_shown.Shown, "behind a wall they need it most");
                Assert.Less(_shown.Mark.position.z, 4.9f, "it is seen before the wall, and not in it");
                Assert.Greater(_shown.Mark.position.z, 4f);
                Assert.AreEqual(Vector3.Distance(Goal.ClosestPoint(Eyes), Eyes), Metres, 0.6f, "the metres are those to the ball");
            }
            finally { Object.DestroyImmediate(wall); }

            // what they hold needs no mark, and what is gone has none
            ball.Body.isKinematic = false;
            _right.Put(ball.transform.position, Quaternion.identity);
            yield return Looks(0f, 0f, 0.1f);
            Grip(true);
            yield return Looks(0f, 0f, 0.6f);
            Assert.IsTrue(ball.Held);
            _right.Put(new Vector3(0.2f, 1.2f, 3f), Quaternion.identity);
            yield return Looks(0f, 0f, 0.6f);
            Assert.IsNull(_shown.Shown, "they have it");
            Assert.IsNull(_shown.Points);
            Grip(false);
            yield return Looks(0f, 0f, 0.8f);
            Assert.IsFalse(ball.Held);
            yield return Looks(0f, 25f, 0.8f);       // (it lies at their feet, almost)
            Assert.IsNotNull(_shown.Shown, "it lies at " + ball.transform.position);
            Play("{'op':'remove','id':'ball'}");
            yield return Looks(0f, 0f, 0.5f);
            Assert.IsNull(_shown.Shown);
            Assert.IsNull(_shown.Points);
            Assert.AreEqual("Catch the ball", _world.Play.Objective);
        }

        [UnityTest]
        public IEnumerator ItIsKeptWithTheGameAndWithTheWordsItBelongsTo()
        {
            yield return Built("{'op':'zone','id':'cup','at':[0,0.1,9],'radius':1}", "{'op':'hud','objective':'Putt it home','at':'cup'}");
            Dictionary<string, object> kept = MiniJson.ParseObject(MiniJson.Serialize(_world.Play.Progress()));
            Assert.AreEqual("cup", kept.Text("mark"));
            Play("{'op':'hud','objective':'Find the key'}");
            Assert.IsNull(_world.Play.Mark);
            Assert.IsFalse(_world.Play.Progress().ContainsKey("mark"));
            _world.Play.Resume(Statement.Wrap(kept));
            Assert.AreEqual(("Putt it home", "cup"), (_world.Play.Objective, _world.Play.Mark));
            Assert.IsTrue(_world.Play.Goal.Find(out _) && _world.Play.Goal.Zone);

            var ledger = new Ledger();
            foreach (string line in new[] { "{\"op\":\"hud\",\"objective\":\"Putt it home\",\"at\":\"cup\"}", "{\"op\":\"hud\",\"banner\":\"Halfway\",\"show\":[\"score\"]}" })
            {
                Assert.IsTrue(Statement.TryParse(line, out Statement s));
                ledger.Record(s);
            }
            StringAssert.Contains("\"at\":\"cup\"", ledger.Lines().Single(), "words for a moment leave it");
            Assert.IsTrue(Statement.TryParse("{\"op\":\"hud\",\"objective\":\"Find the key\"}", out Statement other));
            ledger.Record(other);
            StringAssert.DoesNotContain("\"at\"", ledger.Lines().Single(), "a save must not lead to the cup with the words of the key");
        }

        /// <summary>What they ride goes along with their head: its windscreen isn't between them and the goal, or the mark would stand before their face while they look far away.</summary>
        [UnityTest]
        public IEnumerator WhatTheyRideDoesNotStandInTheWay([Values("sports_car", "prop_plane")] string asset)
        {
            yield return Built("{'op':'spawn','id':'tower','asset':'tower','at':[0,0,90]}", "{'op':'hud','objective':'Reach the tower','at':'tower'}", "{'op':'ride','asset':'" + asset + "'}");
            yield return Seconds(1f);
            Assert.IsTrue(_vehicle.Riding);
            // from where the rider's eyes are, whichever way they look
            Vector3 eyes = _rig.Head.position, to = Vector3.ProjectOnPlane(Goal.center - eyes, Vector3.up);
            float yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            foreach (float aside in new[] { 0f, -20f, 20f })
            {
                yield return Looks(yaw + aside, 0f, 1f, 0f, eyes);
                Assert.IsNotNull(_shown.Shown);
                Assert.Greater(Vector3.Distance(_shown.Mark.position, eyes), 15f, asset + ": it stands before their face");
            }
            yield return Looks(yaw - 90f, 0f, 1.2f, 0f, eyes);
            Assert.IsNotNull(_shown.Points);
            Assert.Greater(_shown.Arrow.localPosition.magnitude, 1.9f, asset);
            if (asset == "sports_car") yield break;
            yield return Looks(yaw, 0f, 1f, 0f, eyes);
            PlayAlongTests.Photo("9-in-a-plane", _world, eyes, eyes + _rig.Head.forward, 84f, 1280, 1100, "goal");
        }

        /// <summary>A hand before their face is nothing that hides the goal: the mark would jump on to it.</summary>
        [UnityTest]
        public IEnumerator TheirOwnHandDoesNotStandInTheWay()
        {
            yield return Built("{'op':'spawn','id':'barrel','asset':'barrel','at':[0,0,12]}", "{'op':'hud','objective':'Reach the barrel','at':'barrel'}");
            yield return Looks(0f, 0f, 0.6f);
            _right.Put(Eyes + Way * 0.9f, Quaternion.identity);
            yield return Looks(0f, 0f, 0.8f);
            Assert.Greater(Vector3.Distance(_shown.Mark.position, Eyes), 9f);
            Assert.AreEqual(0.9f, Vector3.Distance(_rig.RightHand.position, Eyes), 0.05f, "it is there");
        }

        /// <summary>The one that is meant is in their hand: neither the zone of its name nor what is named after it takes the mark. Of several it is the next.</summary>
        [UnityTest]
        public IEnumerator WhatIsInTheirHandIsNotLookedForElsewhere()
        {
            yield return Built("{'op':'spawn','id':'ball','asset':'ball','at':[0,0.3,1],'physics':true}", "{'op':'spawn','id':'ball_spare','asset':'ball','at':[4,0.3,9],'physics':true}",
                "{'op':'zone','id':'ball','at':[0,0,14],'radius':2}", "{'op':'hud','objective':'Pick up the ball','at':'ball'}");
            Prop ball = _world.Props.All.Single(p => p.GroupId == "ball");
            Assert.IsTrue(_world.Play.Goal.Find(out Bounds at) && Vector3.Distance(at.center, ball.transform.position) < 0.3f, "the ball");
            _right.Put(ball.transform.position, Quaternion.identity);
            yield return Seconds(0.1f);
            Grip(true);
            yield return Seconds(0.6f);
            Assert.IsTrue(ball.Held);
            Assert.IsFalse(_world.Play.Goal.Find(out _), "they have it");
            Play("{'op':'zone','id':'ball','remove':true}", "{'op':'hud','objective':'Collect the balls','at':'ball_spare'}");
            Assert.IsTrue(_world.Play.Goal.Find(out at) && Mathf.Abs(at.center.x - 4f) < 0.5f);
        }

        /// <summary>One of several is taken: the next is marked in the same moment, and nothing blinks.</summary>
        [UnityTest]
        public IEnumerator OfSeveralTheNextIsMarkedAtOnce()
        {
            yield return Built("{'op':'spawn','id':'coins_1','asset':'coin','at':[0,1,8]}", "{'op':'spawn','id':'coins_2','asset':'coin','at':[3,1,12]}", "{'op':'hud','objective':'Collect the coins','at':'coins'}");
            yield return Looks(0f, 0f, 0.6f);
            Assert.AreEqual(0f, Way.x, 0.03f, "the nearest");
            Play("{'op':'remove','id':'coins_1'}");
            bool gone = false;
            yield return Looks(0f, 0f, 0.4f, 0f, null, () => gone |= _shown.Shown == null);
            Assert.IsFalse(gone);
            Assert.Greater(Way.x, 0.15f, "and then the other");
        }

        /// <summary>How it looks: left in $CHECK_OUT/goal, to be looked at.</summary>
        [UnityTest]
        public IEnumerator HowItLooks()
        {
            yield return Built("{'op':'spawn','id':'barrel','asset':'barrel','at':[2,0,14]}", "{'op':'spawn','id':'tower','asset':'tower','at':[-4,0,45]}", "{'op':'spawn','id':'snowman','asset':'snowman','at':[-3,0,6]}",
                "{'op':'zone','id':'cup','at':[1.5,0.1,5],'radius':0.5,'show':'ring'}", "{'op':'hud','objective':'Reach the barrel','at':'barrel'}");
            void Photo(string name) => PlayAlongTests.Photo(name, _world, _rig.Head.position, _rig.Head.position + _rig.Head.forward, 84f, 1280, 1100, "goal");
            yield return Looks(0f, 0f, 0.8f);
            Photo("1-in-view");
            yield return Looks(0f, 0f, 7f);
            Photo("2-quiet");
            yield return Looks(-60f, 5f, 1f);
            Photo("3-to-the-right");
            yield return Looks(170f, 0f, 1f);
            Photo("4-behind");
            yield return Looks(0f, 65f, 1f);
            Photo("5-they-look-down");
            Play("{'op':'hud','objective':'Climb the tower','at':'tower'}");
            yield return Looks(0f, 0f, 1f);
            Assert.IsNotNull(_shown.Shown);
            Photo("6-tower");
            Play("{'op':'hud','objective':'Putt it home','at':'cup'}");
            yield return Looks(0f, 0f, 1f);
            Photo("7-zone");
            Play("{'op':'sky','preset':'night','t':0.1}", "{'op':'hud','objective':'Reach the barrel','at':'barrel'}");
            yield return Looks(0f, 0f, 1f);
            Photo("8-night");
            yield return Looks(100f, 0f, 1.2f);
            Photo("4b-to-the-left");
            yield return Looks(0f, -60f, 1.2f);
            Photo("5b-they-look-up");
            Play("{'op':'sky','preset':'clear_noon','t':0.1}");
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.GetComponent<Renderer>().sharedMaterial = _world.Objects.LitMaterial;
            wall.transform.position = new Vector3(2f, 1.5f, 6f);
            wall.transform.localScale = new Vector3(6f, 3f, 0.2f);
            yield return Looks(0f, 0f, 1.5f);
            Photo("1b-behind-a-wall");
            Object.DestroyImmediate(wall);
            Play("{'op':'spawn','id':'flag','asset':'flag','at':[3,0,62]}", "{'op':'hud','objective':'Reach the flag','at':'flag'}");
            yield return Looks(0f, 0f, 1.5f);
            Photo("1c-sixty-metres");
        }
    }
}
