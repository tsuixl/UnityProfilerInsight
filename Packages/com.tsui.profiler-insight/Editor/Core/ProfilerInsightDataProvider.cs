using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tsui.ProfilerInsight.Analysis;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Profiler;
using Tsui.ProfilerInsight.Storage;

namespace Tsui.ProfilerInsight.Core
{
    internal sealed class ProfilerInsightDataProvider : IInsightDataProvider, IDisposable
    {
        public const int DefaultMaxRecords = 1000;
        public const int DefaultMaxSessions = 50;
        private const int AnalysisCacheLimit = 32;

        private readonly IProfilerDataSource source;
        private readonly int maxRecords;
        private readonly int maxSessions;
        private readonly InsightStorage storage;
        private readonly Dictionary<string, SessionIndex> sessions = new Dictionary<string, SessionIndex>(StringComparer.Ordinal);
        private readonly LinkedList<(CaptureRecord Record, FrameAnalysis Analysis)> recentAnalyses =
            new LinkedList<(CaptureRecord, FrameAnalysis)>();
        private readonly Dictionary<CaptureRecord, LinkedListNode<(CaptureRecord Record, FrameAnalysis Analysis)>> analyses =
            new Dictionary<CaptureRecord, LinkedListNode<(CaptureRecord, FrameAnalysis)>>();
        private SessionIndex current;
        private SessionIndex viewed;
        private bool historyLoaded;

        public ProfilerInsightDataProvider(IProfilerDataSource source, int maxRecords = DefaultMaxRecords,
            InsightStorage storage = null, int maxSessions = DefaultMaxSessions, string resumeSessionId = null)
        {
            this.source = source;
            this.maxRecords = Math.Max(0, maxRecords);
            this.maxSessions = Math.Max(1, maxSessions);
            this.storage = storage;
            viewed = current = ResumeSession(resumeSessionId) ?? CreateSession();
            sessions.Add(current.Id, current);
            source.Reset += OnReset;
        }

        public event Action RecordsChanged;
        internal event Action CurrentSessionChanged;

        public IReadOnlyList<CaptureRecord> Records => viewed.Records;
        public IReadOnlyList<SessionInfo> Sessions
        {
            get
            {
                LoadHistory();
                return NewestFirst(sessions.Values).Select(session => new SessionInfo(session.Id, session.CreatedAtUtc,
                    session.Records.Count, session == current)).ToArray();
            }
        }

        internal string CurrentSessionId => current.Id;
        internal bool CaptureSuppressed { get; set; }
        public string ViewedSessionId => viewed.Id;
        public bool CanRequestAnalysis => false;

        public void ViewSession(string sessionId)
        {
            if (sessionId == null || sessionId == viewed.Id)
                return;

            if (!sessions.TryGetValue(sessionId, out var session))
            {
                LoadHistory();
                if (!sessions.TryGetValue(sessionId, out session))
                    return;
            }

            viewed = session;
            RecordsChanged?.Invoke();
        }

        public CaptureRecord CaptureFrame(long frameIndex)
        {
            if (frameIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(frameIndex));
            if (CaptureSuppressed)
                return null;

            ViewSession(current.Id);
            return FindRecord(frameIndex) ?? SaveCapture(frameIndex, null, null);
        }

        public void CaptureStutter(StutterSegment segment)
        {
            if (CaptureSuppressed)
                return;
            var existing = FindRecord(segment.PeakFrame);
            if (existing == null || existing.Source == CaptureSource.Manual)
                SaveCapture(segment.PeakFrame, existing, segment);
        }

