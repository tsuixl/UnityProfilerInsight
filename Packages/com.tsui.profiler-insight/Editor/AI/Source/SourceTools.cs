using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace Tsui.ProfilerInsight.AI
{
    internal static class SourceTools
    {
        public const string SearchCode = "search_code";
        public const string ReadFile = "read_file";
        public const string ListDirectory = "list_directory";

        private const string SearchSchema = "{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"query\"]," +
            "\"properties\":{\"query\":{\"type\":\"string\"},\"path\":{\"type\":\"string\"}}}";
        private const string ReadSchema = "{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"path\"]," +
            "\"properties\":{\"path\":{\"type\":\"string\"},\"start_line\":{\"type\":\"integer\"},\"line_count\":{\"type\":\"integer\"}}}";
        private const string ListSchema = "{\"type\":\"object\",\"additionalProperties\":false," +
            "\"properties\":{\"path\":{\"type\":\"string\"}}}";
        private const string SourceScope = " Text files anywhere within the project root can be accessed. " +
            "Use project-relative paths, for example Assets/Scripts/Foo.cs.";

        public static readonly string OpenAIToolsJson = "[" +
            Definition(SearchCode, FormattableString.Invariant($"Find literal text in files. If path is omitted, search Assets/, Packages/, ProjectSettings/, and Library/PackageCache/. Returns up to {ProjectSourceAccess.MaxSearchMatches} matches."), SearchSchema) + "," +
            Definition(ReadFile, FormattableString.Invariant($"Read numbered lines from a project-relative text file. Defaults to {ProjectSourceAccess.DefaultReadLines} lines starting at line 1. Returns up to {ProjectSourceAccess.MaxReadLines} lines per call. Use start_line to continue on the next page."), ReadSchema) + "," +
            Definition(ListDirectory, "List visible entries in a project-relative directory. If path is omitted, list the project root.", ListSchema) + "]";

        public static string Execute(ProjectSourceAccess access, string toolName, string argumentsJson, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (access == null)
                return "Error: source access is disabled.";
            if (toolName != SearchCode && toolName != ReadFile && toolName != ListDirectory)
                return "Error: unknown source tool.";

            try
            {
                if (string.IsNullOrWhiteSpace(argumentsJson))
                    throw new FormatException();
                var fields = JsonFields.ReadObject(argumentsJson);
                return toolName switch
                {
                    SearchCode => access.Search(Text(fields, "query"), Text(fields, "path", optional: true), cancellation),
                    ReadFile => access.ReadFile(Text(fields, "path"), Integer(fields, "start_line", 1),
                        Integer(fields, "line_count", ProjectSourceAccess.DefaultReadLines), cancellation),
                    _ => access.ListDirectory(Text(fields, "path", optional: true), cancellation)
                };
            }
            catch (FormatException)
            {
                return "Error: invalid source tool arguments.";
            }
        }

        private static string Definition(string name, string description, string schema) =>
            "{\"type\":\"function\",\"function\":{\"name\":\"" + name + "\",\"description\":" +
            JsonFields.WriteString(description + SourceScope) + ",\"parameters\":" + schema + "}}";

        private static string Text(Dictionary<string, string> fields, string name, bool optional = false)
        {
            fields.TryGetValue(name, out var value);
            if (optional && (value == null || value == "null"))
                return null;
            var text = JsonFields.ReadString(value);
            return optional && string.IsNullOrWhiteSpace(text) ? null : text;
        }

        private static int Integer(Dictionary<string, string> fields, string name, int defaultValue)
        {
            if (!fields.TryGetValue(name, out var value) || value == "null")
                return defaultValue;
            if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
                throw new FormatException();
            return number;
        }
    }
}
