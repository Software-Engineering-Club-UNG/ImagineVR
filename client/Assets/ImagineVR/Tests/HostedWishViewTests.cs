using System.Collections.Generic;
using NUnit.Framework;

namespace ImagineVR.Tests
{
    public sealed class HostedWishViewTests
    {
        [Test]
        public void TracksProgressOrderedLinesCostNotesAndGuidance()
        {
            var view = new HostedWishView();
            Assert.IsFalse(view.HasActive);

            view.Apply(new WishNotice { Request = "req1", State = "heard" });
            Assert.IsTrue(view.HasActive);
            Assert.AreEqual("Waiting for its turn…", HostedWishView.StatusLabel(view.Current));

            view.Apply(new WishNotice { Request = "req1", Line = Hosted.Said("op", "transcript", "text", "a lighthouse") });
            view.Apply(new WishNotice { Request = "req1", State = "building" });
            view.Apply(new WishNotice { Request = "req1", Line = Hosted.Said("op", "say", "text", "There it is.") });
            Assert.AreEqual(2, view.Current.Lines.Count);
            Assert.AreEqual("a lighthouse", view.Current.Lines[0].Text("text"));
            Assert.AreEqual("There it is.", view.Current.Lines[1].Text("text"));
            Assert.AreEqual("Building…", HostedWishView.StatusLabel(view.Current));

            view.Apply(new WishNotice { Request = "req1", State = "stopped", MayHaveCost = true });
            Assert.IsFalse(view.HasActive);
            Assert.AreEqual("This may have cost something.", view.Current.CostNote);

            view.Apply(new WishNotice { Request = "req2", State = "failed", Code = "speech_not_ready", MayHaveCost = false });
            Assert.AreEqual("Set up speech on the Mac, or press X and choose Type a request.", view.Current.Message);
            Assert.AreEqual("Nothing was billed.", view.Current.CostNote);

            view.Apply(new WishNotice { Request = "req3", State = "unknown", MayHaveCost = true });
            StringAssert.Contains("may have cost something", view.Current.CostNote);

            view.Apply(new WishNotice { Request = "req4", State = "not_sent", MayHaveCost = false });
            Assert.AreEqual("Nothing was sent or billed.", view.Current.CostNote);

            view.Clear();
            Assert.IsNull(view.Current);
            Assert.IsNull(view.Find("req1"));
        }
    }
}
