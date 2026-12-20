using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace Tsui.ProfilerInsight.AI
{
    internal interface IProjectHistoryAccess
    {
        HistoryEvidence Read(string projectRoot, string relativeFile, int line, TimeSpan timeout, CancellationToken cancellation);
    }

    internal sealed class ProjectHistoryAccess : IProjectHistoryAccess
    {
        private const int ContextRadius = 2;
        private const string NotCommitted = "This file is not committed yet.";
        private const string NoHistory = "No history was found for this line.";
        private const string GitLogFormat = "--format=%x00%h%x00%an%x00%cn%x00%ad%x00%B%x00";
        private static readonly Regex BlameHeader = new Regex(@"^([0-9a-f]{40}|[0-9a-f]{64}) ([0-9]+) ([0-9]+)(?: [0-9]+)?$");
        private static readonly Regex QuotedPathEscape = new Regex(@"\\([0-7]{3}|.)");
        private static readonly Regex PrivateErrorText = new Regex(
            @"(?i)(?:[a-z][a-z0-9+.-]*://|[a-z]:[\\/]|[\\/])[^'""<>]*");
        private static readonly IReadOnlyDictionary<string, string> GitEnvironment = new Dictionary<string, string>
        {
            ["LC_ALL"] = "C",
            ["GIT_OPTIONAL_LOCKS"] = "0",
            ["GIT_TERMINAL_PROMPT"] = "0"
        };
        private readonly ICliProcessRunner runner;

        public ProjectHistoryAccess(ICliProcessRunner runner = null)
        {
            this.runner = runner ?? new CliProcessRunner();
        }

        public HistoryEvidence Read(string projectRoot, string relativeFile, int line, TimeSpan timeout,
            CancellationToken cancellation)
        {
            var elapsed = Stopwatch.StartNew();
            try
            {
                if (!(new ProjectSourceAccess(projectRoot).Resolve(relativeFile, cancellation) is FileInfo target))
                    return new HistoryEvidence("The file no longer exists.");
                if (line <= 0)
                    return new HistoryEvidence("No line number was reported for this file.");

                for (var directory = target.Directory; directory != null; directory = directory.Parent)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var git = Path.Combine(directory.FullName, ".git");
                    if (Directory.Exists(git) || File.Exists(git))
                        return ReadGit(target, directory.FullName, line, Remaining, cancellation);
                    if (Directory.Exists(Path.Combine(directory.FullName, ".svn")))
                        return ReadSvn(target, line, Remaining, cancellation);
                }
                return new HistoryEvidence("This file is not under version control.");
            }
            catch (HistoryCommandException error)
            {
                return new HistoryEvidence(error.Message);
            }
            catch (FileNotFoundException)
            {
                return new HistoryEvidence("The file no longer exists.");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                return new HistoryEvidence("The file history could not be read.");
            }
            catch (Exception error) when (error is FormatException || error is OverflowException || error is XmlException)
            {
                return new HistoryEvidence("The version-control history could not be read.");
            }

            TimeSpan Remaining()
            {
                cancellation.ThrowIfCancellationRequested();
                var remaining = timeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                    throw new TimeoutException();
                return remaining;
            }
        }

        private HistoryEvidence ReadGit(FileInfo target, string repositoryRoot, int line, Func<TimeSpan> remaining,
            CancellationToken cancellation)
        {
            var first = Math.Max(1, line - ContextRadius);
            var code = ReadContext(target, first, line, cancellation);
            if (line - first >= code.Count)
                return new HistoryEvidence(NoHistory);

            var options = new[] { "--no-pager", "--literal-pathspecs", "-c", "core.quotepath=false",
                "-c", "i18n.logOutputEncoding=UTF-8", "-c", "log.showSignature=false" };
            var blame = Run("git", options.Concat(new[] { "blame", "--porcelain", "-w", "-M", "-C", "-L",
                FormattableString.Invariant($"{first},{first + code.Count - 1}"), "--", target.Name }),
                target, remaining, cancellation, GitEnvironment);
            if (blame.ExitCode != 0)
            {
                if (blame.Stderr.StartsWith("fatal: no such path", StringComparison.Ordinal) ||
                    blame.Stderr.StartsWith("fatal: no such ref: HEAD", StringComparison.Ordinal))
                    return new HistoryEvidence(NotCommitted);
                throw Failed("git", blame.Stderr);
            }

            var lines = ReadGitBlame(blame.Stdout);
            if (!lines.TryGetValue(line, out var origin))
                return new HistoryEvidence(NoHistory);
            if (origin.IsUncommitted)
                return new HistoryEvidence("This line has uncommitted local changes.");
            if (string.IsNullOrEmpty(origin.File))
                return new HistoryEvidence("The original file was missing from git blame.");

            // blame 输出的是仓库根相对路径，即使文件位于子目录或最初在其他目录。
            var log = Run("git", options.Concat(new[] { "-C", repositoryRoot, "log", "-L",
                FormattableString.Invariant($"{origin.OriginalLine},{origin.OriginalLine}:{origin.File}"),
                origin.Commit, "-n", "8", GitLogFormat, "--abbrev=12", "--date=short", "--no-notes", "--no-color",
                "--no-ext-diff", "--no-textconv" }),
                target, remaining, cancellation, GitEnvironment);
            if (log.ExitCode != 0)
                throw Failed("git", log.Stderr);
            var changes = ReadGitLog(log.Stdout);
            return MakeEvidence(first, code, lines.Where(pair => !pair.Value.IsUncommitted)
                .ToDictionary(pair => pair.Key, pair => pair.Value.Revision), changes);
        }

        private HistoryEvidence ReadSvn(FileInfo target, int line, Func<TimeSpan> remaining, CancellationToken cancellation)
        {
            // SVN 把 @ 解释为 peg revision 分隔符，末尾的空 peg revision 让文件名中的 @ 保持原样。
            var file = target.Name.IndexOf('@') < 0 ? target.Name : target.Name + "@";
            string Svn(params string[] arguments)
            {
                var result = Run("svn", arguments.Concat(new[] { "--non-interactive", "--", file }),
                    target, remaining, cancellation);
                if (result.ExitCode != 0)
                    throw Failed("svn", result.Stderr);
                return result.Stdout;
            }

            var status = XDocument.Parse(Svn("status", "--xml", "--verbose")).Descendants("wc-status").FirstOrDefault();
            var item = (string)status?.Attribute("item");
            if (item == null || item == "unversioned" || item == "ignored" || item == "added" || item == "none")
                return new HistoryEvidence(NotCommitted);
            var modified = item != "normal" || (string)status?.Attribute("props") == "modified";
            var first = Math.Max(1, line - ContextRadius);
            var code = ReadContext(target, first, line, cancellation);
            if (line - first >= code.Count)
                return new HistoryEvidence(NoHistory);

            var lines = new Dictionary<int, HistoryRevision>();
            foreach (var entry in XDocument.Parse(Svn("blame", "--xml")).Descendants("entry"))
            {
                cancellation.ThrowIfCancellationRequested();
                var number = (int?)entry.Attribute("line-number") ?? 0;
                var commit = entry.Element("commit");
                if (number >= first && number - first < code.Count && commit?.Attribute("revision") != null)
                    lines[number] = ReadSvnRevision(commit);
            }
            if (!lines.TryGetValue(line, out var origin))
                return new HistoryEvidence(NoHistory);

            var log = Svn("log", "--xml", "-l", "8", "-r", origin.Revision.Substring(1) + ":1");
            var revisions = XDocument.Parse(log).Descendants("logentry").Select(ReadSvnRevision).ToList();
            if (!revisions.Any(change => change.Revision == origin.Revision))
                revisions.Insert(0, origin);
            var diffs = new HashSet<string>(new[] { origin.Revision }, StringComparer.Ordinal);
            foreach (var change in revisions.Where(change => change.Revision != origin.Revision).Take(2))
                diffs.Add(change.Revision);
            var changes = revisions.Select(change => diffs.Contains(change.Revision)
                ? new HistoryRevision(change.Revision, change.Author, change.Date, change.Message,
                    diff: Svn("diff", "--internal-diff", "-c", change.Revision.Substring(1)).TrimEnd())
                : change).ToArray();
            return MakeEvidence(first, code, lines, changes, modified);
        }

        private CliProcessResult Run(string executable, IEnumerable<string> arguments, FileInfo target,
            Func<TimeSpan> remaining, CancellationToken cancellation, IReadOnlyDictionary<string, string> environment = null)
        {
            try
            {
                var result = runner.Run(executable, arguments.ToArray(), null, target.DirectoryName, remaining(),
                    cancellation, tolerateInvalidUtf8: true, environment: environment);
                // Unix launcher failures can arrive as stderr rather than a Process.Start exception.
                if (result.ExitCode == 127 || (result.Stdout.Length == 0 &&
                    result.Stderr.StartsWith("Can't exec ", StringComparison.Ordinal) &&
                    result.Stderr.Contains("No such file or directory")))
                    throw NotInstalled(executable);
                return result;
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 2 || error.NativeErrorCode == 3)
            {
                throw NotInstalled(executable);
            }
            catch (Win32Exception)
            {
                throw new HistoryCommandException($"Could not start the {executable} command line.");
            }
            catch (AIProviderException)
            {
                throw new HistoryCommandException($"The {executable} history command exceeded its output limit.");
            }
        }

        private static HistoryCommandException NotInstalled(string executable) =>
            new HistoryCommandException($"{executable} command line was not found.");

        private static HistoryCommandException Failed(string executable, string stderr)
        {
            var firstLine = stderr.TrimStart().Split(new[] { '\r', '\n' }, 2)[0].Trim();
            firstLine = PrivateErrorText.Replace(firstLine, "[redacted]");
            if (firstLine.Length > 500)
                firstLine = firstLine.Substring(0, 500) + "…";
            return new HistoryCommandException($"{executable} history command failed." +
                (firstLine.Length == 0 ? "" : " " + firstLine));
        }

        private static List<string> ReadContext(FileInfo target, int first, int line, CancellationToken cancellation)
        {
            var code = new List<string>();
            using var reader = new StreamReader(target.FullName, new UTF8Encoding(false));
            var last = (long)line + ContextRadius;
            for (var number = 1L; number <= last; number++)
            {
                cancellation.ThrowIfCancellationRequested();
                var text = reader.ReadLine();
                if (text == null)
                    break;
                if (number >= first)
                {
                    const int contextLineLimit = 500;
                    if (text.Length > contextLineLimit)
                    {
                        var length = char.IsHighSurrogate(text[contextLineLimit - 1]) ? contextLineLimit - 1 : contextLineLimit;
                        text = text.Substring(0, length) + "…";
                    }
                    code.Add(text);
                }
            }
            return code;
        }

        private static HistoryEvidence MakeEvidence(int first, IReadOnlyList<string> code,
            IReadOnlyDictionary<int, HistoryRevision> lines, IReadOnlyList<HistoryRevision> changes, bool modified = false)
        {
            var context = new StringBuilder();
            if (modified)
                context.AppendLine("The file has local modifications. Line numbers may differ from the committed version.");
            context.AppendLine("Current lines and their last recorded changes:");
            for (var offset = 0; offset < code.Count; offset++)
            {
                var number = first + offset;
                context.Append(number).Append(": ").AppendLine(code[offset]);
                if (lines.TryGetValue(number, out var change))
                    context.Append("  ").Append(change.Attribution).Append(" | ").AppendLine(change.Message);
            }
            context.Append("Earlier changes and diffs:");
            return new HistoryEvidence(context.ToString(), changes, lines.Values);
        }

        private static Dictionary<int, GitBlameLine> ReadGitBlame(string output)
        {
            var lines = new Dictionary<int, GitBlameLine>();
            var metadata = new Dictionary<string, GitBlameLine>(StringComparer.Ordinal);
            using var reader = new StringReader(output);
            string text;
            while ((text = reader.ReadLine()) != null)
            {
                var header = BlameHeader.Match(text);
                if (!header.Success)
                    continue;
                var commit = header.Groups[1].Value;
                if (!metadata.TryGetValue(commit, out var entry))
                {
                    entry = new GitBlameLine { Commit = commit };
                    metadata.Add(commit, entry);
                }
                while ((text = reader.ReadLine()) != null && !text.StartsWith("\t", StringComparison.Ordinal))
                {
                    if (text.StartsWith("author ", StringComparison.Ordinal)) entry.Author = text.Substring(7);
                    else if (text.StartsWith("committer ", StringComparison.Ordinal)) entry.Committer = text.Substring(10);
                    else if (text.StartsWith("author-time ", StringComparison.Ordinal)) entry.Time = text.Substring(12);
                    else if (text.StartsWith("author-tz ", StringComparison.Ordinal)) entry.TimeZone = text.Substring(10);
                    else if (text.StartsWith("summary ", StringComparison.Ordinal)) entry.Message = text.Substring(8);
                    else if (text.StartsWith("filename ", StringComparison.Ordinal)) entry.File = UnquotePath(text.Substring(9));
                }
                var number = int.Parse(header.Groups[3].Value, CultureInfo.InvariantCulture);
                var original = int.Parse(header.Groups[2].Value, CultureInfo.InvariantCulture);
                lines[number] = entry.AtLine(original);
            }
            return lines;
        }

        private static string UnquotePath(string path)
        {
            if (path.Length < 2 || path[0] != '"' || path[path.Length - 1] != '"')
                return path;
            return QuotedPathEscape.Replace(path.Substring(1, path.Length - 2), match =>
            {
                var escape = match.Groups[1].Value;
                if (escape.Length == 3)
                    return ((char)Convert.ToInt32(escape, 8)).ToString();
                return escape switch
                {
                    "a" => "\a", "b" => "\b", "t" => "\t", "n" => "\n", "v" => "\v",
                    "f" => "\f", "r" => "\r", _ => escape
                };
            });
        }

        private static HistoryRevision[] ReadGitLog(string output)
        {
            var fields = output.Split('\0');
            if (fields.Length % 6 != 1 || !string.IsNullOrWhiteSpace(fields[0]))
                throw new FormatException();
            var changes = new List<HistoryRevision>();
            for (var index = 1; index < fields.Length; index += 6)
                changes.Add(new HistoryRevision(fields[index], fields[index + 1], fields[index + 3], fields[index + 4].TrimEnd(),
                    fields[index + 2], fields[index + 5].Trim()));
            return changes.ToArray();
        }

        private static HistoryRevision ReadSvnRevision(XElement entry)
        {
            var revision = (string)entry.Attribute("revision");
            if (!long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw new FormatException();
            var date = DateTimeOffset.TryParse((string)entry.Element("date"), CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var timestamp) ? Date(timestamp) : "";
            return new HistoryRevision("r" + revision, (string)entry.Element("author") ?? "", date,
                (string)entry.Element("msg") ?? "");
        }

        private static string Date(DateTimeOffset timestamp) => timestamp.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private sealed class GitBlameLine
        {
            public string Commit;
            public string Author;
            public string Committer;
            public string Time;
            public string TimeZone;
            public string Message;
            public string File;
            public int OriginalLine;
            public HistoryRevision Revision;
            public bool IsUncommitted => Commit.All(character => character == '0');

            public GitBlameLine AtLine(int original)
            {
                var line = (GitBlameLine)MemberwiseClone();
                line.OriginalLine = original;
                var date = "";
                if (long.TryParse(Time, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
                {
                    var time = DateTimeOffset.FromUnixTimeSeconds(seconds);
                    if (int.TryParse(TimeZone, NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset))
                        time = time.AddMinutes(offset / 100 * 60 + offset % 100);
                    date = Date(time);
                }
                var location = File == null ? null : FormattableString.Invariant($"{File}:{original}");
                line.Revision = new HistoryRevision(Commit.Substring(0, 12), Author ?? "", date, Message ?? "", Committer,
                    originalLocation: location);
                return line;
            }
        }

        private sealed class HistoryCommandException : Exception
        {
            public HistoryCommandException(string message) : base(message) { }
        }
    }
}
