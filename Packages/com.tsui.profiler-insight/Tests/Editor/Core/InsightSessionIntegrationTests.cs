using System.Collections;
using System.Diagnostics;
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
            const int WaitTimeoutMs = 5000;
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

                // 帧回调送达时机不固定，按墙钟时间等待记录出现；Profiler 需保持开启，卡顿段要等后续正常帧才会结束。
                CaptureRecord FindRecord() => session.Data.Records.FirstOrDefault(item =>
                    item.Source == CaptureSource.Detected && item.PeakDurationMs >= 100);
                var stopwatch = Stopwatch.StartNew();
                CaptureRecord record = null;
                while (stopwatch.ElapsedMilliseconds < WaitTimeoutMs)
                {
                    yield return null;
                    record = FindRecord();
                    if (record != null)
                        break;
                }

                ProfilerDriver.enabled = false;

                var maxPeakMs = session.Data.Records.Count == 0 ? 0 : session.Data.Records.Max(item => item.PeakDurationMs);
                Assert.That(record, Is.Not.Null,
                    $"未从真实 Profiler 帧检测到至少 100 ms 的卡顿。firstFrameIndex={ProfilerDriver.firstFrameIndex}，"
                    + $"lastFrameIndex={ProfilerDriver.lastFrameIndex}，记录数={session.Data.Records.Count}，"
                    + $"最大 PeakDurationMs={maxPeakMs}，等待 {stopwatch.ElapsedMilliseconds} ms。");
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