        public bool IsFrameAvailable(CaptureRecord record)
        {
            return record != null && IsInBuffer(record.PeakFrame) &&
                source.TryReadFrameTime(record.PeakFrame, out var timing) && timing.FrameStartMs == record.FrameStartMs;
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
            var wasEmpty = current.Records.Count == 0;
            var record = existing ?? new CaptureRecord
            {
                Id = current.NextRecordId++,
                SessionId = current.Id,
                TimeSeconds = GetTimeSeconds(snapshot, firstFrameIndex),
                PeakFrame = frameIndex,
                FrameStartMs = snapshot.FrameStartMs
            };
            record.Source = segment.HasValue ? CaptureSource.Detected : CaptureSource.Manual;
            record.StartFrame = segment?.StartFrame ?? frameIndex;
            record.EndFrame = segment?.EndFrame ?? frameIndex;
            record.PeakDurationMs = segment?.PeakDurationMs ?? snapshot.FrameMs;
            record.BaselineMs = baselineMs;

            if (existing == null)
                current.Records.Add(record);

            var removed = TrimRecords();
            if (removed == null || !removed.Contains(record))
            {
                CacheAnalysis(record, analysis);
                storage?.WriteSnapshot(record, analysis);
            }

            if (current.Records.Count > 0)
                storage?.WriteSession(current);
            else if (!wasEmpty)
                storage?.DeleteSession(current.Id);

            if (removed != null)
            {
                foreach (var evicted in removed)
                {
                    RemoveCachedAnalysis(evicted);
                    if (current.Records.Count > 0 && (evicted != record || existing != null))
                        storage?.DeleteSnapshot(evicted);
                }
            }

            if (wasEmpty && current.Records.Count > 0)
                EnforceSessionLimit();
            RecordsChanged?.Invoke();
            return record;
        }

        public FrameAnalysis GetAnalysis(CaptureRecord record)
        {
            if (record == null)
                return null;
            if (analyses.TryGetValue(record, out var cached))
            {
                recentAnalyses.Remove(cached);
                recentAnalyses.AddFirst(cached);
                return cached.Value.Analysis;
            }

            var analysis = storage?.ReadSnapshot(record);
            if (analysis != null)
                CacheAnalysis(record, analysis);
            return analysis;
        }

        public string ExportJson(CaptureRecord record)
        {
            var analysis = GetAnalysis(record);
            return analysis == null ? null : InsightJsonExport.Format(record, analysis);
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
            return current.Records.Find(record => record.PeakFrame == frameIndex && IsFrameAvailable(record));
        }

        private bool IsInBuffer(long frameIndex)
        {
            return frameIndex >= 0 && frameIndex >= source.FirstFrameIndex && frameIndex <= source.LastFrameIndex;
        }

        private List<CaptureRecord> TrimRecords()
        {
            var records = current.Records;
            List<CaptureRecord> removed = null;
            while (records.Count > maxRecords)
            {
                var index = records.FindIndex(record => record.Source == CaptureSource.Detected);
                if (index < 0)
                    break;
                removed ??= new List<CaptureRecord>();
                removed.Add(records[index]);
                records.RemoveAt(index);
            }

            return removed;
        }

        private void OnReset()
        {
            var previous = current;
            current = CreateSession();
            sessions.Add(current.Id, current);
            if (viewed == previous)
                viewed = current;
            if (previous.Records.Count == 0)
                sessions.Remove(previous.Id);
            CurrentSessionChanged?.Invoke();
            RecordsChanged?.Invoke();
        }

        private SessionIndex ResumeSession(string id)
        {
            if (storage == null || !SessionIndex.TryParseId(id, out var localTime, out _))
                return null;

            var session = storage.ReadSession(id);
            if (session == null)
                return storage.SessionExists(id) ? null : new SessionIndex(id, localTime.ToUniversalTime());
            if (session.Records.Count == 0)
                return session;

            var latest = session.Records[session.Records.Count - 1];
            if (latest.PeakFrame > source.LastFrameIndex ||
                (IsInBuffer(latest.PeakFrame) && source.TryReadFrameTime(latest.PeakFrame, out var timing) &&
                    timing.FrameStartMs != latest.FrameStartMs))
                return null;
            return session;
        }

