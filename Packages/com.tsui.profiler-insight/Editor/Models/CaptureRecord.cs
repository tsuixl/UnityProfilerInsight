namespace Tsui.ProfilerInsight.Models
{
    internal enum CaptureSource
    {
        Detected,
        Manual
    }

    internal sealed class CaptureRecord
    {
        public int Id { get; set; }
        public string SessionId { get; set; }
        public CaptureSource Source { get; set; }
        public double TimeSeconds { get; set; }
        public long StartFrame { get; set; }
        public long EndFrame { get; set; }
        public long PeakFrame { get; set; }
        public double FrameStartMs { get; set; }
        public double PeakDurationMs { get; set; }
        public double BaselineMs { get; set; }
        public long FrameCount => EndFrame - StartFrame + 1;
        public bool HasAIReport { get; set; }
    }
}
