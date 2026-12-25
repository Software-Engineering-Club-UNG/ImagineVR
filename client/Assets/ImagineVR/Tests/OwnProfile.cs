using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace ImagineVR.Tests
{
    /// <summary>
    /// Before any test: the app's folder is one of this run's, with no server in it, and what would be the player's own is a
    /// place nobody goes. A test that gives the app a folder of its own puts this one back; one that goes to the player's
    /// after all fails the run here, and has read and changed nothing of theirs. And nobody listens to the room: the microphone is one that hears nothing.
    /// </summary>
    [SetUpFixture]
    public sealed class OwnProfile
    {
        static string _root, _run, _never;
        static IEar _ear;

        [OneTimeSetUp]
        public void Begin()
        {
            _root = Path.Combine(Path.GetTempPath(), "imaginevr-tests");
            _run = Guid.NewGuid().ToString("N");
            string mine = Profile.Make(_root, _run);
            _never = Path.Combine(mine, "the-players-own");
            Profile.Personal = _never;
            ImagineApp.DataFolder = Path.Combine(mine, "data");
            _ear = Ear.Here;
            Ear.Here = new FakeEar();
        }

        [OneTimeTearDown]
        public void End()
        {
            bool went = Directory.Exists(_never);
            string what = went ? string.Join(", ", Directory.GetFileSystemEntries(_never)) : "";
            ImagineApp.DataFolder = null;
            Profile.Personal = null;
            Ear.Here = _ear;
            Profile.Clear(_root, _run);
            Assert.IsFalse(went, "a test wrote in the player's own folder: " + what);
        }
    }
}
