using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;

namespace Tsui.ProfilerInsight.AI
{
    internal sealed class ProjectSourceAccess
    {
        internal const int DefaultReadLines = 500;
        internal const int MaxReadLines = 2000;
        internal const int MaxSearchMatches = 100;
        private const int MaxReadLineLength = 2000;
        private const int MaxSearchLineLength = 200;
        private const int MaxDirectoryEntries = 1000;
        private const int TextProbeBytes = 8192;
        private const string InvalidPath = "Error: specify a visible path within the project root.";
        private const string NonTextFile = "Error: the source file is not a text file (NUL byte in the file header).";
        private const string PackageCachePath = "Library/PackageCache";
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static readonly string[] DefaultSearchPaths = { "Assets", "Packages", "ProjectSettings", PackageCachePath };
        private static readonly string[] ProjectScriptPaths = { "Assets", "Packages" };
        private static readonly string[] PackageScriptPaths = { PackageCachePath };
        private static readonly HashSet<string> SkippedSearchExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".tga", ".psd", ".exr", ".hdr", ".gif", ".bmp", ".tif", ".tiff",
            ".fbx", ".obj", ".blend", ".dll", ".so", ".dylib", ".exe", ".pdb", ".mdb", ".a", ".lib", ".bundle",
            ".mp3", ".wav", ".ogg", ".aiff", ".mp4", ".mov", ".webm", ".ttf", ".otf", ".zip", ".7z", ".gz",
            ".unitypackage", ".bytes", ".bin", ".raw", ".data", ".snap", ".pinsight"
        };
        private static readonly StringComparison PathComparison = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private readonly string rootPrefix;

        public ProjectSourceAccess(string projectRoot)
        {
            if (string.IsNullOrEmpty(projectRoot) || !Path.IsPathRooted(projectRoot) ||
                (Path.DirectorySeparatorChar == '\\' && (projectRoot.Length < 3 ||
                    (projectRoot[1] == ':' ? projectRoot[2] != '\\' && projectRoot[2] != '/' :
                        !projectRoot.StartsWith(@"\\", StringComparison.Ordinal)))))
                throw new ArgumentException("An absolute project path is required.", nameof(projectRoot));

            var fullPath = Path.GetFullPath(projectRoot);
            var trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            ProjectRoot = trimmed.Length < Path.GetPathRoot(fullPath).Length ? Path.GetPathRoot(fullPath) : trimmed;
            rootPrefix = trimmed + Path.DirectorySeparatorChar;
        }

        public string ProjectRoot { get; }

        public string Search(string query, string path = null, CancellationToken cancellation = default)
        {
            return Execute(() =>
            {
                if (string.IsNullOrWhiteSpace(query) || query.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                    return "Error: specify a non-empty single-line search query.";

                DirectoryInfo directory = null;
                IEnumerable<FileSystemInfo> files;
                if (path == null)
                    files = WalkPaths(DefaultSearchPaths, cancellation);
                else
                {
                    var entry = Resolve(path, cancellation);
                    if (entry == null)
                        return InvalidPath;
                    directory = entry as DirectoryInfo;
                    files = directory == null ? new[] { entry } : Walk(directory, cancellation);
                }

                var result = new StringBuilder();
                var matches = 0;
                foreach (var file in files)
                {
                    try
                    {
                        using var reader = OpenText(file, cancellation, out var error);
                        if (reader == null)
                        {
                            if (path != null && directory == null)
                                return error;
                            continue;
                        }

                        var relative = RelativePath(file);
                        long lineNumber = 0;
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            lineNumber++;
                            if (line.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                            if (matches++ >= MaxSearchMatches)
                                return result.Append("More matches available. Narrow the path or use a more specific query.").ToString();
                            line = line.Trim();
                            result.Append(relative).Append(':').Append(lineNumber.ToString(CultureInfo.InvariantCulture))
                                .Append(": ");
                            AppendLineText(result, line, MaxSearchLineLength);
                            result.Append('\n');
                        }
                    }
                    catch (Exception error) when (IsFileError(error) && (path == null || directory != null))
                    {
                        continue;
                    }
                }

                return matches == 0 ? "No matches found." : result.ToString();
            }, cancellation);
        }

        public string ReadFile(string path, int startLine = 1, int lineCount = DefaultReadLines,
            CancellationToken cancellation = default)
        {
            return Execute(() =>
            {
                if (startLine < 1 || lineCount < 1)
                    return "Error: start_line and line_count must be positive.";
                if (!(Resolve(path, cancellation) is FileInfo file))
                    return InvalidPath;
                using var reader = OpenText(file, cancellation, out var error);
                if (reader == null)
                    return error;

                var page = new StringBuilder();
                var endLine = (long)startLine + Math.Min(lineCount, MaxReadLines) - 1;
                long lineNumber = 0;
                while (true)
                {
                    var isPageLine = lineNumber >= startLine - 1L && lineNumber < endLine;
                    var line = reader.ReadLine(isPageLine ? MaxReadLineLength + 1 : 0);
                    if (line == null)
                        break;
                    lineNumber++;
                    if (!isPageLine)
                        continue;
                    page.Append(lineNumber.ToString(CultureInfo.InvariantCulture)).Append(": ");
                    AppendLineText(page, line, MaxReadLineLength, " … (line truncated)");
                    page.Append('\n');
                }

                if (lineNumber > endLine)
                    page.Append(FormattableString.Invariant($"More lines available. Continue from line {endLine + 1}."));
                return FormattableString.Invariant($"{RelativePath(file)} ({lineNumber} lines)\n") + page;
            }, cancellation);
        }

        public string ListDirectory(string path = null, CancellationToken cancellation = default)
        {
            return Execute(() =>
            {
                if (!(Resolve(string.IsNullOrEmpty(path) ? "." : path, cancellation) is DirectoryInfo directory))
                    return InvalidPath;

                var result = new StringBuilder();
                var count = 0;
                foreach (var entry in VisibleEntries(directory, cancellation))
                {
                    if (count++ >= MaxDirectoryEntries)
                        return result.Append("More entries omitted.").ToString();
                    result.Append(RelativePath(entry));
                    if (entry is DirectoryInfo)
                        result.Append('/');
                    result.Append('\n');
                }
                return count == 0 ? "No visible entries." : result.ToString();
            }, cancellation);
        }

        internal IEnumerable<FileSystemInfo> EnumerateScripts(bool packageCache, CancellationToken cancellation)
        {
            return WalkPaths(packageCache ? PackageScriptPaths : ProjectScriptPaths, cancellation)
                .Where(file => file.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase));
        }

