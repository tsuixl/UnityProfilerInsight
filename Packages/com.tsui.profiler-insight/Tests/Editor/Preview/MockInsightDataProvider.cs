using System;
using System.Collections.Generic;
using System.Linq;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Storage;
using Tsui.ProfilerInsight.Tests.AI;

namespace Tsui.ProfilerInsight.Tests.Preview
{
    internal sealed class MockInsightDataProvider : IInsightDataProvider, IAIChoiceSource
    {
        private const double BaselineMs = 16.2;
        private const double ReferenceFrameMs = 86.4;
        private const string CurrentId = "20261220-120000";
        private const string HistoryId = "20261219-120000";

        private readonly List<CaptureRecord> records = new List<CaptureRecord>();
        private readonly List<CaptureRecord> history = new List<CaptureRecord>
        {
            CreateRecord(1, 5.5, 321, 322, 322, 65.5, sessionId: HistoryId)
        };
        private readonly Dictionary<CaptureRecord, FrameAnalysis> analyses = new Dictionary<CaptureRecord, FrameAnalysis>();
        private readonly Dictionary<CaptureRecord, AIAnalysisReport> reports = new Dictionary<CaptureRecord, AIAnalysisReport>();
        private readonly Dictionary<CaptureRecord, string> errors = new Dictionary<CaptureRecord, string>();
        private CaptureRecord analyzing;

        public MockInsightDataProvider(bool withSampleRecords = true)
        {
            if (!withSampleRecords)
                return;

            records.AddRange(new[]
            {
                CreateRecord(1, 12.1, 710, 710, 710, 54.8),
                CreateRecord(2, 19.7, 1167, 1168, 1168, 69.3),
                CreateRecord(3, 24.5, 1441, 1443, 1442, 77.1),
                CreateRecord(4, 28.9, 1685, 1685, 1685, 60.2),
                CreateRecord(5, 33.4, 1941, 1943, 1942, ReferenceFrameMs),
                CreateRecord(6, 34.6, 2010, 2011, 2010, 72.6)
            });

            RequestAnalysis(records[4]);
            CompleteAnalysis();
        }

