using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Profiler;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine.TestTools;

namespace Tsui.ProfilerInsight.Tests.Profiler
{
    internal sealed class UnityProfilerDataSourceTests
    {
        private const int RecordingUpdates = 20;
        private const int WaitTimeoutMs = 5000;
        // 帧时长和采样时长由不同的 Profiler 视图提供，允许时间换算与求和产生的微小误差。
        private const double TimingToleranceMs = 0.1;

        [SetUp]
        public void SuppressCurrentSession()
        {
            InsightSession.SuppressCurrentForTests = true;
        }

        [TearDown]
        public void RestoreCurrentSession()
        {
            InsightSession.SuppressCurrentForTests = false;
        }

        [UnityTest]
        public IEnumerator ReadsRecordedEditorFrame()
        {
            var wasEnabled = ProfilerDriver.enabled;
            var wasProfilingEditor = ProfilerDriver.profileEditor;

            try
            {
                ProfilerDriver.enabled = false;
                ProfilerDriver.ClearAllFrames();
                ProfilerDriver.profileEditor = true;
                ProfilerDriver.enabled = true;

                for (var update = 0; update < RecordingUpdates; update++)
                    yield return null;

                // 帧数据到达时机不固定，按墙钟时间等待至少录到两帧。
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.ElapsedMilliseconds < WaitTimeoutMs
                       && !(ProfilerDriver.firstFrameIndex >= 0
                            && ProfilerDriver.lastFrameIndex > ProfilerDriver.firstFrameIndex))
                    yield return null;

                ProfilerDriver.enabled = false;
                yield return null;

                using var source = new UnityProfilerDataSource();
                var first = source.FirstFrameIndex;
                var last = source.LastFrameIndex;
                Assert.That(first, Is.GreaterThanOrEqualTo(0), "编辑器 Profiler 未录到任何帧。");
                Assert.That(last, Is.GreaterThanOrEqualTo(first));

                FrameTiming timing = default;
                FrameSnapshot snapshot = null;
                var frameIndex = last;
                for (; frameIndex >= first; frameIndex--)
                {
                    if (!source.TryReadFrameTime(frameIndex, out timing) || timing.FrameMs <= 0)
                        continue;

                    var candidate = source.ReadSnapshot(frameIndex);
                    if (candidate != null && candidate.Roots.Any(root => root.Name == "EditorLoop"))
                    {
                        snapshot = candidate;
                        break;
                    }
                }

                Assert.That(snapshot, Is.Not.Null, "未读取到包含顶层 EditorLoop 的编辑器帧。");
                Assert.That(timing.EditorLoopMs, Is.Zero);
                Assert.That(snapshot.FrameIndex, Is.EqualTo(frameIndex));
                Assert.That(snapshot.FrameMs, Is.EqualTo(timing.FrameMs).Within(TimingToleranceMs));
                Assert.That(snapshot.EditorLoopMs, Is.Zero);
                Assert.That(snapshot.Roots, Is.Not.Empty);
                Assert.That(snapshot.IsTruncated, Is.False);

                var editorLoop = snapshot.Roots.Single(root => root.Name == "EditorLoop");
                Assert.That(source.TryReadEditorLoopTime(frameIndex, out var rawEditorLoopMs), Is.True);
                Assert.That(rawEditorLoopMs, Is.GreaterThan(0));
                Assert.That(rawEditorLoopMs, Is.EqualTo(editorLoop.TotalMs).Within(TimingToleranceMs));
                AssertRawSampleLayout((int)frameIndex);

                AssertSampleTree(snapshot.Roots);
                Assert.That(snapshot.Roots.Sum(root => root.TotalMs),
                    Is.LessThanOrEqualTo(snapshot.FrameMs + TimingToleranceMs));
                Assert.That(snapshot.GcAllocBytes, Is.GreaterThanOrEqualTo(0));
                Assert.That(snapshot.GcAllocBytes, Is.EqualTo(snapshot.Roots.Sum(root => root.GcAllocBytes)));

                Assert.That(source.TryReadFrameTime(first - 1, out _), Is.False);
                Assert.That(source.ReadSnapshot(first - 1), Is.Null);
                Assert.That(source.TryReadFrameTime(last + 1, out _), Is.False);
                Assert.That(source.ReadSnapshot(last + 1), Is.Null);
            }
            finally
            {
                ProfilerDriver.enabled = false;
                ProfilerDriver.ClearAllFrames();
                ProfilerDriver.profileEditor = wasProfilingEditor;
                ProfilerDriver.enabled = wasEnabled;
            }
        }

        private static void AssertRawSampleLayout(int frameIndex)
        {
            using var hierarchy = ProfilerDriver.GetHierarchyFrameDataView(frameIndex, 0,
                HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                HierarchyFrameDataView.columnTotalTime, sortAscending: false);
            Assert.That(hierarchy.valid, Is.True);

            var roots = new List<int>();
            hierarchy.GetItemChildren(hierarchy.GetRootItemID(), roots);
            Assert.That(roots.Any(id => hierarchy.ItemContainsRawFrameDataViewIndex(id, 0)), Is.False,
                "原始索引 0 应为线程根。");
            Assert.That(roots.Any(id => hierarchy.ItemContainsRawFrameDataViewIndex(id, 1)), Is.True,
                "原始索引 1 应为第一个顶层采样。");
        }

        private static void AssertSampleTree(IReadOnlyList<SampleNode> nodes)
        {
            Assert.That(nodes.Select(node => node.TotalMs), Is.Ordered.Descending);
            foreach (var node in nodes)
            {
                Assert.That(node.Name, Is.Not.Null.And.Not.Empty);
                Assert.That(node.TotalMs, Is.GreaterThanOrEqualTo(node.SelfMs - TimingToleranceMs), node.Name);
                Assert.That(node.Calls, Is.GreaterThanOrEqualTo(1), node.Name);
                AssertSampleTree(node.Children);
            }
        }
    }
}
