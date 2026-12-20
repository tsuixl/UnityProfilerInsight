using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tsui.ProfilerInsight.AI;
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
        private readonly AIAnalysisService ai;
        private readonly Dictionary<CaptureRecord, AIAnalysisReport> memoryReports =
            new Dictionary<CaptureRecord, AIAnalysisReport>();
        private readonly Dictionary<CaptureRecord, string> analysisErrors = new Dictionary<CaptureRecord, string>();
        private readonly Dictionary<string, SessionIndex> sessions = new Dictionary<string, SessionIndex>(StringComparer.Ordinal);
        private readonly LinkedList<(CaptureRecord Record, FrameAnalysis Analysis)> recentAnalyses =
            new LinkedList<(CaptureRecord, FrameAnalysis)>();
        private readonly Dictionary<CaptureRecord, LinkedListNode<(CaptureRecord Record, FrameAnalysis Analysis)>> analyses =
            new Dictionary<CaptureRecord, LinkedListNode<(CaptureRecord, FrameAnalysis)>>();
        private SessionIndex current;
        private SessionIndex viewed;
        private bool historyLoaded;
        private CaptureRecord analyzing;
        private string analysisMessage;

        public ProfilerInsightDataProvider(IProfilerDataSource source, int maxRecords = DefaultMaxRecords,
            InsightStorage storage = null, int maxSessions = DefaultMaxSessions, string resumeSessionId = null,
            AIAnalysisService ai = null)
        {
            this.source = source;
            this.maxRecords = Math.Max(0, maxRecords);
            this.maxSessions = Math.Max(1, maxSessions);
            this.storage = storage;
            this.ai = ai;
            viewed = current = ResumeSession(resumeSessionId) ?? CreateSession();
            sessions.Add(current.Id, current);
            source.Reset += OnReset;
        }

        public event Action RecordsChanged;
        public event Action<CaptureRecord> AnalysisStateChanged;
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
        internal IReadOnlyList<CaptureRecord> CurrentRecords => current.Records;
        internal bool CaptureSuppressed { get; set; }
        public string ViewedSessionId => viewed.Id;
        public bool CanRequestAnalysis => ai != null;
        public IAIChoiceSource AnalysisChoices => ai;
        public bool IsAnalysisRunning => ai?.IsRunning == true;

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
                    ForgetRecord(evicted);
                    if (current.Records.Count > 0 && (evicted != record || existing != null))
                    {
                        storage?.DeleteSnapshot(evicted);
                        storage?.DeleteReport(evicted);
                    }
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
            if (!TryGetRecordSession(record, out _))
                return null;
            if (storage == null)
                return memoryReports.TryGetValue(record, out var memoryReport) ? memoryReport : null;

            // 报告先于索引写入。中断后仍可从独立报告文件恢复。
            var report = storage.ReadReport(record);
            record.HasAIReport = report != null;
            return report;
        }

        public AIAnalysisStatus GetAnalysisStatus(CaptureRecord record)
        {
            if (record == null)
                return default;
            if (record == analyzing)
                return new AIAnalysisStatus(AIAnalysisState.Running, analysisMessage);
            return analysisErrors.TryGetValue(record, out var error)
                ? new AIAnalysisStatus(AIAnalysisState.Failed, error)
                : default;
        }

        public void RequestAnalysis(CaptureRecord record, AIAnalysisChoice? choice = null)
        {
            if (ai == null || ai.IsRunning || !TryGetRecordSession(record, out _))
                return;

            var frame = GetAnalysis(record);
            if (frame == null)
            {
                analysisErrors[record] = "This frame snapshot is missing or unreadable.";
                AnalysisStateChanged?.Invoke(record);
                return;
            }

            if (!ai.TryStart(record, frame, message =>
                {
                    analysisMessage = message;
                    AnalysisStateChanged?.Invoke(record);
                },
                (report, error) => CompleteAnalysis(record, report, error), choice))
                return;

            analyzing = record;
            analysisMessage = ai.InitialMessage;
            analysisErrors.Remove(record);
            AnalysisStateChanged?.Invoke(record);
        }

        public void DeleteRecord(CaptureRecord record)
        {
            if (!TryGetRecordSession(record, out var session))
                return;

            session.Records.Remove(record);
            ForgetRecord(record);
            storage?.DeleteSnapshot(record);
            storage?.DeleteReport(record);

            if (session.Records.Count > 0)
                storage?.WriteSession(session);
            else
            {
                // 当前会话保留对象，后续新记录会重新写出。
                if (session != current)
                {
                    sessions.Remove(session.Id);
                    if (viewed == session)
                        viewed = current;
                }

                storage?.DeleteSession(session.Id);
            }

            RecordsChanged?.Invoke();
        }

        public void CancelAnalysis()
        {
            if (ai?.Cancel() != true)
                return;
            analysisMessage = "Canceling AI analysis…";
            AnalysisStateChanged?.Invoke(analyzing);
        }

        internal void ProcessAnalysisCallbacks()
        {
            ai?.ProcessCallbacks();
        }

        private void CompleteAnalysis(CaptureRecord record, AIAnalysisReport report, string error)
        {
            analyzing = null;
            analysisMessage = null;
            if (TryGetRecordSession(record, out var session))
            {
                if (report != null)
                {
                    if (storage == null)
                        memoryReports[record] = report;
                    if (storage == null || storage.WriteReport(record, report))
                    {
                        record.HasAIReport = true;
                        storage?.WriteSession(session);
                    }
                    else
                        error = "Could not save the AI report. Check the Profiler Insight data directory.";
                }

                if (error != null)
                    analysisErrors[record] = error;
            }

            AnalysisStateChanged?.Invoke(record);
        }

        private bool TryGetRecordSession(CaptureRecord record, out SessionIndex session)
        {
            session = null;
            return record?.SessionId != null && sessions.TryGetValue(record.SessionId, out session) &&
                session.Records.Contains(record);
        }

        public void Dispose()
        {
            source.Reset -= OnReset;
            ai?.Dispose();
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
                    ForgetRecord(record);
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

        private void ForgetRecord(CaptureRecord record)
        {
            RemoveCachedAnalysis(record);
            memoryReports.Remove(record);
            analysisErrors.Remove(record);
            record.HasAIReport = false;
            if (record == analyzing)
                ai.Cancel();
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