        private SessionIndex CreateSession()
        {
            var now = DateTime.UtcNow;
            var prefix = now.ToLocalTime().ToString(SessionIndex.IdTimeFormat, CultureInfo.InvariantCulture);
            var id = prefix;
            var sequence = 1;
            if (current != null && current.Id.StartsWith(prefix, StringComparison.Ordinal))
            {
                SessionIndex.TryParseId(current.Id, out _, out sequence);
                id = prefix + "-" + (++sequence).ToString(CultureInfo.InvariantCulture);
            }

            while (sessions.ContainsKey(id) || storage?.SessionExists(id) == true)
                id = prefix + "-" + (++sequence).ToString(CultureInfo.InvariantCulture);
            return new SessionIndex(id, now);
        }

        private void LoadHistory()
        {
            if (storage == null || historyLoaded)
                return;

            historyLoaded = true;
            foreach (var id in storage.GetSessionIds())
            {
                if (sessions.ContainsKey(id))
                    continue;
                var session = storage.ReadSession(id);
                if (session != null && session.Records.Count > 0)
                    sessions.Add(id, session);
            }

            TrimSessions(KnownHistory());
        }

        private static IOrderedEnumerable<SessionIndex> NewestFirst(IEnumerable<SessionIndex> source)
        {
            return source.OrderByDescending(session => session.CreatedAtUtc)
                .ThenByDescending(session => session.Id.Length)
                .ThenByDescending(session => session.Id, StringComparer.Ordinal);
        }

        private void EnforceSessionLimit()
        {
            if (historyLoaded || storage == null)
            {
                TrimSessions(KnownHistory());
                return;
            }

            var ids = storage.GetSessionIds();
            if (ids.Count <= maxSessions)
                return;

            // 裁剪只需要会话创建时间，记录列表仍在查看历史时加载。
            var history = ids.Where(id => id != current.Id)
                .Select(id => sessions.TryGetValue(id, out var known) ? known : storage.ReadSessionHeader(id))
                .Where(session => session != null);
            TrimSessions(history);
        }

        private IEnumerable<SessionIndex> KnownHistory()
        {
            return sessions.Values.Where(session => session != current && session.Records.Count > 0);
        }

        private void TrimSessions(IEnumerable<SessionIndex> history)
        {
            var historySlots = current.Records.Count > 0 ? maxSessions - 1 : maxSessions;
            foreach (var session in NewestFirst(history).Skip(historySlots).ToArray())
            {
                if (viewed == session)
                    viewed = current;
                sessions.Remove(session.Id);
                foreach (var record in session.Records)
                    RemoveCachedAnalysis(record);
                storage?.DeleteSession(session.Id);
            }
        }

        private void CacheAnalysis(CaptureRecord record, FrameAnalysis analysis)
        {
            RemoveCachedAnalysis(record);
            analyses.Add(record, recentAnalyses.AddFirst((record, analysis)));
            // 无存储层时，分析结果只能随记录保存在内存中。
            if (storage != null && recentAnalyses.Count > AnalysisCacheLimit)
                RemoveCachedAnalysis(recentAnalyses.Last.Value.Record);
        }

        private void RemoveCachedAnalysis(CaptureRecord record)
        {
            if (!analyses.TryGetValue(record, out var cached))
                return;
            recentAnalyses.Remove(cached);
            analyses.Remove(record);
        }

        private double GetTimeSeconds(FrameSnapshot snapshot, long firstFrameIndex)
        {
            if (!current.StartMs.HasValue)
            {
                current.StartMs = firstFrameIndex >= 0 && firstFrameIndex != snapshot.FrameIndex &&
                    source.TryReadFrameTime(firstFrameIndex, out var firstTiming)
                    ? firstTiming.FrameStartMs
                    : snapshot.FrameStartMs;
            }

            return Math.Max(0, (snapshot.FrameStartMs - current.StartMs.Value) / 1000);
        }
    }
}
