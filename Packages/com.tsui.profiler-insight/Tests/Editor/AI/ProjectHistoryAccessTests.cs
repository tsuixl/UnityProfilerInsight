using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;

namespace Tsui.ProfilerInsight.Tests.AI
{
    internal sealed class ProjectHistoryAccessTests
    {
        private const string RelativeFile = "Assets/Example.cs";
        private const string Hash = "abcdefabcdef1234567890abcdef1234567890ab";
        private const string Revision = "abcdefabcdef";
        private const string EarlierRevision = "123456123456";
        private string root;
        private string project;
        private string file;

        [SetUp]
        public void SetUp()
        {
            root = HistoryTestRepository.CreateDirectory();
            project = Path.Combine(root, "Project");
            file = Path.Combine(project, RelativeFile);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "class Example\n{\n    void Slow() { Work(); }\n}\n");
        }

        [TearDown]
        public void TearDown() => HistoryTestRepository.DeleteDirectory(root);

        [Test]
        public void UsesGitMetadataAndOriginalPathFromTheFileDirectory()
        {
            File.WriteAllText(Path.Combine(root, ".git"), "gitdir: fixture");
            var fake = new HistoryRunner
            {
                Execute = (executable, arguments) =>
                {
                    Assert.That(executable, Is.EqualTo("git"));
                    if (arguments.Contains("blame"))
                    {
                        Assert.That(arguments, Does.Contain("--porcelain").And.Contain("1,4").And.Contain("Example.cs"));
                        return new CliProcessResult(0, Blame(Hash));
                    }
                    Assert.That(arguments, Does.Contain("-C").And.Contain(root).And.Contain("17,17:Old Folder/Former.cs")
                        .And.Contain(Hash).And.Contain("--date=short"));
                    return new CliProcessResult(0, Log(Revision, "Vera Vector", "Introduced Work()", "+Work();") +
                        Log(EarlierRevision, "Remy Render", "Initial version\n\nMessage body", "-Cheap();"));
                }
            };

            var evidence = Read(fake);
            var text = evidence.Render(HistoryEvidence.LocationLimit);

            Assert.That(fake.Calls, Is.EqualTo(2));
            Assert.That(fake.Directory, Is.EqualTo(Path.GetDirectoryName(file)));
            Assert.That(fake.Lenient, Is.True);
            Assert.That(fake.Environment["GIT_TERMINAL_PROMPT"], Is.EqualTo("0"));
            Assert.That(evidence.Revisions[Revision].Author, Is.EqualTo("Vera Vector"));
            Assert.That(evidence.Revisions[Revision].Date, Is.EqualTo("2026-04-02"));
            Assert.That(text, Does.Contain("3:     void Slow() { Work(); }").And.Contain("Committer: Perry Proxy")
                .And.Contain("Original location: Old Folder/Former.cs:17")
                .And.Contain("Initial version\n\nMessage body").And.Contain("-Cheap();").And.Contain("+Work();"));
        }

        [Test]
        public void UsesNearestSvnAndReadsStatusBlameLogAndThreeDiffs()
        {
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            Directory.CreateDirectory(Path.Combine(project, ".svn"));
            var diffs = new List<string>();
            var fake = new HistoryRunner
            {
                Execute = (executable, args) =>
                {
                    Assert.That(executable, Is.EqualTo("svn"));
                    Assert.That(args, Does.Contain("--non-interactive").And.Contain("Example.cs"));
                    switch (args[0])
                    {
                        case "status":
                            return new CliProcessResult(0, "<status><target><entry><wc-status item='modified'/></entry></target></status>");
                        case "blame":
                            return new CliProcessResult(0, "<blame><target><entry line-number='3'><commit revision='8'>" +
                                "<author>Vera Vector</author><date>2026-04-02T03:00:00Z</date></commit></entry></target></blame>");
                        case "log":
                            Assert.That(args, Does.Contain("8:1").And.Contain("-l").And.Contain("8"));
                            return new CliProcessResult(0, "<log>" + SvnEntry(8) + SvnEntry(6) + SvnEntry(4) + SvnEntry(2) + "</log>");
                        case "diff":
                            diffs.Add(args[3]);
                            return new CliProcessResult(0, "+Patch " + args[3]);
                        default:
                            throw new InvalidOperationException();
                    }
                }
            };

            var evidence = Read(fake);
            var text = evidence.Render(HistoryEvidence.LocationLimit);

            Assert.That(diffs, Is.EqualTo(new[] { "8", "6", "4" }));
            Assert.That(evidence.Revisions.Keys, Is.EquivalentTo(new[] { "r8", "r6", "r4", "r2" }));
            Assert.That(evidence.Revisions["r8"].Date, Is.EqualTo("2026-04-02"));
            Assert.That(text, Does.Contain("local modifications").And.Contain("Message 2").And.Contain("+Patch 4")
                .And.Not.Contain("+Patch 2"));
        }

