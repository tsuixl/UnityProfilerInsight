using System;
using System.Collections.Generic;
using System.Linq;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Preview
{
    internal sealed class MockInsightDataProvider : IInsightDataProvider
    {
        private const double BaselineMs = 16.2;
        private const double ReferenceFrameMs = 86.4;

        private readonly Dictionary<long, AIAnalysisReport> reports = new Dictionary<long, AIAnalysisReport>();

        public MockInsightDataProvider()
        {
            Events = new[]
            {
                CreateEvent(1, 12.1, 710, 710, 710, 54.8),
                CreateEvent(2, 19.7, 1167, 1168, 1168, 69.3),
                CreateEvent(3, 24.5, 1441, 1443, 1442, 77.1),
                CreateEvent(4, 28.9, 1685, 1685, 1685, 60.2),
                CreateEvent(5, 33.4, 1941, 1943, 1942, ReferenceFrameMs),
                CreateEvent(6, 34.6, 2010, 2011, 2010, 72.6)
            };

            RequestAnalysis(1942);
        }

        public IReadOnlyList<StutterEvent> Events { get; }

        public FrameAnalysis GetEventAnalysis(StutterEvent stutter)
        {
            return CreateAnalysis(stutter.PeakFrame, stutter.PeakDurationMs, stutter.BaselineMs);
        }

        public FrameAnalysis GetFrameAnalysis(long frameIndex)
        {
            if (frameIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(frameIndex));

            var stutter = Events.FirstOrDefault(item => item.PeakFrame == frameIndex);
            return stutter != null
                ? GetEventAnalysis(stutter)
                : CreateAnalysis(frameIndex, 28.7 + frameIndex % 8 * 0.7, BaselineMs);
        }

        public AIAnalysisReport GetReport(long frameIndex)
        {
            return reports.TryGetValue(frameIndex, out var report) ? report : null;
        }

        public AIAnalysisReport RequestAnalysis(long frameIndex)
        {
            var frame = GetFrameAnalysis(frameIndex);
            var report = new AIAnalysisReport
            {
                FrameIndex = frameIndex,
                Title = "Enemy spawning coincides with a CPU spike",
                Severity = frame.FrameMs >= 50 ? "High" : "Medium",
                Confidence = "Medium",
                Evidence = new[]
                {
                    FormattableString.Invariant($"The main thread took {frame.FrameMs:F1} ms against a {frame.BaselineMs:F1} ms baseline."),
                    "EnemySpawner.Update() calls Object.Instantiate and allocates managed memory.",
                    "Canvas.BuildBatch also appears on the main thread in the same frame."
                },
                Inference = "Creating several enemies in one update likely concentrates instantiation and UI work in a single frame.",
                Suggestions = new[]
                {
                    "Prewarm and reuse enemy instances through an object pool.",
                    "Spread spawn requests across multiple frames and batch UI updates."
                },
                Verification = "Capture the same spawn wave and compare main-thread duration, Object.Instantiate calls, and GC Alloc."
            };

            reports[frameIndex] = report;
            foreach (var stutter in Events.Where(item => item.PeakFrame == frameIndex))
                stutter.HasAIReport = true;

            return report;
        }

        private static StutterEvent CreateEvent(int id, double time, long start, long end, long peak, double duration)
        {
            return new StutterEvent
            {
                Id = id,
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
                markers.Add(new MarkerDelta
                {
                    Name = name,
                    SelfMs = scaledSelfMs,
                    BaselineSelfMs = baselineSelfMs,
                    Calls = calls
                });

                return new SampleNode
                {
                    Name = name,
                    TotalMs = scaledSelfMs + children.Sum(child => child.TotalMs),
                    SelfMs = scaledSelfMs,
                    Calls = calls,
                    GcAllocBytes = bytes + children.Sum(child => child.GcAllocBytes),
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
                GcAllocBytes = root.GcAllocBytes,
                TopMarkers = markers.OrderByDescending(marker => marker.DeltaMs).ToArray(),
                Roots = new[] { root }
            };
        }
    }
}
