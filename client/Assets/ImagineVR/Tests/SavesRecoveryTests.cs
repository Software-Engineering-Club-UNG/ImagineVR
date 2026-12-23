using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ImagineVR.Tests
{
    /// <summary>Of a save's two files the one that is whole is loaded, and it is there until there is another.</summary>
    public class SavesRecoveryTests : SavesOnDisk
    {
        /// <summary>The castle with a hut in it, and then with a well in the hut's place.</summary>
        void TwoGenerations()
        {
            Build("hut");
            Save("castle");
            Remove("hut");
            Add("well");
            Save("castle");
        }

        // ------------------------------------------------------------------ #173

        [UnityTest]
        public IEnumerator TheWholeCopyBeforeIsLoadedWhenTheNewestIsCutShortAndOutlivesAWriteThatFails()
        {
            TwoGenerations();
            Truncate(PathOf("w-castle"), 1);
            Restart();
            yield return Load("castle");
            Assert.IsTrue(Here("hut") && Here("tower") && !Here("well"), "the one before, and all of it");
            Assert.AreEqual(1, Said("newest copy of \"castle\" is damaged: bringing back the one before it"), Notes);
            Assert.AreEqual(1, Said("which is whole"), Notes);
            Assert.AreEqual("castle", _saves.Current);

            // the next write fails, at the last moment there is; and the app is started again
            Add("mill");
            _saves.Step = (step, path) => { if (step == "replace") throw new IOException("no room"); };
            Save("castle");
            Restart();
            yield return Load("castle");
            Assert.IsTrue(Here("hut") && !Here("mill"), "still whole");

            // one that works does not put the damaged file where the whole one is
            Add("mill");
            Save("castle");
            Garble(PathOf("w-castle"));
            Restart();
            yield return Load("castle");
            Assert.IsTrue(Here("hut") && Here("tower") && !Here("mill"));

            // and from then on the one before is again the one before
            Add("mill");
            Save("castle");
            Add("barn");
            Save("castle");
            Garble(PathOf("w-castle"));
            yield return Load("castle");
            Assert.IsTrue(Here("mill") && !Here("barn"));
        }

        [UnityTest]
        public IEnumerator TheNewestIsLoadedWhenItIsWholeWhateverTheOneBeforeIs([Values(false, true)] bool garbled)
        {
            TwoGenerations();
            if (garbled) Garble(PathOf("w-castle") + ".bak");
            Restart();
            yield return Load("castle");
            Assert.IsTrue(Here("well") && !Here("hut"));
            Assert.AreEqual(0, Said("damaged"), Notes);
        }

        [UnityTest]
        public IEnumerator WithNoWholeCopyTheOneWithMoreLeftIsLoaded([Values(false, true)] bool before)
        {
            TwoGenerations();
            Truncate(PathOf("w-castle") + (before ? "" : ".bak"), 1);
            Truncate(PathOf("w-castle") + (before ? ".bak" : ""), 4);
            Restart();
            yield return Load("castle");
            Assert.AreEqual(before, Here("hut"));
            Assert.AreEqual(!before, Here("well"));
            Assert.AreEqual(1, Said("bringing back the rest"), Notes);
            Assert.AreEqual(0, Said("whole"), Notes);
        }

        [UnityTest]
        public IEnumerator WithNothingToReadInEitherThePlaceStaysAsItIs()
        {
            TwoGenerations();
            Garble(PathOf("w-castle"));
            Garble(PathOf("w-castle") + ".bak");
            Add("mill");
            _notes.Clear();
            Assert.IsFalse(_saves.Load("castle"));
            for (int i = 0; i < 60; i++) yield return null;
            Assert.IsTrue(Here("well") && Here("mill") && Here("tower"));
            Assert.AreEqual(1, Said("too damaged to read"), Notes);
            Assert.AreEqual("castle", _saves.Current);
        }

        [UnityTest]
        public IEnumerator WhereTheyWereLastTimeIsFoundInTheWholeCopyToo([Values("cut short", "garbled", "not there")] string how)
        {
            Build("hut");
            _saves.TurnEnded();
            Remove("hut");
            Add("well");
            _saves.TurnEnded();
            _saves.Flush();
            if (how == "cut short") Truncate(PathOf("_auto"), 1);
            else if (how == "garbled") Garble(PathOf("_auto"));
            else File.Delete(PathOf("_auto"));
            Restart();
            _saves.Offer();
            Assert.AreEqual(1, Said("where you were last time is kept"), Notes);

            // something else is built, and written over nothing of it
            Build("mill");
            _saves.TurnEnded();
            _saves.TurnEnded();
            _saves.Flush();
            yield return Load("last");
            Assert.IsTrue(Here("hut") && Here("tower") && !Here("well") && !Here("mill"), Notes);
            Assert.AreEqual(1, Said("is damaged: bringing back the one before it"), Notes);
        }

        [UnityTest]
        public IEnumerator ACopyLeftBehindByAnEarlierStartIsNotTakenForWhereTheyWere()
        {
            Build("hut");
            _saves.TurnEnded();
            Remove("hut");
            Add("well");
            _saves.TurnEnded();
            _saves.Flush();
            string old = File.ReadAllText(PathOf("_auto") + ".bak");
            for (int starts = 0; starts < 3; starts++)
            {
                Restart();
                // as an older version of the app left it there
                if (starts == 0) File.WriteAllText(PathOf("_auto") + ".bak", old);
            }
            yield return Load("last");
            Assert.IsTrue(Here("well") && !Here("hut"), Notes);
            Assert.AreEqual(0, Said("damaged"), Notes);
        }

        [UnityTest]
        public IEnumerator APartKeptOnPurposeIsNotADamagedOne([Values(false, true)] bool damaged)
        {
            Build("hut");
            _saves.TurnEnded();
            Add("well");
            for (int i = 0; i < Ledger.MaxEntries; i++) _saves.Record(Statement.Make("zone", "id", "z" + i, "note", "n"));
            _saves.TurnEnded();
            _saves.Flush();
            if (damaged) Truncate(PathOf("_auto_part"), 3);
            Restart();
            yield return Load("last");
            Assert.IsTrue(Here("hut"));
            // the whole one is the older, and is worth more than a piece of a part
            Assert.AreEqual(!damaged, Here("well"), Notes);
            Assert.AreEqual(damaged ? 0 : 1, Said("parts are missing"), Notes);
            Assert.AreEqual(damaged ? 1 : 0, Said("is damaged: bringing back the one before it"), Notes);
        }
    }
}
