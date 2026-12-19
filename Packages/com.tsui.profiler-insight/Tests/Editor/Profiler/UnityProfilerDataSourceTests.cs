using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Profiler;
using UnityEditorInternal;
using UnityEngine.TestTools;

namespace Tsui.ProfilerInsight.Tests.Profiler
{
    internal sealed class UnityProfilerDataSourceTests
    {
        private const int RecordingUpdates = 20;
        // 帧时长和采样时长由不同的 Profiler 视图提供，允许时间换算与求和产生的微小误差。
        private const double TimingToleranceMs = 0.1;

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

                ProfilerDriver.enabled = false;
                yield return null;

                using var source = new UnityProfilerDataSource();
                var first = source.FirstFrameIndex;
                var last = source.LastFrameIndex;
                Assert.That(first, Is.GreaterThanOrEqualTo(0), "编辑器 Profiler 未录到任何帧。");
                Assert.That(last, Is.GreaterThanOrEqualTo(first));

                var frameIndex = last;
                var hasFrameTime = source.TryReadFrameTime(frameIndex, out var frameMs, out _);
                if ((!hasFrameTime || frameMs <= 0) && last > first)
                {
                    frameIndex--;
                    hasFrameTime = source.TryReadFrameTime(frameIndex, out frameMs, out _);
                }

                Assert.That(hasFrameTime, Is.True, $"无法读取 Profiler 第 {frameIndex} 帧的时长。");
                Assert.That(frameMs, Is.GreaterThan(0));

                var snapshot = source.ReadSnapshot(frameIndex);
                Assert.That(snapshot, Is.Not.Null);
                Assert.That(snapshot.FrameIndex, Is.EqualTo(frameIndex));
                Assert.That(snapshot.FrameMs, Is.GreaterThan(0));
                Assert.That(snapshot.Roots, Is.Not.Empty);
                Assert.That(snapshot.IsTruncated, Is.False);

                AssertSampleTree(snapshot.Roots);
                Assert.That(snapshot.Roots.Sum(root => root.TotalMs),
                    Is.LessThanOrEqualTo(snapshot.FrameMs + TimingToleranceMs));
                Assert.That(snapshot.GcAllocBytes, Is.GreaterThanOrEqualTo(0));
                Assert.That(snapshot.GcAllocBytes, Is.EqualTo(snapshot.Roots.Sum(root => root.GcAllocBytes)));

                Assert.That(source.TryReadFrameTime(first - 1, out _, out _), Is.False);
                Assert.That(source.ReadSnapshot(first - 1), Is.Null);
                Assert.That(source.TryReadFrameTime(last + 1, out _, out _), Is.False);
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
