using Tsui.ProfilerInsight.Models;
using UnityEditor.Profiling;
using UnityEditorInternal;

namespace Tsui.ProfilerInsight.Profiler
{
    internal sealed class UnityProfilerDataSource : IProfilerDataSource
    {
        private const int MainThreadIndex = 0;

        public long FirstFrameIndex => ProfilerDriver.firstFrameIndex;
        public long LastFrameIndex => ProfilerDriver.lastFrameIndex;

        public bool TryReadFrameTime(long frameIndex, out double frameMs, out double frameStartMs)
        {
            frameMs = 0;
            frameStartMs = 0;
            if (!IsInBuffer(frameIndex))
                return false;

            using var view = ProfilerDriver.GetRawFrameDataView((int)frameIndex, MainThreadIndex);
            if (!view.valid || view.frameIndex != frameIndex)
                return false;

            frameMs = view.frameTimeMs;
            frameStartMs = view.frameStartTimeMs;
            return true;
        }

        public FrameSnapshot ReadSnapshot(long frameIndex)
        {
            if (!IsInBuffer(frameIndex))
                return null;

            using var view = ProfilerDriver.GetHierarchyFrameDataView((int)frameIndex, MainThreadIndex,
                HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                HierarchyFrameDataView.columnTotalTime, sortAscending: false);
            if (!view.valid || view.frameIndex != frameIndex)
                return null;

            return ProfilerFrameReader.Read(view);
        }

        private bool IsInBuffer(long frameIndex)
        {
            return frameIndex >= 0 && frameIndex >= FirstFrameIndex && frameIndex <= LastFrameIndex;
        }
    }
}
