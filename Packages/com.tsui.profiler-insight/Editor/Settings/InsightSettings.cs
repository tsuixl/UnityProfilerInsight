using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Detection;
using UnityEditor;
using UnityEngine;

namespace Tsui.ProfilerInsight.Settings
{
    [FilePath("UserSettings/ProfilerInsightSettings.asset", FilePathAttribute.Location.ProjectFolder)]
    internal sealed class InsightSettings : ScriptableSingleton<InsightSettings>
    {
        private const string DefaultDataDirectory = "ProfilerInsight";
        [SerializeField] private bool monitoringEnabled = true;
        [SerializeField] private DetectionMode mode = DetectionSettings.DefaultMode;
        [SerializeField] private float fixedThresholdMs = DetectionSettings.DefaultFixedThresholdMs;
        [SerializeField] private float dynamicMultiplier = DetectionSettings.DefaultDynamicMultiplier;
        [SerializeField] private int targetFrameRate = DetectionSettings.DefaultTargetFrameRate;
        [SerializeField] private int baselineWindow = DetectionSettings.DefaultBaselineWindow;
        [SerializeField] private int minBaselineFrames = DetectionSettings.DefaultMinBaselineFrames;
        [SerializeField] private int maxSegmentFrames = DetectionSettings.DefaultMaxSegmentFrames;
        [SerializeField] private int maxRecords = ProfilerInsightDataProvider.DefaultMaxRecords;
        [SerializeField] private int maxSessions = ProfilerInsightDataProvider.DefaultMaxSessions;
        [SerializeField] private string dataDirectory = DefaultDataDirectory;
        [SerializeField] private AIChannel defaultAIChannel = AIChannel.Auto;
        [SerializeField] private string claudeExecutablePath;
        [SerializeField] private string claudeModel;
        [SerializeField] private string codexExecutablePath;
        [SerializeField] private string codexModel;
        [SerializeField] private int aiRequestTimeoutSeconds = 180;

        public bool MonitoringEnabled
        {
            get => monitoringEnabled;
            set => monitoringEnabled = value;
        }

        public int MaxRecords => maxRecords;
        public int MaxSessions => maxSessions;
        public string DataDirectory => string.IsNullOrWhiteSpace(dataDirectory) ? DefaultDataDirectory : dataDirectory;
        public string ClaudeExecutablePath => claudeExecutablePath;
        public string CodexExecutablePath => codexExecutablePath;

        public AIAnalysisOptions GetAIAnalysisOptions()
        {
            return new AIAnalysisOptions(defaultAIChannel, claudeModel, codexModel, aiRequestTimeoutSeconds);
        }

        public DetectionSettings GetDetectionSettings()
        {
            return new DetectionSettings
            {
                Mode = mode,
                FixedThresholdMs = fixedThresholdMs,
                DynamicMultiplier = dynamicMultiplier,
                TargetFrameRate = targetFrameRate,
                BaselineWindow = baselineWindow,
                MinBaselineFrames = minBaselineFrames,
                MaxSegmentFrames = maxSegmentFrames
            };
        }

        public void SaveChanges()
        {
            Save(saveAsText: true);
        }
    }
}
