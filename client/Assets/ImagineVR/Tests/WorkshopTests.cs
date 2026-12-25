using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Plays client/Assets/ImagineVR/Tests/WorkshopSent.txt through every scenario in shared/workshop-play.json
    /// using OwnWorld/Authority, real Wearer poses, hosted hand actions and physics (#311),
    /// and checks HostedWishes sends the exact workshop JSON.
    /// </summary>
    public sealed class WorkshopTests
    {
        OwnWorld _mac;
        long _action;

        [SetUp]
        public void SetUp()
        {
            Library.EnsureLoaded();
            _mac = new OwnWorld { HasLease = true };
            _action = 0;
        }

        [TearDown]
        public void TearDown()
        {
            _mac?.Dispose();
            _mac = null;
        }

        static string[] ScriptLines() =>
            File.ReadAllLines(Path.Combine(Application.dataPath, "ImagineVR", "Tests", "WorkshopSent.txt"), Encoding.UTF8)
                .Where(line => !string.IsNullOrWhiteSpace(line) && MiniJson.ParseObject(line).Text("op") != "done")
                .ToArray();

        IEnumerator LoadWorkshop()
        {
            foreach (string line in ScriptLines())
            {
                yield return PlayedService.Until(() => _mac.Authority.Stands, "ground");
                _mac.PlayJson(line);
            }
            _mac.Authority.Ends();
            yield return PlayedService.Until(() => _mac.Authority.Stands, "settled");
            for (int i = 0; i < 6; i++) yield return new WaitForFixedUpdate();
        }

        Prop Ball() => _mac.Only("ball");

        GameObject TargetOf(string id)
        {
            Hittable hit = Hittable.All.FirstOrDefault(h => h != null && HostedState.Of(_mac.World, h) && h.Group == id);
            if (hit != null) return hit.gameObject;
            Group g = _mac.World.Objects.Get(id);
            Assert.IsNotNull(g, "missing group " + id);
            return g.Extras.Count > 0 ? g.Extras[0] : null;
        }

        void PoseHand(Vector3 at, Quaternion turn, float grip = 0f, long holds = 0, bool right = true)
        {
            var active = new Wearer.Hand { Tracked = true, At = at, Turn = turn, Points = turn, Grip = grip, Holds = holds };
            var idle = new Wearer.Hand { Tracked = true, At = new Vector3(right ? -0.3f : 0.3f, 1.2f, 0.2f), Turn = Quaternion.identity, Points = Quaternion.identity };
            var wearer = new Wearer
            {
                Ready = true, Focus = true, Tracked = true, Jump = (ushort)(_action + 1),
                Head = new Vector3(0f, 1.6f, 0f), Turn = Quaternion.identity,
                Right = right ? active : idle,
                Left = right ? idle : active
            };
            _mac.Authority.Posed(wearer, 1000 + _action * 50);
        }

        Dictionary<string, object> Act(string what, Vector3 at, Quaternion turn, int i, string how = null, bool thrown = false, Vector3 speed = default, bool right = true)
        {
            var fields = new Dictionary<string, object>
            {
                ["g"] = (double)_mac.Authority.Generation,
                ["a"] = (double)(++_action),
                ["do"] = what,
                ["hand"] = right ? "r" : "l",
                ["i"] = (double)i,
                ["in"] = 0.0,
                ["jump"] = (double)_action,
                ["at"] = HostedState.Numbers(at.x, at.y, at.z, turn.x, turn.y, turn.z, turn.w),
                ["t"] = (double)(1000 + _action * 50)
            };
            if (how != null) fields["how"] = how;
            if (what == "release")
            {
                fields["thrown"] = thrown;
                fields["v"] = HostedState.Numbers(speed.x, speed.y, speed.z);
                fields["spin"] = HostedState.Numbers(0f, 0f, 0f);
            }
            return _mac.Authority.Acted(fields);
        }

        IEnumerator Press(string id, bool right = true)
        {
            GameObject target = TargetOf(id);
            Assert.IsNotNull(target, "missing press target " + id);
            Hittable h = target.GetComponent<Hittable>() ?? target.GetComponentInChildren<Hittable>();
            int num = h != null ? h.Number : 0;
            Collider col = target.GetComponentInChildren<Collider>();
            Vector3 aim = col != null ? col.bounds.center : target.transform.position + Vector3.up * 0.2f;
            Vector3 from = aim + new Vector3(0f, 0f, -0.4f);
            Quaternion look = Quaternion.LookRotation((aim - from).normalized);
            PoseHand(from, look, right: right);
            Physics.SyncTransforms();
            Assert.AreEqual("done", Act("press", from, look, num, right: right).Text("code"), "failed to press " + id);
            yield return new WaitForFixedUpdate();
        }

        IEnumerator GrabBall()
        {
            Prop ball = Ball();
            Vector3 at = ball.transform.position;
            PoseHand(at, Quaternion.identity, grip: 1f);
            Physics.SyncTransforms();
            Assert.AreEqual("done", Act("grab", at, Quaternion.identity, ball.Number, how: "touch").Text("code"), "failed to grab ball");
            yield return new WaitForFixedUpdate();
        }

        [UnityTest]
        public IEnumerator EverySharedWorkshopPlayMatchesExpectedCountersAndObjectives()
        {
            string path = Path.Combine(Application.dataPath, "..", "..", "shared", "workshop-play.json");
            Dictionary<string, object> fixture = MiniJson.ParseObject(File.ReadAllText(path, Encoding.UTF8));
            List<object> plays = fixture.Get("plays") as List<object>;
            Assert.IsNotNull(plays);
            Assert.AreEqual(3, plays.Count);

            foreach (Dictionary<string, object> play in plays.OfType<Dictionary<string, object>>())
            {
                string why = play.Text("why");
                yield return LoadWorkshop();
                foreach (Dictionary<string, object> step in play.Each("steps"))
                {
                    string act = step.Text("do");
                    switch (act)
                    {
                        case "press":
                            yield return Press(step.Text("what"), right: !Ball().Held);
                            break;
                        case "grab":
                            yield return GrabBall();
                            break;
                        case "miss":
                        {
                            Prop ball = Ball();
                            Vector3 at = ball.transform.position;
                            PoseHand(at, Quaternion.identity, grip: 0f, holds: ball.Number);
                            Assert.AreEqual("done", Act("release", at, Quaternion.identity, ball.Number, thrown: false, speed: new Vector3(0.4f, 0f, 0.2f)).Text("code"));
                            for (int i = 0; i < 15; i++) yield return new WaitForFixedUpdate();
                            break;
                        }
                        case "throw_in":
                        {
                            Prop ball = Ball();
                            if (!ball.Held) yield return GrabBall();
                            if (_mac.World.Play.Number("goals") > 0)
                            {
                                // Keep poses alive during the 1.5s scored-rule cooldown so Proxy.Stale (1s) does not force-release.
                                for (int k = 0; k < 8; k++)
                                {
                                    PoseHand(ball.transform.position, Quaternion.identity, grip: 1f, holds: ball.Number);
                                    yield return new WaitForSeconds(0.22f);
                                }
                            }
                            Vector3 dropAt = new Vector3(0f, 1.05f, 1.5f);
                            PoseHand(dropAt, Quaternion.identity, grip: 0f, holds: ball.Number);
                            ball.transform.position = dropAt;
                            ball.Body.position = dropAt;
                            Assert.AreEqual("done", Act("release", dropAt, Quaternion.identity, ball.Number, thrown: false).Text("code"));
                            for (int i = 0; i < 30; i++) yield return new WaitForFixedUpdate();
                            break;
                        }
                        case "roll":
                        {
                            Prop ball = Ball();
                            ball.Unpark();
                            ball.Body.WakeUp();
                            ball.Body.linearVelocity = new Vector3(0.15f, 0f, 0.05f);
                            for (int i = 0; i < 15; i++) yield return new WaitForFixedUpdate();
                            break;
                        }
                        case "replay":
                            yield return LoadWorkshop();
                            break;
                        default:
                            Assert.Fail("unknown workshop action " + act);
                            break;
                    }

                    Dictionary<string, object> then = step.Under("then");
                    if (then == null) continue;
                    foreach (var pair in then)
                    {
                        if (pair.Key == "objective")
                            Assert.AreEqual(pair.Value, _mac.World.Play.Objective, why + " after " + act + " objective");
                        else
                            Assert.AreEqual((double)pair.Value, _mac.World.Play.Number(pair.Key), why + " after " + act + " var " + pair.Key);
                    }
                }
            }
        }

        [Test]
        public void WorkshopRequestPostsExactJsonBody()
        {
            var wishes = new HostedWishes();
            wishes.Seat("p1", "inst1");
            wishes.Pass("pass1");
            wishes.Room(true);
            Assert.IsTrue(wishes.AddWorkshop("1111222233334444"));
            HostedWishes.Upload up = wishes.Next(0);
            Assert.IsNotNull(up);
            Assert.AreEqual("application/json", up.ContentType);
            Assert.AreEqual("{\"workshop\":true}", Encoding.UTF8.GetString(up.Body));
            Assert.IsNull(up.To);
            Assert.IsNull(up.Preferences);
        }
    }
}
