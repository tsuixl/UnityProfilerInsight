using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Models;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal sealed class InsightRootView : IDisposable
    {
        private const string AssetPath = "Packages/com.tsui.profiler-insight/Editor/UI/";
        internal const string MainLayoutPath = AssetPath + "Uxml/Insight.uxml";
        internal const string DetailLayoutPath = AssetPath + "Uxml/FrameDetail.uxml";
        internal const string StyleSheetPath = AssetPath + "Styles/Insight.uss";

        private readonly IInsightDataProvider data;
        private readonly Func<bool> getMonitoringEnabled;
        private readonly Action<bool> setMonitoringEnabled;
        private readonly ToolbarToggle monitor;
        private readonly ToolbarButton analyzeSelectedFrame;
        private readonly ToolbarMenu sessionMenu;
        private readonly Label sessionSummary;
        private readonly CaptureListView captureList;
        private readonly HelpBox noRecords;
        private long selectedFrame = -1;

        public InsightRootView(IInsightDataProvider data, Func<bool> getMonitoringEnabled, Action<bool> setMonitoringEnabled)
        {
            this.data = data;
            this.getMonitoringEnabled = getMonitoringEnabled;
            this.setMonitoringEnabled = setMonitoringEnabled;
            var mainLayout = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(MainLayoutPath);
            var detailLayout = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(DetailLayoutPath);
            var styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);

            string failedPath = null;
            if (mainLayout == null || mainLayout.importedWithErrors)
                failedPath = MainLayoutPath;
            else if (detailLayout == null || detailLayout.importedWithErrors)
                failedPath = DetailLayoutPath;
            else if (styleSheet == null || styleSheet.importedWithErrors)
                failedPath = StyleSheetPath;

            if (failedPath != null)
            {
                Element = new HelpBox($"Could not load the Insight UI asset: {failedPath}", HelpBoxMessageType.Error);
                return;
            }

            Element = mainLayout.Instantiate();
            Element.AddToClassList("insight-fill");
            Element.styleSheets.Add(styleSheet);
            monitor = Element.Q<ToolbarToggle>("monitor");
            monitor.SetValueWithoutNotify(getMonitoringEnabled());
            monitor.RegisterValueChangedCallback(OnMonitoringChanged);
            analyzeSelectedFrame = Element.Q<ToolbarButton>("analyze-selected-frame");
            analyzeSelectedFrame.clicked += AnalyzeSelectedFrame;
            SetSelectedFrame(-1);
            sessionMenu = Element.Q<ToolbarMenu>("session-menu");
            UpdateSessionMenu();
            Element.Q<ToolbarSpacer>("insight-spacer").flex = true;
            sessionSummary = Element.Q<Label>("session-summary");
            UpdateSessionSummary();
            ConfigureSettingsButton(Element.Q<ToolbarButton>("settings"));

            CaptureDetail = new FrameDetailView(detailLayout, data);
            noRecords = Element.Q<HelpBox>("no-records");
            Element.Q<VisualElement>("capture-detail").Add(CaptureDetail.Element);
            CaptureDetail.GoToFrameRequested += index => GoToFrameRequested?.Invoke(index);

            captureList = new CaptureListView(Element.Q<MultiColumnListView>("capture-list"), data.Records, ExportJson,
                DeleteRecord, data.GetAnalysisStatus);
            captureList.SelectionChanged += BindCapture;
            captureList.SelectFirst();
            BindCapture(captureList.SelectedRecord);
            data.RecordsChanged += OnRecordsChanged;
            data.AnalysisStateChanged += OnAnalysisStateChanged;
        }

        public VisualElement Element { get; }
        internal FrameDetailView CaptureDetail { get; }
        internal CaptureListView CaptureList => captureList;
        public event Action<long> GoToFrameRequested;

        internal Func<CaptureRecord, bool> ConfirmDelete { get; set; } = _ => EditorUtility.DisplayDialog("Delete Record",
            "This record has an AI report. Delete the record and its report?", "Delete", "Cancel");

        public void Dispose()
        {
            data.RecordsChanged -= OnRecordsChanged;
            data.AnalysisStateChanged -= OnAnalysisStateChanged;
            monitor?.UnregisterValueChangedCallback(OnMonitoringChanged);
        }

        public void SetSelectedFrame(long frameIndex)
        {
            selectedFrame = frameIndex;
            if (analyzeSelectedFrame == null)
                return;

            var hasFrame = frameIndex >= 0;
            analyzeSelectedFrame.SetEnabled(hasFrame);
            analyzeSelectedFrame.tooltip = hasFrame ? string.Empty : "Select a frame in the Profiler first.";
        }

        internal void AnalyzeSelectedFrame()
        {
            if (selectedFrame < 0 || captureList == null)
                return;

            var record = data.CaptureFrame(selectedFrame);
            if (record == null)
                return;

            captureList.Select(record);
            BindCapture(record);
            CaptureDetail.ShowEvidence();
        }

        internal void RefreshControls()
        {
            monitor.SetValueWithoutNotify(getMonitoringEnabled());
            CaptureDetail.UpdateGoToFrameAvailability();
        }

        private void OnMonitoringChanged(ChangeEvent<bool> change)
        {
            setMonitoringEnabled(change.newValue);
        }

        private void OnRecordsChanged()
        {
            captureList.Refresh(data.Records);
            UpdateSessionMenu();
            UpdateSessionSummary();
            var record = captureList.SelectedRecord;
            UpdateCaptureVisibility(record);
            CaptureDetail.Refresh(record);
        }

        private void BindCapture(CaptureRecord record)
        {
            UpdateCaptureVisibility(record);
            CaptureDetail.Bind(record);
            if (record != null)
                captureList.RefreshReport(record);
        }

        private void OnAnalysisStateChanged(CaptureRecord record)
        {
            CaptureDetail.RefreshAnalysis(record);
            captureList.RefreshReport(record);
        }

        private void UpdateCaptureVisibility(CaptureRecord record)
        {
            InsightViewLayout.SetVisible(noRecords, data.Records.Count == 0);
            InsightViewLayout.SetVisible(CaptureDetail.Element, record != null);
        }

        private void UpdateSessionSummary()
        {
            var stutters = data.Records.Count(record => record.Source == CaptureSource.Detected);
            var manual = data.Records.Count - stutters;
            var summary = stutters == 1 ? "1 stutter" : $"{stutters} stutters";
            sessionSummary.text = manual == 0 ? summary : $"{summary}, {manual} manual";
        }

        private void UpdateSessionMenu()
        {
            sessionMenu.menu.MenuItems().Clear();
            foreach (var session in data.Sessions)
            {
                var name = session.IsCurrent ? "Current Session"
                    : session.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                var selected = session.Id == data.ViewedSessionId;
                var lastSeparator = session.Id.LastIndexOf('-');
                var suffix = !session.IsCurrent && lastSeparator > session.Id.IndexOf('-')
                    ? $" [{session.Id.Substring(lastSeparator + 1)}]" : string.Empty;
                sessionMenu.menu.AppendAction(FormattableString.Invariant($"{name}{suffix} ({session.RecordCount})"),
                    _ => data.ViewSession(session.Id),
                    selected ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
                if (selected)
                    sessionMenu.text = name;
            }
        }

        private void DeleteRecord(CaptureRecord record)
        {
            if (record.HasAIReport && !ConfirmDelete(record))
                return;
            data.DeleteRecord(record);
        }

        private void ExportJson(CaptureRecord record)
        {
            var json = data.ExportJson(record);
            if (json == null)
            {
                EditorUtility.DisplayDialog("Export as JSON", "This frame snapshot is missing or unreadable.", "OK");
                return;
            }

            var name = FormattableString.Invariant($"{record.SessionId}-{record.Id}");
            var path = EditorUtility.SaveFilePanel("Export as JSON", string.Empty, name, "json");
            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                EditorUtility.DisplayDialog("Could Not Export JSON", error.Message, "OK");
            }
        }

        private static void ConfigureSettingsButton(ToolbarButton button)
        {
            var icon = EditorGUIUtility.IconContent("SettingsIcon").image;
            if (icon != null)
            {
                var image = new Image { image = icon, pickingMode = PickingMode.Ignore };
                image.AddToClassList("insight-settings-icon");
                button.Add(image);
            }
            else
            {
                button.text = "Settings";
            }

            button.tooltip = "Open Profiler Insight preferences.";
            button.clicked += InsightPreferences.Open;
        }
    }

    internal static class InsightViewLayout
    {
        public static void SetVisible(VisualElement element, bool visible)
        {
            element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        public static void BindCell(Column column, Func<int, string> format, bool number = false)
        {
            column.makeCell = () =>
            {
                var cell = new Label();
                cell.AddToClassList("insight-cell");
                cell.EnableInClassList("insight-number", number);
                return cell;
            };
            column.bindCell = (cell, index) => ((Label)cell).text = format(index);
        }

        public static string Milliseconds(double value)
        {
            return FormattableString.Invariant($"{value:F1}");
        }

        public static string SignedMilliseconds(double value)
        {
            return FormattableString.Invariant($"{value:+0.0;-0.0;0.0}");
        }

        public static string Bytes(long bytes)
        {
            if (bytes >= 1024 * 1024)
                return FormattableString.Invariant($"{bytes / (1024.0 * 1024):F1} MB");
            if (bytes >= 1024)
                return FormattableString.Invariant($"{bytes / 1024.0:F1} KB");
            return FormattableString.Invariant($"{bytes} B");
        }
    }
}
