using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Tests.Core;
using Tsui.ProfilerInsight.Tests.Preview;
using Tsui.ProfilerInsight.UI.Views;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.Tests.UI
{
    internal sealed class InsightViewTests
    {
        [Test]
        public void PreviewAssetsLoadAndRootCanBeConstructed()
        {
            var main = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(InsightRootView.MainLayoutPath);
            var detail = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(InsightRootView.DetailLayoutPath);
            var style = AssetDatabase.LoadAssetAtPath<StyleSheet>(InsightRootView.StyleSheetPath);
            Assert.That(main, Is.Not.Null);
            Assert.That(detail, Is.Not.Null);
            Assert.That(style, Is.Not.Null);
            Assert.That(main.importedWithErrors || detail.importedWithErrors || style.importedWithErrors, Is.False);

            using var root = CreateRoot(new MockInsightDataProvider());
            Assert.That(root.Element, Is.Not.InstanceOf<HelpBox>());
            Assert.That(root.Element.Q<ToolbarButton>("settings").enabledSelf, Is.True);
            var columns = root.Element.Q<MultiColumnListView>("capture-list").columns;
            Assert.That(columns.Select(column => column.title),
                Is.EqualTo(new[] { "Time", "Frame", "Duration ms", "Frames", "Source", "AI" }));
            Assert.That(columns.Where(column => column.sortable).Select(column => column.title),
                Is.EqualTo(new[] { "Time", "Frame", "Duration ms", "Frames", "Source", "AI" }));
            Assert.That(root.Element.Query<MultiColumnTreeView>("hierarchy").ToList().Count, Is.EqualTo(1));
            Assert.That(root.Element.Q<Label>("session-summary").text, Is.EqualTo("6 stutters"));
        }

        [Test]
        public void SessionMenuListsSessionsAndSwitchesTheRecordsAndDetails()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var menu = root.Element.Q<ToolbarMenu>("session-menu");
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var history = data.Sessions.Single(session => !session.IsCurrent);
            var historyName = history.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            menu.menu.PrepareForDisplay(null);
            var actions = menu.menu.MenuItems().Cast<DropdownMenuAction>().ToArray();

            Assert.That(menu.text, Is.EqualTo("Current Session"));
            Assert.That(actions.Select(action => action.name), Is.EqualTo(new[] { "Current Session (6)", historyName + " (1)" }));
            Assert.That(actions[0].status, Is.EqualTo(DropdownMenuAction.Status.Checked));

            actions[1].Execute();

            Assert.That(menu.text, Is.EqualTo(historyName));
            Assert.That(list.itemsSource.Cast<CaptureRecord>(), Is.EqualTo(data.Records));
            Assert.That(list.selectedItem, Is.SameAs(data.Records.Single()));
            Assert.That(root.CaptureDetail.Element.Q<Label>("frame-number").text, Is.EqualTo("Frame 322"));
            menu.menu.PrepareForDisplay(null);
            var updated = menu.menu.MenuItems().Cast<DropdownMenuAction>().ToArray();
            Assert.That(updated[1].status, Is.EqualTo(DropdownMenuAction.Status.Checked));

            updated[0].Execute();
            Assert.That(list.itemsSource.Count, Is.EqualTo(6));
            Assert.That(menu.text, Is.EqualTo("Current Session"));
        }

        [Test]
        public void MissingSnapshotShowsAHelpBoxAndHidesStaleMetrics()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var detail = root.CaptureDetail.Element;
            var help = detail.Q<HelpBox>("snapshot-unavailable");
            Assert.That(help.style.display.value, Is.EqualTo(DisplayStyle.None));

            data.SnapshotAvailable = false;
            root.CaptureDetail.Bind(data.Records[1]);
            Assert.That(help.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(detail.Q<VisualElement>("frame-metrics").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(detail.Q<ToolbarButton>("go-to-frame").enabledSelf, Is.True);

            data.SnapshotAvailable = true;
            root.CaptureDetail.Bind(data.Records[0]);
            Assert.That(help.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(detail.Q<VisualElement>("frame-metrics").style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void CaptureListBindsFirstRecordAndDetailsShowFullHierarchy()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var captureList = root.Element.Q<MultiColumnListView>("capture-list");
            Assert.That(captureList.itemsSource.Count, Is.EqualTo(data.Records.Count));
            Assert.That(captureList.selectedItem, Is.SameAs(data.Records[0]));

            var detail = root.CaptureDetail;
            var markers = detail.Element.Q<MultiColumnListView>("top-markers");
            var hierarchy = detail.Element.Q<MultiColumnTreeView>("hierarchy");
            var analysis = data.GetAnalysis(data.Records[0]);
            Assert.That(markers.itemsSource.Count, Is.EqualTo(10));
            detail.ToggleMarkerCount();
            Assert.That(markers.itemsSource.Count, Is.EqualTo(analysis.TopMarkers.Count));
            detail.ToggleMarkerCount();
            Assert.That(markers.itemsSource.Count, Is.EqualTo(10));

            var rootId = hierarchy.GetRootIds().Single();
            Assert.That(hierarchy.GetItemDataForId<SampleNode>(rootId).Name, Is.EqualTo("PlayerLoop"));
            Assert.That(hierarchy.IsExpanded(rootId), Is.True);
            Assert.That(hierarchy.GetTreeCount(), Is.EqualTo(analysis.TopMarkers.Count));
        }

        [Test]
        public void TopMarkersShowsFormattedGcAllocationInTheLastColumn()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var detail = root.CaptureDetail;
            var markers = detail.Element.Q<MultiColumnListView>("top-markers");
            detail.ToggleMarkerCount();

            var column = markers.columns.Last();
            Assert.That(column.name, Is.EqualTo("gc"));
            Assert.That(column.title, Is.EqualTo("GC Alloc"));
            Assert.That(column.sortable, Is.True);

            var names = markers.itemsSource.Cast<MarkerDelta>().Select(marker => marker.Name).ToList();
            var cell = (Label)column.makeCell();
            column.bindCell(cell, names.IndexOf("Object.Instantiate"));
            Assert.That(cell.text, Is.EqualTo("1.1 MB"));
            Assert.That(cell.ClassListContains("insight-number"), Is.True);

            column.bindCell(cell, names.IndexOf("Physics.Raycast"));
            Assert.That(cell.text, Is.EqualTo("0 B"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnalysisButtonsWaitForChoiceConfirmation(bool retry)
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var detail = root.CaptureDetail;
            if (retry)
            {
                detail.RequestAnalysis();
                data.CompleteAnalysis();
            }

            Button button = retry ? detail.Element.Q<Button>("reanalyze") : detail.Element.Q<ToolbarButton>("analyze");
            VisualElement anchor = null;
            IAIChoiceSource choiceSource = null;
            Action<AIAnalysisChoice> confirm = null;
            detail.OpenAnalysisChoice = (element, source, callback) =>
            {
                anchor = element;
                choiceSource = source;
                confirm = callback;
            };

            var invoke = typeof(Clickable).GetMethod("Invoke", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(invoke, Is.Not.Null);
            invoke.Invoke(button.clickable, new object[] { null });

            Assert.That(data.IsAnalysisRunning, Is.False);
            Assert.That(anchor, Is.SameAs(button));
            Assert.That(choiceSource, Is.SameAs(data.AnalysisChoices));
            Assert.That(confirm, Is.Not.Null);

            var selection = new AIAnalysisChoice(AIChannel.CodexCli, "selected-model", "high");
            confirm(selection);

            Assert.That(data.IsAnalysisRunning, Is.True);
            Assert.That(data.LastAnalysisChoice, Is.EqualTo(selection));
        }

        [Test]
        public void RequestingAnalysisShowsAndRemembersReport()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var detail = root.CaptureDetail;
            var reportView = detail.Element.Q<ScrollView>("report-view");
            var record = data.Records[0];
            Assert.That(record.HasAIReport, Is.False);
            Assert.That(reportView.Q<HelpBox>().text, Is.EqualTo("No AI analysis for this frame yet. Click Analyze with AI."));

            detail.RequestAnalysis();

            Assert.That(detail.Element.Q<ToolbarToggle>("analysis-tab").value, Is.True);
            Assert.That(reportView.Q<HelpBox>().text, Does.Contain("Mock CLI"));
            Assert.That(reportView.Q<Button>("cancel-analysis"), Is.Not.Null);
            Assert.That(detail.Element.Q<ToolbarButton>("analyze").enabledSelf, Is.False);
            Assert.That(detail.Element.Q<ToolbarButton>("analyze").tooltip, Does.Contain("already running"));
            Assert.That(data.GetReport(record), Is.Null);

            data.CompleteAnalysis();

            var report = data.GetReport(record);
            Assert.That(reportView.Q<Label>("report-title").text, Is.EqualTo(report.Title));
            Assert.That(reportView.Q<Button>("export-markdown").enabledSelf, Is.True);
            Assert.That(reportView.Q<Button>("reanalyze").enabledSelf, Is.True);
            Assert.That(record.HasAIReport, Is.True);
        }

        [Test]
        public void ShowsCodeLocationsWithNavigationLimitedToAvailableAssets()
        {
            var view = new AIReportView(new ScrollView());
            const string packageFile = "Packages/com.tsui.profiler-insight/Editor/Models/AIAnalysisReport.cs";
            const string missingFile = "Assets/ProfilerInsightTests/MissingCodeLocation.cs";
            var report = new AIAnalysisReport
            {
                Title = "主线程耗时增加",
                Summary = "Spawn work increased the frame time.",
                Cause = "Spawn ran nine times.\nEach spawn allocated a new object.",
                UsedSource = true,
                CodeReferences = new[]
                {
                    new CodeReference(packageFile, 45, "Check <b>this line</b>."),
                    new CodeReference(missingFile, 0, "No line number.")
                }
            };

            view.Bind(report, default, null, null);

            var title = view.Element.Q<Label>("report-title");
            Assert.That(title.style.unityFontStyleAndWeight.value, Is.Not.EqualTo(UnityEngine.FontStyle.Bold));
            Assert.That(title.ClassListContains("insight-report-title"), Is.True);
            Assert.That(title.selection.isSelectable, Is.True);
            var reportText = view.Element.Query<Label>(className: "insight-report-text").ToList();
            Assert.That(reportText.Single(label => label.text == report.StatusLine).selection.isSelectable, Is.True);
            Assert.That(reportText.Single(label => label.text == report.Summary).selection.isSelectable, Is.True);
            Assert.That(reportText.Single(label => label.text == report.Cause).selection.isSelectable, Is.True);
            Assert.That(view.Element.Query<Label>(className: "insight-report-heading").ToList().Select(label => label.text),
                Is.EqualTo(new[] { "Summary", "Cause", "Code", "Solution" }));
            var locations = view.Element.Q("code-locations");
            Assert.That(locations, Is.Not.Null);
            var buttons = locations.Query<Button>(className: "insight-report-location").ToList();
            Assert.That(buttons.Select(button => button.text), Is.EqualTo(new[] { packageFile + ":45", missingFile }));
            Assert.That(buttons[0].enabledSelf, Is.True);
            Assert.That(buttons[0].enableRichText, Is.False);
            Assert.That(buttons[1].enabledSelf, Is.False);
            Assert.That(buttons[1].tooltip, Is.EqualTo("This file is not available in the project."));
            var note = locations.Query<Label>().ToList().Single(label => label.text == report.CodeReferences[0].Note);
            Assert.That(note.enableRichText, Is.False);
            Assert.That(note.selection.isSelectable, Is.True);
        }

        [TestCase("Lin Example", "a1b2c3d", "2026-12-20", "History available.", "Introduced by Lin Example · a1b2c3d · 2026-12-20")]
        [TestCase("Lin Example", "", "2026-12-20", "", "Introduced by Lin Example · 2026-12-20")]
        [TestCase("Lin Example", "a1b2c3d", "", "", "Introduced by Lin Example · a1b2c3d")]
        [TestCase("Lin Example", "", "", "", "Introduced by Lin Example")]
        [TestCase("", "", "", "History unavailable.", "")]
        [TestCase("", "", "", "", "")]
        public void ShowsTraceDetailsWhenAvailable(string author, string revision, string date, string traceNote, string attribution)
        {
            var view = new AIReportView(new ScrollView());
            view.Bind(new AIAnalysisReport
            {
                UsedSource = true,
                CodeReferences = new[]
                {
                    new CodeReference("Assets/Foo.cs", 12, "Allocates a buffer.",
                        author: author, revision: revision, date: date, traceNote: traceNote)
                }
            }, default, null, null);

            var trace = view.Element.Q("code-locations").Query<Label>(className: "insight-report-trace").ToList();
            Assert.That(trace.Select(label => label.text),
                Is.EqualTo(new[] { attribution, traceNote }.Where(line => line.Length > 0)));
            Assert.That(trace.All(label => label.selection.isSelectable), Is.True);
        }

        [Test]
        public void OmitsTheSummarySectionForLegacyReports()
        {
            var view = new AIReportView(new ScrollView());
            view.Bind(new AIAnalysisReport { Summary = string.Empty, Cause = "Legacy explanation." }, default, null, null);

            Assert.That(view.Element.Query<Label>(className: "insight-report-heading").ToList().Select(label => label.text),
                Is.EqualTo(new[] { "Cause", "Solution" }));
        }

        [Test]
        public void ShowsOrderedSolutionWithCodeFixesAndCopiesOriginalCode()
        {
            const string file = "Assets/Scripts/EnemySpawner.cs";
            const string code = "if (enemy == null)\n{\n\treturn;\n}";
            const string fix = "Return early when the enemy is unavailable.";
            var view = new AIReportView(new ScrollView());
            view.Bind(new AIAnalysisReport
            {
                UsedSource = true,
                Solution = new[] { "Guard the enemy access.", "Reuse the lookup result." },
                Verification = "Capture the next spawn wave.",
                CodeReferences = new[]
                {
                    new CodeReference(file, 12, "Guard the enemy access.", fix, code),
                    new CodeReference(file, 24, "Avoid repeated lookups.", "Cache the lookup result."),
                    new CodeReference(file, 0, "Review the spawn logic."),
                    new CodeReference(file, 36, "Clear the buffer.", code: "buffer.Clear();")
                }
            }, default, null, null);

            var locations = view.Element.Q("code-locations");
            Assert.That(locations.Q(className: "insight-report-fix"), Is.Null);
            Assert.That(locations.Q(className: "insight-report-code"), Is.Null);
            var solution = view.Element.Q("report-solution");
            Assert.That(solution.Children().OfType<Label>().Select(label => label.text),
                Is.EqualTo(new[] { "Solution", "1. Guard the enemy access.", "2. Reuse the lookup result.", "Verify: Capture the next spawn wave." }));
            Assert.That(((Label)solution[solution.childCount - 1]).text, Is.EqualTo("Verify: Capture the next spawn wave."));
            var items = solution.Query<VisualElement>(className: "insight-report-location-item").ToList();
            Assert.That(items.Count, Is.EqualTo(3));
            Assert.That(items.Select(item => item.Q<Button>(className: "insight-report-location").text),
                Is.EqualTo(new[] { file + ":12", file + ":24", file + ":36" }));
            var fixLabel = items[0].Q<Label>(className: "insight-report-fix");
            Assert.That(fixLabel.text, Is.EqualTo("Fix: " + fix));
            Assert.That(fixLabel.selection.isSelectable, Is.True);
            Assert.That(fixLabel.style.unityFontStyleAndWeight.value, Is.Not.EqualTo(UnityEngine.FontStyle.Bold));
            var block = items[0].Q<VisualElement>(className: "insight-report-code");
            var codeLabel = block.Q<Label>(className: "insight-report-code__text");
            Assert.That(codeLabel.text, Is.EqualTo(code.Replace("\t", "    ")));
            Assert.That(codeLabel.enableRichText, Is.False);
            Assert.That(codeLabel.selection.isSelectable, Is.True);
            Assert.That(items[1].Q<Label>(className: "insight-report-fix").text, Is.EqualTo("Fix: Cache the lookup result."));
            Assert.That(items[1].Q(className: "insight-report-code"), Is.Null);
            Assert.That(items[2].Q(className: "insight-report-fix"), Is.Null);
            Assert.That(items[2].Q<Label>(className: "insight-report-code__text").text, Is.EqualTo("buffer.Clear();"));

            var copy = block.Q<Button>(className: "insight-report-code__copy");
            Assert.That(copy.text, Is.EqualTo("Copy"));
            // 直接调用 Clickable 的回调，无需挂载面板或等待模拟点击。
            var invoke = typeof(Clickable).GetMethod("Invoke", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(invoke, Is.Not.Null);
            var previousClipboard = EditorGUIUtility.systemCopyBuffer;
            try
            {
                EditorGUIUtility.systemCopyBuffer = "Before copying code";
                invoke.Invoke(copy.clickable, new object[] { null });
                Assert.That(EditorGUIUtility.systemCopyBuffer, Is.EqualTo(code));
            }
            finally
            {
                EditorGUIUtility.systemCopyBuffer = previousClipboard;
            }
        }

        [TestCase("abcdef", 1, 4, "bcd")]
        [TestCase("abcdef", 4, 1, "bcd")]
        [TestCase("abcdef", -3, 20, "abcdef")]
        [TestCase("abcdef", 7, 20, "")]
        [TestCase("abcdef", 3, 3, "")]
        [TestCase(null, 0, 1, "")]
        public void SelectedTextHandlesEitherDirectionAndClampsIndices(string text, int cursorIndex, int selectIndex, string expected)
        {
            Assert.That(AIReportView.GetSelectedText(text, cursorIndex, selectIndex), Is.EqualTo(expected));
        }

        [TestCase("Library/PackageCache/com.unity.render-pipelines.universal@14.0.11/Runtime/Foo.cs", "Packages/com.unity.render-pipelines.universal/Runtime/Foo.cs")]
        [TestCase("Library/PackageCache/com.unity.foo@3f2a9c1b7d/Editor/A/B.cs", "Packages/com.unity.foo/Editor/A/B.cs")]
        [TestCase("Library/PackageCache/com.unity.foo/Runtime/Foo.cs", "Packages/com.unity.foo/Runtime/Foo.cs")]
        [TestCase("library/packagecache/com.unity.foo@1.0.0/Runtime/Foo.cs", "Packages/com.unity.foo/Runtime/Foo.cs")]
        [TestCase("Assets/Scripts/Foo.cs", "Assets/Scripts/Foo.cs")]
        [TestCase("Packages/com.tsui.profiler-insight/Editor/Foo.cs", "Packages/com.tsui.profiler-insight/Editor/Foo.cs")]
        [TestCase("Library/PackageCache/", "Library/PackageCache/")]
        [TestCase("Library/PackageCache/com.unity.foo@1.0.0", "Library/PackageCache/com.unity.foo@1.0.0")]
        [TestCase("Library/PackageCache/com.unity.foo@1.0.0/", "Library/PackageCache/com.unity.foo@1.0.0/")]
        [TestCase("Library/PackageCache/@1.0.0/Foo.cs", "Library/PackageCache/@1.0.0/Foo.cs")]
        [TestCase("", "")]
        [TestCase(null, null)]
        public void ToAssetPathMapsPackageCacheOnly(string file, string expected)
        {
            Assert.That(AIReportView.ToAssetPath(file), Is.EqualTo(expected));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ShowsEmptyCodeLocationsOnlyWhenSourceWasUsed(bool usedSource)
        {
            var view = new AIReportView(new ScrollView());
            view.Bind(new AIAnalysisReport { UsedSource = usedSource }, default, null, null);

            var locations = view.Element.Q("code-locations");
            if (usedSource)
            {
                Assert.That(locations, Is.Not.Null);
                Assert.That(locations.Query<Label>().ToList().Select(label => label.text),
                    Is.EqualTo(new[] { "Code", "No code locations were reported." }));
            }
            else
                Assert.That(locations, Is.Null);
        }

        [Test]
        public void FailureAndRunningStateFollowTheSelectedRecord()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var detail = root.CaptureDetail;
            var report = detail.Element.Q<ScrollView>("report-view");
            var analyze = detail.Element.Q<ToolbarButton>("analyze");
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            detail.RequestAnalysis();

            list.SetSelection(1);
            Assert.That(report.Q<HelpBox>().text, Does.Contain("No AI analysis"));
            Assert.That(analyze.enabledSelf, Is.False);
            data.FailAnalysis("The CLI timed out.");
            Assert.That(report.Q<HelpBox>().text, Does.Contain("No AI analysis"));
            Assert.That(analyze.enabledSelf, Is.True);

            list.SetSelection(0);
            Assert.That(report.Q<HelpBox>().messageType, Is.EqualTo(HelpBoxMessageType.Error));
            Assert.That(report.Q<HelpBox>().text, Is.EqualTo("The CLI timed out."));
            Assert.That(report.Q<Label>("report-title"), Is.Null);
            Assert.That(detail.Element.Q<ToolbarToggle>("analysis-tab").value, Is.True);
        }

        [Test]
        public void MockTopMarkersAreOrderedByDescendingDelta()
        {
            var data = new MockInsightDataProvider();
            data.CaptureFrame(long.MaxValue);
            var frames = data.Records.Select(data.GetAnalysis);
            foreach (var frame in frames)
            {
                Assert.That(frame.TopMarkers.Count, Is.GreaterThanOrEqualTo(20));
                Assert.That(frame.TopMarkers.Select(marker => marker.DeltaMs), Is.Ordered.Descending);
            }
        }

        [Test]
        public void AnalyzeSelectedFrameButtonRequiresAProfilerSelection()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var button = root.Element.Q<ToolbarButton>("analyze-selected-frame");

            Assert.That(button.text, Is.EqualTo("Analyze Selected Frame"));
            Assert.That(button.enabledSelf, Is.False);
            Assert.That(button.tooltip, Is.EqualTo("Select a frame in the Profiler first."));

            root.SetSelectedFrame(2500);
            Assert.That(button.enabledSelf, Is.True);
            Assert.That(button.tooltip, Is.Empty);
            Assert.That(data.Records.Count, Is.EqualTo(6));

            root.SetSelectedFrame(-1);
            Assert.That(button.enabledSelf, Is.False);
            Assert.That(button.tooltip, Is.EqualTo("Select a frame in the Profiler first."));
        }

        [Test]
        public void AnalyzingAnUnrecordedFrameAddsAndSelectsAManualRecord()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            list.sortColumnDescriptions.Add(new SortColumnDescription("duration", SortDirection.Ascending));

            root.SetSelectedFrame(2500);
            root.AnalyzeSelectedFrame();

            Assert.That(data.Records.Count, Is.EqualTo(7));
            var record = data.Records.Last();
            Assert.That(record.Source, Is.EqualTo(CaptureSource.Manual));
            Assert.That(record.StartFrame, Is.EqualTo(2500));
            Assert.That(record.EndFrame, Is.EqualTo(2500));
            Assert.That(record.PeakFrame, Is.EqualTo(2500));
            Assert.That(list.itemsSource.Count, Is.EqualTo(data.Records.Count));
            Assert.That(list.itemsSource.Cast<CaptureRecord>().Select(item => item.PeakDurationMs), Is.Ordered.Ascending);
            Assert.That(list.selectedIndex, Is.Zero);
            Assert.That(list.selectedItem, Is.SameAs(record));
            Assert.That(root.Element.Q<Label>("session-summary").text, Is.EqualTo("6 stutters, 1 manual"));
            Assert.That(root.CaptureDetail.Element.Q<Label>("frame-number").text, Is.EqualTo("Frame 2500"));
            Assert.That(root.CaptureDetail.Element.Q<ToolbarToggle>("evidence-tab").value, Is.True);
            Assert.That(record.HasAIReport, Is.False);
            Assert.That(data.GetReport(record), Is.Null);
        }

        [Test]
        public void AnalyzingTheSameManualFrameReselectsItAndReturnsToEvidence()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            root.SetSelectedFrame(2500);
            root.AnalyzeSelectedFrame();
            var record = data.Records.Last();
            root.CaptureDetail.RequestAnalysis();
            data.CompleteAnalysis();
            var report = data.GetReport(record);
            Assert.That(report, Is.Not.Null);
            Assert.That(root.CaptureDetail.Element.Q<ToolbarToggle>("analysis-tab").value, Is.True);

            root.AnalyzeSelectedFrame();

            Assert.That(data.Records.Count, Is.EqualTo(7));
            Assert.That(list.itemsSource.Count, Is.EqualTo(7));
            Assert.That(list.selectedItem, Is.SameAs(record));
            Assert.That(root.CaptureDetail.Element.Q<ToolbarToggle>("evidence-tab").value, Is.True);
            Assert.That(data.GetReport(record), Is.SameAs(report));
        }

        [Test]
        public void AnalyzingADetectedPeakFrameSelectsItsExistingRecord()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var record = data.Records.Single(item => item.PeakFrame == 1942);
            var report = data.GetReport(record);
            Assert.That(report, Is.Not.Null);

            root.SetSelectedFrame(1942);
            root.AnalyzeSelectedFrame();

            Assert.That(data.Records.Count, Is.EqualTo(6));
            Assert.That(list.itemsSource.Count, Is.EqualTo(6));
            Assert.That(list.selectedItem, Is.SameAs(record));
            Assert.That(record.Source, Is.EqualTo(CaptureSource.Detected));
            Assert.That(root.CaptureDetail.Element.Q<Label>("frame-number").text, Is.EqualTo("Frame 1942"));
            Assert.That(data.GetReport(record), Is.SameAs(report));
        }

        [Test]
        public void EmptyStateIsVisibleUntilFirstCapture()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(5, 30, 1000).IsTruncated = true;
            using var data = new ProfilerInsightDataProvider(source);
            using var root = CreateRoot(data);
            var help = root.Element.Q<HelpBox>("no-records");

            Assert.That(help.text, Is.EqualTo("No records yet. Stutters appear here while the Profiler is recording. " +
                "You can also select a frame and click Analyze Selected Frame."));
            Assert.That(help.messageType, Is.EqualTo(HelpBoxMessageType.Info));
            Assert.That(help.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(root.CaptureDetail.Element.style.display.value, Is.EqualTo(DisplayStyle.None));

            root.SetSelectedFrame(5);
            root.AnalyzeSelectedFrame();

            Assert.That(help.style.display.value, Is.EqualTo(DisplayStyle.None));
            var detail = root.CaptureDetail.Element;
            Assert.That(detail.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(detail.Q<Label>("frame-baseline").text, Is.EqualTo("Baseline -"));
            Assert.That(detail.Q<Label>("frame-delta").text, Is.EqualTo("Delta -"));
            var truncated = detail.Q<Label>("hierarchy-truncated");
            Assert.That(truncated.text, Is.EqualTo("Hierarchy truncated"));
            Assert.That(truncated.style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void EditorLoopMetricIsVisibleOnlyWhenTimeWasExcluded()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(5, 30, 1000, editorLoopMs: 12.3);
            source.AddFrame(6, 20, 1020);
            using var data = new ProfilerInsightDataProvider(source);
            var withExclusion = data.CaptureFrame(5);
            var withoutExclusion = data.CaptureFrame(6);
            using var root = CreateRoot(data);
            var label = root.CaptureDetail.Element.Q<Label>("frame-editor-loop");

            root.CaptureDetail.Bind(withExclusion);
            Assert.That(label.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(label.text, Is.EqualTo("EditorLoop 12.3 ms excluded"));

            root.CaptureDetail.Bind(withoutExclusion);
            Assert.That(label.style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [Test]
        public void AiAnalysisButtonIsDisabledWhenProviderCannotRequestAnalysis()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(5, 30, 1000);
            using var data = new ProfilerInsightDataProvider(source);
            var record = data.CaptureFrame(5);
            using var root = CreateRoot(data);
            var analyze = root.CaptureDetail.Element.Q<ToolbarButton>("analyze");

            Assert.That(analyze.enabledSelf, Is.False);
            Assert.That(analyze.tooltip, Is.EqualTo("AI analysis is not available yet."));
            Assert.DoesNotThrow(() => root.CaptureDetail.RequestAnalysis());
            Assert.That(record.HasAIReport, Is.False);
        }

        [Test]
        public void AnalyzingAnUnreadableFrameKeepsListAndSelection()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(5, 30, 1000);
            using var data = new ProfilerInsightDataProvider(source);
            var record = data.CaptureFrame(5);
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");

            root.SetSelectedFrame(6);
            root.AnalyzeSelectedFrame();

            Assert.That(data.Records.Count, Is.EqualTo(1));
            Assert.That(list.itemsSource.Count, Is.EqualTo(1));
            Assert.That(list.selectedItem, Is.SameAs(record));
            Assert.That(root.CaptureDetail.Element.Q<Label>("frame-number").text, Is.EqualTo("Frame 5"));
        }

        [Test]
        public void LiveRecordsRefreshRowsAndSummaryWhilePreservingSelectionAndDetails()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            list.sortColumnDescriptions.Add(new SortColumnDescription("duration", SortDirection.Descending));
            var selected = (CaptureRecord)list.selectedItem;
            root.CaptureDetail.RequestAnalysis();

            data.AddDetectedFrame(3000, 100);

            Assert.That(list.itemsSource.Count, Is.EqualTo(7));
            Assert.That(list.itemsSource.Cast<CaptureRecord>().Select(record => record.PeakDurationMs), Is.Ordered.Descending);
            Assert.That(list.selectedItem, Is.SameAs(selected));
            Assert.That(root.Element.Q<Label>("session-summary").text, Is.EqualTo("7 stutters"));
            Assert.That(root.CaptureDetail.Element.Q<ToolbarToggle>("analysis-tab").value, Is.True);
        }

        [Test]
        public void FirstLiveRecordIsSelectedAndHidesTheEmptyState()
        {
            var data = new MockInsightDataProvider(withSampleRecords: false);
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var help = root.Element.Q<HelpBox>("no-records");
            Assert.That(list.itemsSource.Count, Is.Zero);
            Assert.That(help.style.display.value, Is.EqualTo(DisplayStyle.Flex));

            var first = data.AddDetectedFrame(50, 55);

            Assert.That(list.selectedItem, Is.SameAs(first));
            Assert.That(help.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.CaptureDetail.Element.Q<Label>("frame-number").text, Is.EqualTo("Frame 50"));
            Assert.That(root.Element.Q<Label>("session-summary").text, Is.EqualTo("1 stutter"));
        }

        [Test]
        public void DisposingTheRootStopsRecordRefreshes()
        {
            var data = new MockInsightDataProvider(withSampleRecords: false);
            var root = CreateRoot(data);
            root.Dispose();

            data.AddDetectedFrame(50, 55);

            Assert.That(root.Element.Q<MultiColumnListView>("capture-list").itemsSource.Count, Is.Zero);
        }

        [Test]
        public void MonitorToggleReflectsTheInjectedValueAndInvokesTheSetter()
        {
            var enabled = false;
            var changes = 0;
            using var root = new InsightRootView(new MockInsightDataProvider(withSampleRecords: false), () => enabled,
                value =>
                {
                    enabled = value;
                    changes++;
                });
            var monitor = root.Element.Q<ToolbarToggle>("monitor");
            Assert.That(monitor.value, Is.False);
            Assert.That(monitor.text, Is.EqualTo("Monitor"));
            Assert.That(monitor.tooltip, Is.EqualTo("Automatically record stutters while the Profiler is recording."));
            Assert.That(changes, Is.Zero);

            // BaseField 只有挂到面板后才派发值变化事件。
            var window = UnityEngine.ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.rootVisualElement.Add(root.Element);
                window.Show();
                Assert.That(monitor.panel, Is.Not.Null);
                monitor.value = true;

                Assert.That(enabled, Is.True);
                Assert.That(changes, Is.EqualTo(1));

                enabled = false;
                root.RefreshControls();
                Assert.That(monitor.value, Is.False);
                Assert.That(changes, Is.EqualTo(1));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [Test]
        public void GoToFrameRefreshesAvailabilityAndRechecksOnClick()
        {
            var data = new MockInsightDataProvider();
            var record = data.Records[0];
            data.FrameAvailability = _ => false;
            using var root = CreateRoot(data);
            var goToFrame = root.CaptureDetail.Element.Q<ToolbarButton>("go-to-frame");
            long? navigatedFrame = null;
            root.GoToFrameRequested += frame => navigatedFrame = frame;
            Assert.That(goToFrame.enabledSelf, Is.False);
            Assert.That(goToFrame.tooltip, Is.EqualTo("This frame is no longer in the Profiler buffer."));

            data.FrameAvailability = candidate => candidate == record;
            root.RefreshControls();
            Assert.That(goToFrame.enabledSelf, Is.True);
            root.CaptureDetail.GoToFrame();
            Assert.That(navigatedFrame, Is.EqualTo(record.PeakFrame));

            navigatedFrame = null;
            data.FrameAvailability = _ => false;
            root.CaptureDetail.GoToFrame();
            Assert.That(navigatedFrame, Is.Null);
            Assert.That(goToFrame.enabledSelf, Is.False);
        }

        [UnityTest]
        public IEnumerator TableHeadersStaySingleLineWithAndWithoutSorting()
        {
            using var root = CreateRoot(new MockInsightDataProvider());
            var captures = root.Element.Q<MultiColumnListView>("capture-list");
            var markers = root.CaptureDetail.Element.Q<MultiColumnListView>("top-markers");
            var hierarchy = root.CaptureDetail.Element.Q<MultiColumnTreeView>("hierarchy");
            var window = ShowInWindow(root);
            try
            {
                yield return Layout();
                var views = new BaseVerticalCollectionView[] { captures, markers, hierarchy };
                foreach (var view in views)
                    Assert.That(HeaderHeight(view), Is.InRange(18f, 21f), view.name);

                captures.sortColumnDescriptions.Add(new SortColumnDescription("frame", SortDirection.Descending));
                markers.sortColumnDescriptions.Add(new SortColumnDescription("self", SortDirection.Descending));
                hierarchy.sortColumnDescriptions.Add(new SortColumnDescription("self-time", SortDirection.Descending));
                yield return Layout();
                foreach (var view in views)
                    Assert.That(HeaderHeight(view), Is.InRange(18f, 21f), view.name);
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator HierarchySortsDisplayedRowsAndKeepsExpansion([Values("overview", "total-time", "self-time")] string column)
        {
            using var root = CreateRoot(new MockInsightDataProvider());
            var hierarchy = root.CaptureDetail.Element.Q<MultiColumnTreeView>("hierarchy");
            var window = ShowInWindow(root);
            try
            {
                yield return Layout();
                var rootId = hierarchy.GetRootIds().Single();
                var expanded = AllIds(hierarchy).Where(hierarchy.IsExpanded).ToArray();
                var before = ColumnTexts(hierarchy, 0);
                Assert.That(before.Count, Is.GreaterThanOrEqualTo(6));

                hierarchy.sortColumnDescriptions.Add(new SortColumnDescription(column, SortDirection.Ascending));
                yield return Layout();

                var texts = ColumnTexts(hierarchy, 0);
                var expected = VisibleNames(hierarchy, hierarchy.GetRootIds(), column).Take(texts.Count).ToList();
                Assert.That(texts, Is.EqualTo(expected));
                Assert.That(texts, Is.Not.EqualTo(before));
                Assert.That(hierarchy.IsExpanded(rootId), Is.True);
                Assert.That(AllIds(hierarchy).Where(hierarchy.IsExpanded), Is.EquivalentTo(expanded));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator TopMarkersSortByColumnAndKeepTheOrderWhenToggling()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var detail = root.CaptureDetail;
            var markers = detail.Element.Q<MultiColumnListView>("top-markers");
            var window = ShowInWindow(root);
            try
            {
                yield return Layout();
                var original = markers.itemsSource.Cast<MarkerDelta>().ToList();
                var all = data.GetAnalysis(data.Records[0]).TopMarkers;
                var sorts = new (string Column, SortDirection Direction, IEnumerable<MarkerDelta> Expected)[]
                {
                    ("self", SortDirection.Descending, all.OrderByDescending(marker => marker.SelfMs)),
                    ("marker", SortDirection.Ascending,
                        all.OrderBy(marker => marker.Name, System.StringComparer.OrdinalIgnoreCase)),
                    ("gc", SortDirection.Descending, all.OrderByDescending(marker => marker.GcAllocBytes))
                };

                foreach (var (column, direction, expected) in sorts)
                {
                    markers.sortColumnDescriptions.Clear();
                    markers.sortColumnDescriptions.Add(new SortColumnDescription(column, direction));
                    yield return Layout();

                    var rows = markers.itemsSource.Cast<MarkerDelta>().ToList();
                    Assert.That(rows, Is.EqualTo(expected.Take(10).ToList()), column);
                    var texts = ColumnTexts(markers, 0);
                    Assert.That(texts.Count, Is.GreaterThanOrEqualTo(3));
                    Assert.That(texts, Is.EqualTo(rows.Select(marker => marker.Name).Take(texts.Count).ToList()), column);

                    detail.ToggleMarkerCount();
                    Assert.That(markers.itemsSource.Cast<MarkerDelta>(), Is.EqualTo(expected.ToList()), column);
                    detail.ToggleMarkerCount();
                }

                markers.sortColumnDescriptions.Clear();
                yield return Layout();
                Assert.That(markers.itemsSource.Cast<MarkerDelta>(), Is.EqualTo(original));
                Assert.That(ColumnTexts(markers, 0), Is.EqualTo(original.Select(marker => marker.Name).Take(ColumnTexts(markers, 0).Count).ToList()));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator TopMarkersKeepTheSortWhenSwitchingRecords()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var markers = root.CaptureDetail.Element.Q<MultiColumnListView>("top-markers");
            var window = ShowInWindow(root);
            try
            {
                yield return Layout();
                markers.sortColumnDescriptions.Add(new SortColumnDescription("calls", SortDirection.Ascending));
                yield return Layout();

                root.CaptureDetail.Bind(data.Records[1]);
                yield return Layout();
                Assert.That(markers.itemsSource.Cast<MarkerDelta>().Select(marker => marker.Calls), Is.Ordered.Ascending);
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator CaptureListSortsByEveryColumn()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var window = ShowInWindow(root);
            try
            {
                root.SetSelectedFrame(2500);
                root.AnalyzeSelectedFrame();
                data.RequestAnalysis(data.Records[1]);
                data.CompleteAnalysis();
                yield return Layout();

                var sorts = new (string Column, SortDirection Direction, int Index, System.Func<CaptureRecord, object> Key)[]
                {
                    ("frame", SortDirection.Descending, 1, record => record.PeakFrame),
                    ("frames", SortDirection.Ascending, 3, record => record.FrameCount),
                    ("source", SortDirection.Descending, 4, record => record.Source),
                    ("ai", SortDirection.Descending, 5, record => record.HasAIReport ? "Done" : string.Empty)
                };

                foreach (var (column, direction, index, key) in sorts)
                {
                    list.sortColumnDescriptions.Clear();
                    list.sortColumnDescriptions.Add(new SortColumnDescription(column, direction));
                    yield return Layout();

                    var records = data.Records.ToList();
                    var expected = (direction == SortDirection.Ascending
                        ? records.OrderBy(key).ThenBy(record => record.Id)
                        : records.OrderByDescending(key).ThenBy(record => record.Id)).ToList();
                    Assert.That(list.itemsSource.Cast<CaptureRecord>(), Is.EqualTo(expected), column);
                    var texts = ColumnTexts(list, index);
                    Assert.That(texts.Count, Is.GreaterThanOrEqualTo(4));
                    Assert.That(texts, Is.EqualTo(CellTexts(column, expected).Take(texts.Count).ToList()), column);
                }
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        private static IEnumerable<string> CellTexts(string column, IEnumerable<CaptureRecord> records)
        {
            return records.Select(record => column switch
            {
                "frame" => record.PeakFrame.ToString(CultureInfo.InvariantCulture),
                "frames" => record.FrameCount.ToString(CultureInfo.InvariantCulture),
                "source" => record.Source == CaptureSource.Manual ? "Manual" : "Auto",
                _ => record.HasAIReport ? "Done" : string.Empty
            });
        }

        private static InsightTestWindow ShowInWindow(InsightRootView root)
        {
            var window = UnityEngine.ScriptableObject.CreateInstance<InsightTestWindow>();
            window.position = new UnityEngine.Rect(100, 100, 1000, 800);
            window.rootVisualElement.Add(root.Element);
            window.Show();
            return window;
        }

        private static IEnumerator Layout()
        {
            for (var i = 0; i < 5; i++)
                yield return null;
        }

        private static float HeaderHeight(VisualElement view)
        {
            return view.Q(className: "unity-multi-column-header").layout.height;
        }

        // 读取界面上实际显示的某一列文字，按从上到下的顺序，忽略视口外的复用行。
        private static List<string> ColumnTexts(VisualElement view, int column)
        {
            var bounds = view.worldBound;
            return view.Query<Label>(className: "insight-cell").ToList()
                .Where(label => label.resolvedStyle.display != DisplayStyle.None && label.worldBound.height > 0 &&
                    label.worldBound.yMin >= bounds.yMin && label.worldBound.yMax <= bounds.yMax + 1)
                .GroupBy(label => UnityEngine.Mathf.Round(label.worldBound.y))
                .OrderBy(group => group.Key)
                .Select(group => group.OrderBy(label => label.worldBound.x).ElementAt(column).text)
                .ToList();
        }

        private static IEnumerable<int> AllIds(BaseTreeView tree)
        {
            var pending = new Stack<int>(tree.GetRootIds().Reverse());
            while (pending.Count > 0)
            {
                var id = pending.Pop();
                yield return id;
                foreach (var child in (tree.viewController.GetChildrenIds(id) ?? Enumerable.Empty<int>()).Reverse())
                    pending.Push(child);
            }
        }

        // 按列的比较规则排序后，依展开状态得到应显示的行名称。
        private static IEnumerable<string> VisibleNames(MultiColumnTreeView tree, IEnumerable<int> ids, string column)
        {
            var nodes = ids.Select(id => (Id: id, Node: tree.GetItemDataForId<SampleNode>(id)));
            var ordered = column switch
            {
                "overview" => nodes.OrderBy(item => item.Node.Name, System.StringComparer.OrdinalIgnoreCase),
                "total-time" => nodes.OrderBy(item => item.Node.TotalMs),
                _ => nodes.OrderBy(item => item.Node.SelfMs)
            };
            foreach (var item in ordered.ThenBy(item => item.Id))
            {
                yield return item.Node.Name;
                if (!tree.IsExpanded(item.Id))
                    continue;
                foreach (var name in VisibleNames(tree, (tree.viewController.GetChildrenIds(item.Id) ?? Enumerable.Empty<int>()), column))
                    yield return name;
            }
        }

        [Test]
        public void ContextMenuOffersDeleteBelowExportAfterASeparator()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var menu = new DropdownMenu();

            root.CaptureList.PopulateMenu(menu, data.Records[0]);

            var items = menu.MenuItems();
            Assert.That(items.Count, Is.EqualTo(3));
            Assert.That(((DropdownMenuAction)items[0]).name, Is.EqualTo("Export as JSON..."));
            Assert.That(items[1], Is.InstanceOf<DropdownMenuSeparator>());
            Assert.That(((DropdownMenuAction)items[2]).name, Is.EqualTo("Delete"));
        }

        [Test]
        public void DeletingARecordWithoutAReportSkipsTheConfirmation()
        {
            var data = new MockInsightDataProvider();
            var confirms = 0;
            using var root = CreateRoot(data);
            root.ConfirmDelete = _ =>
            {
                confirms++;
                return true;
            };
            var record = data.Records[0];

            ExecuteDelete(root, record);

            Assert.That(confirms, Is.Zero);
            Assert.That(data.Records, Has.No.Member(record));
            Assert.That(data.Records.Count, Is.EqualTo(5));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DeletingARecordWithAReportAsksFirstAndHonorsTheAnswer(bool confirmed)
        {
            var data = new MockInsightDataProvider();
            var asked = new List<CaptureRecord>();
            using var root = CreateRoot(data);
            root.ConfirmDelete = record =>
            {
                asked.Add(record);
                return confirmed;
            };
            var record = data.Records.Single(item => item.HasAIReport);

            ExecuteDelete(root, record);

            Assert.That(asked, Is.EqualTo(new[] { record }));
            Assert.That(data.Records.Contains(record), Is.Not.EqualTo(confirmed));
            Assert.That(data.Records.Count, Is.EqualTo(confirmed ? 5 : 6));
        }

        [Test]
        public void DeletingAMiddleRowSelectsTheNextRecordAndSyncsTheDetail()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var next = data.Records[2];
            list.selectedIndex = 1;

            ExecuteDelete(root, data.Records[1]);

            Assert.That(list.itemsSource.Count, Is.EqualTo(5));
            Assert.That(list.selectedIndex, Is.EqualTo(1));
            Assert.That(list.selectedItem, Is.SameAs(next));
            Assert.That(root.CaptureDetail.Element.Q<Label>("frame-number").text, Is.EqualTo("Frame " + next.PeakFrame));
            Assert.That(root.Element.Q<Label>("session-summary").text, Is.EqualTo("5 stutters"));
        }

        [Test]
        public void DeletingTheLastRowSelectsTheNewLastRecord()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var previous = data.Records[4];
            list.selectedIndex = 5;

            ExecuteDelete(root, data.Records[5]);

            Assert.That(list.selectedIndex, Is.EqualTo(4));
            Assert.That(list.selectedItem, Is.SameAs(previous));
            Assert.That(root.CaptureDetail.Element.Q<Label>("frame-number").text, Is.EqualTo("Frame " + previous.PeakFrame));
        }

        [Test]
        public void DeletingTheOnlyRecordHidesTheDetailAndShowsTheEmptyState()
        {
            var data = new MockInsightDataProvider(withSampleRecords: false);
            var only = data.AddDetectedFrame(50, 55);
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            Assert.That(list.selectedItem, Is.SameAs(only));

            ExecuteDelete(root, only);

            Assert.That(list.itemsSource.Count, Is.Zero);
            Assert.That(list.selectedItem, Is.Null);
            Assert.That(root.Element.Q<HelpBox>("no-records").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(root.CaptureDetail.Element.style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [Test]
        public void DeleteKeyDeletesTheSelectedRecord()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var selected = data.Records[3];
            list.selectedIndex = 3;

            using (var other = KeyDownEvent.GetPooled('\0', UnityEngine.KeyCode.A, UnityEngine.EventModifiers.None))
                root.CaptureList.OnKeyDown(other);
            Assert.That(data.Records, Has.Member(selected));

            using (var press = KeyDownEvent.GetPooled('\0', UnityEngine.KeyCode.Delete, UnityEngine.EventModifiers.None))
                root.CaptureList.OnKeyDown(press);

            Assert.That(data.Records, Has.No.Member(selected));
            Assert.That(list.itemsSource.Count, Is.EqualTo(5));
        }

        [UnityTest]
        public IEnumerator DeleteKeyReachesTheListThroughThePanel()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            // 无报告的记录不应弹确认框
            root.ConfirmDelete = _ =>
            {
                Assert.Fail("Unexpected delete confirmation.");
                return false;
            };
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var record = data.Records.First(item => !item.HasAIReport);
            var window = ShowInWindow(root);
            try
            {
                yield return Layout();
                list.selectedIndex = list.itemsSource.IndexOf(record);
                Assert.That(list.selectedItem, Is.SameAs(record));
                var countBefore = list.itemsSource.Count;

                list.Focus();
                yield return null;
                var focused = list.panel.focusController.focusedElement as VisualElement;
                Assert.That(focused, Is.Not.Null);
                Assert.That(focused == list || list.Contains(focused), Is.True);
                using (var press = KeyDownEvent.GetPooled('\0', UnityEngine.KeyCode.Delete, UnityEngine.EventModifiers.None))
                {
                    press.target = focused;
                    focused.SendEvent(press);
                }

                Assert.That(data.Records, Has.No.Member(record));
                Assert.That(list.itemsSource.Count, Is.EqualTo(countBefore - 1));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator RightClickOnARowOffersItsMenuAndSelectsIt()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            root.ConfirmDelete = _ =>
            {
                Assert.Fail("Unexpected delete confirmation.");
                return false;
            };
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var record = data.Records.Skip(2).First(item => !item.HasAIReport);
            var window = ShowInWindow(root);
            try
            {
                yield return Layout();
                list.selectedIndex = 0;
                var cell = list.Query<VisualElement>().Where(element => element.userData == record).First();
                Assert.That(cell, Is.Not.Null);
                var menu = new DropdownMenu();
                var raw = new UnityEngine.Event { type = UnityEngine.EventType.MouseUp, button = 1, mousePosition = cell.worldBound.center };
                using (var trigger = MouseUpEvent.GetPooled(raw))
                {
                    trigger.target = cell;
                    root.CaptureList.BuildContextMenu(menu, trigger);
                }

                var items = menu.MenuItems();
                Assert.That(items.Count, Is.EqualTo(3));
                Assert.That(((DropdownMenuAction)items[0]).name, Is.EqualTo("Export as JSON..."));
                Assert.That(items[1], Is.InstanceOf<DropdownMenuSeparator>());
                Assert.That(((DropdownMenuAction)items[2]).name, Is.EqualTo("Delete"));
                Assert.That(list.selectedItem, Is.SameAs(record));
                Assert.That(root.CaptureDetail.Element.Q<Label>("frame-number").text, Is.EqualTo("Frame " + record.PeakFrame));

                ((DropdownMenuAction)items[2]).Execute();
                Assert.That(data.Records, Has.No.Member(record));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [Test]
        public void RightClickOnEmptyListAreaOffersNoMenu()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            list.selectedIndex = 1;
            var selected = list.selectedItem;
            var menu = new DropdownMenu();
            var raw = new UnityEngine.Event { type = UnityEngine.EventType.MouseUp, button = 1 };
            using (var trigger = MouseUpEvent.GetPooled(raw))
            {
                trigger.target = list;
                root.CaptureList.BuildContextMenu(menu, trigger);
            }

            Assert.That(menu.MenuItems().Count, Is.Zero);
            Assert.That(list.selectedItem, Is.SameAs(selected));
        }

        [Test]
        public void MenuKeyOffersTheMenuForTheSelectedRecord()
        {
            var data = new MockInsightDataProvider();
            using var root = CreateRoot(data);
            root.ConfirmDelete = _ =>
            {
                Assert.Fail("Unexpected delete confirmation.");
                return false;
            };
            var list = root.Element.Q<MultiColumnListView>("capture-list");
            var selected = data.Records.First(item => !item.HasAIReport);
            list.selectedIndex = list.itemsSource.IndexOf(selected);
            var menu = new DropdownMenu();
            using (var trigger = KeyUpEvent.GetPooled('\0', UnityEngine.KeyCode.Menu, UnityEngine.EventModifiers.None))
            {
                trigger.target = list;
                root.CaptureList.BuildContextMenu(menu, trigger);
            }

            var items = menu.MenuItems();
            Assert.That(items.Count, Is.EqualTo(3));
            ((DropdownMenuAction)items[2]).Execute();
            Assert.That(data.Records, Has.No.Member(selected));
        }

        private static void ExecuteDelete(InsightRootView root, CaptureRecord record)
        {
            var menu = new DropdownMenu();
            root.CaptureList.PopulateMenu(menu, record);
            menu.MenuItems().OfType<DropdownMenuAction>().Single(action => action.name == "Delete").Execute();
        }

        private static InsightRootView CreateRoot(IInsightDataProvider data)
        {
            return new InsightRootView(data, () => true, _ => { });
        }
    }
}
