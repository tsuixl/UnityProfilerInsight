namespace Tsui.ProfilerInsight.Models
{
    internal sealed class MarkerDelta
    {
        public string Name { get; set; }
        public double SelfMs { get; set; }
        public double BaselineSelfMs { get; set; }
        public double DeltaMs => SelfMs - BaselineSelfMs;
        public int Calls { get; set; }
        public long GcAllocBytes { get; set; }
    }
}
