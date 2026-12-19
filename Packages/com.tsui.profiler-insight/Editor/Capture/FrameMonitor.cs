using System;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Profiler;

namespace Tsui.ProfilerInsight.Capture
{
    internal sealed class FrameMonitor : IDisposable
    {
        private readonly IProfilerDataSource source;
        private StutterDetector detector;
        private StutterMerger merger;
        private bool enabled;

        public FrameMonitor(IProfilerDataSource source, DetectionSettings settings, bool enabled)
        {
            this.source = source;
            ApplyDetectionSettings(settings);
            this.enabled = enabled;
            source.FrameRecorded += OnFrameRecorded;
            source.Reset += OnReset;
        }

        public event Action<StutterSegment> StutterDetected;
        public event Action SessionReset;

        public bool Enabled
        {
            get => enabled;
            set
            {
                if (value && !enabled)
                    ResetDetection();
                enabled = value;
            }
        }

        public void Dispose()
        {
            source.FrameRecorded -= OnFrameRecorded;
            source.Reset -= OnReset;
        }

        public void ApplyDetectionSettings(DetectionSettings settings)
        {
            detector = new StutterDetector(settings);
            merger = new StutterMerger(settings.MaxSegmentFrames);
        }

        private void OnFrameRecorded(long frameIndex)
        {
            if (!enabled || !source.TryReadFrameTime(frameIndex, out var timing))
                return;

            var frameMs = timing.FrameMs;
            if (frameMs <= 0 || double.IsNaN(frameMs) || double.IsInfinity(frameMs))
                return;

            var isStutter = detector.Process(frameMs, out var baselineMs, out var hasBaseline);
            if (merger.Process(frameIndex, frameMs, isStutter, baselineMs, hasBaseline, out var segment))
                StutterDetected?.Invoke(segment);
        }

        private void OnReset()
        {
            ResetDetection();
            SessionReset?.Invoke();
        }

        private void ResetDetection()
        {
            detector.Reset();
            merger.Reset();
        }
    }
}
