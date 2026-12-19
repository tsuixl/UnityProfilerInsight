using System.Collections;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Profiler;
using UnityEditorInternal;
using UnityEngine.TestTools;

namespace Tsui.ProfilerInsight.Tests.Core
{
    internal sealed class InsightSessionIntegrationTests
    {
        [UnityTest]
        public IEnumerator DetectsAStutterWhileRecordingEditorFrames()
        {
            const int recordingUpdates = 20;
            var wasEnabled = ProfilerDriver.enabled;
            var wasProfilingEditor = ProfilerDriver.profileEditor;
            InsightSession session = null;

            try
            {
                ProfilerDriver.enabled = false;
                ProfilerDriver.ClearAllFrames();
                session = new InsightSession(new UnityProfilerDataSource(),
                    new DetectionSettings { Mode = DetectionMode.Fixed, FixedThresholdMs = 50 }, 1000, true);
                ProfilerDriver.profileEditor = true;
                ProfilerDriver.enabled = true;
                for (var update = 0; update < recordingUpdates; update++)
                    yield return null;

                Thread.Sleep(120);

                for (var update = 0; update < recordingUpdates; update++)
                    yield return null;
                ProfilerDriver.enabled = false;
                yield return null;

                var record = session.Data.Records.FirstOrDefault(item =>
                    item.Source == CaptureSource.Detected && item.PeakDurationMs >= 100);
                Assert.That(record, Is.Not.Null, "未从真实 Profiler 帧检测到至少 100 ms 的卡顿。");
                var analysis = session.Data.GetAnalysis(record);
                Assert.That(analysis, Is.Not.Null);
                Assert.That(analysis.Roots, Is.Not.Empty);
            }
            finally
            {
                session?.Dispose();
                ProfilerDriver.enabled = false;
                ProfilerDriver.ClearAllFrames();
                ProfilerDriver.profileEditor = wasProfilingEditor;
                ProfilerDriver.enabled = wasEnabled;
            }
        }
    }
}
