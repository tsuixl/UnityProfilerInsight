using NUnit.Framework;
using Tsui.ProfilerInsight.Analysis;

namespace Tsui.ProfilerInsight.Tests.Analysis
{
    internal sealed class BaselineSelectorTests
    {
        [Test]
        public void FiveSamplesUseMiddleDurationAndReturnAllReferencesInOrder()
        {
            var times = new (long FrameIndex, double FrameMs)[] { (5, 8), (6, 16), (7, 33), (8, 12), (9, 20) };

            Assert.That(BaselineSelector.TrySelect(times, out var baseline, out var references), Is.True);
            Assert.That(baseline, Is.EqualTo(16));
            Assert.That(references, Is.EqualTo(new long[] { 6, 9, 8, 5, 7 }));
        }

        [Test]
        public void SixSamplesUseAverageOfMiddleDurationsAndKeepOnlyFiveReferences()
        {
            var times = new (long FrameIndex, double FrameMs)[] { (1, 12), (2, 3), (3, 30), (4, 17), (5, 8), (6, 20) };

            Assert.That(BaselineSelector.TrySelect(times, out var baseline, out var references), Is.True);
            Assert.That(baseline, Is.EqualTo(14.5));
            Assert.That(references, Is.EqualTo(new long[] { 4, 1, 6, 5, 2 }));
        }

        [Test]
        public void EqualDistancesPreferNewerFramesRegardlessOfInputOrder()
        {
            var times = new (long FrameIndex, double FrameMs)[] { (1, 16), (7, 16), (3, 16), (5, 16), (2, 16), (6, 16), (4, 16) };

            Assert.That(BaselineSelector.TrySelect(times, out var baseline, out var references), Is.True);
            Assert.That(baseline, Is.EqualTo(16));
            Assert.That(references, Is.EqualTo(new long[] { 7, 6, 5, 4, 3 }));
        }

        [TestCase(0)]
        [TestCase(4)]
        public void FewerThanFiveSamplesDoesNotHaveBaseline(int count)
        {
            var times = new (long FrameIndex, double FrameMs)[count];

            Assert.That(BaselineSelector.TrySelect(times, out var baseline, out var references), Is.False);
            Assert.That(baseline, Is.Zero);
            Assert.That(references, Is.Empty);
        }
    }
}
