using System;
using System.Collections.Generic;
using Tsui.ProfilerInsight.Analysis;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Profiler;

namespace Tsui.ProfilerInsight.Core
{
    internal sealed class ProfilerInsightDataProvider : IInsightDataProvider, IDisposable
    {
        public const int DefaultMaxRecords = 1000;

        private readonly IProfilerDataSource source;
        private readonly int maxRecords;
        private readonly List<CaptureRecord> records = new List<CaptureRecord>();
        private readonly Dictionary<CaptureRecord, FrameAnalysis> analyses = new Dictionary<CaptureRecord, FrameAnalysis>();
        private int sessionId;
        private int nextRecordId = 1;
        private double? sessionStartMs;

        public ProfilerInsightDataProvider(IProfilerDataSource source, int maxRecords = DefaultMaxRecords)
        {
            this.source = source;
            this.maxRecords = Math.Max(0, maxRecords);
            source.Reset += OnReset;
        }

        public event Action RecordsChanged;
        public IReadOnlyList<CaptureRecord> Records => records;
        public bool CanRequestAnalysis => false;

        public CaptureRecord CaptureFrame(long frameIndex)
        {
            if (frameIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(frameIndex));

            var existing = FindRecord(frameIndex);
            if (existing != null)
                return existing;

            return SaveCapture(frameIndex, null, null);
        }

        public void CaptureStutter(StutterSegment segment)
        {
            var existing = FindRecord(segment.PeakFrame);
            if (existing == null || existing.Source == CaptureSource.Manual)
                SaveCapture(segment.PeakFrame, existing, segment);
        }

        public bool IsFrameAvailable(CaptureRecord record)
        {
            return record != null && record.SessionId == sessionId && record.PeakFrame >= 0 &&
                record.PeakFrame >= source.FirstFrameIndex && record.PeakFrame <= source.LastFrameIndex;
        }

        private CaptureRecord SaveCapture(long frameIndex, CaptureRecord existing, StutterSegment? segment)
        {
            var snapshot = source.ReadSnapshot(frameIndex);
            if (snapshot == null)
                return null;

            var firstFrameIndex = source.FirstFrameIndex;
            var frameTimes = new List<(long FrameIndex, double FrameMs)>();
            var baselineStart = Math.Max(firstFrameIndex, frameIndex - BaselineSelector.MaxFrameCount);
            for (var index = Math.Max(0, baselineStart); index < frameIndex; index++)
            {
                if (source.TryReadFrameTime(index, out var timing))
                    frameTimes.Add((index, timing.FrameMs));
            }

            var hasBaseline = BaselineSelector.TrySelect(frameTimes, out var baselineMs, out var referenceIndices);
            var references = new List<FrameSnapshot>(referenceIndices.Length);
            foreach (var index in referenceIndices)
            {
                var reference = source.ReadSnapshot(index);
                if (reference != null)
                    references.Add(reference);
            }

            if (!hasBaseline && segment.HasValue)
            {
                baselineMs = segment.Value.BaselineMs;
                hasBaseline = segment.Value.HasBaseline;
            }

            var analysis = FrameAnalyzer.Analyze(snapshot, references, baselineMs, hasBaseline);
            var record = existing ?? new CaptureRecord
            {
                Id = nextRecordId++,
                SessionId = sessionId,
                TimeSeconds = GetTimeSeconds(snapshot, firstFrameIndex),
                PeakFrame = frameIndex
            };
            record.Source = segment.HasValue ? CaptureSource.Detected : CaptureSource.Manual;
            record.StartFrame = segment?.StartFrame ?? frameIndex;
            record.EndFrame = segment?.EndFrame ?? frameIndex;
            record.PeakDurationMs = segment?.PeakDurationMs ?? snapshot.FrameMs;
            record.BaselineMs = baselineMs;

            analyses[record] = analysis;
            if (existing == null)
                records.Add(record);

            TrimRecords();
            RecordsChanged?.Invoke();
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

        public void Dispose()
        {
            source.Reset -= OnReset;
        }

        private CaptureRecord FindRecord(long frameIndex)
        {
            return records.Find(record => record.SessionId == sessionId && record.PeakFrame == frameIndex);
        }

        private void TrimRecords()
        {
            while (records.Count > maxRecords)
            {
                var index = records.FindIndex(record => record.Source == CaptureSource.Detected);
                if (index < 0)
                    return;

                analyses.Remove(records[index]);
                records.RemoveAt(index);
            }
        }

        private void OnReset()
        {
            sessionId++;
            sessionStartMs = null;
        }

        private double GetTimeSeconds(FrameSnapshot snapshot, long firstFrameIndex)
        {
            if (!sessionStartMs.HasValue)
            {
                sessionStartMs = firstFrameIndex >= 0 && firstFrameIndex != snapshot.FrameIndex &&
                    source.TryReadFrameTime(firstFrameIndex, out var firstTiming)
                    ? firstTiming.FrameStartMs
                    : snapshot.FrameStartMs;
            }

            return Math.Max(0, (snapshot.FrameStartMs - sessionStartMs.Value) / 1000);
        }
    }
}
