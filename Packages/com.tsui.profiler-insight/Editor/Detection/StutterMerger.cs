using System;

namespace Tsui.ProfilerInsight.Detection
{
    internal readonly struct StutterSegment
    {
        public StutterSegment(long startFrame, long endFrame, long peakFrame, double peakDurationMs,
            double baselineMs, bool hasBaseline)
        {
            StartFrame = startFrame;
            EndFrame = endFrame;
            PeakFrame = peakFrame;
            PeakDurationMs = peakDurationMs;
            BaselineMs = hasBaseline ? baselineMs : 0;
            HasBaseline = hasBaseline;
        }

        public long StartFrame { get; }
        public long EndFrame { get; }
        public long PeakFrame { get; }
        public double PeakDurationMs { get; }
        public double BaselineMs { get; }
        public bool HasBaseline { get; }
    }

    internal sealed class StutterMerger
    {
        private readonly int maxSegmentFrames;
        private StutterSegment pending;
        private bool hasPending;

        public StutterMerger(int maxSegmentFrames = DetectionSettings.DefaultMaxSegmentFrames)
        {
            this.maxSegmentFrames = Math.Max(1, maxSegmentFrames);
        }

        public bool Process(long frameIndex, double frameMs, bool isStutter, double baselineMs, bool hasBaseline,
            out StutterSegment completed)
        {
            var hasCompleted = hasPending && (!isStutter || frameIndex - 1 != pending.EndFrame);
            completed = hasCompleted ? pending : default;
            if (hasCompleted)
                hasPending = false;

            if (isStutter)
            {
                if (hasPending)
                {
                    var isNewPeak = frameMs > pending.PeakDurationMs;
                    pending = new StutterSegment(pending.StartFrame, frameIndex,
                        isNewPeak ? frameIndex : pending.PeakFrame, isNewPeak ? frameMs : pending.PeakDurationMs,
                        pending.BaselineMs, pending.HasBaseline);
                }
                else
                {
                    pending = new StutterSegment(frameIndex, frameIndex, frameIndex, frameMs, baselineMs, hasBaseline);
                    hasPending = true;
                }

                if (pending.EndFrame - pending.StartFrame + 1 >= maxSegmentFrames)
                {
                    completed = pending;
                    hasPending = false;
                    return true;
                }
            }

            return hasCompleted;
        }

        public void Reset()
        {
            hasPending = false;
        }
    }
}
