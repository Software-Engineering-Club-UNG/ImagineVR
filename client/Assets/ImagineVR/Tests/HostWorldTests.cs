using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The world that the Mac app keeps for whoever comes, with a service that a test plays (#280).</summary>
    public sealed class HostWorldTests
    {
        HostedWorldTests.Service _service;
        HostWorld _host;
        long _leased;

        [TearDown]
        public void TearDown()
        {
            if (_host != null) Object.DestroyImmediate(_host.gameObject);
            _service?.Dispose();
            Time.timeScale = 1f;
        }

        IEnumerator Until(Func<bool> so, string what) => PlayedService.Until(() =>
        {
            Dictionary<string, object> renew = _service.Said("renew", _service.Links).LastOrDefault();
            if (renew != null && (long)renew.Number("n") > _leased)
            {
                _leased = (long)renew.Number("n");
                _service.Says("k", "lease", "e", renew.Number("e"), "n", _leased, "for_ms", 1000.0, "g", 1.0, "rev", 0.0);
            }
            return so();
        }, what);

        void Room(double e, string state, string participant) =>
            _service.Says("k", "room", "e", e, "state", state, "participant", participant, "g", 1.0, "rev", 0.0);

        IEnumerator Comes(int link)
        {
            yield return Until(() => _service.Said("hello", link).Count == 1, "it says who it is");
            _service.Says("k", "hello", "instance", "abcd", "g", 1.0, "rev", 0.0);
            Room(1, "waiting", null);
            yield return Until(() => _host.Connected && _host.RoomState == "waiting", "it is let in");
        }

        static bool Has(World world, string id) => world.Objects.Get(id) != null;

        [UnityTest]
        public IEnumerator EachWhoComesHasANewWorldWhichStandsUntilTheyAreInItAndNothingIsLeftWhenItEnds()
        {
            (float step, float scale) = (Time.fixedDeltaTime, Time.timeScale);
            _service = new HostedWorldTests.Service
            {
                Turn = _ => (200, "{\"op\":\"sky\",\"preset\":\"day\",\"t\":0.1}\n{\"op\":\"spawn\",\"id\":\"lamp\",\"asset\":\"street_lamp\",\"at\":[0,0,4]}\n{\"op\":\"done\",\"outcome\":\"built\"}\n")
            };
            int speaks = 0;
            _host = HostWorld.Of(null, world => { speaks++; return new HostedWorld(_service.Port, _service.Port, "token", world, capabilities: "none"); });
            yield return Comes(1);
            World first = _host.World;
            Assert.AreEqual(0f, Time.timeScale, "nobody is in it");
            Assert.AreEqual(0, _host.Authority.Tick);

            Room(2, "active", "aaaa1111bbbb2222");
            _service.Says("k", "wish", "request", "1111222233334444", "to", null);
            yield return Until(() => _service.Said("played").Any(said => said.Text("over") == "done"), "what was wished for is there");
            Assert.IsTrue(Has(first, "lamp"));
            yield return Until(() => _host.Authority.Tick > 20, "it goes on");
            Assert.AreSame(first, _host.World);
            Assert.Greater(_service.Said("commit").Count, 0);

            // the connection breaks: it is the same world that comes again
            _service.Cuts();
            yield return Until(() => _service.Links == 2, "it comes again");
            Assert.AreSame(first, _host.World);

            // their seat is given up, and somebody else comes
            _service.Says("k", "hello", "instance", "abcd", "g", 1.0, "rev", 0.0);
            Room(3, "ending", "aaaa1111bbbb2222");
            yield return Until(() => _host.RoomState == "ending", "it ends");
            Assert.AreSame(first, _host.World);
            Room(4, "waiting", null);
            yield return Until(() => _host.World != first, "another world");
            yield return Comes(3);
            Assert.IsTrue(first == null, "the first is gone");
            Assert.IsFalse(Has(_host.World, "lamp"));
            Assert.AreEqual((0L, 0f), (_host.Authority.Tick, Time.timeScale));
            Assert.AreNotEqual(_service.Said("hello", 1)[0].Text("authority"), _service.Said("hello", 3)[0].Text("authority"));
            Assert.AreEqual(2, speaks);

            _host.End();
            Assert.AreEqual((step, scale), (Time.fixedDeltaTime, Time.timeScale), "the engine's clock is as it was");
            yield return null;
            Assert.IsTrue(_host == null);
            Assert.AreEqual(0, Object.FindObjectsByType<World>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length);
        }
    }
}
