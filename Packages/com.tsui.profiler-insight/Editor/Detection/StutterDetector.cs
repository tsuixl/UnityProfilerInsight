using System;

namespace Tsui.ProfilerInsight.Detection
{
    internal sealed class StutterDetector
    {
        private readonly DetectionMode mode;
        private readonly double fixedThresholdMs;
        private readonly double dynamicMultiplier;
        private readonly double frameBudgetMs;
        private readonly int minBaselineFrames;
        private readonly double[] normalFrames;
        private readonly double[] sortedFrames;
        private int count;
        private int next;

        public StutterDetector(DetectionSettings settings)
        {
            mode = settings.Mode;
            fixedThresholdMs = settings.FixedThresholdMs;
            dynamicMultiplier = settings.DynamicMultiplier;
            frameBudgetMs = 1000.0 / Math.Max(1, settings.TargetFrameRate);
            minBaselineFrames = Math.Max(1, settings.MinBaselineFrames);
            var window = Math.Max(1, settings.BaselineWindow);
            normalFrames = new double[window];
            sortedFrames = new double[window];
        }

        public bool Process(double frameMs, out double baselineMs, out bool hasBaseline)
        {
            hasBaseline = count > 0;
            baselineMs = hasBaseline ? GetMedian() : 0;
            var exceedsFixedThreshold = mode != DetectionMode.Dynamic && frameMs >= fixedThresholdMs;
            var exceedsDynamicThreshold = mode != DetectionMode.Fixed && count >= minBaselineFrames &&
                frameMs >= baselineMs * dynamicMultiplier && frameMs > frameBudgetMs;
            if (exceedsFixedThreshold || exceedsDynamicThreshold)
                return true;

            AddNormalFrame(frameMs);
            return false;
        }

        public void Reset()
        {
            count = 0;
            next = 0;
        }

        private double GetMedian()
        {
            var middle = count / 2;
            return count % 2 == 0 ? (sortedFrames[middle - 1] + sortedFrames[middle]) / 2 : sortedFrames[middle];
        }

        private void AddNormalFrame(double frameMs)
        {
            if (count == normalFrames.Length)
            {
                var outgoing = FindInsertionIndex(normalFrames[next]);
                count--;
                Array.Copy(sortedFrames, outgoing + 1, sortedFrames, outgoing, count - outgoing);
            }

            normalFrames[next] = frameMs;
            next = (next + 1) % normalFrames.Length;

            var insertion = FindInsertionIndex(frameMs);
            Array.Copy(sortedFrames, insertion, sortedFrames, insertion + 1, count - insertion);
            sortedFrames[insertion] = frameMs;
            count++;
        }

        private int FindInsertionIndex(double frameMs)
        {
            var start = 0;
            var end = count;
            while (start < end)
            {
                var middle = start + (end - start) / 2;
                if (sortedFrames[middle] < frameMs)
                    start = middle + 1;
                else
                    end = middle;
            }

            return start;
        }
    }
}
