using NUnit.Framework;
using Tsui.ProfilerInsight.Analysis;

namespace Tsui.ProfilerInsight.Tests.Analysis
{
    internal sealed class BaselineSelectorTests
    {
        [Test]
        public void OddSampleCountUsesMiddleDurationAndItsFrame()
        {
            var times = new (long FrameIndex, double FrameMs)[] { (5, 8), (6, 16), (7, 33), (8, 12), (9, 20) };

            Assert.That(BaselineSelector.TrySelect(times, out var baseline, out var reference), Is.True);
            Assert.That(baseline, Is.EqualTo(16));
            Assert.That(reference, Is.EqualTo(6));
        }

        [Test]
        public void EvenSampleCountAveragesMiddleDurationsAndPrefersLaterFrameOnTie()
        {
            var times = new (long FrameIndex, double FrameMs)[] { (1, 12), (2, 3), (3, 30), (4, 17), (5, 8), (6, 20) };

            Assert.That(BaselineSelector.TrySelect(times, out var baseline, out var reference), Is.True);
            Assert.That(baseline, Is.EqualTo(14.5));
            Assert.That(reference, Is.EqualTo(4));
        }

        [TestCase(0)]
        [TestCase(4)]
        public void FewerThanFiveSamplesDoesNotHaveBaseline(int count)
        {
            var times = new (long FrameIndex, double FrameMs)[count];

            Assert.That(BaselineSelector.TrySelect(times, out var baseline, out var reference), Is.False);
            Assert.That(baseline, Is.Zero);
            Assert.That(reference, Is.EqualTo(-1));
        }
    }
}
