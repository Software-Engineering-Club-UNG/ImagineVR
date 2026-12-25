using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Where a friend at the Mac may put something for the wearer to see (#288), as the Mac's own world has it: clear ground, a way that is safe, and what may wear a hat.</summary>
    public sealed class PlacesTests
    {
        OwnWorld _mac;
        Wearer _wearer;
        Places _places;
        long _pose;

        World World => _mac.World;

        [TearDown]
        public void TearDown()
        {
            _mac?.Dispose();
            _mac = null;
            Time.timeScale = 1f;
        }

        IEnumerator Opens(params string[] lines)
        {
            _mac = new OwnWorld();
            _wearer = Hosted.Wearing();
            _mac.HasLease = true;
            _acts = 0;
            _places = new Places(World, _mac.Authority.Wearer);
            yield return Plays(lines);
        }

        IEnumerator Plays(params string[] lines)
        {
            foreach (string line in lines)
            {
                yield return Until(() => _mac.Authority.Stands && !World.Terrain.Settling, "the ground is there");
                _mac.Play(line);
            }
            yield return Until(() => _mac.Authority.Stands && !World.Terrain.Settling, "all of it is there");
            yield return Stands(_wearer.Rig.x, _wearer.Rig.z);
            yield return Frames(4);
            Physics.SyncTransforms();
        }

        void Posed() => _mac.Authority.Posed(_wearer, ++_pose * 11);

        IEnumerator Frames(int n) { for (int i = 0; i < n; i++) { World.Shows(); Posed(); yield return null; } }

        IEnumerator Until(Func<bool> so, string what) => PlayedService.Until(() => { World.Shows(); Posed(); return so(); }, what);

        IEnumerator Stands(float x, float z)
        {
            _wearer.Rig = new Vector3(x, 0f, z);
            _wearer.Jump++;
            // (the world may have put them somewhere itself, with new ground: then it takes a second until they are believed to be anywhere else)
            yield return Until(() => !_mac.Authority.Wearer.Put && _mac.Authority.Wearer.Is.Jump == _wearer.Jump, "they stand there");
            yield return Frames(3);
        }

        /// <summary>What is there, pointed at from straight above.</summary>
        Places.Choice Above(string kind, float x, float z, float high = 7f, Func<int, bool> hats = null) =>
            _places.Under(kind, new Ray(new Vector3(x, high, z), Vector3.down), 7, hats);

        string No(string kind, float x, float z, float high = 7f) => Above(kind, x, z, high).No;

        const string Sky = "{'op':'sky','preset':'day','t':0.1}", Flat = "{'op':'terrain','type':'flat','material':'grass','t':0.1}";
        const string House = "{'op':'structure','id':'home','theme':'house','entry':'hall','frame':[0,14,0],'zones':[{'id':'hall','center':[0,0,0],'size':[8,3,8],'openings':[{'side':'south','door':'way'}]}],'doors':[{'id':'way'}]}";

        static float Long(List<Vector3> way) => way.Zip(way.Skip(1), Vector3.Distance).Sum();

        // ------------------------------------------------------------------ the way

        [UnityTest]
        public IEnumerator TheWayGoesRoundAHouseAndInByItsDoorAndOnlyALightShowsWhatCannotBeReached()
        {
            yield return Opens(Sky, Flat, House);
            Places.Choice open = Above(Effect.Fireflies, -3f, 6f);
            Assert.AreEqual(((string)null, 2), (open.No, open.Points.Count), "nothing is in the way");
            Assert.That(open.Points[0].magnitude, Is.InRange(0.3f, 1.4f), "it begins by the wearer, and not under their feet");
            Assert.That(Vector3.Distance(open.Points[1], new Vector3(-3f, 0f, 6f)), Is.LessThan(0.05f));

            Places.Choice behind = Above(Effect.Fireflies, 0f, 22f);
            Assert.IsNull(behind.No);
            Assert.That(behind.Points.Count, Is.InRange(3, Effect.MostPoints), "it has to go round");
            Assert.Greater(Long(behind.Points), 22f);
            for (int k = 0; k + 1 < behind.Points.Count; k++)
                for (float u = 0f; u <= 1f; u += 0.02f)
                {
                    Vector3 at = Vector3.Lerp(behind.Points[k], behind.Points[k + 1], u);
                    Assert.IsFalse(Mathf.Abs(at.x) < 4f && at.z > 10f && at.z < 18f, "it goes through the house at " + at);
                }

            // in a house one looks from inside: the roof is in the way of whoever looks from above
            Assert.AreEqual("wall", No(Effect.Fireflies, 0f, 14f));
            Places.Choice inside = Above(Effect.Fireflies, 2f, 15f, 2f);
            Assert.IsNull(inside.No);
            Assert.Greater(inside.Points.Count, 1, "the door can be opened");
            Assert.IsTrue(inside.Points.Zip(inside.Points.Skip(1), (a, b) => (a, b)).Any(leg => Mathf.Min(leg.a.z, leg.b.z) < 10.2f && Mathf.Max(leg.a.z, leg.b.z) > 9.8f
                && Mathf.Abs(Vector3.Lerp(leg.a, leg.b, Mathf.InverseLerp(leg.a.z, leg.b.z, 10f)).x) < 1.2f), "it goes in by the door");

            World.Structures.Door(Said("{'op':'door','id':'way','state':'lock'}"));
            yield return Frames(3);
            Places.Choice locked = Above(Effect.Fireflies, 2f, 15f, 2f);
            Assert.AreEqual(((string)null, 1, true), (locked.No, locked.Points.Count, locked.Beacon), "nobody gets in: they see a light over it");
        }

        static Statement Said(string line) { Assert.IsTrue(Statement.TryParse(line.Replace('\'', '"'), out Statement s)); return s; }

        [UnityTest]
        public IEnumerator NobodyIsLedIntoDeepWaterNorToWhatHurtsNorPastIt()
        {
            yield return Opens(Sky, Flat, "{'op':'zone','id':'lava','at':[0,0,8],'size':[8,3,3],'effect':{'damage':20}}");
            Assert.AreEqual("harm", No(Effect.Fireflies, 0f, 8f));
            Places.Choice past = Above(Effect.Fireflies, 0f, 14f);
            Assert.IsNull(past.No);
            Assert.Greater(past.Points.Count, 2, "it goes round it");
            for (int k = 0; k + 1 < past.Points.Count; k++)
                for (float u = 0f; u <= 1f; u += 0.02f) Assert.IsFalse(World.Play.Zones.Harms(Vector3.Lerp(past.Points[k], past.Points[k + 1], u) + Vector3.up * 0.5f), "it leads through what hurts");

            yield return Plays("{'op':'terrain','type':'island','material':'sand','t':0.1}");
            yield return Frames(3);
            Assert.IsFalse(float.IsNaN(World.Terrain.WaterY), "there is no sea");
            float shore = 0f;
            while (shore < 150f && World.Terrain.HeightAt(0f, shore) > World.Terrain.WaterY - 0.8f) shore += 0.5f;
            Assert.Less(shore, 150f, "the island has no end");
            yield return Stands(0f, shore - 8f);
            Assert.AreEqual("water", No(Effect.Fireflies, 0f, shore + 2f, 30f));
        }

        // ------------------------------------------------------------------ ducks

        [UnityTest]
        public IEnumerator DucksWalkAcrossWhatTheWearerSeesWhereNothingStands()
        {
            var ring = Enumerable.Range(0, 10).Select(i => "{'op':'spawn','id':'r" + i + "','asset':'barrel','at':["
                + (9f + Mathf.Sin(i * 0.6283f) * 1.3f).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ",0," + (5f + Mathf.Cos(i * 0.6283f) * 1.3f).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "]}");
            yield return Opens(new[] { Sky, Flat, House, "{'op':'spawn','id':'rock','asset':'boulder','at':[-3,0,6]}" }.Concat(ring).ToArray());
            Places.Choice clear = Above(Effect.Ducks, 1f, 4f);
            Assert.AreEqual(((string)null, 2), (clear.No, clear.Points.Count));
            Vector3 way = clear.Points[1] - clear.Points[0], away = new Vector3(1f, 0f, 4f);
            Assert.That(way.magnitude, Is.InRange(2.7f, 4.5f));
            Assert.Less(Mathf.Abs(Vector3.Dot(way.normalized, away.normalized)), 0.2f, "they go across, not at the wearer");

            Places.Choice beside = Above(Effect.Ducks, -1.2f, 6f);
            Assert.IsNull(beside.No, "there is room if they go another way");
            Bounds rock = new Bounds(new Vector3(-3f, 0f, 6f), Vector3.one * 1.2f);
            for (float u = 0f; u <= 1f; u += 0.02f) Assert.IsFalse(rock.Contains(Vector3.Lerp(beside.Points[0], beside.Points[1], u)), "they walk through the rock");

            Assert.AreEqual("thing", No(Effect.Ducks, -3f, 6f));
            Assert.AreEqual("cramped", No(Effect.Ducks, 9f, 5f), "they are fenced in");
            Assert.AreEqual("near", No(Effect.Ducks, 0.9f, 0.9f));
            Assert.AreEqual("far", No(Effect.Ducks, -32f, 5f));
            Assert.AreEqual("unseen", No(Effect.Ducks, 0f, 21f), "it is behind the house");
            Assert.AreEqual("wearer", No(Effect.Ducks, 0f, 0f));
            Assert.AreEqual("sky", _places.Under(Effect.Ducks, new Ray(new Vector3(0f, 1.6f, 0f), new Vector3(0f, 1f, 1f)), 7).No);
            Assert.AreEqual("wall", _places.Under(Effect.Ducks, new Ray(new Vector3(2.5f, 1.6f, 0f), Vector3.forward), 7).No);
            foreach (string no in new[] { "thing", "cramped", "near", "far", "unseen", "wearer", "sky", "wall" }) StringAssert.IsMatch("^[A-Z].*\\.$", Places.Words(no));
        }

        // ------------------------------------------------------------------ hats

        [UnityTest]
        public IEnumerator AHatIsForSceneryAndNotForWhatTheWearerNeedsOrHolds()
        {
            yield return Opens(Sky, Flat, House,
                "{'op':'spawn','id':'man','asset':'snowman','at':[-3,0,5]}",
                "{'op':'spawn','id':'ball','asset':'basketball','at':[3,0,5],'physics':true}",
                "{'op':'spawn','id':'dog','asset':'dog','at':[5,0,6],'behavior':'wander'}",
                "{'op':'spawn','id':'lever','asset':'lever','at':[1,0,7]}",
                "{'op':'spawn','id':'chest','asset':'crate','at':[-1,0,7]}",
                "{'op':'when','id':'opens','event':'press','target':'chest','do':[{'act':'banner','text':'Open!'}]}",
                "{'op':'spawn','id':'shop','asset':'barrel','at':[-5,0,7],'sign':'OPEN'}",
                "{'op':'spawn','id':'tower','asset':'skyscraper','at':[-25,0,20]}",
                "{'op':'spawn','id':'moon','asset':'crate','at':[8,3,8],'motion':'orbit'}",
                "{'op':'spawn','id':'hidden','asset':'snowman','at':[0,0,21]}",
                "{'op':'spawn','id':'close','asset':'barrel','at':[-0.5,0,0.1]}");
            Places.Choice man = Above(Effect.Hat, -3f, 5f);
            int number = World.Objects.Get("man").Items[0].Number;
            Assert.AreEqual(((string)null, number, "snowman"), (man.No, man.I, man.Name));
            Assert.AreEqual("has_one", Above(Effect.Hat, -3f, 5f, 7f, i => i == number).No);
            Prop ball = _mac.Only("ball");
            Vector3 at = ball.transform.position;
            Assert.AreEqual(((string)null, ball.Number), (Above(Effect.Hat, at.x, at.z).No, Above(Effect.Hat, at.x, at.z).I), "what lies about may have one");
            Creature dog = Creature.All.Single(c => c.GroupId == "dog" && HostedState.Of(World, c));
            float grown = Time.time + 0.6f;
            yield return Until(() => Time.time > grown, "it has come up to its size");
            Assert.AreEqual(((string)null, dog.Number), (Above(Effect.Hat, dog.transform.position.x, dog.transform.position.z).No, Above(Effect.Hat, dog.transform.position.x, dog.transform.position.z).I));

            Assert.AreEqual("ground", No(Effect.Hat, 2f, 3f));
            Assert.AreEqual("wearer", No(Effect.Hat, 0f, 0f));
            Assert.AreEqual("control", No(Effect.Hat, 1f, 7f), "a lever is for their hand");
            Assert.AreEqual("control", No(Effect.Hat, -1f, 7f), "a rule waits for it to be pressed");
            Assert.AreEqual("read", No(Effect.Hat, -5f, 7f), "there is a sign on it");
            Assert.AreEqual("big", No(Effect.Hat, -25f, 20f, 200f));
            Assert.AreEqual("unseen", No(Effect.Hat, 0f, 21f));
            Assert.AreEqual("near", No(Effect.Hat, -0.5f, 0.1f));

            // in their hand
            ball.transform.position = _mac.Authority.Wearer.RightHand.position;
            Physics.SyncTransforms();
            Grabs(ball);
            Assert.AreEqual("held", _places.MayWear(Hat.Finder.Of(ball)));
            foreach (string no in new[] { "ground", "wearer", "control", "read", "big", "small", "restless", "near", "unseen", "held", "ridden", "waits", "has_one", "nobody" }) StringAssert.IsMatch("^[A-Z].*[.…]$", Places.Words(no));

            _wearer.Tracked = false;
            yield return Frames(3);
            Assert.AreEqual("nobody", No(Effect.Ducks, 2f, 3f), "nobody knows where they are");
        }

        long _acts;

        void Grabs(Prop prop)
        {
            _wearer.Right.Grip = 1f;
            _wearer.Right.Holds = prop.Number;
            Posed();
            Vector3 palm = _mac.Authority.Wearer.RightHand.position;
            Quaternion turn = _mac.Authority.Wearer.RightHand.rotation;
            Assert.AreEqual("done", _mac.Authority.Acted(Hosted.Said("k", "act", "g", 1, "a", ++_acts, "do", "grab", "hand", "r", "in", 0, "jump", (int)_wearer.Jump, "i", prop.Number, "how", "touch",
                "at", HostedState.Numbers(palm.x, palm.y, palm.z, turn.x, turn.y, turn.z, turn.w))).Text("code"));
        }

        // ------------------------------------------------------------------ while it is on show

        [UnityTest]
        public IEnumerator ItEndsWhenItsThingIsTakenOrGoneOrSomethingGetsInTheWay()
        {
            yield return Opens(Sky, Flat,
                "{'op':'spawn','id':'man','asset':'snowman','at':[-3,0,5]}",
                "{'op':'spawn','id':'ball','asset':'basketball','at':[3,0,5],'physics':true}");
            var finder = new Hat.Finder(World);
            Effect Of(Places.Choice choice)
            {
                Assert.IsNull(choice.No);
                var effect = new Effect { Kind = choice.Kind, I = choice.I, Ms = 15000 };
                effect.Points.AddRange(choice.Points);
                return effect;
            }
            Prop ball = _mac.Only("ball");
            Effect onBall = Of(Above(Effect.Hat, ball.transform.position.x, ball.transform.position.z)), onMan = Of(Above(Effect.Hat, -3f, 5f));
            Effect ducks = Of(Above(Effect.Ducks, 0f, 4f)), way = Of(Above(Effect.Fireflies, 0f, 12f)), light = new Effect { Kind = Effect.Fireflies, Ms = 15000 };
            light.Points.Add(new Vector3(0f, 0f, 12f));
            string Ends(Effect e) => _places.Ends(e, finder);
            foreach (Effect each in new[] { onBall, onMan, ducks, way, light }) Assert.IsNull(Ends(each), each.Kind + " may go on");

            ball.transform.position = _mac.Authority.Wearer.RightHand.position;
            Physics.SyncTransforms();
            Assert.IsNull(Ends(onBall), "it goes where the ball goes");
            Grabs(ball);
            Assert.AreEqual(("held", (string)null), (Ends(onBall), Ends(onMan)));

            yield return Plays("{'op':'remove','id':'man','t':0.1}");
            yield return Until(() => World.Objects.Get("man") == null, "it is taken away");
            Assert.AreEqual("gone", Ends(onMan));

            // they may go up to the ducks, but not stand in their way
            yield return Stands(0f, 3.3f);
            Assert.IsNull(Ends(ducks));
            yield return Stands(0f, 4f);
            Assert.AreEqual("blocked", Ends(ducks));
            yield return Stands(0f, 0f);
            Assert.IsNull(Ends(ducks));
            yield return Plays("{'op':'spawn','id':'wall','asset':'crate','at':[0,0,4]}");
            yield return Until(() => Ends(ducks) == "blocked", "a crate stands there now");
            Assert.AreEqual("blocked", Ends(way));
            Assert.IsNull(Ends(light), "a light has nothing in its way");
        }
    }
}
