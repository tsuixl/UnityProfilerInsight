using System.Collections.Generic;
using NUnit.Framework;
using Tsui.ProfilerInsight.Capture;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Tests.Core;

namespace Tsui.ProfilerInsight.Tests.Capture
{
    internal sealed class FrameMonitorTests
    {
        [Test]
        public void ApplyingSettingsUsesTheNewThresholdAndDiscardsTheOpenSegmentAndBaseline()
        {
            var source = new TestProfilerDataSource();
            using var monitor = new FrameMonitor(source, new DetectionSettings { Mode = DetectionMode.Fixed }, true);
            var detected = new List<StutterSegment>();
            monitor.StutterDetected += detected.Add;
            source.RecordFrame(10, 12);
            source.RecordFrame(11, 55);

            monitor.ApplyDetectionSettings(new DetectionSettings { Mode = DetectionMode.Fixed, FixedThresholdMs = 80 });
            source.RecordFrame(12, 79);
            source.RecordFrame(13, 80);
            source.RecordFrame(14, 10);

            Assert.That(detected, Has.Count.EqualTo(1));
            Assert.That(detected[0].StartFrame, Is.EqualTo(13));
            Assert.That(detected[0].BaselineMs, Is.EqualTo(79));
        }

        [Test]
        public void RecordedFramesEmitASegmentWithoutReadingSnapshots()
        {
            var source = new TestProfilerDataSource();
            using var monitor = new FrameMonitor(source, new DetectionSettings(), true);
            var detected = new List<StutterSegment>();
            monitor.StutterDetected += detected.Add;

            source.RecordFrame(10, 12);
            source.RecordFrame(11, 55);
            source.RecordFrame(12, 70);
            Assert.That(detected, Is.Empty);
            source.RecordFrame(13, 11);

            Assert.That(detected.Count, Is.EqualTo(1));
            Assert.That(detected[0].StartFrame, Is.EqualTo(11));
            Assert.That(detected[0].EndFrame, Is.EqualTo(12));
            Assert.That(detected[0].PeakFrame, Is.EqualTo(12));
            Assert.That(detected[0].BaselineMs, Is.EqualTo(12));
            Assert.That(source.SnapshotReads, Is.Zero);
        }

        [Test]
        public void DisablingSkipsFramesAndReenablingStartsWithFreshDetection()
        {
            var source = new TestProfilerDataSource();
            using var monitor = new FrameMonitor(source, new DetectionSettings(), true);
            var detected = new List<StutterSegment>();
            monitor.StutterDetected += detected.Add;
            source.RecordFrame(10, 12);
            source.RecordFrame(11, 55);

            monitor.Enabled = false;
            source.RecordFrame(12, 10);
            source.RecordFrame(13, 70);
            source.RecordFrame(14, 15);
            Assert.That(detected, Is.Empty);

            monitor.Enabled = true;
            source.RecordFrame(15, 55);
            source.RecordFrame(16, 10);

            Assert.That(detected.Count, Is.EqualTo(1));
            Assert.That(detected[0].StartFrame, Is.EqualTo(15));
            Assert.That(detected[0].HasBaseline, Is.False);
        }

        [Test]
        public void DataSourceResetDiscardsTheOpenSegmentAndBaseline()
        {
            var source = new TestProfilerDataSource();
            using var monitor = new FrameMonitor(source, new DetectionSettings(), true);
            var detected = new List<StutterSegment>();
            var resets = 0;
            monitor.StutterDetected += detected.Add;
            monitor.SessionReset += () => resets++;
            source.RecordFrame(0, 12);
            source.RecordFrame(1, 55);

            source.ClearFrames();
            source.RecordFrame(0, 60);
            source.RecordFrame(1, 10);

            Assert.That(resets, Is.EqualTo(1));
            Assert.That(detected.Count, Is.EqualTo(1));
            Assert.That(detected[0].StartFrame, Is.Zero);
            Assert.That(detected[0].HasBaseline, Is.False);
        }
    }
}
