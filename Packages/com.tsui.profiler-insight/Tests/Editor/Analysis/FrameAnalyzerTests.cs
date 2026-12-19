using System.Linq;
using NUnit.Framework;
using Tsui.ProfilerInsight.Analysis;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Tests.Analysis
{
    internal sealed class FrameAnalyzerTests
    {
        [Test]
        public void AggregatesMarkersAcrossBranchesAndOrdersByDelta()
        {
            var target = new FrameSnapshot
            {
                Roots = new[]
                {
                    Sample("First branch", 0, 1, Sample("Repeated", 3, 2), Sample("Target only", 6, 1)),
                    Sample("Second branch", 0, 1, Sample("Repeated", 5, 4), Sample("Faster", 1, 1))
                }
            };
            var reference = new FrameSnapshot
            {
                Roots = new[]
                {
                    Sample("First branch", 0, 1, Sample("Repeated", 1, 1)),
                    Sample("Second branch", 0, 1, Sample("Repeated", 2, 1), Sample("Faster", 4, 1),
                        Sample("Reference only", 2, 1))
                }
            };

            var analysis = FrameAnalyzer.Analyze(target, reference, 16, true);

            Assert.That(analysis.TopMarkers.Select(marker => marker.DeltaMs), Is.Ordered.Descending);
            Assert.That(analysis.TopMarkers[0].Name, Is.EqualTo("Target only"));
            Assert.That(analysis.TopMarkers[0].BaselineSelfMs, Is.Zero);
            Assert.That(analysis.TopMarkers.Any(marker => marker.Name == "Reference only"), Is.False);
            var repeated = analysis.TopMarkers.Single(marker => marker.Name == "Repeated");
            Assert.That(repeated.SelfMs, Is.EqualTo(8));
            Assert.That(repeated.Calls, Is.EqualTo(6));
            Assert.That(repeated.BaselineSelfMs, Is.EqualTo(3));
            Assert.That(repeated.DeltaMs, Is.EqualTo(5));
        }

        [TestCase(true, false)]
        [TestCase(false, true)]
        public void WithoutReferenceUsesZeroMarkerBaselineAndPreservesFrameData(bool hasBaseline, bool isTruncated)
        {
            var target = new FrameSnapshot
            {
                FrameIndex = 42,
                FrameMs = 25,
                GcAllocBytes = 512,
                Roots = new[] { Sample("PlayerLoop", 2, 1) },
                IsTruncated = isTruncated
            };
            var baselineMs = hasBaseline ? 17 : 0;

            var analysis = FrameAnalyzer.Analyze(target, null, baselineMs, hasBaseline);

            Assert.That(analysis.FrameIndex, Is.EqualTo(42));
            Assert.That(analysis.FrameMs, Is.EqualTo(25));
            Assert.That(analysis.GcAllocBytes, Is.EqualTo(512));
            Assert.That(analysis.Roots, Is.SameAs(target.Roots));
            Assert.That(analysis.BaselineMs, Is.EqualTo(baselineMs));
            Assert.That(analysis.HasBaseline, Is.EqualTo(hasBaseline));
            Assert.That(analysis.IsTruncated, Is.EqualTo(isTruncated));
            Assert.That(analysis.TopMarkers.Single().BaselineSelfMs, Is.Zero);
            Assert.That(analysis.TopMarkers.Single().DeltaMs, Is.EqualTo(2));
        }

        private static SampleNode Sample(string name, double selfMs, int calls, params SampleNode[] children)
        {
            return new SampleNode { Name = name, SelfMs = selfMs, Calls = calls, Children = children };
        }
    }
}
