using System;
using System.Collections.Generic;
using System.Linq;
using Tsui.ProfilerInsight.Models;
using UnityEngine;

namespace Tsui.ProfilerInsight.AI
{
    internal static class AnalysisReportParser
    {
        internal const int MaxLength = 65536;
        private const string CodeFence = "```";
        internal const string Schema = "{\"type\":\"object\",\"additionalProperties\":false," +
            "\"required\":[\"title\",\"severity\",\"confidence\",\"evidence\",\"inference\",\"suggestions\",\"verification\"]," +
            "\"properties\":{\"title\":{\"type\":\"string\"}," +
            "\"severity\":{\"type\":\"string\",\"enum\":[\"low\",\"medium\",\"high\"]}," +
            "\"confidence\":{\"type\":\"string\",\"enum\":[\"low\",\"medium\",\"high\"]}," +
            "\"evidence\":{\"type\":\"array\",\"minItems\":1,\"maxItems\":8,\"items\":{\"type\":\"string\"}}," +
            "\"inference\":{\"type\":\"string\"}," +
            "\"suggestions\":{\"type\":\"array\",\"minItems\":1,\"maxItems\":8,\"items\":{\"type\":\"string\"}}," +
            "\"verification\":{\"type\":\"string\"}}}";

        private static readonly string[] TextFields = { "title", "severity", "confidence", "inference", "verification" };
        private static readonly string[] ListFields = { "evidence", "suggestions" };

        public static AIAnalysisReport Parse(string text)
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

            if (fields.Count != TextFields.Length + ListFields.Length)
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
                Verification = decoded?.verification
            };
            var error = report.ValidationError();
            if (error != null)
                throw Invalid(error);
            return report;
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