        private IEnumerable<FileSystemInfo> WalkPaths(IEnumerable<string> paths, CancellationToken cancellation)
        {
            foreach (var path in paths)
            {
                DirectoryInfo directory;
                try
                {
                    directory = Resolve(path, cancellation) as DirectoryInfo;
                }
                catch (Exception error) when (IsFileError(error))
                {
                    continue;
                }
                if (directory == null)
                    continue;
                foreach (var file in Walk(directory, cancellation))
                    yield return file;
            }
        }

        internal string RelativePath(FileSystemInfo entry) =>
            entry.FullName.Substring(rootPrefix.Length).Replace(Path.DirectorySeparatorChar, '/');

        internal static SourceTextReader OpenText(FileSystemInfo entry, CancellationToken cancellation, out string error)
        {
            cancellation.ThrowIfCancellationRequested();
            error = "Error: could not read the source file.";
            FileStream stream = null;
            try
            {
                entry.Refresh();
                if (!IsVisible(entry))
                    return null;

                stream = File.OpenRead(entry.FullName);
                var bytes = new byte[TextProbeBytes];
                var offset = 0;
                while (offset < bytes.Length)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var read = stream.Read(bytes, offset, bytes.Length - offset);
                    if (read == 0)
                        break;
                    offset += read;
                }

                var bomLength = offset >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
                if (Array.IndexOf(bytes, (byte)0, 0, offset) >= 0)
                {
                    error = NonTextFile;
                    return null;
                }

                stream.Position = bomLength;
                var reader = new SourceTextReader(stream, cancellation);
                stream = null;
                error = null;
                return reader;
            }
            catch (Exception failure) when (IsFileError(failure))
            {
                return null;
            }
            finally
            {
                stream?.Dispose();
            }
        }

        internal sealed class SourceTextReader : IDisposable
        {
            private readonly StreamReader reader;
            private readonly CancellationToken cancellation;
            private readonly char[] buffer = new char[4096];
            private int offset;
            private int count;
            private bool skipLineFeed;

            public SourceTextReader(Stream stream, CancellationToken cancellation)
            {
                reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false);
                this.cancellation = cancellation;
            }

            public string ReadLine(int maxLength = int.MaxValue)
            {
                cancellation.ThrowIfCancellationRequested();
                StringBuilder line = null;
                var hasText = false;
                while (offset < count || FillBuffer())
                {
                    if (skipLineFeed)
                    {
                        skipLineFeed = false;
                        if (buffer[offset] == '\n')
                        {
                            offset++;
                            continue;
                        }
                    }

                    var start = offset;
                    while (offset < count && buffer[offset] != '\r' && buffer[offset] != '\n')
                        offset++;

                    var length = Math.Min(offset - start, maxLength - (line?.Length ?? 0));
                    if (offset < count)
                    {
                        skipLineFeed = buffer[offset++] == '\r';
                        return line == null ? new string(buffer, start, length) : line.Append(buffer, start, length).ToString();
                    }

                    hasText = true;
                    if (length == 0)
                        continue;
                    line ??= new StringBuilder();
                    line.Append(buffer, start, length);
                }

                return hasText ? line?.ToString() ?? string.Empty : null;
            }

            private bool FillBuffer()
            {
                cancellation.ThrowIfCancellationRequested();
                offset = 0;
                count = reader.Read(buffer, 0, buffer.Length);
                return count != 0;
            }

            public void Dispose() => reader.Dispose();
        }

        private static void AppendLineText(StringBuilder result, string line, int maxLength, string truncation = "")
        {
            var length = Math.Min(line.Length, maxLength);
            if (length < line.Length && char.IsHighSurrogate(line[length - 1]))
                length--;
            result.Append(line, 0, length);
            if (length < line.Length)
                result.Append(truncation);
        }

        internal static void AppendLines(StringBuilder result, IReadOnlyList<string> lines, int start, int count,
            CancellationToken cancellation)
        {
            for (var index = start; index < start + count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                result.Append((index + 1).ToString(CultureInfo.InvariantCulture)).Append(": ").Append(lines[index]).Append('\n');
            }
        }

        internal static bool IsFileError(Exception error) =>
            error is IOException || error is UnauthorizedAccessException || error is SecurityException ||
            error is ArgumentException || error is NotSupportedException;

        private string Execute(Func<string> operation, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            string result;
            try
            {
                result = operation();
            }
            catch (Exception error) when (IsFileError(error))
            {
                result = "Error: the source path could not be accessed.";
            }

            cancellation.ThrowIfCancellationRequested();
            return result;
        }

        internal FileSystemInfo Resolve(string path, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path))
                return null;
            // 模型可能按 Windows 习惯写反斜杠，统一当作分隔符；以 \ 或 \\ 开头的路径替换后仍会被拒绝
            path = path.Replace('\\', '/');
            if (path.StartsWith("/", StringComparison.Ordinal))
                return null;

            var relative = path.TrimEnd('/');
            var offset = 0;
            while (offset + 1 < relative.Length && relative[offset] == '.' && relative[offset + 1] == '/')
                offset += 2;
            relative = relative.Substring(offset);
            var root = new DirectoryInfo(ProjectRoot);
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0)
                return null;
            if (relative == ".")
                return root;

            var segments = relative.Split('/');
            FileSystemInfo entry = root;
            for (var index = 0; index < segments.Length; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                var name = segments[index];
                if (!(entry is DirectoryInfo parent) || !IsValidSegment(name))
                    return null;
                // 使用枚举得到的实际名称，避免 Windows 短文件名绕过目录过滤。
                entry = null;
                foreach (var candidate in parent.EnumerateFileSystemInfos(name))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!candidate.Name.Equals(name, PathComparison))
                        continue;
                    entry = candidate;
                    break;
                }
                if (entry == null || !entry.FullName.StartsWith(rootPrefix, PathComparison) || !IsVisible(entry))
                    return null;
            }

            return entry;
        }

        private static bool IsValidSegment(string name)
        {
            if (name.Length == 0 || name == "." || name == ".." || name.EndsWith(".", StringComparison.Ordinal) ||
                name.EndsWith(" ", StringComparison.Ordinal))
                return false;
            foreach (var character in name)
                if (char.IsControl(character) || "\\/:*?\"<>|".IndexOf(character) >= 0)
                    return false;
            return true;
        }

        private static bool IsVisible(FileSystemInfo entry)
        {
            try
            {
                // 点文件和点目录可能含凭据，读取结果会发送给模型服务商。
                return !entry.Name.StartsWith(".", StringComparison.Ordinal) && IsValidSegment(entry.Name) &&
                    (entry.Attributes & FileAttributes.ReparsePoint) == 0;
            }
            catch (Exception error) when (IsFileError(error))
            {
                return false;
            }
        }

        private static IEnumerable<FileSystemInfo> VisibleEntries(DirectoryInfo directory, CancellationToken cancellation)
        {
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                cancellation.ThrowIfCancellationRequested();
                if (IsVisible(entry))
                    yield return entry;
            }
        }

        private static IEnumerable<FileSystemInfo> Walk(DirectoryInfo root, CancellationToken cancellation)
        {
            var pending = new Queue<DirectoryInfo>();
            pending.Enqueue(root);
            while (pending.Count != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var directory = pending.Dequeue();
                directory.Refresh();
                if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                using var entries = VisibleEntries(directory, cancellation).GetEnumerator();
                while (true)
                {
                    FileSystemInfo entry;
                    try
                    {
                        if (!entries.MoveNext())
                            break;
                        entry = entries.Current;
                    }
                    catch (Exception error) when (IsFileError(error))
                    {
                        break;
                    }

                    if (entry is DirectoryInfo child)
                        pending.Enqueue(child);
                    else if (!SkippedSearchExtensions.Contains(entry.Extension))
                        yield return entry;
                }
            }
        }
    }
}
