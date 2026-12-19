using System.Collections.Generic;
using Tsui.ProfilerInsight.Models;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal sealed class AIReportView
    {
        private const string PreviewTooltip = "Not available in this preview.";

        public AIReportView(ScrollView element)
        {
            Element = element;
        }

        public ScrollView Element { get; }

        public void Bind(AIAnalysisReport report)
        {
            Element.Clear();
            Element.scrollOffset = Vector2.zero;
            if (report == null)
            {
                Element.Add(new HelpBox("No AI analysis for this frame yet. Click Analyze with AI.", HelpBoxMessageType.Info));
                return;
            }

            var title = AddText(report.Title, true);
            title.name = "report-title";
            AddText(report.Summary);
            AddSection("Evidence", report.Evidence, true);
            AddSection("Inference", new[] { report.Inference });
            AddSection("Suggestions", report.Suggestions, true);
            AddSection("Verification", new[] { report.Verification });

            var actions = new VisualElement();
            actions.AddToClassList("insight-report-actions");
            actions.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = report.ToMarkdown()) { text = "Copy Report" });
            actions.Add(CreateDisabledButton("Export Markdown"));
            actions.Add(CreateDisabledButton("Re-analyze"));
            Element.Add(actions);
        }

        private void AddSection(string title, IEnumerable<string> lines, bool bulletList = false)
        {
            AddText(title, true).AddToClassList("insight-report-heading");
            foreach (var line in lines)
                AddText(bulletList ? $"• {line}" : line);
        }

        private Label AddText(string text, bool bold = false)
        {
            var label = new Label(text);
            label.AddToClassList("insight-report-text");
            if (bold)
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
            Element.Add(label);
            return label;
        }

        private static Button CreateDisabledButton(string text)
        {
            var button = new Button { text = text, tooltip = PreviewTooltip };
            button.SetEnabled(false);
            return button;
        }
    }
}