        [TestCase("git", "uncommitted", "This line has uncommitted local changes.")]
        [TestCase("git", "untracked", "This file is not committed yet.")]
        [TestCase("git", "missing", "git command line was not found.")]
        [TestCase("git", "failure", "git history command failed. fatal: repository data is unavailable")]
        [TestCase("svn", "untracked", "This file is not committed yet.")]
        [TestCase("svn", "missing", "svn command line was not found.")]
        [TestCase("svn", "failure", "svn history command failed. svn: E170013: Unable to connect to '[redacted]'")]
        public void ExplainsHistoryFailures(string executable, string scenario, string reason)
        {
            Directory.CreateDirectory(Path.Combine(root, "." + executable));
            var fake = new HistoryRunner
            {
                Execute = (_, args) =>
                {
                    if (scenario == "missing")
                        throw new Win32Exception(2);
                    if (executable == "git")
                    {
                        if (scenario == "uncommitted")
                            return new CliProcessResult(0, Blame(new string('0', 40)));
                        return new CliProcessResult(128, stderr: scenario == "untracked" ? "fatal: no such path 'Example.cs' in HEAD"
                            : "fatal: repository data is unavailable");
                    }
                    if (args[0] == "status")
                    {
                        var status = scenario == "untracked" ? "unversioned" : "normal";
                        return new CliProcessResult(0, $"<status><target><entry><wc-status item='{status}'/></entry></target></status>");
                    }
                    return new CliProcessResult(1, stderr: "svn: E170013: Unable to connect to 'https://server.invalid/repo'\r\nSecond line");
                }
            };

            Assert.That(Read(fake).Reason, Is.EqualTo(reason));
        }

        [Test]
        public void ExplainsAnUnversionedFileAndRejectsEscapingPathsBeforeRunningCommands()
        {
            var fake = new HistoryRunner();
            Assert.That(Read(fake).Reason, Is.EqualTo("This file is not under version control."));
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            File.WriteAllText(Path.Combine(root, "Outside.cs"), "outside");
            foreach (var path in new[] { "../Outside.cs", file, "Assets/Missing.cs" })
                Assert.That(Read(fake, path).Reason, Is.EqualTo("The file no longer exists."));
            Assert.That(fake.Calls, Is.Zero);
        }

        [Test]
        public void TruncatesDiffsWithoutDroppingMetadata()
        {
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            var fake = new HistoryRunner
            {
                Execute = (_, args) => args.Contains("blame")
                    ? new CliProcessResult(0, Blame(Hash))
                    : new CliProcessResult(0, Log(Revision, "Vera Vector", "Long difference\n\nMessage body", new string('d', 25000)) +
                        Log(EarlierRevision, "Remy Render", "Older change", "+Other"))
            };
            var evidence = Read(fake);
            var text = evidence.Render(HistoryEvidence.LocationLimit);

            Assert.That(text.Length, Is.LessThanOrEqualTo(HistoryEvidence.LocationLimit));
            Assert.That(text, Does.Contain(HistoryEvidence.TruncatedDiff).And.Contain(EarlierRevision)
                .And.Contain("Remy Render").And.Contain("2026-04-02").And.Contain("Message body").And.Contain("Older change"));
        }

        [Test]
        public void RealGitReadsLineHistoryAcrossFormattingAndInvalidUtf8()
        {
            var repository = new HistoryTestRepository(root);
            repository.Require("git");
            repository.Git("init");
            File.WriteAllText(file, "void Work() { Cheap(); }\n");
            repository.Git("add", ".");
            repository.GitCommit("Remy Render", "Initial code");
            File.WriteAllBytes(file, System.Text.Encoding.ASCII.GetBytes("void Work() { Expensive(); } // ")
                .Concat(new byte[] { 0xff, 0x0a }).ToArray());
            repository.Git("add", ".");
            repository.GitCommit("Vera Vector", "Introduce expensive work");
            File.WriteAllBytes(file, new byte[] { 0x20, 0x20 }.Concat(File.ReadAllBytes(file)).ToArray());
            repository.Git("add", ".");
            repository.GitCommit("Finn Format", "Indent the method");

            var evidence = new ProjectHistoryAccess().Read(project, RelativeFile, 1, TimeSpan.FromSeconds(20), CancellationToken.None);

            Assert.That(evidence.Reason, Is.Null);
            var text = evidence.Render(HistoryEvidence.LocationLimit);
            Assert.That(text, Does.Contain("Introduce expensive work").And.Contain("Initial code")
                .And.Contain("Vera Vector").And.Contain("-void Work() { Cheap(); }").And.Contain("\ufffd")
                .And.Not.Contain("Finn Format"));
        }

