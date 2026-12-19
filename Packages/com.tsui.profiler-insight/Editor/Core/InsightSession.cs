using System;
using System.Collections.Generic;
using System.IO;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Capture;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Profiler;
using Tsui.ProfilerInsight.Settings;
using Tsui.ProfilerInsight.Storage;
using UnityEditor;
using UnityEngine;

namespace Tsui.ProfilerInsight.Core
{
    internal sealed class InsightSession : IDisposable
    {
        private const string SessionStateKey = "Tsui.ProfilerInsight.CurrentSessionId";
        private static InsightSession current;
        private static bool suppressCurrentForTests;

        private readonly IProfilerDataSource source;
        private readonly FrameMonitor monitor;
        private readonly ProfilerInsightDataProvider data;
        private readonly InsightStorage storage;
        private readonly Queue<StutterSegment> pending = new Queue<StutterSegment>();
        private InsightSettings settings;
        private bool disposed;

        public InsightSession(IProfilerDataSource source, DetectionSettings detectionSettings, int maxRecords,
            bool monitoringEnabled, InsightStorage storage = null,
            int maxSessions = ProfilerInsightDataProvider.DefaultMaxSessions, string resumeSessionId = null,
            AIAnalysisService ai = null)
        {
            this.source = source;
            this.storage = storage;
            data = new ProfilerInsightDataProvider(source, maxRecords, storage, maxSessions, resumeSessionId, ai);
            monitor = new FrameMonitor(source, detectionSettings, monitoringEnabled);
            monitor.StutterDetected += pending.Enqueue;
            monitor.SessionReset += pending.Clear;
            EditorApplication.update += Update;
        }

        public static InsightSession Current
        {
            get
            {
                if (current == null)
                {
                    var settings = InsightSettings.instance;
                    var storage = CreateStorage(settings.DataDirectory);
                    var locator = new CliExecutableLocator();
                    var runner = new CliProcessRunner();
                    var ai = new AIAnalysisService(new IAIProvider[]
                    {
                        new ClaudeCliProvider(locator, runner, settings.ClaudeExecutablePath),
                        new CodexCliProvider(locator, runner, settings.CodexExecutablePath)
                    }, settings.GetAIAnalysisOptions());
                    current = new InsightSession(new UnityProfilerDataSource(), settings.GetDetectionSettings(),
                        settings.MaxRecords, !suppressCurrentForTests && settings.MonitoringEnabled, storage,
                        settings.MaxSessions, SessionState.GetString(SessionStateKey, string.Empty), ai) { settings = settings };
                    current.data.CaptureSuppressed = suppressCurrentForTests;
                    current.data.CurrentSessionChanged += SaveCurrentSessionId;
                    SaveCurrentSessionId();
                    AssemblyReloadEvents.beforeAssemblyReload += DisposeCurrent;
                    EditorApplication.quitting += DisposeCurrent;
                }

                return current;
            }
        }

        public IInsightDataProvider Data => data;

        internal static bool SuppressCurrentForTests
        {
            get => suppressCurrentForTests;
            set
            {
                if (suppressCurrentForTests == value)
                    return;
                suppressCurrentForTests = value;
                if (current != null)
                {
                    current.pending.Clear();
                    current.monitor.Enabled = !value && current.settings.MonitoringEnabled;
                    current.data.CaptureSuppressed = value;
                }
            }
        }

        public bool MonitoringEnabled
        {
            get => monitor.Enabled;
            set
            {
                if (monitor.Enabled == value || (this == current && suppressCurrentForTests))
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
            EditorApplication.update -= Update;
            monitor.StutterDetected -= pending.Enqueue;
            monitor.SessionReset -= pending.Clear;
            monitor.Dispose();
            data.Dispose();
            (source as IDisposable)?.Dispose();
            pending.Clear();
            storage?.Dispose();
        }

        internal void ProcessPendingStutter()
        {
            if (pending.Count > 0)
                data.CaptureStutter(pending.Dequeue());
        }

        private void Update()
        {
            ProcessPendingStutter();
            data.ProcessAnalysisCallbacks();
        }

        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            if (!Application.isBatchMode)
                _ = Current;
        }

        private static void SaveCurrentSessionId()
        {
            SessionState.SetString(SessionStateKey, current.data.CurrentSessionId);
        }

        private static InsightStorage CreateStorage(string directory)
        {
            try
            {
                var root = Path.GetDirectoryName(Application.dataPath);
                return new InsightStorage(Path.Combine(root, directory), Debug.LogWarning);
            }
            catch (Exception error) when (error is IOException || error is ArgumentException || error is NotSupportedException)
            {
                Debug.LogWarning($"Profiler Insight: {error.Message}");
                return null;
            }
        }

        private static void DisposeCurrent()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= DisposeCurrent;
            EditorApplication.quitting -= DisposeCurrent;
            if (current != null)
            {
                current.data.CurrentSessionChanged -= SaveCurrentSessionId;
                current.Dispose();
            }
            current = null;
        }
    }
}
