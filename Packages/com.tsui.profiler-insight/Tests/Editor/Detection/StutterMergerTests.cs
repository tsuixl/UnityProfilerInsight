using NUnit.Framework;
using Tsui.ProfilerInsight.Detection;

namespace Tsui.ProfilerInsight.Tests.Detection
{
    internal sealed class StutterMergerTests
    {
        [Test]
        public void ConsecutiveFramesUseTheHighestDurationAndTheStartingBaseline()
        {
            var merger = new StutterMerger();

            Assert.That(merger.Process(10, 55, true, 12, true, out _), Is.False);
            Assert.That(merger.Process(11, 70, true, 13, true, out _), Is.False);
            Assert.That(merger.Process(12, 70, true, 14, true, out _), Is.False);
            Assert.That(merger.Process(13, 15, false, 15, true, out var segment), Is.True);

            Assert.That(segment.StartFrame, Is.EqualTo(10));
            Assert.That(segment.EndFrame, Is.EqualTo(12));
            Assert.That(segment.PeakFrame, Is.EqualTo(11));
            Assert.That(segment.PeakDurationMs, Is.EqualTo(70));
            Assert.That(segment.BaselineMs, Is.EqualTo(12));
            Assert.That(segment.HasBaseline, Is.True);
        }

        [Test]
        public void AStutterCanBeOneFrameWithoutABaseline()
        {
            var merger = new StutterMerger();
            merger.Process(5, 55, true, 0, false, out _);

            Assert.That(merger.Process(6, 10, false, 10, true, out var segment), Is.True);
            Assert.That(segment.StartFrame, Is.EqualTo(5));
            Assert.That(segment.EndFrame, Is.EqualTo(5));
            Assert.That(segment.PeakFrame, Is.EqualTo(5));
            Assert.That(segment.HasBaseline, Is.False);
            Assert.That(segment.BaselineMs, Is.Zero);
        }

        [Test]
        public void AFrameGapCompletesTheOldSegmentAndStartsANewOne()
        {
            var merger = new StutterMerger();
            merger.Process(4, 55, true, 12, true, out _);

            Assert.That(merger.Process(6, 70, true, 14, true, out var first), Is.True);
            Assert.That(first.EndFrame, Is.EqualTo(4));
            Assert.That(merger.Process(7, 10, false, 14, true, out var second), Is.True);
            Assert.That(second.StartFrame, Is.EqualTo(6));
            Assert.That(second.PeakFrame, Is.EqualTo(6));
            Assert.That(second.BaselineMs, Is.EqualTo(14));
        }

        [Test]
        public void ContinuousStutterCompletesAtTheLimitAndStartsAFreshPeak()
        {
            var merger = new StutterMerger(maxSegmentFrames: 2);

            Assert.That(merger.Process(10, 90, true, 12, true, out _), Is.False);
            Assert.That(merger.Process(11, 80, true, 13, true, out var first), Is.True);
            Assert.That(first.StartFrame, Is.EqualTo(10));
            Assert.That(first.EndFrame, Is.EqualTo(11));
            Assert.That(first.PeakFrame, Is.EqualTo(10));
            Assert.That(first.PeakDurationMs, Is.EqualTo(90));
            Assert.That(first.BaselineMs, Is.EqualTo(12));

            Assert.That(merger.Process(12, 55, true, 14, true, out _), Is.False);
            Assert.That(merger.Process(13, 60, true, 15, true, out var second), Is.True);
            Assert.That(second.StartFrame, Is.EqualTo(12));
            Assert.That(second.EndFrame, Is.EqualTo(13));
            Assert.That(second.PeakFrame, Is.EqualTo(13));
            Assert.That(second.PeakDurationMs, Is.EqualTo(60));
            Assert.That(second.BaselineMs, Is.EqualTo(14));
            Assert.That(merger.Process(14, 10, false, 15, true, out _), Is.False);
        }

        [Test]
        public void OneFrameLimitCompletesEachStutterImmediately()
        {
            var merger = new StutterMerger(maxSegmentFrames: 1);

            Assert.That(merger.Process(10, 90, true, 12, true, out var first), Is.True);
            Assert.That(first.StartFrame, Is.EqualTo(10));
            Assert.That(first.EndFrame, Is.EqualTo(10));
            Assert.That(merger.Process(11, 55, true, 12, true, out var second), Is.True);
            Assert.That(second.StartFrame, Is.EqualTo(11));
            Assert.That(second.EndFrame, Is.EqualTo(11));
        }

        [Test]
        public void ResetDiscardsAnOpenSegment()
        {
            var merger = new StutterMerger();
            merger.Process(4, 55, true, 12, true, out _);

            merger.Reset();

            Assert.That(merger.Process(5, 10, false, 0, false, out _), Is.False);
        }
    }
}
