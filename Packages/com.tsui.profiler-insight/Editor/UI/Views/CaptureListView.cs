using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tsui.ProfilerInsight.Models;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal sealed class CaptureListView
    {
        private readonly MultiColumnListView list;
        private readonly List<CaptureRecord> rows;
        private readonly Func<CaptureRecord, AIAnalysisStatus> analysisStatus;
        private readonly Action<CaptureRecord> exportJson;
        private readonly Action<CaptureRecord> delete;

        public CaptureListView(MultiColumnListView list, IReadOnlyList<CaptureRecord> records, Action<CaptureRecord> exportJson,
            Action<CaptureRecord> delete, Func<CaptureRecord, AIAnalysisStatus> analysisStatus)
        {
            this.list = list;
            this.exportJson = exportJson;
            this.delete = delete;
            this.analysisStatus = analysisStatus;
            rows = records.ToList();
            BindCell("time", record => FormatTime(record.TimeSeconds), true);
            BindCell("frame", record => record.PeakFrame.ToString(CultureInfo.InvariantCulture), true);
            BindCell("duration", record => InsightViewLayout.Milliseconds(record.PeakDurationMs), true);
            BindCell("frames", record => record.FrameCount.ToString(CultureInfo.InvariantCulture), true);
            BindCell("source", record => record.Source == CaptureSource.Manual ? "Manual" : "Auto");
            BindCell("ai", AIText);
            list.itemsSource = rows;
            list.selectionChanged += _ => SelectionChanged?.Invoke(SelectedRecord);
            list.columnSortingChanged += () => RefreshRows(SelectedRecord);
            list.AddManipulator(new ContextualMenuManipulator(evt => BuildContextMenu(evt.menu, evt.triggerEvent)));
            list.RegisterCallback<KeyDownEvent>(OnKeyDown);
        }

        internal void BuildContextMenu(DropdownMenu menu, EventBase trigger)
        {
            // 菜单事件的 target 是列表本身，被点中的单元格要从触发它的鼠标事件上取。
            CaptureRecord record = null;
            for (var element = trigger?.target as VisualElement; element != null && element != list; element = element.parent)
            {
                if (element.userData is CaptureRecord hit)
                {
                    record = hit;
                    break;
                }
            }

            // 键盘菜单键没有点中的行，作用于当前选中的记录。
            if (record == null && !(trigger is IMouseEvent) && !(trigger is IPointerEvent))
                record = SelectedRecord;
            if (record == null)
                return;
            if (record != SelectedRecord)
                list.selectedIndex = rows.IndexOf(record);
            PopulateMenu(menu, record);
        }

        internal void PopulateMenu(DropdownMenu menu, CaptureRecord record)
        {
            menu.AppendAction("Export as JSON...", _ => exportJson(record));
            menu.AppendSeparator();
            menu.AppendAction("Delete", _ => delete(record));
        }

        internal void OnKeyDown(KeyDownEvent evt)
        {
            var record = SelectedRecord;
            if (evt.keyCode != KeyCode.Delete || record == null)
                return;
            delete(record);
            evt.StopPropagation();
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
            var selectedIndex = selected == null ? -1 : rows.IndexOf(selected);
            // 切换会话时仍选第一行，只有同一会话内删除才沿用原位置。
            if (records.Count > 0 && selected != null && records[0].SessionId != selected.SessionId)
                selectedIndex = -1;
            rows.Clear();
            rows.AddRange(records);
            RefreshRows(selected, selectFirst, selectedIndex);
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

        private void BindCell(string name, Func<CaptureRecord, string> format, bool number = false)
        {
            var column = list.columns[name];
            InsightViewLayout.BindCell(column, index => format(rows[index]), number);
            var bindText = column.bindCell;
            column.bindCell = (cell, index) =>
            {
                bindText(cell, index);
                cell.userData = rows[index];
            };
            column.unbindCell = (cell, _) => cell.userData = null;
        }

        private void RefreshRows(CaptureRecord selected, bool selectFirst = false, int previousIndex = -1)
        {
            var sortedColumns = list.sortedColumns.ToArray();
            rows.Sort((left, right) =>
            {
                foreach (var sort in sortedColumns)
                {
                    var comparison = sort.column.name switch
                    {
                        "frame" => left.PeakFrame.CompareTo(right.PeakFrame),
                        "duration" => left.PeakDurationMs.CompareTo(right.PeakDurationMs),
                        "frames" => left.FrameCount.CompareTo(right.FrameCount),
                        "source" => left.Source.CompareTo(right.Source),
                        "ai" => string.CompareOrdinal(AIText(left), AIText(right)),
                        _ => left.TimeSeconds.CompareTo(right.TimeSeconds)
                    };
                    if (comparison != 0)
                        return sort.direction == SortDirection.Ascending ? comparison : -comparison;
                }

                return left.Id.CompareTo(right.Id);
            });

            var index = selected == null ? -1 : rows.IndexOf(selected);
            if (index < 0 && selectFirst && rows.Count > 0)
            {
                // 原选中项消失（删除、切换会话）时选原位置，下标超出则选最后一行。
                index = previousIndex < 0 ? 0 : Math.Min(previousIndex, rows.Count - 1);
            }

            list.SetSelectionWithoutNotify(index >= 0 ? new[] { index } : Array.Empty<int>());
            list.RefreshItems();
        }

        private string AIText(CaptureRecord record)
        {
            return analysisStatus(record).State switch
            {
                AIAnalysisState.Running => "Running",
                AIAnalysisState.Failed => "Failed",
                _ => record.HasAIReport ? "Done" : string.Empty
            };
        }

        private static string FormatTime(double timeSeconds)
        {
            var tenths = (long)(timeSeconds * 10);
            return FormattableString.Invariant($"{tenths / 600:00}:{tenths / 10 % 60:00}.{tenths % 10}");
        }
    }
}
