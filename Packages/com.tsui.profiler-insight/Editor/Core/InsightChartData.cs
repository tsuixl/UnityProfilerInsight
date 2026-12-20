using System;
using System.Collections.Generic;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Profiler;

namespace Tsui.ProfilerInsight.Core
{
    internal sealed class InsightChartData : IInsightChartSource, IDisposable
    {
        // 分批读取，避免载入大文件时阻塞界面。
        private const int MaxReadsPerFill = 256;

        private readonly IProfilerDataSource source;
        private readonly Func<IReadOnlyList<CaptureRecord>> currentRecords;
        private readonly Dictionary<long, FrameTiming?> timings = new Dictionary<long, FrameTiming?>();
        private long firstCached = long.MaxValue;
        private long lastCached = long.MinValue;

        public InsightChartData(IProfilerDataSource source, Func<IReadOnlyList<CaptureRecord>> currentRecords)
        {
            this.source = source;
            this.currentRecords = currentRecords;
            source.Reset += Clear;
        }

        public bool Fill(long firstFrame, double[] frameMs, bool[] stutter)
        {
            var firstInBuffer = Math.Max(0, source.FirstFrameIndex);
            var lastInBuffer = source.LastFrameIndex;
            TrimCache(firstInBuffer, lastInBuffer);
            Array.Clear(stutter, 0, stutter.Length);

            var reads = 0;
            var complete = true;
            for (var i = frameMs.Length - 1; i >= 0; i--)
            {
                frameMs[i] = double.NaN;
                var frame = firstFrame + i;
                if (frame < firstInBuffer || frame > lastInBuffer)
                    continue;

                if (!timings.TryGetValue(frame, out var timing))
                {
                    if (reads == MaxReadsPerFill)
                    {
                        complete = false;
                        continue;
                    }

                    reads++;
                    timing = source.TryReadFrameTime(frame, out var value) ? value : (FrameTiming?)null;
                    timings.Add(frame, timing);
                    firstCached = Math.Min(firstCached, frame);
                    lastCached = Math.Max(lastCached, frame);
                }

                var ms = timing?.FrameMs ?? double.NaN;
                if (ms > 0 && !double.IsInfinity(ms))
                    frameMs[i] = ms;
            }

            var firstVisible = Math.Max(firstFrame, firstInBuffer);
            var lastVisible = Math.Min(firstFrame + frameMs.Length - 1, lastInBuffer);
            var records = currentRecords();
            for (var i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record.Source != CaptureSource.Detected)
                    continue;

                if (!timings.TryGetValue(record.PeakFrame, out var peak) || peak?.FrameStartMs != record.FrameStartMs)
                    continue;

                var start = Math.Max(firstVisible, record.StartFrame);
                var end = Math.Min(lastVisible, record.EndFrame);
                if (start <= end)
                {
                    for (var index = (int)(start - firstFrame); index <= end - firstFrame; index++)
                        stutter[index] = true;
                }
            }

            return complete;
        }

        public void Dispose()
        {
            source.Reset -= Clear;
        }

        private void TrimCache(long firstInBuffer, long lastInBuffer)
        {
            if (timings.Count == 0)
                return;

            if (firstInBuffer > lastCached || lastInBuffer < firstCached || firstInBuffer > lastInBuffer)
            {
                Clear();
                return;
            }

            while (firstCached < firstInBuffer)
                timings.Remove(firstCached++);
            while (lastCached > lastInBuffer)
                timings.Remove(lastCached--);
            if (timings.Count == 0)
                Clear();
        }

        private void Clear()
        {
            timings.Clear();
            firstCached = long.MaxValue;
            lastCached = long.MinValue;
        }
    }
}
