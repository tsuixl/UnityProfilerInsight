using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Models;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal sealed class FrameDetailView
    {
        private const int DefaultMarkerCount = 10;
        private const string FrameUnavailableTooltip = "This frame is no longer in the Profiler buffer.";

        private readonly IInsightDataProvider data;
        private readonly ToolbarToggle evidenceTab;
        private readonly ToolbarToggle analysisTab;
        private readonly ToolbarButton goToFrame;
        private readonly ToolbarButton analyze;
        private readonly ToolbarButton toggleMarkers;
        private readonly MultiColumnListView topMarkers;
        private readonly MultiColumnTreeView hierarchy;
        private readonly VisualElement frameMetrics;
        private readonly HelpBox snapshotUnavailable;
        private readonly VisualElement evidenceView;
        private readonly AIReportView reportView;
        private readonly Label frameNumber;
        private readonly Label frameDuration;
        private readonly Label frameBaseline;
        private readonly Label frameDelta;
        private readonly Label frameGc;
        private readonly Label frameEditorLoop;
        private readonly Label hierarchyTruncated;

        private CaptureRecord record;
        private FrameAnalysis frame;
        private bool showAllMarkers;
        private List<TreeViewItemData<SampleNode>> hierarchyItems = new List<TreeViewItemData<SampleNode>>();

        public FrameDetailView(VisualTreeAsset layout, IInsightDataProvider data)
        {
            this.data = data;
            Element = layout.Instantiate();
            Element.AddToClassList("insight-fill");
            evidenceTab = Element.Q<ToolbarToggle>("evidence-tab");
            analysisTab = Element.Q<ToolbarToggle>("analysis-tab");
            goToFrame = Element.Q<ToolbarButton>("go-to-frame");
            analyze = Element.Q<ToolbarButton>("analyze");
            toggleMarkers = Element.Q<ToolbarButton>("toggle-markers");
            topMarkers = Element.Q<MultiColumnListView>("top-markers");
            hierarchy = Element.Q<MultiColumnTreeView>("hierarchy");
            frameMetrics = Element.Q<VisualElement>("frame-metrics");
            snapshotUnavailable = Element.Q<HelpBox>("snapshot-unavailable");
            evidenceView = Element.Q<TwoPaneSplitView>("evidence-view");
            reportView = new AIReportView(Element.Q<ScrollView>("report-view"));
            frameNumber = Element.Q<Label>("frame-number");
            frameDuration = Element.Q<Label>("frame-duration");
            frameBaseline = Element.Q<Label>("frame-baseline");
            frameDelta = Element.Q<Label>("frame-delta");
            frameGc = Element.Q<Label>("frame-gc");
            frameEditorLoop = Element.Q<Label>("frame-editor-loop");
            hierarchyTruncated = Element.Q<Label>("hierarchy-truncated");
            frameNumber.style.unityFontStyleAndWeight = FontStyle.Bold;
            Element.Q<ToolbarSpacer>("detail-spacer").flex = true;
            Element.Q<ToolbarSpacer>("markers-spacer").flex = true;

            SetGoToFrameAvailable(false);
            goToFrame.clicked += GoToFrame;
            analyze.clicked += () => ChooseAnalysis(analyze);
            toggleMarkers.clicked += ToggleMarkerCount;
            evidenceTab.RegisterValueChangedCallback(_ => ShowAnalysis(false));
            analysisTab.RegisterValueChangedCallback(_ => ShowAnalysis(true));
            hierarchy.columnSortingChanged += UpdateHierarchyOrder;
            topMarkers.columnSortingChanged += UpdateMarkerRows;

            ConfigureColumns();
            ShowAnalysis(false);
        }

        public VisualElement Element { get; }
        public event Action<long> GoToFrameRequested;
        internal Action<VisualElement, IAIChoiceSource, Action<AIAnalysisChoice>> OpenAnalysisChoice { get; set; } =
            (anchor, source, confirm) => UnityEditor.PopupWindow.Show(anchor.worldBound, new AnalysisChoicePopup(source, confirm));

        public void Bind(CaptureRecord capture)
        {
            Bind(capture, capture == null ? null : data.GetAnalysis(capture));
        }

        internal void ShowEvidence()
        {
            ShowAnalysis(false);
        }

        public void Refresh(CaptureRecord capture)
        {
            var analysis = capture == null ? null : data.GetAnalysis(capture);
            if (record != capture || frame != analysis)
                Bind(capture, analysis);
            else
                UpdateGoToFrameAvailability();
        }

        public void UpdateGoToFrameAvailability()
        {
            SetGoToFrameAvailable(record != null && data.IsFrameAvailable(record));
        }

        internal void GoToFrame()
        {
            UpdateGoToFrameAvailability();
            if (goToFrame.enabledSelf)
                GoToFrameRequested?.Invoke(record.PeakFrame);
        }

        private void Bind(CaptureRecord capture, FrameAnalysis analysis)
        {
            record = capture;
            frame = analysis;
            UpdateGoToFrameAvailability();
            InsightViewLayout.SetVisible(hierarchyTruncated, frame?.IsTruncated == true);
            InsightViewLayout.SetVisible(frameEditorLoop, frame?.EditorLoopMs > 0);
            InsightViewLayout.SetVisible(frameMetrics, frame != null);
            InsightViewLayout.SetVisible(snapshotUnavailable, record != null && frame == null);
            evidenceTab.SetEnabled(frame != null);
            analysisTab.SetEnabled(record != null);
            showAllMarkers = false;
            ShowAnalysis(record != null && (analysisTab.value || frame == null && record.HasAIReport));
            RefreshAnalysis(record);
            UpdateMarkerRows();
            hierarchy.ClearSelection();
            hierarchy.CollapseAll();
            if (frame == null)
            {
                hierarchyItems.Clear();
                UpdateHierarchyOrder();
                return;
            }

            frameNumber.text = FormattableString.Invariant($"Frame {frame.FrameIndex}");
            frameDuration.text = $"CPU {InsightViewLayout.Milliseconds(frame.FrameMs)} ms";
            frameBaseline.text = frame.HasBaseline ? $"Baseline {InsightViewLayout.Milliseconds(frame.BaselineMs)} ms" : "Baseline -";
            frameDelta.text = frame.HasBaseline
                ? $"Delta {InsightViewLayout.SignedMilliseconds(frame.FrameMs - frame.BaselineMs)} ms"
                : "Delta -";
            frameGc.text = $"GC Alloc {InsightViewLayout.Bytes(frame.GcAllocBytes)}";
            frameEditorLoop.text = frame.EditorLoopMs > 0
                ? $"EditorLoop {InsightViewLayout.Milliseconds(frame.EditorLoopMs)} ms excluded"
                : string.Empty;

            var nextId = 0;
            hierarchyItems = BuildTreeItems(frame.Roots, ref nextId);
            UpdateHierarchyOrder();
            ExpandHeaviestPath();
        }

        private void SetGoToFrameAvailable(bool available)
        {
            goToFrame.SetEnabled(available);
            goToFrame.tooltip = available ? string.Empty : FrameUnavailableTooltip;
        }

        private void ChooseAnalysis(VisualElement anchor)
        {
            var source = data.AnalysisChoices;
            if (record == null || !analyze.enabledSelf || !anchor.enabledInHierarchy || source == null)
                return;

            var capture = record;
            OpenAnalysisChoice(anchor, source, choice =>
            {
                if (record == capture)
                    RequestAnalysis(choice);
            });
        }

        internal void RequestAnalysis(AIAnalysisChoice? choice = null)
        {
            if (record == null || !analyze.enabledSelf)
                return;

            ShowAnalysis(true);
            data.RequestAnalysis(record, choice);
        }

        internal void RefreshAnalysis(CaptureRecord changed)
        {
            if (record == changed)
                reportView.Bind(record == null ? null : data.GetReport(record), data.GetAnalysisStatus(record),
                    data.CancelAnalysis, ChooseAnalysis);

            var enabled = frame != null && data.CanRequestAnalysis && !data.IsAnalysisRunning;
            var tooltip = data.IsAnalysisRunning ? "An AI analysis is already running." :
                !data.CanRequestAnalysis ? "AI analysis is not available yet." :
                frame == null ? "This frame snapshot is missing or unreadable." : string.Empty;
            analyze.SetEnabled(enabled);
            analyze.tooltip = tooltip;
            reportView.SetRetryAvailable(enabled, tooltip);
        }

        internal void ToggleMarkerCount()
        {
            showAllMarkers = !showAllMarkers;
            UpdateMarkerRows();
        }

        private void ShowAnalysis(bool showAnalysis)
        {
            evidenceTab.SetValueWithoutNotify(!showAnalysis);
            analysisTab.SetValueWithoutNotify(showAnalysis);
            InsightViewLayout.SetVisible(evidenceView, frame != null && !showAnalysis);
            InsightViewLayout.SetVisible(reportView.Element, record != null && showAnalysis);
        }

        private void UpdateMarkerRows()
        {
            var markers = SortMarkers(frame?.TopMarkers ?? Array.Empty<MarkerDelta>(), topMarkers.sortedColumns.ToArray());
            var rowCount = showAllMarkers ? markers.Count : Math.Min(markers.Count, DefaultMarkerCount);
            topMarkers.itemsSource = markers.Take(rowCount).ToArray();
            topMarkers.RefreshItems();
            InsightViewLayout.SetVisible(toggleMarkers, markers.Count > DefaultMarkerCount);
            toggleMarkers.text = showAllMarkers ? "Show Top 10" : $"Show All ({markers.Count})";
        }

        private static IReadOnlyList<MarkerDelta> SortMarkers(IReadOnlyList<MarkerDelta> markers,
            IReadOnlyList<SortColumnDescription> sortedColumns)
        {
            if (sortedColumns.Count == 0)
                return markers;

            // OrderBy 是稳定排序，相等时保持原始顺序。
            return markers.OrderBy(marker => marker, Comparer<MarkerDelta>.Create((left, right) =>
            {
                foreach (var sort in sortedColumns)
                {
                    var comparison = sort.column.name switch
                    {
                        "marker" => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase),
                        "self" => left.SelfMs.CompareTo(right.SelfMs),
                        "baseline" => left.BaselineSelfMs.CompareTo(right.BaselineSelfMs),
                        "delta" => left.DeltaMs.CompareTo(right.DeltaMs),
                        "calls" => left.Calls.CompareTo(right.Calls),
                        "gc" => left.GcAllocBytes.CompareTo(right.GcAllocBytes),
                        _ => 0
                    };
                    if (comparison != 0)
                        return sort.direction == SortDirection.Ascending ? comparison : -comparison;
                }

                return 0;
            })).ToList();
        }

        private void ConfigureColumns()
        {
            MarkerDelta MarkerAt(int index) => (MarkerDelta)topMarkers.itemsSource[index];
            SampleNode SampleAt(int index) => hierarchy.GetItemDataForIndex<SampleNode>(index);
            string Percentage(double timeMs)
            {
                var frameMs = frame?.FrameMs ?? 0;
                var percent = frameMs > 0 ? timeMs * 100 / frameMs : 0;
                return FormattableString.Invariant($"{percent:F1}%");
            }

            InsightViewLayout.BindCell(topMarkers.columns["marker"], index => MarkerAt(index).Name);
            InsightViewLayout.BindCell(topMarkers.columns["self"], index => InsightViewLayout.Milliseconds(MarkerAt(index).SelfMs), true);
            InsightViewLayout.BindCell(topMarkers.columns["baseline"], index => InsightViewLayout.Milliseconds(MarkerAt(index).BaselineSelfMs), true);
            InsightViewLayout.BindCell(topMarkers.columns["delta"], index => InsightViewLayout.SignedMilliseconds(MarkerAt(index).DeltaMs), true);
            InsightViewLayout.BindCell(topMarkers.columns["calls"], index => MarkerAt(index).Calls.ToString(CultureInfo.InvariantCulture), true);
            InsightViewLayout.BindCell(topMarkers.columns["gc"], index => InsightViewLayout.Bytes(MarkerAt(index).GcAllocBytes), true);

            InsightViewLayout.BindCell(hierarchy.columns["overview"], index => SampleAt(index).Name);
            InsightViewLayout.BindCell(hierarchy.columns["total-percent"], index => Percentage(SampleAt(index).TotalMs), true);
            InsightViewLayout.BindCell(hierarchy.columns["self-percent"], index => Percentage(SampleAt(index).SelfMs), true);
            InsightViewLayout.BindCell(hierarchy.columns["calls"], index => SampleAt(index).Calls.ToString(CultureInfo.InvariantCulture), true);
            InsightViewLayout.BindCell(hierarchy.columns["gc"], index => InsightViewLayout.Bytes(SampleAt(index).GcAllocBytes), true);
            InsightViewLayout.BindCell(hierarchy.columns["total-time"], index => InsightViewLayout.Milliseconds(SampleAt(index).TotalMs), true);
            InsightViewLayout.BindCell(hierarchy.columns["self-time"], index => InsightViewLayout.Milliseconds(SampleAt(index).SelfMs), true);
        }

        private static List<TreeViewItemData<SampleNode>> BuildTreeItems(IReadOnlyList<SampleNode> nodes, ref int nextId)
        {
            var items = new List<TreeViewItemData<SampleNode>>(nodes.Count);
            foreach (var node in nodes)
            {
                var id = nextId++;
                items.Add(new TreeViewItemData<SampleNode>(id, node, BuildTreeItems(node.Children, ref nextId)));
            }

            return items;
        }

        private void UpdateHierarchyOrder()
        {
            var sortedColumns = hierarchy.sortedColumns.ToArray();
            hierarchy.SetRootItems(sortedColumns.Length == 0 ? hierarchyItems : SortTreeItems(hierarchyItems, sortedColumns));
            hierarchy.RefreshItems();
        }

        private static List<TreeViewItemData<SampleNode>> SortTreeItems(IEnumerable<TreeViewItemData<SampleNode>> source,
            IReadOnlyList<SortColumnDescription> sortedColumns)
        {
            var items = source.Select(item => new TreeViewItemData<SampleNode>(item.id, item.data,
                SortTreeItems(item.children, sortedColumns))).ToList();
            items.Sort((left, right) =>
            {
                foreach (var sort in sortedColumns)
                {
                    var comparison = sort.column.name switch
                    {
                        "overview" => string.Compare(left.data.Name, right.data.Name, StringComparison.OrdinalIgnoreCase),
                        "total-percent" or "total-time" => left.data.TotalMs.CompareTo(right.data.TotalMs),
                        "self-percent" or "self-time" => left.data.SelfMs.CompareTo(right.data.SelfMs),
                        "calls" => left.data.Calls.CompareTo(right.data.Calls),
                        "gc" => left.data.GcAllocBytes.CompareTo(right.data.GcAllocBytes),
                        _ => 0
                    };
                    if (comparison != 0)
                        return sort.direction == SortDirection.Ascending ? comparison : -comparison;
                }

                return left.id.CompareTo(right.id);
            });
            return items;
        }

        private void ExpandHeaviestPath()
        {
            var item = hierarchyItems.OrderByDescending(node => node.data.TotalMs).FirstOrDefault();
            while (item.hasChildren)
            {
                hierarchy.ExpandItem(item.id);
                item = item.children.OrderByDescending(child => child.data.TotalMs).First();
            }
        }
    }
}
