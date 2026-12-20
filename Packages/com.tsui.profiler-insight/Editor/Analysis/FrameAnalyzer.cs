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
            var markers = AggregateMarkers(target.Roots, collectGc: true);
            if (references.Count > 0 && markers.Count > 0)
            {
                var referenceMarkers = references.Select(reference => AggregateMarkers(reference.Roots, collectGc: false)).ToArray();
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

        private static Dictionary<string, MarkerDelta> AggregateMarkers(IReadOnlyList<SampleNode> roots, bool collectGc)
        {
            var markers = new Dictionary<string, MarkerDelta>(StringComparer.Ordinal);
            var activeNames = collectGc ? new HashSet<string>(StringComparer.Ordinal) : null;
            var pending = new Stack<(SampleNode Sample, bool IsExit)>();
            foreach (var root in roots)
                pending.Push((root, false));

            while (pending.Count > 0)
            {
                var (sample, isExit) = pending.Pop();
                if (isExit)
                {
                    activeNames.Remove(sample.Name);
                    continue;
                }

                if (!markers.TryGetValue(sample.Name, out var marker))
                {
                    marker = new MarkerDelta { Name = sample.Name };
                    markers.Add(sample.Name, marker);
                }

                marker.SelfMs += sample.SelfMs;
                marker.Calls += sample.Calls;
                // 最外层同名节点已包含子节点的 GC 分配，离开其子树后再移除名称。
                if (activeNames?.Add(sample.Name) == true)
                {
                    marker.GcAllocBytes += sample.GcAllocBytes;
                    pending.Push((sample, true));
                }

                foreach (var child in sample.Children)
                    pending.Push((child, false));
            }

            return markers;
        }
    }
}
