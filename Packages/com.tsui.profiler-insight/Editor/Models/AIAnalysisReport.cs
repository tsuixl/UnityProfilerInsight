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

        public string Summary => $"Severity: {Severity}    Confidence: {Confidence}    Frame {FrameIndex.ToString(CultureInfo.InvariantCulture)}";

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
