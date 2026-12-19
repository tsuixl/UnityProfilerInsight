using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tsui.ProfilerInsight.Models;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal sealed class StutterListView
    {
        private readonly MultiColumnListView list;
        private readonly List<StutterEvent> rows;

        public StutterListView(MultiColumnListView list, IReadOnlyList<StutterEvent> events)
        {
            this.list = list;
            rows = events.ToList();
            InsightViewLayout.BindCell(list.columns["time"], index => FormatTime(rows[index].TimeSeconds), true);
            InsightViewLayout.BindCell(list.columns["peak-frame"], index => rows[index].PeakFrame.ToString(CultureInfo.InvariantCulture), true);
            InsightViewLayout.BindCell(list.columns["duration"], index => InsightViewLayout.Milliseconds(rows[index].PeakDurationMs), true);
            InsightViewLayout.BindCell(list.columns["frames"], index => rows[index].FrameCount.ToString(CultureInfo.InvariantCulture), true);
            InsightViewLayout.BindCell(list.columns["ai"], index => rows[index].HasAIReport ? "Done" : string.Empty);
            list.itemsSource = rows;
            list.selectionChanged += _ => SelectionChanged?.Invoke(SelectedEvent);
            list.columnSortingChanged += SortRows;
        }

        public StutterEvent SelectedEvent => list.selectedItem as StutterEvent;
        public event Action<StutterEvent> SelectionChanged;

        public void SelectFirst()
        {
            if (rows.Count > 0)
                list.SetSelectionWithoutNotify(new[] { 0 });
        }

        public void RefreshReport(long frameIndex)
        {
            for (var index = 0; index < rows.Count; index++)
            {
                if (rows[index].PeakFrame == frameIndex)
                    list.RefreshItem(index);
            }
        }

        private void SortRows()
        {
            var selected = SelectedEvent;
            var sortedColumns = list.sortedColumns.ToArray();
            rows.Sort((left, right) =>
            {
                foreach (var sort in sortedColumns)
                {
                    var comparison = sort.column.name == "duration"
                        ? left.PeakDurationMs.CompareTo(right.PeakDurationMs)
                        : left.TimeSeconds.CompareTo(right.TimeSeconds);
                    if (comparison != 0)
                        return sort.direction == SortDirection.Ascending ? comparison : -comparison;
                }

                return left.Id.CompareTo(right.Id);
            });

            if (selected != null)
                list.SetSelectionWithoutNotify(new[] { rows.IndexOf(selected) });
            list.RefreshItems();
        }

        private static string FormatTime(double timeSeconds)
        {
            var time = TimeSpan.FromSeconds(timeSeconds);
            return FormattableString.Invariant($"{(int)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds / 100}");
        }
    }
}
