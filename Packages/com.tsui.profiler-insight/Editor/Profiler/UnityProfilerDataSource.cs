using System;
using Tsui.ProfilerInsight.Models;
using UnityEditor.Profiling;
using UnityEditorInternal;

namespace Tsui.ProfilerInsight.Profiler
{
    internal sealed class UnityProfilerDataSource : IProfilerDataSource, IDisposable
    {
        private const int MainThreadIndex = 0;
        private const string EditorLoopMarkerName = "EditorLoop";

        public UnityProfilerDataSource()
        {
            ProfilerDriver.NewProfilerFrameRecorded += OnFrameRecorded;
            ProfilerDriver.profileCleared += OnReset;
            ProfilerDriver.profileLoaded += OnReset;
        }

        public event Action<long> FrameRecorded;
        public event Action Reset;

        public long FirstFrameIndex => ProfilerDriver.firstFrameIndex;
        public long LastFrameIndex => ProfilerDriver.lastFrameIndex;

        public bool TryReadFrameTime(long frameIndex, out FrameTiming timing)
        {
            return TryReadFrameTime(frameIndex, !ProfilerDriver.profileEditor, out timing);
        }

        internal bool TryReadEditorLoopTime(long frameIndex, out double editorLoopMs)
        {
            var hasTiming = TryReadFrameTime(frameIndex, excludeEditorLoop: true, out var timing);
            editorLoopMs = timing.EditorLoopMs;
            return hasTiming;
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

            if (ProfilerDriver.profileEditor)
            {
                var fullTiming = new FrameTiming(view.frameTimeMs, view.frameStartTimeMs, 0);
                return ProfilerFrameReader.Read(view, fullTiming, FrameDataView.invalidMarkerId);
            }

            if (!TryReadFrameTime(frameIndex, excludeEditorLoop: true, out var timing))
                return null;

            return ProfilerFrameReader.Read(view, timing, view.GetMarkerId(EditorLoopMarkerName));
        }

        public void Dispose()
        {
            ProfilerDriver.NewProfilerFrameRecorded -= OnFrameRecorded;
            ProfilerDriver.profileCleared -= OnReset;
            ProfilerDriver.profileLoaded -= OnReset;
        }

        private void OnFrameRecorded(int connectionId, int frameIndex)
        {
            FrameRecorded?.Invoke(frameIndex);
        }

        private void OnReset()
        {
            Reset?.Invoke();
        }

        private bool TryReadFrameTime(long frameIndex, bool excludeEditorLoop, out FrameTiming timing)
        {
            timing = default;
            if (!IsInBuffer(frameIndex))
                return false;

            using var view = ProfilerDriver.GetRawFrameDataView((int)frameIndex, MainThreadIndex);
            if (!view.valid || view.frameIndex != frameIndex)
                return false;

            var editorLoopMs = excludeEditorLoop ? ReadTopLevelEditorLoopTime(view) : 0;
            timing = new FrameTiming(Math.Max(0, view.frameTimeMs - editorLoopMs), view.frameStartTimeMs, editorLoopMs);
            return true;
        }

        private static double ReadTopLevelEditorLoopTime(RawFrameDataView view)
        {
            var editorLoopMarkerId = view.GetMarkerId(EditorLoopMarkerName);
            if (editorLoopMarkerId == FrameDataView.invalidMarkerId)
                return 0;

            double editorLoopMs = 0;
            var sampleCount = view.sampleCount;
            // 索引 0 是线程根。采样按树的前序排列，跳过所有后代即可到达下一个顶层采样。
            for (var index = 1; index < sampleCount; index += 1 + view.GetSampleChildrenCountRecursive(index))
            {
                if (view.GetSampleMarkerId(index) == editorLoopMarkerId)
                    editorLoopMs += view.GetSampleTimeMs(index);
            }

            return editorLoopMs;
        }

        private bool IsInBuffer(long frameIndex)
        {
            return frameIndex >= 0 && frameIndex >= FirstFrameIndex && frameIndex <= LastFrameIndex;
        }
    }
}
