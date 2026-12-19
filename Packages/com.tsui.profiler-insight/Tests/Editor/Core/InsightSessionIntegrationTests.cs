using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Profiler;
using Tsui.ProfilerInsight.Storage;
using UnityEditorInternal;
using UnityEngine.TestTools;

namespace Tsui.ProfilerInsight.Tests.Core
{
    internal sealed class InsightSessionIntegrationTests
    {
        [SetUp]
        public void SuppressCurrentSession()
        {
            InsightSession.SuppressCurrentForTests = true;
        }

        [TearDown]
        public void RestoreCurrentSession()
        {
            InsightSession.SuppressCurrentForTests = false;
        }

        [UnityTest]
        public IEnumerator DetectsAStutterWhileRecordingEditorFrames()
        {
            const int recordingUpdates = 20;
            const int WaitTimeoutMs = 5000;
            var wasEnabled = ProfilerDriver.enabled;
            var wasProfilingEditor = ProfilerDriver.profileEditor;
            InsightSession session = null;
            var warnings = new List<string>();
            var root = Path.Combine(Path.GetTempPath(), "ProfilerInsight-" + Guid.NewGuid().ToString("N"));
            InsightStorage resumedStorage = null;
            UnityProfilerDataSource resumedSource = null;
            ProfilerInsightDataProvider resumed = null;

            try
            {
                ProfilerDriver.enabled = false;
                ProfilerDriver.ClearAllFrames();
                session = new InsightSession(new UnityProfilerDataSource(),
                    new DetectionSettings { Mode = DetectionMode.Fixed, FixedThresholdMs = 50 }, 1000, true,
                    new InsightStorage(root, warnings.Add));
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
                Assert.That(session.Data.IsFrameAvailable(record), Is.True,
                    "真实帧的起始时间与记录不一致，记录的帧起始时间与校验时读到的值不相等。");

                // 释放会话以落盘，再用新的存储层与数据源模拟域重载后的续用。
                var sessionId = record.SessionId;
                var recordId = record.Id;
                session.Dispose();
                session = null;

                resumedStorage = new InsightStorage(root, warnings.Add);
                resumedSource = new UnityProfilerDataSource();
                resumed = new ProfilerInsightDataProvider(resumedSource, storage: resumedStorage, resumeSessionId: sessionId);
                Assert.That(resumed.CurrentSessionId, Is.EqualTo(sessionId), "缓冲区未变化，应当续用原会话。");
                var restored = resumed.Records.FirstOrDefault(item => item.Id == recordId);
                Assert.That(restored, Is.Not.Null, "续用的会话中未读回原记录。");
                Assert.That(resumed.IsFrameAvailable(restored), Is.True, "读回的记录与真实帧的起始时间不一致。");
                var restoredAnalysis = resumed.GetAnalysis(restored);
                Assert.That(restoredAnalysis, Is.Not.Null);
                Assert.That(restoredAnalysis.Roots, Is.Not.Empty);
                Assert.That(warnings, Is.Empty);
            }
            finally
            {
                session?.Dispose();
                resumed?.Dispose();
                resumedStorage?.Dispose();
                resumedSource?.Dispose();
                ProfilerDriver.enabled = false;
                ProfilerDriver.ClearAllFrames();
                ProfilerDriver.profileEditor = wasProfilingEditor;
                ProfilerDriver.enabled = wasEnabled;
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
        }
    }
}
