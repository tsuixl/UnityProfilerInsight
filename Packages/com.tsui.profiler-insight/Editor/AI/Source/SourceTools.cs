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
        private const string ListSchema = "{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"path\"]," +
            "\"properties\":{\"path\":{\"type\":\"string\"}}}";
        private const string SourceScope = " Only source files under Assets/ and Packages/ can be accessed. " +
            "Use project-relative paths, for example Assets/Scripts/Foo.cs.";

        public static readonly string OpenAIToolsJson = "[" +
            Definition(SearchCode, "Find literal text in source files, optionally within a project-relative path.", SearchSchema) + "," +
            Definition(ReadFile, "Read numbered lines from a project-relative source file. Defaults to 200 lines starting at line 1.", ReadSchema) + "," +
            Definition(ListDirectory, "List visible entries in a project-relative source directory.", ListSchema) + "]";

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
                        Integer(fields, "line_count", 200), cancellation),
                    _ => access.ListDirectory(Text(fields, "path"), cancellation)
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
