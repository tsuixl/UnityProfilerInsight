using System;
using System.Collections.Generic;
using System.Linq;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Analysis
{
    internal static class FrameAnalyzer
    {
        public static FrameAnalysis Analyze(FrameSnapshot target, FrameSnapshot reference, double baselineMs, bool hasBaseline)
        {
            var markers = AggregateMarkers(target.Roots);
            if (reference != null)
            {
                var referenceMarkers = AggregateMarkers(reference.Roots);
                foreach (var marker in markers.Values)
                {
                    if (referenceMarkers.TryGetValue(marker.Name, out var referenceMarker))
                        marker.BaselineSelfMs = referenceMarker.SelfMs;
                }
            }

            return new FrameAnalysis
            {
                FrameIndex = target.FrameIndex,
                FrameMs = target.FrameMs,
                BaselineMs = baselineMs,
                HasBaseline = hasBaseline,
                GcAllocBytes = target.GcAllocBytes,
                Roots = target.Roots,
                IsTruncated = target.IsTruncated,
                TopMarkers = markers.Values.OrderByDescending(marker => marker.DeltaMs).ToArray()
            };
        }

        private static Dictionary<string, MarkerDelta> AggregateMarkers(IReadOnlyList<SampleNode> roots)
        {
            var markers = new Dictionary<string, MarkerDelta>(StringComparer.Ordinal);
            var pending = new Stack<SampleNode>(roots);
            while (pending.Count > 0)
            {
                var sample = pending.Pop();
                if (!markers.TryGetValue(sample.Name, out var marker))
                {
                    marker = new MarkerDelta { Name = sample.Name };
                    markers.Add(sample.Name, marker);
                }

                marker.SelfMs += sample.SelfMs;
                marker.Calls += sample.Calls;
                foreach (var child in sample.Children)
                    pending.Push(child);
            }

            return markers;
        }
    }
}