        [Test]
        public void RealSvnReadsCommittedFileRevisionsAndDiffs()
        {
            var repository = new HistoryTestRepository(root);
            repository.Require("svn");
            repository.Require("svnadmin");
            var svnRoot = Path.Combine(root, "repository");
            repository.Run("svnadmin", "create", svnRoot);
            repository.Run("svn", "checkout", "--non-interactive", new Uri(svnRoot).AbsoluteUri, project);
            var svn = new HistoryTestRepository(project);
            File.WriteAllText(file, "void Work() { Cheap(); }\n");
            svn.Run("svn", "add", "--non-interactive", "Assets");
            svn.Run("svn", "commit", "--non-interactive", "--username", "Remy Render", "-m", "Initial code");
            File.WriteAllText(file, "void Work() { Expensive(); }\n");
            svn.Run("svn", "commit", "--non-interactive", "--username", "Vera Vector", "-m", "Introduce expensive work");
            File.WriteAllText(file, "    void Work() { Expensive(); }\n");
            svn.Run("svn", "commit", "--non-interactive", "--username", "Finn Format", "-m", "Indent the method");
            svn.Run("svn", "update", "--non-interactive");

            var evidence = new ProjectHistoryAccess().Read(project, RelativeFile, 1, TimeSpan.FromSeconds(20), CancellationToken.None);

            Assert.That(evidence.Reason, Is.Null);
            Assert.That(evidence.Revisions.Keys, Is.EquivalentTo(new[] { "r1", "r2", "r3" }));
            Assert.That(evidence.Render(HistoryEvidence.LocationLimit), Does.Contain("Introduce expensive work")
                .And.Contain("Initial code").And.Contain("-void Work() { Cheap(); }").And.Contain("+void Work() { Expensive(); }"));
        }

        private HistoryEvidence Read(ICliProcessRunner runner, string path = RelativeFile) =>
            new ProjectHistoryAccess(runner).Read(project, path, 3, TimeSpan.FromSeconds(20), CancellationToken.None);

        private static string Blame(string commit) => $"{commit} 17 3 1\n" +
            "author Vera Vector\nauthor-time 1775109600\nauthor-tz +0800\ncommitter Perry Proxy\n" +
            "summary Introduced Work()\nfilename Old Folder/Former.cs\n\t    void Slow() { Work(); }\n";

        private static string Log(string revision, string author, string message, string patch) =>
            "\0" + revision + "\0" + author + "\0Perry Proxy\0" + "2026-04-02\0" + message + "\0\n" + patch;

        private static string SvnEntry(int revision) =>
            $"<logentry revision='{revision}'><author>Vera Vector</author><date>2026-04-02T03:00:00Z</date>" +
            $"<msg>Message {revision}</msg></logentry>";

        private sealed class HistoryRunner : ICliProcessRunner
        {
            public Func<string, IReadOnlyList<string>, CliProcessResult> Execute;
            public int Calls;
            public string Directory;
            public bool Lenient;
            public IReadOnlyDictionary<string, string> Environment;

            public CliProcessResult Run(string executable, IReadOnlyList<string> arguments, string input,
                string workingDirectory, TimeSpan timeout, CancellationToken cancellation, int stdoutLimit,
                bool tolerateInvalidUtf8, IReadOnlyDictionary<string, string> environment)
            {
                Calls++;
                Directory = workingDirectory;
                Lenient = tolerateInvalidUtf8;
                Environment = environment;
                return Execute(executable, arguments);
            }
        }
    }

    internal sealed class HistoryTestRepository
    {
        private readonly string directory;
        private readonly CliProcessRunner runner = new CliProcessRunner();

        public HistoryTestRepository(string directory) => this.directory = directory;

        public static string CreateDirectory()
        {
            var directory = Path.Combine(Path.GetTempPath(), "ProfilerInsight-History-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }

        public static void DeleteDirectory(string directory)
        {
            if (directory == null || !Directory.Exists(directory))
                return;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    var writable = attributes & ~FileAttributes.ReadOnly;
                    File.SetAttributes(file, writable == 0 ? FileAttributes.Normal : writable);
                }
            }
            Directory.Delete(directory, recursive: true);
        }

        public void Require(string executable)
        {
            try
            {
                var result = runner.Run(executable, new[] { "--version" }, null, directory, TimeSpan.FromSeconds(10), CancellationToken.None);
                if (result.ExitCode == 127 || result.Stderr.StartsWith("Can't exec ", StringComparison.Ordinal))
                    Assert.Ignore($"{executable} is required for this test.");
                Assert.That(result.ExitCode, Is.Zero, result.Stderr);
            }
            catch (Win32Exception error) when (error.NativeErrorCode == 2 || error.NativeErrorCode == 3)
            {
                Assert.Ignore($"{executable} is required for this test.");
            }
        }

        public void Git(params string[] args) => Run("git", args);

        public void GitCommit(string author, string message) =>
            Git("-c", "user.name=" + author, "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "-c", "core.hooksPath=.", "commit", "-m", message);

        public void Run(string executable, params string[] arguments)
        {
            var result = runner.Run(executable, arguments, null, directory, TimeSpan.FromSeconds(15), CancellationToken.None);
            Assert.That(result.ExitCode, Is.Zero, result.Stderr);
        }
    }
}
