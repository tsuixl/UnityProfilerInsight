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
        bool TryReadFrameTime(long frameIndex, out FrameTiming timing);
        FrameSnapshot ReadSnapshot(long frameIndex);
    }
}
