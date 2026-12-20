using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tsui.ProfilerInsight.Models;
using UnityEngine;

namespace Tsui.ProfilerInsight.AI
{
    internal static class AnalysisReportParser
    {
        internal const int MaxLength = 65536;
        private const string CodeFence = "```";
        private const string SchemaStart = "{\"type\":\"object\",\"additionalProperties\":false," +
            "\"required\":[\"title\",\"severity\",\"confidence\",\"evidence\",\"inference\",\"suggestions\",\"verification\"";
        private const string ReportProperties = "],\"properties\":{\"title\":{\"type\":\"string\"}," +
            "\"severity\":{\"type\":\"string\",\"enum\":[\"low\",\"medium\",\"high\"]}," +
            "\"confidence\":{\"type\":\"string\",\"enum\":[\"low\",\"medium\",\"high\"]}," +
            "\"evidence\":{\"type\":\"array\",\"minItems\":1,\"maxItems\":8,\"items\":{\"type\":\"string\"}}," +
            "\"inference\":{\"type\":\"string\"}," +
            "\"suggestions\":{\"type\":\"array\",\"minItems\":1,\"maxItems\":8,\"items\":{\"type\":\"string\"}}," +
            "\"verification\":{\"type\":\"string\"}";
        internal const string Schema = SchemaStart + ReportProperties + "}}";
        internal const string SourceSchema = SchemaStart + ",\"codeReferences\"" + ReportProperties +
            ",\"codeReferences\":{\"type\":\"array\",\"minItems\":0,\"maxItems\":8,\"items\":{" +
            "\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"file\",\"line\",\"note\"]," +
            "\"properties\":{\"file\":{\"type\":\"string\"},\"line\":{\"type\":\"integer\"},\"note\":{\"type\":\"string\"}}}}}}";

        private static readonly string[] TextFields = { "title", "severity", "confidence", "inference", "verification" };
        private static readonly string[] ListFields = { "evidence", "suggestions" };

        public static string GetSchema(bool sourceAllowed) => sourceAllowed ? SourceSchema : Schema;

        public static AIAnalysisReport Parse(string text, bool allowCodeReferences = true)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw Invalid("The response was empty.");
            if (text.Length > MaxLength)
                throw Invalid("The response exceeded the report size limit.");

            var json = text.Trim().TrimStart('\uFEFF').TrimStart();
            if (json.StartsWith(CodeFence, StringComparison.Ordinal) && json.EndsWith(CodeFence, StringComparison.Ordinal))
            {
                var lineEnd = json.IndexOf('\n');
                if (lineEnd >= 3 && lineEnd < json.Length - 3)
                {
                    var language = json.Substring(3, lineEnd - 3).Trim();
                    if (language.Length == 0 || language.Equals("json", StringComparison.OrdinalIgnoreCase))
                        json = json.Substring(lineEnd + 1, json.Length - 4 - lineEnd).Trim();
                }
            }

            Dictionary<string, string> fields;
            try
            {
                fields = JsonFields.ReadObject(json);
            }
            catch (FormatException)
            {
                throw Invalid("Expected a valid JSON object.");
            }

            foreach (var name in TextFields)
                if (!fields.TryGetValue(name, out var textValue) || textValue[0] != '"')
                    throw Invalid($"'{name}' must be a non-empty string.");
            foreach (var name in ListFields)
            {
                if (!fields.TryGetValue(name, out var listValue) || listValue[0] != '[')
                    throw Invalid($"'{name}' must contain 1 to 8 strings.");
                var items = JsonFields.ReadArray(listValue);
                if (items.Count < 1 || items.Count > 8 || items.Any(item => item[0] != '"'))
                    throw Invalid($"'{name}' must contain 1 to 8 strings.");
            }

            var hasReferences = allowCodeReferences && fields.TryGetValue("codeReferences", out _);
            if (fields.Count != TextFields.Length + ListFields.Length + (hasReferences ? 1 : 0))
                throw Invalid("The response contained unexpected fields.");

            ReportFields decoded;
            try
            {
                decoded = JsonUtility.FromJson<ReportFields>(json);
            }
            catch (ArgumentException)
            {
                throw Invalid("Could not read the report JSON.");
            }

            var report = new AIAnalysisReport
            {
                Title = decoded?.title,
                Severity = decoded?.severity,
                Confidence = decoded?.confidence,
                Evidence = decoded?.evidence,
                Inference = decoded?.inference,
                Suggestions = decoded?.suggestions,
                Verification = decoded?.verification,
                CodeReferences = hasReferences ? ReadCodeReferences(fields["codeReferences"]) : Array.Empty<CodeReference>()
            };
            var error = report.ValidationError();
            if (error != null)
                throw Invalid(error);
            return report;
        }

        private static IReadOnlyList<CodeReference> ReadCodeReferences(string json)
        {
            if (json[0] != '[')
                throw Invalid("'codeReferences' must be an array.");

            var references = new List<CodeReference>();
            foreach (var entry in JsonFields.ReadArray(json))
            {
                if (entry[0] != '{')
                    continue;
                try
                {
                    var fields = JsonFields.ReadObject(entry);
                    if (fields.Count != 3 || !fields.TryGetValue("file", out var rawFile) ||
                        !fields.TryGetValue("line", out var rawLine) || !fields.TryGetValue("note", out var rawNote) ||
                        !int.TryParse(rawLine, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var line))
                        continue;
                    var file = CodeReference.NormalizeFile(JsonFields.ReadString(rawFile));
                    var note = JsonFields.ReadString(rawNote).Trim();
                    if (file == null || note.Length == 0)
                        continue;
                    references.Add(new CodeReference(file, Math.Max(0, line), note));
                    if (references.Count == AIAnalysisReport.MaxCodeReferences)
                        break;
                }
                catch (FormatException)
                {
                    // 略过无效定位，保留报告中的其他有效内容。
                }
            }
            return references.AsReadOnly();
        }

        private static AIProviderException Invalid(string reason)
        {
            return new AIProviderException($"Invalid AI report. {reason}");
        }

        [Serializable]
        private sealed class ReportFields
        {
            public string title;
            public string severity;
            public string confidence;
            public string[] evidence;
            public string inference;
            public string[] suggestions;
            public string verification;
        }
    }
}
