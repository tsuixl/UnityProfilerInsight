using System;
using System.Collections.Generic;
using Tsui.ProfilerInsight.Capture;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Profiler;
using Tsui.ProfilerInsight.Settings;
using UnityEditor;

namespace Tsui.ProfilerInsight.Core
{
    internal sealed class InsightSession : IDisposable
    {
        private static InsightSession current;

        private readonly IProfilerDataSource source;
        private readonly FrameMonitor monitor;
        private readonly ProfilerInsightDataProvider data;
        private readonly Queue<StutterSegment> pending = new Queue<StutterSegment>();
        private InsightSettings settings;
        private bool disposed;

        public InsightSession(IProfilerDataSource source, DetectionSettings detectionSettings, int maxRecords,
            bool monitoringEnabled)
        {
            this.source = source;
            data = new ProfilerInsightDataProvider(source, maxRecords);
            monitor = new FrameMonitor(source, detectionSettings, monitoringEnabled);
            monitor.StutterDetected += pending.Enqueue;
            monitor.SessionReset += pending.Clear;
            EditorApplication.update += ProcessPendingStutter;
        }

        public static InsightSession Current
        {
            get
            {
                if (current == null)
                {
                    var settings = InsightSettings.instance;
                    current = new InsightSession(new UnityProfilerDataSource(), settings.GetDetectionSettings(),
                        settings.MaxRecords, settings.MonitoringEnabled) { settings = settings };
                    AssemblyReloadEvents.beforeAssemblyReload += DisposeCurrent;
                    EditorApplication.quitting += DisposeCurrent;
                }

                return current;
            }
        }

        public IInsightDataProvider Data => data;

        public bool MonitoringEnabled
        {
            get => monitor.Enabled;
            set
            {
                if (monitor.Enabled == value)
                    return;

                monitor.Enabled = value;
                if (settings != null)
                {
                    settings.MonitoringEnabled = value;
                    settings.SaveChanges();
                }
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            EditorApplication.update -= ProcessPendingStutter;
            monitor.StutterDetected -= pending.Enqueue;
            monitor.SessionReset -= pending.Clear;
            monitor.Dispose();
            data.Dispose();
            (source as IDisposable)?.Dispose();
            pending.Clear();
        }

        internal void ProcessPendingStutter()
        {
            if (pending.Count > 0)
                data.CaptureStutter(pending.Dequeue());
        }

        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            _ = Current;
        }

        private static void DisposeCurrent()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= DisposeCurrent;
            EditorApplication.quitting -= DisposeCurrent;
            current?.Dispose();
            current = null;
        }
    }
}
