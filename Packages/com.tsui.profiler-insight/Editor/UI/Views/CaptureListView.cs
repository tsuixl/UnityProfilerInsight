using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tsui.ProfilerInsight.Models;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal sealed class CaptureListView
    {
        private readonly MultiColumnListView list;
        private readonly List<CaptureRecord> rows;

        public CaptureListView(MultiColumnListView list, IReadOnlyList<CaptureRecord> records)
        {
            this.list = list;
            rows = records.ToList();
            InsightViewLayout.BindCell(list.columns["time"], index => FormatTime(rows[index].TimeSeconds), true);
            InsightViewLayout.BindCell(list.columns["frame"], index => rows[index].PeakFrame.ToString(CultureInfo.InvariantCulture), true);
            InsightViewLayout.BindCell(list.columns["duration"], index => InsightViewLayout.Milliseconds(rows[index].PeakDurationMs), true);
            InsightViewLayout.BindCell(list.columns["frames"], index => rows[index].FrameCount.ToString(CultureInfo.InvariantCulture), true);
            InsightViewLayout.BindCell(list.columns["source"], index => rows[index].Source == CaptureSource.Manual ? "Manual" : "Auto");
            InsightViewLayout.BindCell(list.columns["ai"], index => rows[index].HasAIReport ? "Done" : string.Empty);
            list.itemsSource = rows;
            list.selectionChanged += _ => SelectionChanged?.Invoke(SelectedRecord);
            list.columnSortingChanged += () => RefreshRows(SelectedRecord);
        }

        public CaptureRecord SelectedRecord => list.selectedItem as CaptureRecord;
        public event Action<CaptureRecord> SelectionChanged;

        public void SelectFirst()
        {
            if (rows.Count > 0)
                list.SetSelectionWithoutNotify(new[] { 0 });
        }

        public void Refresh(IReadOnlyList<CaptureRecord> records)
        {
            var selected = SelectedRecord;
            var selectFirst = rows.Count == 0 || selected != null;
            rows.Clear();
            rows.AddRange(records);
            RefreshRows(selected, selectFirst);
        }

        public void Select(CaptureRecord record)
        {
            var index = rows.IndexOf(record);
            if (index < 0)
                return;

            list.SetSelectionWithoutNotify(new[] { index });
            list.ScrollToItem(index);
        }

        public void RefreshReport(CaptureRecord record)
        {
            var index = rows.IndexOf(record);
            if (index >= 0)
                list.RefreshItem(index);
        }

        private void RefreshRows(CaptureRecord selected, bool selectFirst = false)
        {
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

            var index = selected == null ? -1 : rows.IndexOf(selected);
            if (index < 0 && selectFirst && rows.Count > 0)
                index = 0;

            list.SetSelectionWithoutNotify(index >= 0 ? new[] { index } : Array.Empty<int>());
            list.RefreshItems();
        }

        private static string FormatTime(double timeSeconds)
        {
            var tenths = (long)(timeSeconds * 10);
            return FormattableString.Invariant($"{tenths / 600:00}:{tenths / 10 % 60:00}.{tenths % 10}");
        }
    }
}
