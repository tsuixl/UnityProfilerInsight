using System;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Models;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal sealed class InsightRootView
    {
        private const string AssetPath = "Packages/com.tsui.profiler-insight/Editor/UI/";
        internal const string MainLayoutPath = AssetPath + "Uxml/Insight.uxml";
        internal const string DetailLayoutPath = AssetPath + "Uxml/FrameDetail.uxml";
        internal const string StyleSheetPath = AssetPath + "Styles/Insight.uss";

        private readonly IInsightDataProvider data;
        private readonly ToolbarToggle stuttersTab;
        private readonly ToolbarToggle selectedFrameTab;
        private readonly VisualElement stuttersView;
        private readonly VisualElement selectedFrameView;
        private readonly HelpBox noSelectedFrame;
        private readonly StutterListView stutterList;
        private readonly FrameDetailView selectedDetail;
        private long selectedFrame = -1;
        private long firstAvailableFrame = -1;
        private long lastAvailableFrame = -1;

        public InsightRootView(IInsightDataProvider data)
        {
            this.data = data;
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
            stuttersTab = Element.Q<ToolbarToggle>("stutters-tab");
            selectedFrameTab = Element.Q<ToolbarToggle>("selected-frame-tab");
            stuttersView = Element.Q<TwoPaneSplitView>("stutters-view");
            selectedFrameView = Element.Q<VisualElement>("selected-frame-view");
            noSelectedFrame = selectedFrameView.Q<HelpBox>("no-selected-frame");
            Element.Q<ToolbarSpacer>("insight-spacer").flex = true;
            Element.Q<Label>("session-summary").text = data.Events.Count == 1 ? "1 stutter" : $"{data.Events.Count} stutters";
            ConfigureSettingsButton(Element.Q<ToolbarButton>("settings"));

            StutterDetail = new FrameDetailView(detailLayout, data, true);
            Element.Q<VisualElement>("stutter-detail").Add(StutterDetail.Element);
            StutterDetail.GoToFrameRequested += index => GoToFrameRequested?.Invoke(index);

            selectedDetail = new FrameDetailView(detailLayout, data, false);
            selectedFrameView.Add(selectedDetail.Element);
            InsightViewLayout.SetVisible(selectedDetail.Element, false);

            stutterList = new StutterListView(stuttersView.Q<MultiColumnListView>("stutter-list"), data.Events);
            StutterDetail.AnalysisCompleted += report =>
            {
                stutterList.RefreshReport(report.FrameIndex);
                selectedDetail.UpdateReport(report);
            };
            selectedDetail.AnalysisCompleted += report =>
            {
                stutterList.RefreshReport(report.FrameIndex);
                StutterDetail.UpdateReport(report);
            };

            stutterList.SelectionChanged += BindStutter;
            stutterList.SelectFirst();
            BindStutter(stutterList.SelectedEvent);
            stuttersTab.RegisterValueChangedCallback(_ => ShowSelectedFrame(false));
            selectedFrameTab.RegisterValueChangedCallback(_ => ShowSelectedFrame(true));
            ShowSelectedFrame(false);
        }

        public VisualElement Element { get; }
        internal FrameDetailView StutterDetail { get; }
        public event Action<long> GoToFrameRequested;

        public void SetSelectedFrame(long frameIndex)
        {
            if (selectedDetail == null || selectedFrame == frameIndex)
                return;

            selectedFrame = frameIndex;
            var hasFrame = frameIndex >= 0;
            InsightViewLayout.SetVisible(noSelectedFrame, !hasFrame);
            InsightViewLayout.SetVisible(selectedDetail.Element, hasFrame);
            selectedDetail.Bind(hasFrame ? data.GetFrameAnalysis(frameIndex) : null);
        }

        public void SetAvailableFrames(long first, long last)
        {
            if (firstAvailableFrame == first && lastAvailableFrame == last)
                return;

            firstAvailableFrame = first;
            lastAvailableFrame = last;
            UpdateGoToFrame();
        }

        public bool CanGoToFrame(long frameIndex)
        {
            return frameIndex >= 0 && frameIndex >= firstAvailableFrame && frameIndex <= lastAvailableFrame;
        }

        private void BindStutter(StutterEvent stutter)
        {
            InsightViewLayout.SetVisible(StutterDetail.Element, stutter != null);
            StutterDetail.Bind(stutter == null ? null : data.GetEventAnalysis(stutter));
            UpdateGoToFrame();
        }

        private void UpdateGoToFrame()
        {
            StutterDetail?.SetGoToFrameAvailable(CanGoToFrame(stutterList.SelectedEvent?.PeakFrame ?? -1));
        }

        private void ShowSelectedFrame(bool showSelectedFrame)
        {
            stuttersTab.SetValueWithoutNotify(!showSelectedFrame);
            selectedFrameTab.SetValueWithoutNotify(showSelectedFrame);
            InsightViewLayout.SetVisible(stuttersView, !showSelectedFrame);
            InsightViewLayout.SetVisible(selectedFrameView, showSelectedFrame);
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

            button.tooltip = "Settings are not available in this preview.";
            button.SetEnabled(false);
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
