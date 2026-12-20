using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Tsui.ProfilerInsight.Models;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal sealed class AIReportView
    {
        private Button reanalyze;

        public AIReportView(ScrollView element)
        {
            Element = element;
        }

        public ScrollView Element { get; }

        public void Bind(AIAnalysisReport report, AIAnalysisStatus status, Action cancel, Action<VisualElement> retry)
        {
            reanalyze = null;
            Element.Clear();
            Element.scrollOffset = Vector2.zero;
            if (status.State == AIAnalysisState.Running)
            {
                Element.Add(new HelpBox(status.Message, HelpBoxMessageType.Info));
                var controls = new VisualElement();
                controls.AddToClassList("insight-report-actions");
                controls.Add(new Button(cancel) { name = "cancel-analysis", text = "Cancel" });
                Element.Add(controls);
            }
            else if (status.State == AIAnalysisState.Failed)
                Element.Add(new HelpBox(status.Message, HelpBoxMessageType.Error));

            if (report == null)
            {
                if (status.State == AIAnalysisState.None)
                    Element.Add(new HelpBox("No AI analysis for this frame yet. Click Analyze with AI.", HelpBoxMessageType.Info));
                return;
            }

            var title = AddText(report.Title);
            title.name = "report-title";
            title.AddToClassList("insight-report-title");
            AddText(report.StatusLine);
            if (!string.IsNullOrEmpty(report.Summary))
                AddText(report.Summary, parent: AddSection("Summary"));
            AddText(report.Cause, parent: AddSection("Cause"));
            if (report.UsedSource)
                AddCodeLocations(report.CodeReferences);
            AddSolution(report);

            var actions = new VisualElement();
            actions.AddToClassList("insight-report-actions");
            actions.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = report.ToMarkdown()) { text = "Copy Report" });
            actions.Add(new Button(() => ExportMarkdown(report)) { name = "export-markdown", text = "Export Markdown" });
            var retryButton = new Button { name = "reanalyze", text = "Re-analyze" };
            retryButton.clicked += () => retry?.Invoke(retryButton);
            reanalyze = retryButton;
            actions.Add(reanalyze);
            Element.Add(actions);
        }

        public void SetRetryAvailable(bool enabled, string tooltip)
        {
            if (reanalyze == null)
                return;
            reanalyze.SetEnabled(enabled);
            reanalyze.tooltip = tooltip;
        }

        private VisualElement AddSection(string title, string name = null)
        {
            var section = new VisualElement { name = name };
            Element.Add(section);
            AddText(title, true, section).AddToClassList("insight-report-heading");
            return section;
        }

        private void AddCodeLocations(IReadOnlyList<CodeReference> references)
        {
            var locations = AddSection("Code", "code-locations");
            if (references.Count == 0)
                AddText("No code locations were reported.", parent: locations);

            foreach (var reference in references)
            {
                var item = AddLocation(locations, reference);
                AddText(reference.Note, parent: item);
                var attribution = reference.GetAttribution();
                if (attribution.Length > 0)
                    AddText(attribution, parent: item).AddToClassList("insight-report-trace");
                if (reference.TraceNote.Length > 0)
                    AddText(reference.TraceNote, parent: item).AddToClassList("insight-report-trace");
            }
        }

        private void AddSolution(AIAnalysisReport report)
        {
            var solution = AddSection("Solution", "report-solution");
            for (var index = 0; index < report.Solution.Count; index++)
                AddText(FormattableString.Invariant($"{index + 1}. {report.Solution[index]}"), parent: solution);

            foreach (var reference in report.CodeReferences)
            {
                if (!reference.HasFix)
                    continue;
                var item = AddLocation(solution, reference);
                if (reference.Fix.Length > 0)
                    AddText($"Fix: {reference.Fix}", parent: item).AddToClassList("insight-report-fix");
                if (reference.Code.Length > 0)
                    AddCodeBlock(item, reference.Code);
            }
            AddText($"Verify: {report.Verification}", parent: solution);
        }

        private static VisualElement AddLocation(VisualElement parent, CodeReference reference)
        {
            var path = reference.Location;
            var button = new Button(() => OpenCodeLocation(reference))
            {
                text = path,
                tooltip = path,
                enableRichText = false
            };
            button.AddToClassList("insight-report-location");
            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(ToAssetPath(reference.File), AssetPathToGUIDOptions.OnlyExistingAssets)))
            {
                button.SetEnabled(false);
                button.tooltip = "This file is not available in the project.";
            }

            var item = new VisualElement();
            item.AddToClassList("insight-report-location-item");
            parent.Add(item);
            item.Add(button);
            return item;
        }

        private void AddCodeBlock(VisualElement parent, string code)
        {
            var block = new VisualElement();
            block.AddToClassList("insight-report-code");
            parent.Add(block);

            var copy = new Button(() => EditorGUIUtility.systemCopyBuffer = code) { text = "Copy" };
            copy.AddToClassList("insight-report-code__copy");
            block.Add(copy);

            var label = AddText(code.Replace("\t", "    "), parent: block);
            label.AddToClassList("insight-report-code__text");
            var font = EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") as Font;
            if (font != null)
                label.style.unityFontDefinition = FontDefinition.FromFont(font);
        }

        private const string PackageCachePrefix = "Library/PackageCache/";

        // 包缓存路径对应的资源路径是 Packages/<包名>/...；其余输入与不完整输入原样返回。
        internal static string ToAssetPath(string file)
        {
            if (string.IsNullOrEmpty(file) || !file.StartsWith(PackageCachePrefix, StringComparison.OrdinalIgnoreCase))
                return file;

            var rest = file.Substring(PackageCachePrefix.Length);
            var slash = rest.IndexOf('/');
            if (slash <= 0 || slash == rest.Length - 1)
                return file;

            var directory = rest.Substring(0, slash);
            var at = directory.IndexOf('@');
            var packageName = at < 0 ? directory : directory.Substring(0, at);
            if (packageName.Length == 0)
                return file;
            return "Packages/" + packageName + rest.Substring(slash);
        }

        private static void OpenCodeLocation(CodeReference reference)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(ToAssetPath(reference.File));
            if (asset == null)
                return;
            if (reference.Line == 0)
                AssetDatabase.OpenAsset(asset);
            else
                AssetDatabase.OpenAsset(asset, reference.Line);
        }

        private Label AddText(string text, bool bold = false, VisualElement parent = null)
        {
            var label = new ReportLabel(text);
            label.AddToClassList("insight-report-text");
            if (bold)
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
            (parent ?? Element).Add(label);
            return label;
        }

        internal static string GetSelectedText(string text, int cursorIndex, int selectIndex)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            int start = Mathf.Clamp(Math.Min(cursorIndex, selectIndex), 0, text.Length);
            int end = Mathf.Clamp(Math.Max(cursorIndex, selectIndex), 0, text.Length);
            return text.Substring(start, end - start);
        }

        private sealed class ReportLabel : Label
        {
            public ReportLabel(string text) : base(text)
            {
                enableRichText = false;
                selection.isSelectable = true;
                this.AddManipulator(new ContextualMenuManipulator(BuildCopyMenu));
            }

            private void BuildCopyMenu(ContextualMenuPopulateEvent evt)
            {
                var selectedText = GetSelectedText(text, selection.cursorIndex, selection.selectIndex);
                evt.menu.AppendAction("Copy", _ => EditorGUIUtility.systemCopyBuffer = selectedText,
                    selectedText.Length == 0 ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
                evt.menu.AppendAction("Copy Paragraph", _ => EditorGUIUtility.systemCopyBuffer = text);
            }

            protected override void ExecuteDefaultActionAtTarget(EventBase evt)
            {
                // 菜单由操纵器填充，避免 Unity 再追加一个 Copy 项。
                if (!(evt is ContextualMenuPopulateEvent))
                    base.ExecuteDefaultActionAtTarget(evt);
            }
        }

        private static void ExportMarkdown(AIAnalysisReport report)
        {
            var name = FormattableString.Invariant($"ProfilerInsight-Frame-{report.FrameIndex}");
            var path = EditorUtility.SaveFilePanel("Export Markdown", string.Empty, name, "md");
            if (string.IsNullOrEmpty(path))
                return;
            try
            {
                File.WriteAllText(path, report.ToMarkdown(), new UTF8Encoding(false));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is NotSupportedException)
            {
                EditorUtility.DisplayDialog("Could Not Export Markdown", "Check that the selected file can be written.", "OK");
            }
        }
    }
}
