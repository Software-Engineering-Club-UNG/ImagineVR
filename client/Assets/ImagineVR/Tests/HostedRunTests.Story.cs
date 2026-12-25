using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    public sealed partial class HostedRunTests
    {
        [UnityTest, Explicit("started by hand: scripts/check.sh hosted")]
        [Timeout(300000)]
        public IEnumerator TheStoryRespondsAfterTheWearersWaitingWish([Values(false, true)] bool spare)
        {
            const string chat = "/chat/completions", first = "Tell me about this place", second = "Is it safe to walk here?";
            Dictionary<string, object> fixture = Hosted.Shared("hosted-story");
            string what = fixture.Under("body").Text("event");
            yield return Meets(spare, new[] { "{'op':'sky','preset':'morning','t':0.1}", "{'op':'terrain','type':'flat','t':0.1}" });
            _provider.Auto = request => { if (request.Path != chat) request.Answer(404, "{}"); };
            var notices = new List<WishNotice>();
            _link.WishChanged += notices.Add;

            string one = _link.Wish(first);
            Assert.IsNotNull(one);
            yield return Until(() => _provider.To(chat).Count == 1, "the first wish did not reach the builder", 25.0);
            StringAssert.Contains(first, _provider.To(chat)[0].Body);
            _real.World.Play.Direct(what);
            _real.World.Play.Direct("A dog barked just after the bell.");
            string two = _link.Wish(second);
            Assert.IsNotNull(two);
            yield return Until(() => notices.Any(each => each.Request == two && each.State == "heard"), "the service did not take the second wish");
            _provider.To(chat)[0].Answer(200, Writes("{'op':'say','text':'You are at a crossroads.'}"));

            yield return Until(() => _provider.To(chat).Count == 2, "the second wish did not reach the builder", 25.0);
            StringAssert.Contains(second, _provider.To(chat)[1].Body, "the story overtook the wearer’s waiting wish");
            _provider.To(chat)[1].Answer(200, Writes("{'op':'say','text':'Stay on the path.'}"));

            yield return Until(() => _provider.To(chat).Count == 3, "the world’s event never reached the builder", 15.0);
            FakeServer.Request story = _provider.To(chat)[2];
            StringAssert.Contains("THIS JUST HAPPENED", story.Body);
            StringAssert.Contains(what, story.Body);
            StringAssert.DoesNotContain("A dog barked just after the bell.", story.Body);
            story.Answer(200, Writes(MiniJson.Serialize(fixture.Under("answer"))));

            string id = fixture.Under("answer").Text("id");
            bool Has(ImagineVR.World world) => world.Props.All.Any(prop => prop != null && prop.GroupId == id);      // (a lantern can be taken)
            yield return Until(() => notices.Any(each => each.Final && each.Request != one && each.Request != two) &&
                Has(_real.World) && Has(_follower.World), "the story’s answer did not reach both worlds", 25.0);
            string request = notices.Single(each => each.Final && each.Request != one && each.Request != two).Request;
            StringAssert.IsMatch("^[0-9a-f]{16}$", request);
            Assert.AreEqual("done", notices.Last(each => each.Request == request).State);
            yield return Same("after the story continued");
        }
    }
}
