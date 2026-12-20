using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Tsui.ProfilerInsight.Models
{
    internal sealed class CodeReference
    {
        public CodeReference(string file, int line, string note)
        {
            File = file;
            Line = line;
            Note = note;
        }

        public string File { get; }
        public int Line { get; }
        public string Note { get; }

        internal static string NormalizeFile(string file)
        {
            if (string.IsNullOrWhiteSpace(file))
                return null;
            var path = file.Trim().Replace('\\', '/');
            if (path[0] == '/' || path.IndexOf(':') >= 0)
                return null;
            foreach (var character in path)
                if (char.IsControl(character))
                    return null;

            var names = new List<string>();
            foreach (var name in path.Split('/'))
            {
                if (name == "..")
                    return null;
                if (name.Length != 0 && name != ".")
                    names.Add(name);
            }
            return names.Count == 0 || path.EndsWith("/", StringComparison.Ordinal) ? null : string.Join("/", names);
        }
    }

    internal sealed class AIAnalysisReport
    {
        internal const int MaxCodeReferences = 8;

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
        public bool UsedSource { get; set; }
        public IReadOnlyList<CodeReference> CodeReferences { get; set; } = Array.Empty<CodeReference>();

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
            if (CodeReferences == null || CodeReferences.Count > MaxCodeReferences)
                return "Code references must contain at most 8 entries.";
            foreach (var reference in CodeReferences)
                if (reference == null || string.IsNullOrWhiteSpace(reference.File) ||
                    CodeReference.NormalizeFile(reference.File) != reference.File ||
                    reference.Line < 0 || string.IsNullOrWhiteSpace(reference.Note))
                    return "Code references require a project-relative file, non-negative line number, and note.";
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

            if (UsedSource)
            {
                markdown.Append("\n## Code Locations\n\n");
                if (CodeReferences.Count == 0)
                    markdown.Append("No code locations were reported.\n");
                foreach (var reference in CodeReferences)
                {
                    markdown.Append("- `").Append(reference.File);
                    if (reference.Line != 0)
                        markdown.Append(':').Append(reference.Line.ToString(CultureInfo.InvariantCulture));
                    markdown.Append("` — ").Append(reference.Note).Append('\n');
                }
            }

            markdown.Append("\n## Inference\n\n").Append(Inference).Append("\n\n## Suggestions\n\n");
            foreach (var item in Suggestions)
                markdown.Append("- ").Append(item).Append('\n');

            return markdown.Append("\n## Verification\n\n").Append(Verification).Append('\n').ToString();
        }
    }
}
