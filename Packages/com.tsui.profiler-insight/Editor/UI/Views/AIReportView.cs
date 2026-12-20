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

        public void Bind(AIAnalysisReport report, AIAnalysisStatus status, Action cancel, Action retry)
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
            AddText(report.Summary);
            AddSection("Evidence", report.Evidence, true);
            if (report.UsedSource)
                AddCodeLocations(report.CodeReferences);
            AddSection("Inference", new[] { report.Inference });
            AddSection("Suggestions", report.Suggestions, true);
            AddSection("Verification", new[] { report.Verification });

            var actions = new VisualElement();
            actions.AddToClassList("insight-report-actions");
            actions.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = report.ToMarkdown()) { text = "Copy Report" });
            actions.Add(new Button(() => ExportMarkdown(report)) { name = "export-markdown", text = "Export Markdown" });
            reanalyze = new Button(retry) { name = "reanalyze", text = "Re-analyze" };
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

        private void AddSection(string title, IEnumerable<string> lines, bool bulletList = false)
        {
            AddText(title, true).AddToClassList("insight-report-heading");
            foreach (var line in lines)
                AddText(bulletList ? $"• {line}" : line);
        }

        private void AddCodeLocations(IReadOnlyList<CodeReference> references)
        {
            var locations = new VisualElement { name = "code-locations" };
            Element.Add(locations);
            AddText("Code Locations", true, locations).AddToClassList("insight-report-heading");
            if (references.Count == 0)
                AddText("No code locations were reported.", parent: locations);

            foreach (var reference in references)
            {
                var path = reference.Line == 0 ? reference.File : FormattableString.Invariant($"{reference.File}:{reference.Line}");
                var button = new Button(() => OpenCodeLocation(reference))
                {
                    text = path,
                    tooltip = path,
                    enableRichText = false
                };
                button.AddToClassList("insight-report-location");
                if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(reference.File, AssetPathToGUIDOptions.OnlyExistingAssets)))
                {
                    button.SetEnabled(false);
                    button.tooltip = "This file is not available in the project.";
                }

                locations.Add(button);
                AddText(reference.Note, parent: locations);
            }
        }

        private static void OpenCodeLocation(CodeReference reference)
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(reference.File);
            if (asset == null)
                return;
            if (reference.Line == 0)
                AssetDatabase.OpenAsset(asset);
            else
                AssetDatabase.OpenAsset(asset, reference.Line);
        }

        private Label AddText(string text, bool bold = false, VisualElement parent = null)
        {
            var label = new Label(text) { enableRichText = false };
            label.AddToClassList("insight-report-text");
            if (bold)
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
            (parent ?? Element).Add(label);
            return label;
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
