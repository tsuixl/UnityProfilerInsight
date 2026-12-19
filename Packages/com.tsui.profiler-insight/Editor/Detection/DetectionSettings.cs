namespace Tsui.ProfilerInsight.Detection
{
    internal enum DetectionMode
    {
        Fixed,
        Dynamic,
        Hybrid
    }

    internal sealed class DetectionSettings
    {
        public const DetectionMode DefaultMode = DetectionMode.Hybrid;
        public const float DefaultFixedThresholdMs = 50;
        public const float DefaultDynamicMultiplier = 2.5f;
        public const int DefaultTargetFrameRate = 60;
        public const int DefaultBaselineWindow = 120;
        public const int DefaultMinBaselineFrames = 30;
        public const int DefaultMaxSegmentFrames = 300;

        public DetectionMode Mode { get; set; } = DefaultMode;
        public double FixedThresholdMs { get; set; } = DefaultFixedThresholdMs;
        public double DynamicMultiplier { get; set; } = DefaultDynamicMultiplier;
        public int TargetFrameRate { get; set; } = DefaultTargetFrameRate;
        public int BaselineWindow { get; set; } = DefaultBaselineWindow;
        public int MinBaselineFrames { get; set; } = DefaultMinBaselineFrames;
        public int MaxSegmentFrames { get; set; } = DefaultMaxSegmentFrames;
    }
}
