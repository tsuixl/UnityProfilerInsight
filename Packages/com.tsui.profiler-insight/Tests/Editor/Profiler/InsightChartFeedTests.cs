using System;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using NUnit.Framework;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Profiler;
using Tsui.ProfilerInsight.UI;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.Tests.Profiler
{
    internal sealed class InsightChartFeedTests
    {
        private static readonly Type ModuleType = typeof(InsightProfilerModule);
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
            BindingFlags.DeclaredOnly;
        private const string ContainerName = "toolbar-and-charts__legacy-imgui-container";
        private const string SelectedModuleKey = "ProfilerWindow.SelectedModuleIndex";
        private const int MissingSelectedModule = int.MinValue;

        [UnityTest]
        public IEnumerator WritesBothSeriesAndPreservesThemThroughProfilerRepaint()
        {
            var splitKey = (string)typeof(ProfilerWindow)
                .GetField("k_MainSplitViewFixedPaneSizePreferenceKey", BindingFlags.NonPublic | BindingFlags.Static)
                ?.GetRawConstantValue();
            Assert.That(splitKey, Is.Not.Null.And.Not.Empty);

            var hadSplit = EditorPrefs.HasKey(splitKey);
            var splitSize = EditorPrefs.GetFloat(splitKey);
            var selectedModule = SessionState.GetInt(SelectedModuleKey, MissingSelectedModule);
            var wasEnabled = ProfilerDriver.enabled;
            var wasProfilingEditor = ProfilerDriver.profileEditor;
            var wasSuppressed = InsightSession.SuppressCurrentForTests;
            ProfilerWindow window = null;
            try
            {
                InsightSession.SuppressCurrentForTests = true;
                window = ScriptableObject.CreateInstance<ProfilerWindow>();
                window.position = new Rect(100, 100, 1000, 700);
                window.Show();
                yield return null;

                // 自定义模块排在最后，滚到底让 Insight 图表进入可见区域。只影响这个窗口实例。
                var graphPos = FindMember(typeof(ProfilerWindow), "m_GraphPos", (type, name) => type.GetField(name, Flags));
                Assert.That(graphPos, Is.Not.Null, "找不到 ProfilerWindow.m_GraphPos。");
                graphPos.SetValue(window, new Vector2(0, 100000));

                ProfilerDriver.enabled = false;
                ProfilerDriver.ClearAllFrames();
                ProfilerDriver.profileEditor = true;
                ProfilerDriver.enabled = true;
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.ElapsedMilliseconds < 5000
                       && !(ProfilerDriver.firstFrameIndex >= 0
                            && ProfilerDriver.lastFrameIndex > ProfilerDriver.firstFrameIndex))
                    yield return null;
                ProfilerDriver.enabled = false;
                yield return null;
                Assert.That(ProfilerDriver.firstFrameIndex, Is.GreaterThanOrEqualTo(0));
                Assert.That(ProfilerDriver.lastFrameIndex, Is.GreaterThan(ProfilerDriver.firstFrameIndex));

                var container = window.rootVisualElement.Q<IMGUIContainer>(ContainerName);
                Assert.That(container, Is.Not.Null);
                var source = new TestChartSource();
                var original = container.onGUIHandler;
                Assert.That(InsightChartFeed.Attach(window, typeof(string), source), Is.True);
                for (var i = 0; i < 3; i++)
                {
                    window.Repaint();
                    container.MarkDirtyRepaint();
                    yield return null;
                }

                Assert.That(source.FillCalls, Is.Zero);
                Assert.That(InsightChartFeed.TryReadSeries(window, typeof(string), out _, out _, out _, out _), Is.False);
                Assert.That(InsightChartFeed.Attach(window, ModuleType, source), Is.True);
                var attached = container.onGUIHandler;
                Assert.That(attached, Is.Not.SameAs(original));
                Assert.That(InsightChartFeed.Attach(window, ModuleType, source), Is.True);
                Assert.That(container.onGUIHandler, Is.SameAs(attached));

                var repaints = 0;
                var survivedDrawing = true;
                container.onGUIHandler = () =>
                {
                    if (Event.current.type != EventType.Repaint)
                    {
                        attached();
                        return;
                    }

                    attached();
                    repaints++;
                    survivedDrawing &= SeriesMatch(window, out _);
                };

                for (var i = 0; i < 10; i++)
                {
                    window.Repaint();
                    container.MarkDirtyRepaint();
                    yield return null;
                }

                Assert.That(repaints, Is.GreaterThan(0), "Profiler 窗口没有收到重绘事件。");

                if (source.FillCalls == 0)
                    Assert.Ignore("The Insight module is disabled in the Profiler Modules menu.");

                Assert.That(source.FillCalls, Is.EqualTo(repaints));
                Assert.That(survivedDrawing, Is.True, "Unity 绘制后图表数据与写入值不同。");
                Assert.That(ChartWasDrawn(window), Is.True, "Insight 图表没有被绘制，绘制后保留的断言没有意义");
                Assert.That(SeriesMatch(window, out var visibleFrames), Is.True);
                Assert.That(visibleFrames, Is.GreaterThanOrEqualTo(2));

                ProfilerDriver.ClearAllFrames();
                for (var i = 0; i < 3; i++)
                {
                    window.Repaint();
                    container.MarkDirtyRepaint();
                    yield return null;
                }

                Assert.That(SeriesMatch(window, out visibleFrames), Is.True);
                Assert.That(visibleFrames, Is.Zero);
                Assert.That(survivedDrawing, Is.True);
                Assert.That(source.FillCalls, Is.EqualTo(repaints));
            }
            finally
            {
                try
                {
                    if (window)
                        window.Close();
                }
                finally
                {
                    if (hadSplit)
                        EditorPrefs.SetFloat(splitKey, splitSize);
                    else
                        EditorPrefs.DeleteKey(splitKey);
                    if (selectedModule == MissingSelectedModule)
                        SessionState.EraseInt(SelectedModuleKey);
                    else
                        SessionState.SetInt(SelectedModuleKey, selectedModule);

                    ProfilerDriver.enabled = false;
                    ProfilerDriver.ClearAllFrames();
                    ProfilerDriver.profileEditor = wasProfilingEditor;
                    ProfilerDriver.enabled = wasEnabled;
                    InsightSession.SuppressCurrentForTests = wasSuppressed;
                    InsightChartFeed.RemoveClosedWindows();
                }
            }
        }

        private static bool ChartWasDrawn(ProfilerWindow window)
        {
            var modules = FindMember(typeof(ProfilerWindow), "m_AllModules", (type, name) => type.GetField(name, Flags))
                ?.GetValue(window) as IEnumerable;
            if (modules == null)
                return false;

            foreach (var module in modules)
            {
                if (module?.GetType() != ModuleType)
                    continue;

                var chart = FindMember(module.GetType(), "Chart", (type, name) => type.GetProperty(name, Flags))
                    ?.GetValue(module);
                var rect = FindMember(chart?.GetType(), "lastChartRect", (type, name) => type.GetField(name, Flags))
                    ?.GetValue(chart);
                return rect is Rect drawn && drawn.width > 0 && drawn.height > 0;
            }

            return false;
        }

        private static T FindMember<T>(Type declaringType, string name, Func<Type, string, T> lookup) where T : class
        {
            for (var type = declaringType; type != null; type = type.BaseType)
            {
                var member = lookup(type, name);
                if (member != null)
                    return member;
            }

            return null;
        }

        private static bool SeriesMatch(ProfilerWindow window, out int visibleFrames)
        {
            visibleFrames = 0;
            if (!InsightChartFeed.TryReadSeries(window, ModuleType, out var cpu, out var stutter,
                out var available, out var firstFrame) || cpu.Length == 0)
                return false;

            for (var index = 0; index < cpu.Length; index++)
            {
                var ms = TestChartSource.GetTime(firstFrame + index, out var isStutter);
                var hasData = !double.IsNaN(ms);
                if (hasData)
                    visibleFrames++;

                var value = hasData ? (float)(ms * 1e6) : 0f;
                if (available[index] != (hasData ? 1 : 0) ||
                    cpu[index] != (isStutter ? 0f : value) ||
                    stutter[index] != (isStutter ? value : 0f))
                    return false;
            }

            return true;
        }

        private sealed class TestChartSource : IInsightChartSource
        {
            public int FillCalls { get; private set; }

            public bool Fill(long firstFrame, double[] frameMs, bool[] stutter)
            {
                FillCalls++;
                for (var i = 0; i < frameMs.Length; i++)
                    frameMs[i] = GetTime(firstFrame + i, out stutter[i]);
                return true;
            }

            public static double GetTime(long frame, out bool stutter)
            {
                stutter = false;
                if (frame < 0 || frame < ProfilerDriver.firstFrameIndex || frame > ProfilerDriver.lastFrameIndex)
                    return double.NaN;

                stutter = frame % 2 == 0;
                return stutter ? 41.25 : 10.5;
            }
        }
    }
}
