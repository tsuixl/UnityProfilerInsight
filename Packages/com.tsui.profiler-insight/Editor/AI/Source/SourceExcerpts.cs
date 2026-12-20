using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.AI
{
    internal static class SourceExcerpts
    {
        public const int MaxLength = 40000;
        private const int MaxTypes = 5;
        private const int MaxWholeFileLines = 400;
        private const int MaxMethodLines = 150;
        private const int FallbackLines = 80;
        private const string Truncated = "Source excerpts truncated.\n";
        private static readonly Regex Identifier = new Regex(@"^\w+$");
        private static readonly Regex GenericArguments = new Regex(@"<[^<>]*>");
        private static readonly Regex NonCode = new Regex(
            @"//[^\r\n]*|/\*[\s\S]*?\*/|@""(?:""""|[^""])*""|""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\\r\n])*'");

        public static string Build(FrameAnalysis frame, ProjectSourceAccess access, CancellationToken cancellation)
        {
            var hotspots = new List<Hotspot>();
            var types = new HashSet<string>(StringComparer.Ordinal);
            cancellation.ThrowIfCancellationRequested();
            foreach (var marker in frame.TopMarkers.OrderByDescending(marker => marker.DeltaMs))
            {
                cancellation.ThrowIfCancellationRequested();
                if (!TryParseMarker(marker.Name, out var type, out var method) || !types.Add(type))
                    continue;
                hotspots.Add(new Hotspot(marker.Name, type, method));
                if (hotspots.Count == MaxTypes)
                    break;
            }

            if (hotspots.Count == 0)
                return string.Empty;

            try
            {
                var files = access.EnumerateScripts(packageCache: false, cancellation).ToArray();
                LocateByFileName(hotspots, files.Concat(access.EnumerateScripts(packageCache: true, cancellation)), cancellation);
                LocateByContent(hotspots, files, cancellation);

                var result = new StringBuilder();
                var wholeFiles = new HashSet<string>(StringComparer.Ordinal);
                foreach (var hotspot in hotspots)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (hotspot.File == null || wholeFiles.Contains(hotspot.File.FullName))
                        continue;

                    using var reader = ProjectSourceAccess.OpenText(hotspot.File, cancellation, out _);
                    if (reader == null)
                        continue;
                    var lines = new List<string>();
                    string line;
                    while ((line = reader.ReadLine()) != null)
                        lines.Add(line);
                    if (lines.Count == 0)
                        continue;

                    var path = access.RelativePath(hotspot.File);
                    var marker = AnalysisPrompt.MarkerName(hotspot.Marker);
                    if (lines.Count <= MaxWholeFileLines)
                    {
                        var previousLength = result.Length;
                        result.Append(FormattableString.Invariant(
                            $"--- {path} (lines 1-{lines.Count}, whole file) for marker {marker}\n"));
                        ProjectSourceAccess.AppendLines(result, lines, 0, lines.Count, cancellation);
                        if (result.Length <= MaxLength)
                        {
                            wholeFiles.Add(hotspot.File.FullName);
                            continue;
                        }
                        result.Length = previousLength;
                    }

                    var (start, count) = FindMethod(lines, hotspot.Method, cancellation);
                    result.Append(FormattableString.Invariant(
                        $"--- {path} (lines {start + 1}-{start + count}) for marker {marker}\n"));
                    ProjectSourceAccess.AppendLines(result, lines, start, count, cancellation);
                    if (result.Length > MaxLength)
                    {
                        result.Length = MaxLength - Truncated.Length - 1;
                        if (result.Length > 0 && char.IsHighSurrogate(result[result.Length - 1]))
                            result.Length--;
                        result.Append('\n').Append(Truncated);
                        break;
                    }
                }
                return result.ToString();
            }
            catch (Exception error) when (ProjectSourceAccess.IsFileError(error))
            {
                return string.Empty;
            }
        }

        internal static bool TryParseMarker(string marker, out string type, out string method)
        {
            type = method = null;
            var arguments = marker?.IndexOf('(') ?? -1;
            if (arguments <= 0)
                return false;

            var name = marker.Substring(0, arguments).Trim();
            name = name.Substring(name.LastIndexOf('!') + 1);
            // 先移除泛型参数中的命名空间，再按类型与方法分段。
            string simplified;
            do
            {
                simplified = name;
                name = GenericArguments.Replace(name, "");
            }
            while (name.Length < simplified.Length);

            var parts = name.Replace("::", ".").Split('.');
            if (parts.Length < 2)
                return false;

            const char genericArity = '\u0060';
            var outerType = parts[parts.Length - 2].Split('+', '/', genericArity)[0].Trim();
            var methodName = parts[parts.Length - 1].Split(genericArity)[0].Trim();
            if (!Identifier.IsMatch(outerType) || !Identifier.IsMatch(methodName))
                return false;

            type = outerType;
            method = methodName;
            return true;
        }

        private static void LocateByFileName(List<Hotspot> hotspots, IEnumerable<FileSystemInfo> files, CancellationToken cancellation)
        {
            var remaining = hotspots.Count;
            foreach (var file in files)
            {
                cancellation.ThrowIfCancellationRequested();
                var name = Path.GetFileNameWithoutExtension(file.Name);
                foreach (var hotspot in hotspots)
                {
                    if (hotspot.File != null || !name.Equals(hotspot.Type, StringComparison.OrdinalIgnoreCase))
                        continue;
                    hotspot.File = file;
                    if (--remaining == 0)
                        return;
                }
            }
        }

        private static void LocateByContent(List<Hotspot> hotspots, FileSystemInfo[] files, CancellationToken cancellation)
        {
            var unresolved = hotspots.Where(hotspot => hotspot.File == null).ToList();
            foreach (var file in files)
            {
                if (unresolved.Count == 0)
                    break;
                cancellation.ThrowIfCancellationRequested();
                using var reader = ProjectSourceAccess.OpenText(file, cancellation, out _);
                if (reader == null)
                    continue;

                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.IndexOf("class", StringComparison.Ordinal) < 0 &&
                        line.IndexOf("struct", StringComparison.Ordinal) < 0)
                        continue;
                    for (var index = unresolved.Count - 1; index >= 0; index--)
                    {
                        var hotspot = unresolved[index];
                        if (!hotspot.TypeDeclaration.IsMatch(line))
                            continue;
                        hotspot.File = file;
                        unresolved.RemoveAt(index);
                    }
                    if (unresolved.Count == 0)
                        break;
                }
            }
        }

        private static (int Start, int Count) FindMethod(IReadOnlyList<string> lines, string method, CancellationToken cancellation)
        {
            // 保留换行位置，避免字符串和注释中的括号影响声明与方法体定位。
            var code = NonCode.Replace(string.Join("\n", lines), match =>
                new string(match.Value.Select(character => character == '\n' ? '\n' : ' ').ToArray())).Split('\n');
            var declaration = new Regex(@"^\s*(?:[\w.<>?,\[\]]+\s+)+" + Regex.Escape(method) + @"\s*\(");
            for (var index = 0; index < code.Length; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                var line = code[index];
                var match = declaration.Match(line);
                if (!match.Success || line.TrimStart().StartsWith("return ", StringComparison.Ordinal) ||
                    line.TrimStart().StartsWith("await ", StringComparison.Ordinal) ||
                    line.TrimStart().StartsWith("throw ", StringComparison.Ordinal))
                    continue;
                var count = MethodLength(code, index, match.Length - 1, cancellation);
                if (count > 0)
                    return (index, count);
            }

            return (0, Math.Min(FallbackLines, lines.Count));
        }

        private static int MethodLength(string[] lines, int start, int openParenthesis, CancellationToken cancellation)
        {
            var parentheses = 0;
            var braces = 0;
            var hasBody = false;
            var expressionBody = false;
            var end = Math.Min(lines.Length, start + MaxMethodLines);
            for (var index = start; index < end; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                var line = lines[index];
                for (var column = index == start ? openParenthesis : 0; column < line.Length; column++)
                {
                    var character = line[column];
                    if (character == '(')
                        parentheses++;
                    else if (character == ')')
                        parentheses--;
                    if (parentheses > 0 && !hasBody)
                        continue;

                    if (character == '{')
                    {
                        hasBody = true;
                        braces++;
                    }
                    else if (character == '}' && hasBody && --braces == 0 && !expressionBody)
                        return index - start + 1;
                    else if (character == '=' && column + 1 < line.Length && line[column + 1] == '>' && !hasBody)
                        expressionBody = true;
                    else if (character == ';' && braces == 0)
                        return expressionBody ? index - start + 1 : 0;
                }
            }
            return hasBody || expressionBody ? end - start : 0;
        }

        private sealed class Hotspot
        {
            public Hotspot(string marker, string type, string method)
            {
                Marker = marker;
                Type = type;
                Method = method;
                TypeDeclaration = new Regex(@"\b(?:class|struct)\s+" + Regex.Escape(type) + @"\b");
            }

            public string Marker { get; }
            public string Type { get; }
            public string Method { get; }
            public Regex TypeDeclaration { get; }
            public FileSystemInfo File { get; set; }
        }
    }
}
