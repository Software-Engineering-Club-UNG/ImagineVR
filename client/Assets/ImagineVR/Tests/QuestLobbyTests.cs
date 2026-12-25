using System;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace ImagineVR.Tests
{
    /// <summary>The home of the headset's app, from which one goes into a Mac's world or plays alone.</summary>
    public sealed class QuestLobbyTests
    {
        string _data, _dataBefore;
        Role _role;
        GameObject _app;

        [SetUp]
        public void SetUp()
        {
            Sfx.Init(null);      // kept outside what is destroyed after each test
            _dataBefore = ImagineApp.DataFolder;
            _role = Startup.Role;
            ImagineApp.DataFolder = _data = Path.Combine(Path.GetTempPath(), "imaginevr-lobby-tests-" + Guid.NewGuid().ToString("N"));
            ImagineApp.Quiet = true;
        }

        [TearDown]
        public void TearDown()
        {
            if (_app != null) Object.DestroyImmediate(_app);
            Library.ForgetMade();
            Startup.Role = _role;
            ImagineApp.DataFolder = _dataBefore;
            ImagineApp.Quiet = ImagineApp.Typing = false;
            if (Directory.Exists(_data)) Directory.Delete(_data, true);
        }

        static int Count<T>() where T : Component => Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;

        [UnityTest]
        public IEnumerator ThereIsNoWorldInTheLobbyAndWhoeverPlaysAloneHasTheAppAsItWas()
        {
            _app = new GameObject("App");
            QuestLobby lobby = _app.AddComponent<QuestLobby>();
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual((0, 1), (Count<World>(), Count<HostedPlay>()));
            Assert.IsFalse(Object.FindAnyObjectByType<Voice>(FindObjectsInactive.Include).enabled, "nobody listens in the lobby");
            Assert.IsFalse(Object.FindAnyObjectByType<Terminal>(FindObjectsInactive.Include).gameObject.activeInHierarchy);

            typeof(QuestLobby).GetMethod("Standalone", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null).Invoke(lobby, null);
            for (int i = 0; i < 3; i++) yield return null;
            Assert.AreEqual((1, 0, 0), (Count<ImagineApp>(), Count<QuestLobby>(), Count<HostedPlay>()));
            Assert.AreEqual((1, 1, 1, 1), (Count<World>(), Count<Rig>(), Count<Terminal>(), Count<Voice>()));
            ImagineApp app = _app.GetComponent<ImagineApp>();
            Assert.IsTrue(app.Voice.enabled && app.Rig.LeftGrabber.enabled && app.Rig.RightGrabber.enabled);
        }
    }
}
