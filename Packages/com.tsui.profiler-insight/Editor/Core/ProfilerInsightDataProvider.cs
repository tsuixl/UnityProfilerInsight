using System;
using System.Collections.Generic;
using System.Linq;
using Tsui.ProfilerInsight.Analysis;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Profiler;

namespace Tsui.ProfilerInsight.Core
{
    internal sealed class ProfilerInsightDataProvider : IInsightDataProvider
    {
        private readonly IProfilerDataSource source;
        private readonly List<CaptureRecord> records = new List<CaptureRecord>();
        private readonly Dictionary<CaptureRecord, FrameAnalysis> analyses = new Dictionary<CaptureRecord, FrameAnalysis>();
        private double? sessionStartMs;

        public ProfilerInsightDataProvider(IProfilerDataSource source)
        {
            this.source = source;
        }

        public IReadOnlyList<CaptureRecord> Records => records;
        public bool CanRequestAnalysis => false;

        public CaptureRecord CaptureFrame(long frameIndex)
        {
            if (frameIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(frameIndex));

            var existing = records.FirstOrDefault(record => record.PeakFrame == frameIndex);
            if (existing != null)
                return existing;

            var snapshot = source.ReadSnapshot(frameIndex);
            if (snapshot == null)
                return null;

            var firstFrameIndex = source.FirstFrameIndex;
            var frameTimes = new List<(long FrameIndex, double FrameMs)>();
            var baselineStart = Math.Max(firstFrameIndex, frameIndex - BaselineSelector.MaxFrameCount);
            for (var index = Math.Max(0, baselineStart); index < frameIndex; index++)
            {
                if (source.TryReadFrameTime(index, out var frameMs, out _))
                    frameTimes.Add((index, frameMs));
            }

            var hasBaseline = BaselineSelector.TrySelect(frameTimes, out var baselineMs, out var referenceIndex);
            var reference = hasBaseline ? source.ReadSnapshot(referenceIndex) : null;
            var analysis = FrameAnalyzer.Analyze(snapshot, reference, baselineMs, hasBaseline);
            var record = new CaptureRecord
            {
                Id = records.Count + 1,
                Source = CaptureSource.Manual,
                TimeSeconds = GetTimeSeconds(snapshot, firstFrameIndex),
                StartFrame = frameIndex,
                EndFrame = frameIndex,
                PeakFrame = frameIndex,
                PeakDurationMs = snapshot.FrameMs,
                BaselineMs = baselineMs
            };

            analyses.Add(record, analysis);
            records.Add(record);
            return record;
        }

        public FrameAnalysis GetAnalysis(CaptureRecord record)
        {
            return analyses.TryGetValue(record, out var analysis) ? analysis : null;
        }

        public AIAnalysisReport GetReport(CaptureRecord record)
        {
            return null;
        }

        public AIAnalysisReport RequestAnalysis(CaptureRecord record)
        {
            throw new NotSupportedException();
        }

        private double GetTimeSeconds(FrameSnapshot snapshot, long firstFrameIndex)
        {
            if (!sessionStartMs.HasValue)
            {
                sessionStartMs = firstFrameIndex >= 0 && firstFrameIndex != snapshot.FrameIndex &&
                    source.TryReadFrameTime(firstFrameIndex, out _, out var firstFrameStartMs)
                    ? firstFrameStartMs
                    : snapshot.FrameStartMs;
            }

            return Math.Max(0, (snapshot.FrameStartMs - sessionStartMs.Value) / 1000);
        }
    }
}
