using NUnit.Framework;
using Tsui.ProfilerInsight.Detection;

namespace Tsui.ProfilerInsight.Tests.Detection
{
    internal sealed class StutterDetectorTests
    {
        [Test]
        public void FixedModeUsesOnlyItsInclusiveThreshold()
        {
            var detector = new StutterDetector(new DetectionSettings
            {
                Mode = DetectionMode.Fixed,
                MinBaselineFrames = 1
            });

            Assert.That(detector.Process(10, out _, out _), Is.False);
            Assert.That(detector.Process(40, out _, out _), Is.False);
            Assert.That(detector.Process(50, out _, out _), Is.True);
        }

        [Test]
        public void DynamicModeNeedsEnoughSamplesAndDoesNotUseTheFixedThreshold()
        {
            var detector = new StutterDetector(new DetectionSettings
            {
                Mode = DetectionMode.Dynamic,
                FixedThresholdMs = 10,
                MinBaselineFrames = 2
            });

            Assert.That(detector.Process(10, out _, out _), Is.False);
            Assert.That(detector.Process(30, out _, out _), Is.False);
            Assert.That(detector.Process(50, out var baseline, out var hasBaseline), Is.True);
            Assert.That(baseline, Is.EqualTo(20));
            Assert.That(hasBaseline, Is.True);
        }

        [Test]
        public void DynamicModeRequiresTimeToBeStrictlyAboveTheFrameBudget()
        {
            var detector = new StutterDetector(new DetectionSettings
            {
                Mode = DetectionMode.Dynamic,
                TargetFrameRate = 50,
                MinBaselineFrames = 2
            });

            detector.Process(8, out _, out _);
            detector.Process(8, out _, out _);

            Assert.That(detector.Process(20, out _, out _), Is.False);
            Assert.That(detector.Process(21, out _, out _), Is.True);
        }

        [Test]
        public void HybridModeRecordsWhenEitherThresholdMatches()
        {
            var detector = new StutterDetector(new DetectionSettings { MinBaselineFrames = 2 });

            Assert.That(detector.Process(50, out _, out var hasBaseline), Is.True);
            Assert.That(hasBaseline, Is.False);
            detector.Process(10, out _, out _);
            detector.Process(10, out _, out _);
            Assert.That(detector.Process(25, out _, out _), Is.True);
        }

        [Test]
        public void StuttersDoNotEnterTheMedianWindow()
        {
            var detector = new StutterDetector(new DetectionSettings { Mode = DetectionMode.Fixed });
            detector.Process(10, out _, out _);
            detector.Process(14, out _, out _);

            Assert.That(detector.Process(50, out var firstBaseline, out _), Is.True);
            Assert.That(detector.Process(80, out var nextBaseline, out _), Is.True);
            Assert.That(firstBaseline, Is.EqualTo(12));
            Assert.That(nextBaseline, Is.EqualTo(12));
        }

        [Test]
        public void BaselineUsesOnlyTheMostRecentNormalFrames()
        {
            var detector = new StutterDetector(new DetectionSettings { Mode = DetectionMode.Fixed, BaselineWindow = 3 });
            detector.Process(8, out _, out _);
            detector.Process(12, out _, out _);
            detector.Process(16, out _, out _);
            detector.Process(50, out var fullWindow, out _);
            detector.Process(20, out _, out _);
            detector.Process(12, out _, out _);
            detector.Process(50, out var shiftedWindow, out _);
            detector.Process(24, out _, out _);
            detector.Process(50, out var wrappedWindow, out _);

            Assert.That(fullWindow, Is.EqualTo(12));
            Assert.That(shiftedWindow, Is.EqualTo(16));
            Assert.That(wrappedWindow, Is.EqualTo(20));
        }

        [Test]
        public void ResetClearsTheBaselineAndWarmupCount()
        {
            var detector = new StutterDetector(new DetectionSettings { Mode = DetectionMode.Dynamic, MinBaselineFrames = 1 });
            detector.Process(10, out _, out _);
            Assert.That(detector.Process(50, out _, out _), Is.True);

            detector.Reset();

            Assert.That(detector.Process(50, out var baseline, out var hasBaseline), Is.False);
            Assert.That(baseline, Is.Zero);
            Assert.That(hasBaseline, Is.False);
        }
    }
}
