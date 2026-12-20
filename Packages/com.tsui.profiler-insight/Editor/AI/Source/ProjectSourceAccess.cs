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
        public const string BudgetExhausted = "Error: source access budget exhausted. Write the final report now.";
        private const int MaxOperations = 30;
        private const int MaxReturnedCharacters = 300000;
        private const int MaxScannedFiles = 20000;
        private const int MaxFileBytes = 1024 * 1024;
        private const int MaxSearchMatches = 50;
        private const int MaxDirectoryEntries = 200;
        private const string InvalidPath = "Error: specify a visible path within the project root.";
        private const string NonTextFile = "Error: the source file is not a text file (expected UTF-8 without NUL characters).";
        private const string PackageCachePath = "Library/PackageCache";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly string[] DefaultSearchPaths = { "Assets", "Packages", "ProjectSettings", PackageCachePath };
        private static readonly string[] ProjectScriptPaths = { "Assets", "Packages" };
        private static readonly string[] PackageScriptPaths = { PackageCachePath };
        private static readonly HashSet<string> SkippedSearchExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".meta", ".png", ".jpg", ".jpeg", ".tga", ".psd", ".exr", ".hdr", ".gif", ".bmp", ".tif", ".tiff",
            ".fbx", ".obj", ".blend", ".dll", ".so", ".dylib", ".exe", ".pdb", ".mdb", ".a", ".lib", ".bundle",
            ".mp3", ".wav", ".ogg", ".aiff", ".mp4", ".mov", ".webm", ".ttf", ".otf", ".zip", ".7z", ".gz",
            ".unitypackage", ".bytes", ".bin", ".raw", ".data", ".snap", ".pinsight",
            ".asset", ".prefab", ".unity", ".mat", ".anim", ".controller", ".lighting", ".cubemap",
            ".renderTexture", ".physicMaterial"
        };
        private static readonly StringComparison PathComparison = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private readonly string rootPrefix;
        private readonly object budgetLock = new object();
        private int operations;
        private int returnedCharacters;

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
                var scanned = 0;
                foreach (var file in files)
                {
                    if (scanned++ >= MaxScannedFiles)
                        return result.Append("Search stopped at the 20,000-file scan limit.").ToString();

                    if (!TryReadLines(file, cancellation, out var lines, out var error))
                    {
                        if (path != null && directory == null)
                            return error;
                        continue;
                    }

                    var relative = RelativePath(file);
                    for (var index = 0; index < lines.Count; index++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (lines[index].IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        if (matches++ >= MaxSearchMatches)
                            return result.Append("More matches omitted.").ToString();
                        var line = lines[index].Trim();
                        var length = Math.Min(200, line.Length);
                        if (length < line.Length && char.IsHighSurrogate(line[length - 1]))
                            length--;
                        result.Append(relative).Append(':').Append((index + 1).ToString(CultureInfo.InvariantCulture))
                            .Append(": ").Append(line, 0, length).Append('\n');
                    }
                }

                return matches == 0 ? "No matches found." : result.ToString();
            }, cancellation);
        }

        public string ReadFile(string path, int startLine = 1, int lineCount = 200,
            CancellationToken cancellation = default)
        {
            return Execute(() =>
            {
                if (startLine < 1 || lineCount < 1)
                    return "Error: start_line and line_count must be positive.";
                if (!(Resolve(path, cancellation) is FileInfo file))
                    return InvalidPath;
                if (!TryReadLines(file, cancellation, out var lines, out var error))
                    return error;

                var result = new StringBuilder().Append(RelativePath(file)).Append(" (")
                    .Append(lines.Count.ToString(CultureInfo.InvariantCulture)).Append(" lines)\n");
                var first = startLine - 1;
                if (first < lines.Count)
                    AppendLines(result, lines, first, Math.Min(400, Math.Min(lineCount, lines.Count - first)), cancellation);
                return result.ToString();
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
                .Where(file => file.Extension.Equals(".cs", StringComparison.OrdinalIgnoreCase)).Take(MaxScannedFiles);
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

        internal static bool TryReadLines(FileSystemInfo entry, CancellationToken cancellation,
            out List<string> lines, out string error)
        {
            cancellation.ThrowIfCancellationRequested();
            lines = null;
            error = "Error: could not read the source file.";
            try
            {
                // 读取前重新检查文件属性，且即使文件在读取中增长也保持字节上限。
                entry.Refresh();
                if (!IsVisible(entry))
                    return false;

                using var stream = File.OpenRead(entry.FullName);
                var length = stream.Length;
                if (length > MaxFileBytes)
                {
                    error = "Error: source files larger than 1 MB cannot be read.";
                    return false;
                }

                var bytes = new byte[(int)length];
                var offset = 0;
                while (offset < bytes.Length)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var read = stream.Read(bytes, offset, Math.Min(8192, bytes.Length - offset));
                    if (read == 0)
                        break;
                    offset += read;
                }
                if (stream.ReadByte() != -1)
                {
                    error = "Error: the source file grew while being read.";
                    return false;
                }

                var bom = offset >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
                var text = Utf8.GetString(bytes, bom, offset - bom);
                if (text.IndexOf('\0') >= 0)
                {
                    error = NonTextFile;
                    return false;
                }
                using var reader = new StringReader(text);
                lines = new List<string>();
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    cancellation.ThrowIfCancellationRequested();
                    lines.Add(line);
                }
                error = null;
                return true;
            }
            catch (DecoderFallbackException)
            {
                error = NonTextFile;
                return false;
            }
            catch (Exception failure) when (IsFileError(failure))
            {
                return false;
            }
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
            lock (budgetLock)
            {
                cancellation.ThrowIfCancellationRequested();
                if (operations >= MaxOperations || returnedCharacters >= MaxReturnedCharacters)
                    return BudgetExhausted;
                operations++;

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
                if (result.Length > MaxReturnedCharacters - returnedCharacters)
                {
                    returnedCharacters = MaxReturnedCharacters;
                    return BudgetExhausted;
                }
                returnedCharacters += result.Length;
                return result;
            }
        }

        private FileSystemInfo Resolve(string path, CancellationToken cancellation)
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
                if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    directory.Name.EndsWith("~", StringComparison.Ordinal))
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
