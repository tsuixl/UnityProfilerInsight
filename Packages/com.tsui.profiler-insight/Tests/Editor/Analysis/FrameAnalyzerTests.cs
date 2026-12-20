using System;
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
                    Sample("First branch", 0, 1, 128, Sample("Repeated", 3, 2, 128), Sample("Target only", 6, 1)),
                    Sample("Second branch", 0, 1, 256, Sample("Repeated", 5, 4, 256), Sample("Faster", 1, 1))
                }
            };
            var reference = new FrameSnapshot
            {
                Roots = new[]
                {
                    Sample("First branch", 0, 1, 512, Sample("Repeated", 1, 1, 512)),
                    Sample("Second branch", 0, 1, Sample("Repeated", 2, 1), Sample("Faster", 4, 1),
                        Sample("Reference only", 2, 1))
                }
            };

            var analysis = FrameAnalyzer.Analyze(target, new[] { reference }, 16, true);

            Assert.That(analysis.TopMarkers.Select(marker => marker.DeltaMs), Is.Ordered.Descending);
            Assert.That(analysis.TopMarkers[0].Name, Is.EqualTo("Target only"));
            Assert.That(analysis.TopMarkers[0].BaselineSelfMs, Is.Zero);
            Assert.That(analysis.TopMarkers.Any(marker => marker.Name == "Reference only"), Is.False);
            var repeated = analysis.TopMarkers.Single(marker => marker.Name == "Repeated");
            Assert.That(repeated.SelfMs, Is.EqualTo(8));
            Assert.That(repeated.Calls, Is.EqualTo(6));
            Assert.That(repeated.GcAllocBytes, Is.EqualTo(384));
            Assert.That(repeated.BaselineSelfMs, Is.EqualTo(3));
            Assert.That(repeated.DeltaMs, Is.EqualTo(5));
        }

        [Test]
        public void NestedMarkersOnlyCountGcForTheOutermostOccurrenceOfEachName()
        {
            var target = new FrameSnapshot
            {
                Roots = new[]
                {
                    Sample("A", 3, 1, 128,
                        Sample("A", 2, 2, 16),
                        Sample("B", 1, 1, 64,
                            Sample("A", 4, 3, 32))),
                    Sample("A", 5, 4, 256)
                }
            };

            var analysis = FrameAnalyzer.Analyze(target, Array.Empty<FrameSnapshot>(), 0, false);

            var recursiveMarker = analysis.TopMarkers.Single(marker => marker.Name == "A");
            Assert.That(recursiveMarker.GcAllocBytes, Is.EqualTo(384));
            Assert.That(recursiveMarker.SelfMs, Is.EqualTo(14));
            Assert.That(recursiveMarker.Calls, Is.EqualTo(10));
            Assert.That(analysis.TopMarkers.Single(marker => marker.Name == "B").GcAllocBytes, Is.EqualTo(64));
        }

        [TestCase(new double[] { 80, 2, 5 }, 5d)]
        [TestCase(new double[] { 80, 2, 5, 10 }, 7.5d)]
        public void BaselineSelfTimeUsesMedianAcrossReferences(double[] selfTimes, double expected)
        {
            var target = new FrameSnapshot { Roots = new[] { Sample("PlayerLoop", 20, 1) } };
            var references = selfTimes.Select(time => new FrameSnapshot
            {
                Roots = new[] { Sample("PlayerLoop", time / 2, 1), Sample("PlayerLoop", time / 2, 1) }
            }).ToArray();

            var analysis = FrameAnalyzer.Analyze(target, references, 16, true);

            Assert.That(analysis.TopMarkers.Single().BaselineSelfMs, Is.EqualTo(expected));
        }

        [Test]
        public void MissingMarkersContributeZeroToTheMedian()
        {
            var target = new FrameSnapshot
            {
                Roots = new[] { Sample("PlayerLoop", 20, 1), Sample("Other", 20, 1) }
            };
            var references = new[]
            {
                new FrameSnapshot { Roots = new[] { Sample("PlayerLoop", 4, 1), Sample("Other", 10, 1) } },
                new FrameSnapshot { Roots = new[] { Sample("PlayerLoop", 8, 1) } },
                new FrameSnapshot()
            };

            var analysis = FrameAnalyzer.Analyze(target, references, 16, true);

            Assert.That(analysis.TopMarkers.Single(marker => marker.Name == "PlayerLoop").BaselineSelfMs, Is.EqualTo(4));
            Assert.That(analysis.TopMarkers.Single(marker => marker.Name == "Other").BaselineSelfMs, Is.Zero);
        }

        [TestCase(true, false)]
        [TestCase(false, true)]
        public void WithoutReferenceUsesZeroMarkerBaselineAndPreservesFrameData(bool hasBaseline, bool isTruncated)
        {
            var target = new FrameSnapshot
            {
                FrameIndex = 42,
                FrameMs = 25,
                EditorLoopMs = 12.3,
                GcAllocBytes = 512,
                Roots = new[] { Sample("PlayerLoop", 2, 1) },
                IsTruncated = isTruncated
            };
            var baselineMs = hasBaseline ? 17 : 0;

            var analysis = FrameAnalyzer.Analyze(target, Array.Empty<FrameSnapshot>(), baselineMs, hasBaseline);

            Assert.That(analysis.FrameIndex, Is.EqualTo(42));
            Assert.That(analysis.FrameMs, Is.EqualTo(25));
            Assert.That(analysis.EditorLoopMs, Is.EqualTo(12.3));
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
            return Sample(name, selfMs, calls, 0, children);
        }

        private static SampleNode Sample(string name, double selfMs, int calls, long gcAllocBytes, params SampleNode[] children)
        {
            return new SampleNode { Name = name, SelfMs = selfMs, Calls = calls, GcAllocBytes = gcAllocBytes, Children = children };
        }
    }
}