        public event Action RecordsChanged;
        public event Action<CaptureRecord> AnalysisStateChanged;
        public IReadOnlyList<CaptureRecord> Records => ViewedSessionId == CurrentId ? (IReadOnlyList<CaptureRecord>)records : history;
        public IReadOnlyList<SessionInfo> Sessions => new[]
        {
            new SessionInfo(CurrentId, new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc), records.Count, true),
            new SessionInfo(HistoryId, new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc), history.Count, false)
        };
        public string ViewedSessionId { get; private set; } = CurrentId;
        public bool CanRequestAnalysis => true;
        public IAIChoiceSource AnalysisChoices => this;
        public AIAnalysisChoice? LastAnalysisChoice { get; private set; }

        public AIAnalysisOptions ReadOptions() => new AIAnalysisOptions(AIChannel.ClaudeCli, claudeModel: "Preview model");

        public IAIProvider CreateProvider(AIChannel channel) =>
            channel == AIChannel.ClaudeCli ? new TestAIProvider(channel) : null;
        public bool IsAnalysisRunning => analyzing != null;
        public Func<CaptureRecord, bool> FrameAvailability { get; set; } = _ => true;
        public bool SnapshotAvailable { get; set; } = true;

        public void ViewSession(string sessionId)
        {
            if (sessionId == ViewedSessionId || (sessionId != CurrentId && sessionId != HistoryId))
                return;
            ViewedSessionId = sessionId;
            RecordsChanged?.Invoke();
        }

        public bool IsFrameAvailable(CaptureRecord record)
        {
            return FrameAvailability(record);
        }

        public CaptureRecord AddDetectedFrame(long frameIndex, double duration)
        {
            var record = CreateRecord(records.Count + 1, frameIndex / 60.0, frameIndex, frameIndex, frameIndex, duration);
            records.Add(record);
            RecordsChanged?.Invoke();
            return record;
        }

        public CaptureRecord CaptureFrame(long frameIndex)
        {
            if (frameIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(frameIndex));

            ViewSession(CurrentId);
            var existing = records.FirstOrDefault(record => record.PeakFrame == frameIndex);
            if (existing != null)
                return existing;

            var duration = 28.7 + frameIndex % 8 * 0.7;
            var manual = CreateRecord(records.Count + 1, frameIndex / 60.0, frameIndex, frameIndex, frameIndex,
                duration, CaptureSource.Manual);
            records.Add(manual);
            RecordsChanged?.Invoke();
            return manual;
        }

        public FrameAnalysis GetAnalysis(CaptureRecord record)
        {
            if (!SnapshotAvailable)
                return null;
            if (!analyses.TryGetValue(record, out var analysis))
            {
                analysis = CreateAnalysis(record.PeakFrame, record.PeakDurationMs, record.BaselineMs);
                analyses.Add(record, analysis);
            }

            return analysis;
        }

        public string ExportJson(CaptureRecord record)
        {
            var analysis = GetAnalysis(record);
            return analysis == null ? null : InsightJsonExport.Format(record, analysis);
        }

        public AIAnalysisReport GetReport(CaptureRecord record)
        {
            return record != null && reports.TryGetValue(record, out var report) ? report : null;
        }

        public AIAnalysisStatus GetAnalysisStatus(CaptureRecord record)
        {
            if (record != null && record == analyzing)
                return new AIAnalysisStatus(AIAnalysisState.Running, "Analyzing with Mock CLI…");
            return record != null && errors.TryGetValue(record, out var error)
                ? new AIAnalysisStatus(AIAnalysisState.Failed, error)
                : default;
        }

        public void RequestAnalysis(CaptureRecord record, AIAnalysisChoice? choice = null)
        {
            if (IsAnalysisRunning || record == null)
                return;
            LastAnalysisChoice = choice;
            analyzing = record;
            errors.Remove(record);
            AnalysisStateChanged?.Invoke(record);
        }

        public void CancelAnalysis()
        {
            var record = analyzing;
            if (record == null)
                return;
            analyzing = null;
            AnalysisStateChanged?.Invoke(record);
        }

        public void DeleteRecord(CaptureRecord record)
        {
            if (record == null || !records.Remove(record) && !history.Remove(record))
                return;
            if (record == analyzing)
                CancelAnalysis();
            reports.Remove(record);
            errors.Remove(record);
            analyses.Remove(record);
            RecordsChanged?.Invoke();
        }

        public void FailAnalysis(string error)
        {
            if (analyzing == null)
                return;
            errors[analyzing] = error;
            CancelAnalysis();
        }

        public void CompleteAnalysis()
        {
            var record = analyzing;
            if (record == null)
                return;
            var frame = GetAnalysis(record);
            var report = new AIAnalysisReport
            {
                FrameIndex = frame.FrameIndex,
                Title = "Enemy spawning coincides with a CPU spike",
                Severity = frame.FrameMs >= 50 ? "high" : "medium",
                Confidence = "medium",
                ProviderName = "Mock CLI",
                ModelName = "Preview model",
                GeneratedAtUtc = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc),
                UsedSource = true,
                CodeReferences = new[]
                {
                    new CodeReference("Packages/com.tsui.profiler-insight/Editor/Models/AIAnalysisReport.cs", 45,
                        "Path normalization continues for input that is already invalid.",
                        "Reject empty or whitespace-only input before normalizing the path.",
                        "if (string.IsNullOrWhiteSpace(file))\n{\n\t// 跳过空路径。\n\treturn null;\n}",
                        author: "Lin Example", revision: "a1b2c3d", date: "2026-12-18",
                        traceNote: "The path normalization change introduced this branch."),
                    new CodeReference("Assets/Scripts/EnemySpawner.cs", 28, "Enemy instantiation occurs here in the sample report.",
                        "Prewarm a pool and reuse inactive enemies during gameplay."),
                    new CodeReference("Packages/com.tsui.profiler-insight/Editor/UI/Views/AIReportView.cs", 0,
                        "An available script without a specific line.")
                },
                Summary = "Spawning several enemies in one update likely caused the spike. Prewarm an enemy pool and spread spawns across frames.",
                Cause = FormattableString.Invariant($"The main thread took {frame.FrameMs:F1} ms against a {frame.BaselineMs:F1} ms baseline.") +
                    "\nEnemySpawner.Update() calls Object.Instantiate and allocates managed memory." +
                    "\nCanvas.BuildBatch also appears on the main thread in the same frame." +
                    "\n\nCreating several enemies in one update likely concentrates instantiation and UI work in a single frame.",
                Solution = new[]
                {
                    "Prewarm and reuse enemy instances through an object pool.",
                    "Spread spawn requests across multiple frames and batch UI updates."
                },
                Verification = "Capture the same spawn wave and compare main-thread duration, Object.Instantiate calls, and GC Alloc."
            };

            reports[record] = report;
            record.HasAIReport = true;
            CancelAnalysis();
        }

        private static CaptureRecord CreateRecord(int id, double time, long start, long end, long peak, double duration,
            CaptureSource source = CaptureSource.Detected, string sessionId = CurrentId)
        {
            return new CaptureRecord
            {
                Id = id,
                SessionId = sessionId,
                Source = source,
                TimeSeconds = time,
                StartFrame = start,
                EndFrame = end,
                PeakFrame = peak,
                PeakDurationMs = duration,
                BaselineMs = BaselineMs
            };
        }

        private static FrameAnalysis CreateAnalysis(long frameIndex, double frameMs, double baselineMs)
        {
            var markers = new List<MarkerDelta>();
            var scale = frameMs / ReferenceFrameMs;

            SampleNode Sample(string name, double selfMs, double baselineSelfMs, int calls, long bytes,
                params SampleNode[] children)
            {
                var scaledSelfMs = selfMs * scale;
                var gcAllocBytes = bytes + children.Sum(child => child.GcAllocBytes);
                markers.Add(new MarkerDelta
                {
                    Name = name,
                    SelfMs = scaledSelfMs,
                    BaselineSelfMs = baselineSelfMs,
                    Calls = calls,
                    GcAllocBytes = gcAllocBytes
                });

                return new SampleNode
                {
                    Name = name,
                    TotalMs = scaledSelfMs + children.Sum(child => child.TotalMs),
                    SelfMs = scaledSelfMs,
                    Calls = calls,
                    GcAllocBytes = gcAllocBytes,
                    Children = children
                };
            }

            var scripts = Sample("Update.ScriptRunBehaviourUpdate", 0.6, 0.2, 1, 0,
                Sample("BehaviourUpdate", 1.1, 0.4, 1, 0,
                    Sample("EnemySpawner.Update()", 9.7, 0.4, 1, 32768,
                        Sample("Object.Instantiate", 25.2, 0.2, 12, 0,
                            Sample("EnemyAgent.Awake()", 6.7, 0.3, 12, 49152),
                            Sample("GC.Alloc", 1.1, 0.1, 28, 1101005)),
                        Sample("SpawnPoint.Resolve()", 1.8, 0.5, 12, 0)),
                    Sample("TargetingSystem.Update()", 2.5, 0.8, 1, 8192),
                    Sample("Physics.Raycast", 1.2, 0.4, 24, 0),
                    Sample("Animator.Update", 1.0, 0.5, 12, 0)));
            var ui = Sample("PostLateUpdate.UpdateCanvasRectTransform", 0.4, 0.2, 1, 0,
                Sample("Canvas.SendWillRenderCanvases", 0.7, 0.3, 1, 0,
                    Sample("Canvas.BuildBatch", 10.4, 2.1, 3, 40960),
                    Sample("Layout.Rebuild", 2.8, 0.6, 4, 16384),
                    Sample("Graphic.Rebuild", 1.2, 0.4, 6, 8192)));
            var render = Sample("Camera.Render", 3.2, 1.4, 2, 0,
                Sample("CullScriptable", 3.0, 1.0, 2, 0),
                Sample("RenderLoop.Draw", 4.0, 2.1, 2, 0),
                Sample("ScriptableRenderContext.Submit", 1.5, 0.6, 2, 0));
            var physics = Sample("FixedUpdate.PhysicsFixedUpdate", 0.2, 0.1, 2, 0,
                Sample("Physics.Simulate", 2.4, 1.1, 2, 0),
                Sample("Physics.FetchResults", 0.5, 0.2, 2, 0));
            var rootSelfMs = (frameMs - scripts.TotalMs - ui.TotalMs - render.TotalMs - physics.TotalMs) / scale;
            var rootBaselineMs = baselineMs - markers.Sum(marker => marker.BaselineSelfMs);
            var root = Sample("PlayerLoop", rootSelfMs, rootBaselineMs, 1, 0, scripts, ui, render, physics);

            return new FrameAnalysis
            {
                FrameIndex = frameIndex,
                FrameMs = frameMs,
                BaselineMs = baselineMs,
                HasBaseline = true,
                GcAllocBytes = root.GcAllocBytes,
                TopMarkers = markers.OrderByDescending(marker => marker.DeltaMs).ToArray(),
                Roots = new[] { root }
            };
        }
    }
}
