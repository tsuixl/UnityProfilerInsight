using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tsui.ProfilerInsight.Models
{
    internal sealed class CodeReference
    {
        internal const int MaxCodeLength = 8000;

        public CodeReference(string file, int line, string note, string fix = "", string code = "",
            string author = "", string revision = "", string date = "", string traceNote = "")
        {
            File = file;
            Line = line;
            Note = note;
            Fix = fix ?? string.Empty;
            Code = code ?? string.Empty;
            Author = author ?? string.Empty;
            Revision = revision ?? string.Empty;
            Date = date ?? string.Empty;
            TraceNote = traceNote ?? string.Empty;
        }

        public string File { get; }
        public int Line { get; }
        public string Note { get; }
        public string Fix { get; }
        public string Code { get; }
        public string Author { get; }
        public string Revision { get; }
        public string Date { get; }
        public string TraceNote { get; }

        internal string Location => Line == 0 ? File : FormattableString.Invariant($"{File}:{Line}");
        internal bool HasFix => Fix.Length != 0 || Code.Length != 0;

        internal string GetAttribution()
        {
            if (Author.Length == 0)
                return string.Empty;

            return $"Introduced by {Author}" +
                (Revision.Length == 0 ? string.Empty : $" · {Revision}") +
                (Date.Length == 0 ? string.Empty : $" · {Date}");
        }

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
        public string Summary { get; set; } = string.Empty;
        public string Cause { get; set; }
        public IReadOnlyList<string> Solution { get; set; } = Array.Empty<string>();
        public string Verification { get; set; }
        public string ProviderName { get; set; }
        public string ModelName { get; set; }
        public DateTime GeneratedAtUtc { get; set; }
        public bool UsedSource { get; set; }
        public IReadOnlyList<CodeReference> CodeReferences { get; set; } = Array.Empty<CodeReference>();

        public string StatusLine => $"Severity: {Severity}    Confidence: {Confidence}    Frame {FrameIndex.ToString(CultureInfo.InvariantCulture)}" +
            (string.IsNullOrEmpty(ProviderName) ? string.Empty : $"    {ProviderName} · {ModelName}");

        internal string ValidationError(bool allowEmptySummary = false)
        {
            if (!allowEmptySummary && string.IsNullOrWhiteSpace(Summary))
                return "Summary must contain text.";
            if (string.IsNullOrWhiteSpace(Title) || string.IsNullOrWhiteSpace(Cause) || string.IsNullOrWhiteSpace(Verification))
                return "Title, cause, and verification must each contain text.";
            if (!IsLevel(Severity) || !IsLevel(Confidence))
                return "Severity and confidence must each be low, medium, or high.";
            if (!IsTextList(Solution))
                return "Solution must contain 1 to 8 non-empty strings.";
            if (CodeReferences == null || CodeReferences.Count > MaxCodeReferences)
                return "Code references must contain at most 8 entries.";
            foreach (var reference in CodeReferences)
            {
                if (reference == null || string.IsNullOrWhiteSpace(reference.File) ||
                    CodeReference.NormalizeFile(reference.File) != reference.File ||
                    reference.Line < 0 || string.IsNullOrWhiteSpace(reference.Note))
                    return "Code references require a project-relative file, non-negative line number, and note.";
                if (reference.Fix == null || reference.Code == null || reference.Code.Length > CodeReference.MaxCodeLength)
                    return $"Code references require fix and code strings, and code cannot exceed {CodeReference.MaxCodeLength} characters.";
            }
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
            markdown.Append(StatusLine).Append("\n\n");
            if (!string.IsNullOrEmpty(Summary))
                markdown.Append("## Summary\n\n").Append(Summary).Append("\n\n");
            markdown.Append("## Cause\n\n").Append(Cause).Append('\n');

            if (UsedSource)
            {
                markdown.Append("\n## Code\n");
                if (CodeReferences.Count == 0)
                    markdown.Append("\nNo code locations were reported.\n");
                foreach (var reference in CodeReferences)
                {
                    AppendLocation(markdown, reference);
                    markdown.Append('\n').Append(reference.Note).Append('\n');
                    var attribution = reference.GetAttribution();
                    if (attribution.Length > 0)
                        markdown.Append('\n').Append(attribution).Append('\n');
                    if (reference.TraceNote.Length > 0)
                        markdown.Append('\n').Append(reference.TraceNote).Append('\n');
                }
            }

            markdown.Append("\n## Solution\n\n");
            for (var index = 0; index < Solution.Count; index++)
                markdown.Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append(". ").Append(Solution[index]).Append('\n');

            foreach (var reference in CodeReferences)
            {
                if (!reference.HasFix)
                    continue;
                AppendLocation(markdown, reference);
                if (reference.Fix.Length > 0)
                    markdown.Append("\n**Fix:** ").Append(reference.Fix).Append('\n');
                if (reference.Code.Length > 0)
                    AppendCode(markdown, reference);
            }

            return markdown.Append("\n**Verify:** ").Append(Verification).Append('\n').ToString();
        }

        private static void AppendLocation(StringBuilder markdown, CodeReference reference)
        {
            markdown.Append("\n### `").Append(reference.Location).Append("`\n");
        }

        private static void AppendCode(StringBuilder markdown, CodeReference reference)
        {
            var fenceLength = 3;
            foreach (Match run in Regex.Matches(reference.Code, "`{3,}"))
                fenceLength = Math.Max(fenceLength, run.Length + 1);
            var fence = new string('\u0060', fenceLength);
            var extensionStart = reference.File.LastIndexOf('.');
            var extension = extensionStart >= 0 ? reference.File.Substring(extensionStart).ToLowerInvariant() : string.Empty;
            var language = extension switch
            {
                ".cs" => "csharp",
                ".shader" or ".hlsl" or ".cginc" or ".compute" => "hlsl",
                _ => string.Empty
            };
            markdown.Append('\n').Append(fence).Append(language).Append('\n').Append(reference.Code);
            if (!reference.Code.EndsWith("\n", StringComparison.Ordinal))
                markdown.Append('\n');
            markdown.Append(fence).Append('\n');
        }
    }
}
