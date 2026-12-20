using System;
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
        internal const string DefaultDataDirectory = "ProfilerInsight";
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
        [SerializeField] private string claudeEffort = string.Empty;
        [SerializeField] private string codexExecutablePath;
        [SerializeField] private string codexModel;
        [SerializeField] private string codexEffort = string.Empty;
        [SerializeField] private int aiRequestTimeoutSeconds = AIAnalysisOptions.DefaultTimeoutSeconds;
        [SerializeField] private bool aiSourceAccess = true;
        [SerializeField] private bool aiTraceAuthors = true;
        [SerializeField] private string deepSeekModel = OpenAICompatibleProvider.DefaultDeepSeekModel;
        [SerializeField] private string deepSeekEffort = string.Empty;
        [SerializeField] private string deepSeekKeyEnvironmentVariable;
        [SerializeField] private string openAICompatibleBaseUrl;
        [SerializeField] private string openAICompatibleModel;
        [SerializeField] private string openAICompatibleEffort = string.Empty;
        [SerializeField] private string openAICompatibleKeyEnvironmentVariable;
        [SerializeField] private AIReportLanguage reportLanguage = AIReportLanguage.English;

        // 保留既有 UserSettings 序列化字段，纯数据副本供设置页与 Edit Mode 测试使用。
        private InsightSettingsValues values;
        public InsightSettingsValues Values => values ??= JsonUtility.FromJson<InsightSettingsValues>(JsonUtility.ToJson(this));

        public void SaveChanges()
        {
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(Values), this);
            Save(saveAsText: true);
        }
    }

    [Serializable]
    internal sealed class InsightSettingsValues
    {
        public bool monitoringEnabled = true;
        public DetectionMode mode = DetectionSettings.DefaultMode;
        public float fixedThresholdMs = DetectionSettings.DefaultFixedThresholdMs;
        public float dynamicMultiplier = DetectionSettings.DefaultDynamicMultiplier;
        public int targetFrameRate = DetectionSettings.DefaultTargetFrameRate;
        public int baselineWindow = DetectionSettings.DefaultBaselineWindow;
        public int minBaselineFrames = DetectionSettings.DefaultMinBaselineFrames;
        public int maxSegmentFrames = DetectionSettings.DefaultMaxSegmentFrames;
        public int maxRecords = ProfilerInsightDataProvider.DefaultMaxRecords;
        public int maxSessions = ProfilerInsightDataProvider.DefaultMaxSessions;
        public string dataDirectory = InsightSettings.DefaultDataDirectory;
        public AIChannel defaultAIChannel = AIChannel.Auto;
        public string claudeExecutablePath;
        public string claudeModel;
        public string claudeEffort = string.Empty;
        public string codexExecutablePath;
        public string codexModel;
        public string codexEffort = string.Empty;
        public int aiRequestTimeoutSeconds = AIAnalysisOptions.DefaultTimeoutSeconds;
        public bool aiSourceAccess = true;
        public bool aiTraceAuthors = true;
        public string deepSeekModel = OpenAICompatibleProvider.DefaultDeepSeekModel;
        public string deepSeekEffort = string.Empty;
        public string deepSeekKeyEnvironmentVariable;
        public string openAICompatibleBaseUrl;
        public string openAICompatibleModel;
        public string openAICompatibleEffort = string.Empty;
        public string openAICompatibleKeyEnvironmentVariable;
        public AIReportLanguage reportLanguage = AIReportLanguage.English;

        public string DataDirectory => string.IsNullOrWhiteSpace(dataDirectory) ? InsightSettings.DefaultDataDirectory : dataDirectory;
        public string DeepSeekModel => string.IsNullOrWhiteSpace(deepSeekModel) ? OpenAICompatibleProvider.DefaultDeepSeekModel : deepSeekModel;

        public AIAnalysisOptions GetAIAnalysisOptions()
        {
            return new AIAnalysisOptions(defaultAIChannel, claudeModel, codexModel, aiRequestTimeoutSeconds,
                DeepSeekModel, openAICompatibleModel, reportLanguage, claudeEffort, codexEffort, deepSeekEffort,
                openAICompatibleEffort, aiSourceAccess, aiTraceAuthors);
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

    }
}
