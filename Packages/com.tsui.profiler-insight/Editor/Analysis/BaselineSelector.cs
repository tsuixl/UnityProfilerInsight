using System;
using System.Collections.Generic;
using System.Linq;

namespace Tsui.ProfilerInsight.Analysis
{
    internal static class BaselineSelector
    {
        internal const int MaxFrameCount = 120;
        internal const int MaxReferenceFrameCount = 5;
        private const int MinFrameCount = 5;

        public static bool TrySelect(IReadOnlyList<(long FrameIndex, double FrameMs)> frameTimes,
            out double baselineMs, out long[] referenceFrameIndices)
        {
            baselineMs = 0;
            referenceFrameIndices = Array.Empty<long>();
            if (frameTimes.Count < MinFrameCount)
                return false;

            var sorted = frameTimes.OrderBy(frame => frame.FrameMs).ToArray();
            var middle = sorted.Length / 2;
            var median = sorted.Length % 2 == 0
                ? (sorted[middle - 1].FrameMs + sorted[middle].FrameMs) / 2
                : sorted[middle].FrameMs;
            baselineMs = median;
            referenceFrameIndices = sorted.OrderBy(frame => Math.Abs(frame.FrameMs - median))
                .ThenByDescending(frame => frame.FrameIndex)
                .Take(MaxReferenceFrameCount)
                .Select(frame => frame.FrameIndex)
                .ToArray();

            return true;
        }
    }
}
