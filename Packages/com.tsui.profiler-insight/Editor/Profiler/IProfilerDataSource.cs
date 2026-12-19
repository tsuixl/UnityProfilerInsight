using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Profiler
{
    internal interface IProfilerDataSource
    {
        long FirstFrameIndex { get; }
        long LastFrameIndex { get; }
        bool TryReadFrameTime(long frameIndex, out double frameMs, out double frameStartMs);
        FrameSnapshot ReadSnapshot(long frameIndex);
    }
}
