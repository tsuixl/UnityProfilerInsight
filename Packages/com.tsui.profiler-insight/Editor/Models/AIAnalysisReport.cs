using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Tsui.ProfilerInsight.Models
{
    internal sealed class AIAnalysisReport
    {
        public long FrameIndex { get; set; }
        public string Title { get; set; }
        public string Severity { get; set; }
        public string Confidence { get; set; }
        public IReadOnlyList<string> Evidence { get; set; } = Array.Empty<string>();
        public string Inference { get; set; }
        public IReadOnlyList<string> Suggestions { get; set; } = Array.Empty<string>();
        public string Verification { get; set; }
        public string ProviderName { get; set; }
        public string ModelName { get; set; }
        public DateTime GeneratedAtUtc { get; set; }

        public string Summary => $"Severity: {Severity}    Confidence: {Confidence}    Frame {FrameIndex.ToString(CultureInfo.InvariantCulture)}" +
            (string.IsNullOrEmpty(ProviderName) ? string.Empty : $"    {ProviderName} · {ModelName}");

        internal string ValidationError()
        {
            if (string.IsNullOrWhiteSpace(Title) || string.IsNullOrWhiteSpace(Inference) || string.IsNullOrWhiteSpace(Verification))
                return "Title, inference, and verification must each contain text.";
            if (!IsLevel(Severity) || !IsLevel(Confidence))
                return "Severity and confidence must each be low, medium, or high.";
            if (!IsTextList(Evidence) || !IsTextList(Suggestions))
                return "Evidence and suggestions must each contain 1 to 8 non-empty strings.";
            return null;
        }

        private static bool IsLevel(string value) => value == "low" || value == "medium" || value == "high";

        private static bool IsTextList(IReadOnlyList<string> items)
        {
            if (items == null || items.Count < 1 || items.Count > 8)
                return false;
            foreach (var item in items)
                if (string.IsNullOrWhiteSpace(item))
                    return false;
            return true;
        }

        public string ToMarkdown()
        {
            var markdown = new StringBuilder();
            markdown.Append("# ").Append(Title).Append("\n\n");
            markdown.Append(Summary).Append("\n\n## Evidence\n\n");
            foreach (var item in Evidence)
                markdown.Append("- ").Append(item).Append('\n');

            markdown.Append("\n## Inference\n\n").Append(Inference).Append("\n\n## Suggestions\n\n");
            foreach (var item in Suggestions)
                markdown.Append("- ").Append(item).Append('\n');

            return markdown.Append("\n## Verification\n\n").Append(Verification).Append('\n').ToString();
        }
    }
}
