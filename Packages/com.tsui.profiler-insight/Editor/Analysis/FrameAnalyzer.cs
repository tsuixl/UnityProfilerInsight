using System;
using System.Collections.Generic;
using System.Linq;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Analysis
{
    internal static class FrameAnalyzer
    {
        public static FrameAnalysis Analyze(FrameSnapshot target, IReadOnlyList<FrameSnapshot> references,
            double baselineMs, bool hasBaseline)
        {
            var markers = AggregateMarkers(target.Roots);
            if (references.Count > 0 && markers.Count > 0)
            {
                var referenceMarkers = references.Select(reference => AggregateMarkers(reference.Roots)).ToArray();
                var selfTimes = new double[referenceMarkers.Length];
                var middle = selfTimes.Length / 2;
                foreach (var marker in markers.Values)
                {
                    for (var index = 0; index < referenceMarkers.Length; index++)
                    {
                        selfTimes[index] = referenceMarkers[index].TryGetValue(marker.Name, out var referenceMarker)
                            ? referenceMarker.SelfMs
                            : 0;
                    }

                    Array.Sort(selfTimes);
                    marker.BaselineSelfMs = selfTimes.Length % 2 == 0
                        ? (selfTimes[middle - 1] + selfTimes[middle]) / 2
                        : selfTimes[middle];
                }
            }

            return new FrameAnalysis
            {
                FrameIndex = target.FrameIndex,
                FrameMs = target.FrameMs,
                EditorLoopMs = target.EditorLoopMs,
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
