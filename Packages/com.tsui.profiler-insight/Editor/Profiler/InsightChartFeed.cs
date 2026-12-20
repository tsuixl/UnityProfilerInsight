using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Profiling.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.Profiler
{
    internal interface IInsightChartSource
    {
        // 缺失的帧写入 NaN。返回 false 时需要重绘以继续读取。
        // stutter 标记属于自动检测到的卡顿段的帧。
        bool Fill(long firstFrame, double[] frameMs, bool[] stutter);
    }

    internal sealed class InsightChartFeed
    {
        private const string ContainerName = "toolbar-and-charts__legacy-imgui-container";
        private static readonly List<InsightChartFeed> Feeds = new List<InsightChartFeed>();
        private static readonly ReflectionBindings Bindings = ResolveBindings();
        private static bool warned;

        private readonly ProfilerWindow window;
        private IMGUIContainer container;
        private Action original;
        private Action wrapper;
        private Type moduleType;
        private IInsightChartSource source;
        private double[] frameMs = Array.Empty<double>();
        private bool[] stutterFlags = Array.Empty<bool>();
        private object lastChart;
        private float lastScale = -1f;
        private bool disabled;

        private InsightChartFeed(ProfilerWindow window)
        {
            this.window = window;
        }

        internal static bool Attach(ProfilerWindow window, Type moduleType, IInsightChartSource source)
        {
            RemoveClosedWindows();
            if (Bindings == null || !window)
                return false;

            try
            {
                var container = window.rootVisualElement.Q<IMGUIContainer>(ContainerName);
                if (container?.onGUIHandler == null)
                    return false;

                var feed = Feeds.Find(candidate => candidate.window == window);
                if (feed == null)
                {
                    feed = new InsightChartFeed(window);
                    Feeds.Add(feed);
                }

                if (feed.disabled)
                    return false;

                feed.moduleType = moduleType;
                feed.source = source;
                if (feed.container == container && feed.wrapper == container.onGUIHandler)
                    return true;

                feed.Wrap(container);
                feed.Repaint();
                return true;
            }
            catch (Exception error)
            {
                WarnOnce(error);
                return false;
            }
        }

        internal static void RepaintAll()
        {
            RemoveClosedWindows();
            foreach (var feed in Feeds)
            {
                if (!feed.disabled)
                    feed.Repaint();
            }
        }

        internal static void RemoveClosedWindows()
        {
            for (var i = Feeds.Count - 1; i >= 0; i--)
            {
                if (!Feeds[i].window)
                    Feeds.RemoveAt(i);
            }
        }

        internal static bool TryReadSeries(ProfilerWindow window, Type moduleType, out float[] cpu,
            out float[] stutter, out int[] available, out int firstFrame)
        {
            cpu = stutter = null;
            available = null;
            firstFrame = 0;
            if (Bindings == null || !window)
                return false;

            try
            {
                var module = FindModule(window, moduleType);
                return module != null && ReadArrays(Bindings.Chart.GetValue(module), out cpu, out stutter,
                    out available, out firstFrame);
            }
            catch (Exception error)
            {
                WarnOnce(error);
                return false;
            }
        }

        private void Wrap(IMGUIContainer nextContainer)
        {
            if (container != null && container.onGUIHandler == wrapper)
                container.onGUIHandler = original;

            container = nextContainer;
            var nextOriginal = container.onGUIHandler;
            Action nextWrapper = null;
            nextWrapper = () =>
            {
                // 旧包装也可能被新版处理器捕获，同一事件只写入一次。
                if (wrapper == nextWrapper)
                    Feed();
                nextOriginal();
            };
            original = nextOriginal;
            wrapper = nextWrapper;
            container.onGUIHandler = wrapper;
        }

        private void Repaint()
        {
            container?.MarkDirtyRepaint();
            if (window)
                window.Repaint();
        }

        private void Feed()
        {
            int[] available = null;
            try
            {
                if (disabled || Event.current?.type != EventType.Repaint)
                    return;

                var module = FindModule(window, moduleType);
                if (module == null || !(bool)Bindings.Active.GetValue(module))
                    return;

                // 先让 Unity 更新，避免它在绘制时覆盖写入的数据。
                Bindings.Update.Invoke(module, null);
                var chart = Bindings.Chart.GetValue(module);
                if (!ReadArrays(chart, out var cpu, out var stutter, out available, out var firstFrame))
                    return;

                if (frameMs.Length != cpu.Length)
                {
                    frameMs = new double[cpu.Length];
                    stutterFlags = new bool[cpu.Length];
                }

                var complete = source.Fill(firstFrame, frameMs, stutterFlags);
                for (var i = 0; i < frameMs.Length; i++)
                {
                    var hasData = !double.IsNaN(frameMs[i]);
                    var value = hasData ? (float)(frameMs[i] * 1e6) : 0f;
                    cpu[i] = stutterFlags[i] ? 0f : value;
                    stutter[i] = stutterFlags[i] ? value : 0f;
                    available[i] = hasData ? 1 : 0;
                }

                if (!ReferenceEquals(chart, lastChart))
                {
                    lastChart = chart;
                    lastScale = -1f;
                }

                // 缩放以真实数据上次计算的结果为插值起点。
                Bindings.Scale.SetValue(chart, lastScale);
                Bindings.ComputeScale.Invoke(chart,
                    new object[] { firstFrame, Math.Max((int)window.firstAvailableFrameIndex, firstFrame), cpu.Length });
                lastScale = (float)Bindings.Scale.GetValue(chart);

                // 占位计数器没有格式化值，隐藏选中帧的空标签。
                Bindings.LabelRange.SetValue(chart, new Vector2(float.PositiveInfinity, float.PositiveInfinity));
                if (!complete)
                    Repaint();
            }
            catch (Exception error)
            {
                disabled = true;
                if (available != null)
                    Array.Clear(available, 0, available.Length);
                WarnOnce(error);
            }
        }

        private static ProfilerModule FindModule(ProfilerWindow window, Type moduleType)
        {
            if (Bindings.Modules.GetValue(window) is List<ProfilerModule> modules)
            {
                foreach (var module in modules)
                {
                    if (module?.GetType() == moduleType)
                        return module;
                }
            }

            return null;
        }

        private static bool ReadArrays(object chart, out float[] cpu, out float[] stutter, out int[] available,
            out int firstFrame)
        {
            cpu = stutter = null;
            available = null;
            firstFrame = 0;
            if (chart == null || !(Bindings.Series.GetValue(chart) is Array series) || series.Length != 2)
                return false;

            var data = Bindings.Data.GetValue(chart);
            cpu = (float[])Bindings.YValues.GetValue(series.GetValue(0));
            stutter = (float[])Bindings.YValues.GetValue(series.GetValue(1));
            available = (int[])Bindings.Available.GetValue(data);
            firstFrame = (int)Bindings.DomainOffset.GetValue(data);
            return cpu != null && stutter != null && available != null &&
                cpu.Length == stutter.Length && cpu.Length == available.Length;
        }

        private static ReflectionBindings ResolveBindings()
        {
            try
            {
                return new ReflectionBindings();
            }
            catch (Exception error)
            {
                WarnOnce(error);
                return null;
            }
        }

        private static void WarnOnce(Exception error)
        {
            if (warned)
                return;

            warned = true;
            var cause = error.GetBaseException();
            Debug.LogWarning("Profiler Insight: the Insight chart could not be updated on this Unity version. " +
                $"Recorded frames are still listed in the Insight panel. ({cause.GetType().Name}: {cause.Message})");
        }

        private sealed class ReflectionBindings
        {
            private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                BindingFlags.DeclaredOnly;

            public readonly FieldInfo Modules;
            public readonly PropertyInfo Active;
            public readonly MethodInfo Update;
            public readonly PropertyInfo Chart;
            public readonly FieldInfo Series;
            public readonly FieldInfo Data;
            public readonly PropertyInfo YValues;
            public readonly PropertyInfo Available;
            public readonly PropertyInfo DomainOffset;
            public readonly FieldInfo Scale;
            public readonly MethodInfo ComputeScale;
            public readonly PropertyInfo LabelRange;

            public ReflectionBindings()
            {
                var moduleType = typeof(ProfilerModule);
                Modules = Find(typeof(ProfilerWindow), "m_AllModules", (type, name) => type.GetField(name, Flags));
                Active = Find(moduleType, "active", (type, name) => type.GetProperty(name, Flags));
                Update = Find(moduleType, "Update",
                    (type, name) => type.GetMethod(name, Flags, null, Type.EmptyTypes, null));
                Chart = Find(moduleType, "Chart", (type, name) => type.GetProperty(name, Flags));

                var chartType = Chart.PropertyType;
                Series = Find(chartType, "m_Series", (type, name) => type.GetField(name, Flags));
                Data = Find(chartType, "m_Data", (type, name) => type.GetField(name, Flags));
                YValues = Find(Series.FieldType.GetElementType(), "yValues",
                    (type, name) => type.GetProperty(name, Flags));
                Available = Find(Data.FieldType, "dataAvailable", (type, name) => type.GetProperty(name, Flags));
                DomainOffset = Find(Data.FieldType, "chartDomainOffset", (type, name) => type.GetProperty(name, Flags));
                Scale = Find(chartType, "m_MaximumScaleInterpolationValue", (type, name) => type.GetField(name, Flags));
                ComputeScale = Find(chartType, "ComputeChartScaleValue", (type, name) =>
                    type.GetMethod(name, Flags, null, new[] { typeof(int), typeof(int), typeof(int) }, null));
                LabelRange = Find(chartType, "labelRange", (type, name) => type.GetProperty(name, Flags));
            }

            private static T Find<T>(Type declaringType, string name, Func<Type, string, T> lookup)
                where T : MemberInfo
            {
                for (var type = declaringType; type != null; type = type.BaseType)
                {
                    var member = lookup(type, name);
                    if (member != null)
                        return member;
                }

                throw new MissingMemberException(declaringType?.FullName, name);
            }
        }
    }
}
