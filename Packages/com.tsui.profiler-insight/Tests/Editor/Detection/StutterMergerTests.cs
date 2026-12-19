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
        public void ResetDiscardsAnOpenSegment()
        {
            var merger = new StutterMerger();
            merger.Process(4, 55, true, 12, true, out _);

            merger.Reset();

            Assert.That(merger.Process(5, 10, false, 0, false, out _), Is.False);
        }
    }
}
