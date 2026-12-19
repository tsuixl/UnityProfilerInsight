using System;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Profiler
{
    internal interface IProfilerDataSource
    {
        event Action<long> FrameRecorded;
        event Action Reset;
        long FirstFrameIndex { get; }
        long LastFrameIndex { get; }
        bool TryReadFrameTime(long frameIndex, out double frameMs, out double frameStartMs);
        FrameSnapshot ReadSnapshot(long frameIndex);
    }
}
