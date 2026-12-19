using System.Linq;
using NUnit.Framework;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Preview;
using Tsui.ProfilerInsight.UI.Views;
using UnityEditor;
using UnityEditor.UIElements;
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

            InsightRootView root = null;
            Assert.DoesNotThrow(() => root = new InsightRootView(new MockInsightDataProvider()));
            Assert.That(root.Element, Is.Not.InstanceOf<HelpBox>());
            Assert.That(root.Element.Q<MultiColumnListView>("stutter-list").columns.Count, Is.EqualTo(5));
            Assert.That(root.Element.Query<MultiColumnTreeView>("hierarchy").ToList().Count, Is.EqualTo(2));
        }

        [Test]
        public void StutterListBindsFirstEventAndDetailsShowFullHierarchy()
        {
            var data = new MockInsightDataProvider();
            var root = new InsightRootView(data);
            var stutterList = root.Element.Q<MultiColumnListView>("stutter-list");
            Assert.That(stutterList.itemsSource.Count, Is.EqualTo(data.Events.Count));
            Assert.That(stutterList.selectedItem, Is.SameAs(data.Events[0]));

            var detail = root.StutterDetail;
            var markers = detail.Element.Q<MultiColumnListView>("top-markers");
            var hierarchy = detail.Element.Q<MultiColumnTreeView>("hierarchy");
            var analysis = data.GetEventAnalysis(data.Events[0]);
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
        public void RequestingAnalysisShowsAndRemembersReport()
        {
            var data = new MockInsightDataProvider();
            var root = new InsightRootView(data);
            var detail = root.StutterDetail;
            var reportView = detail.Element.Q<ScrollView>("report-view");
            var stutter = data.Events[0];
            Assert.That(stutter.HasAIReport, Is.False);
            Assert.That(reportView.Q<HelpBox>().text, Is.EqualTo("No AI analysis for this frame yet. Click Analyze with AI."));

            detail.RequestAnalysis();

            var report = data.GetReport(stutter.PeakFrame);
            Assert.That(detail.Element.Q<ToolbarToggle>("analysis-tab").value, Is.True);
            Assert.That(reportView.Q<Label>("report-title").text, Is.EqualTo(report.Title));
            Assert.That(stutter.HasAIReport, Is.True);
        }

        [Test]
        public void MockTopMarkersAreOrderedByDescendingDelta()
        {
            var data = new MockInsightDataProvider();
            var frames = data.Events.Select(data.GetEventAnalysis).Append(data.GetFrameAnalysis(long.MaxValue));
            foreach (var frame in frames)
            {
                Assert.That(frame.TopMarkers.Count, Is.GreaterThanOrEqualTo(20));
                Assert.That(frame.TopMarkers.Select(marker => marker.DeltaMs), Is.Ordered.Descending);
            }
        }
    }
}
