using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Profiler;
using UnityEditor;
using UnityEngine;

namespace Tsui.ProfilerInsight.UI
{
    internal static class InsightChartBinder
    {
        private const double CheckInterval = 0.5;
        private static IInsightDataProvider data;
        private static double nextCheck;

        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            if (Application.isBatchMode)
                return;

            data = InsightSession.Current.Data;
            data.RecordsChanged += InsightChartFeed.RepaintAll;
            EditorApplication.update += BindWindows;
            AssemblyReloadEvents.beforeAssemblyReload += Unsubscribe;
        }

        private static void BindWindows()
        {
            var now = EditorApplication.timeSinceStartup;
            if (now < nextCheck || InsightSession.SuppressCurrentForTests)
                return;
            nextCheck = now + CheckInterval;

            InsightChartFeed.RemoveClosedWindows();
            if (!EditorWindow.HasOpenInstances<ProfilerWindow>())
                return;

            var chart = InsightSession.Current.Chart;
            foreach (var window in Resources.FindObjectsOfTypeAll<ProfilerWindow>())
                InsightChartFeed.Attach(window, typeof(InsightProfilerModule), chart);
        }

        private static void Unsubscribe()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= Unsubscribe;
            EditorApplication.update -= BindWindows;
            data.RecordsChanged -= InsightChartFeed.RepaintAll;
        }
    }
}
