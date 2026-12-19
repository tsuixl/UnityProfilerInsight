using System;
using System.Collections.Generic;
using System.Linq;

namespace Tsui.ProfilerInsight.Analysis
{
    internal static class BaselineSelector
    {
        internal const int MaxFrameCount = 120;
        private const int MinFrameCount = 5;

        public static bool TrySelect(IReadOnlyList<(long FrameIndex, double FrameMs)> frameTimes,
            out double baselineMs, out long referenceFrameIndex)
        {
            baselineMs = 0;
            referenceFrameIndex = -1;
            if (frameTimes.Count < MinFrameCount)
                return false;

            var sorted = frameTimes.OrderBy(frame => frame.FrameMs).ToArray();
            var middle = sorted.Length / 2;
            baselineMs = sorted.Length % 2 == 0
                ? (sorted[middle - 1].FrameMs + sorted[middle].FrameMs) / 2
                : sorted[middle].FrameMs;

            var closestDistance = double.PositiveInfinity;
            foreach (var frame in sorted)
            {
                var distance = Math.Abs(frame.FrameMs - baselineMs);
                if (distance < closestDistance || (distance == closestDistance && frame.FrameIndex > referenceFrameIndex))
                {
                    closestDistance = distance;
                    referenceFrameIndex = frame.FrameIndex;
                }
            }

            return true;
        }
    }
}
