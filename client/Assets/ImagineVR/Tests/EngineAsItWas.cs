using NUnit.Framework.Interfaces;
using UnityEngine;
using UnityEngine.TestRunner;

[assembly: TestRunCallback(typeof(ImagineVR.Tests.EngineAsItWas))]

namespace ImagineVR.Tests
{
    /// <summary>
    /// The app sets the pace of the whole engine when it starts: 90 frames a second at most, and physics to
    /// match. A test that starts it used to leave that behind, and those that came after ran on it: with other
    /// physics than when run alone, and many times slower, as their frames otherwise go by as fast as they can.
    /// So after every test the engine is as it was before the first, whatever the test did.
    /// </summary>
    public sealed class EngineAsItWas : ITestRunCallback
    {
        float _step, _scale;
        int _rate, _sync;

        public void RunStarted(ITest testsToRun)
        {
            _step = Time.fixedDeltaTime;
            _scale = Time.timeScale;
            _rate = Application.targetFrameRate;
            _sync = QualitySettings.vSyncCount;
        }

        public void TestFinished(ITestResult result)
        {
            if (result.Test.IsSuite) return;
            Time.fixedDeltaTime = _step;
            Time.timeScale = _scale;
            Application.targetFrameRate = _rate;
            QualitySettings.vSyncCount = _sync;
        }

        public void TestStarted(ITest test) { }
        public void RunFinished(ITestResult testResults) { }
    }
}
