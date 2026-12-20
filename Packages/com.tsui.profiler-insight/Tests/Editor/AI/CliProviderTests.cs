using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;

namespace Tsui.ProfilerInsight.Tests.AI
{
    internal sealed class CliProviderTests
    {
        private string directory;

        [SetUp]
        public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "ProfilerInsight-Tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(directory, recursive: true);
        }

        [TestCase("simple", "simple")]
        [TestCase("two words", "\"two words\"")]
        [TestCase("a\"b", "\"a\\\"b\"")]
        [TestCase("dir\\path\\", "dir\\path\\")]
        [TestCase("dir with space\\", "\"dir with space\\\\\"")]
        [TestCase("a\\\"b", "\"a\\\\\\\"b\"")]
        [TestCase("", "\"\"")]
        public void NativeArgumentQuoting(string argument, string expected)
        {
            Assert.That(CliProcessRunner.QuoteArgument(argument), Is.EqualTo(expected));
        }

        [Test]
        public void LocatorUsesOverrideThenPathThenCommonDirectories()
        {
            var windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            var extension = windows ? ".EXE" : string.Empty;
            var configured = MakeFile("override" + extension);
            var preferred = MakeFile("preferred/claude" + extension);
            var fallback = MakeFile("common/claude" + extension);
            var locator = new CliExecutableLocator(windows, Path.GetDirectoryName(preferred), null,
                new[] { Path.GetDirectoryName(fallback) });

            Assert.That(locator.Find("claude", configured), Is.EqualTo(configured));
            Assert.That(locator.Find("claude", Path.Combine(directory, "missing")), Is.EqualTo(preferred));
            File.Delete(preferred);
            Assert.That(locator.Find("claude", null), Is.EqualTo(fallback));
            Assert.That(locator.Find("codex", null), Is.Null);
        }

        [Test]
        public void ReportsWhetherTheExecutableCameFromTheConfiguredPath()
        {
            var windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            var extension = windows ? ".EXE" : string.Empty;
            var configured = MakeFile("override" + extension);
            var fallback = MakeFile(Path.Combine("bin", "claude" + extension));
            var locator = new CliExecutableLocator(windows, Path.GetDirectoryName(fallback), null, Array.Empty<string>());

            var result = locator.Locate("claude", configured);
            Assert.That(result.Path, Is.EqualTo(configured));
            Assert.That(result.IsConfigured, Is.True);

            result = locator.Locate("claude", Path.Combine(directory, "missing"));
            Assert.That(result.Path, Is.EqualTo(fallback));
            Assert.That(result.IsConfigured, Is.False);

            result = locator.Locate("claude", null);
            Assert.That(result.Path, Is.EqualTo(fallback));
            Assert.That(result.IsConfigured, Is.False);

            File.Delete(fallback);
            result = locator.Locate("claude", Path.Combine(directory, "missing"));
            Assert.That(result.Path, Is.Null);
            Assert.That(result.IsConfigured, Is.False);
        }

        [TestCase(AIChannel.ClaudeCli)]
        [TestCase(AIChannel.CodexCli)]
        public void ProviderLocatesTheExecutableUsingTheConfiguredPath(AIChannel channel)
        {
            var windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            var configured = MakeFile(windows ? "override.EXE" : "override");
            var locator = new CliExecutableLocator(windows, string.Empty, null, Array.Empty<string>());
            var runner = new FakeCliRunner(_ => throw new AssertionException("Locating the executable must not launch a CLI."));
            ICliExecutableSource provider = channel == AIChannel.ClaudeCli
                ? (ICliExecutableSource)new ClaudeCliProvider(locator, runner, configured)
                : new CodexCliProvider(locator, runner, configured);

            var result = provider.LocateExecutable();

            Assert.That(result.Path, Is.EqualTo(configured));
            Assert.That(result.IsConfigured, Is.True);
        }

        [Test]
        public void WindowsLocatorHonorsPathExtensionOrder()
        {
            var batch = MakeFile("npm/codex.CMD");
            var native = MakeFile("npm/codex.EXE");
            var locator = new CliExecutableLocator(true, Path.GetDirectoryName(batch), ".CMD;.EXE", Array.Empty<string>());

            Assert.That(locator.Find("codex", null), Is.EqualTo(batch));
            File.Delete(batch);
            Assert.That(locator.Find("codex", null), Is.EqualTo(native));
        }

        [Test]
        public void WindowsBatchRunnerSeparatesCommandTextFromArgumentValues()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                Assert.Ignore("This launch mode is specific to Windows.");
            var executable = MakeFile("npm tools/codex.cmd");
            const string model = "example %PATH% & model";
            var launch = CliProcessRunner.CreateStartInfo(executable, new[] { "--model", model, "" }, directory);

            Assert.That(Path.GetFileName(launch.FileName), Is.EqualTo("cmd.exe"));
            Assert.That(launch.Arguments, Does.StartWith("/d /v:off /s /c").And.Not.Contain(model));
            Assert.That(launch.EnvironmentVariables["PINSIGHT_CLI_ARG_0"], Is.EqualTo(executable));
            Assert.That(launch.EnvironmentVariables["PINSIGHT_CLI_ARG_2"], Is.EqualTo(model));
            Assert.That(launch.RedirectStandardInput && launch.RedirectStandardOutput && launch.RedirectStandardError, Is.True);
        }

        [TestCase("claude.exe", "chosen-model", true, "high")]
        [TestCase("claude.cmd", "", false, null)]
        [TestCase("claude.bat", null, false, " ")]
        public void ClaudeSendsPromptOverStdinAndOnlyUsesSchemaForNativeCli(string binary, string model, bool expectsSchema, string effort)
        {
            var executable = MakeFile(binary);
            string workingDirectory = null;
            var runner = new FakeCliRunner(call =>
            {
                workingDirectory = call.Directory;
                Assert.That(call.Executable, Is.EqualTo(executable));
                Assert.That(call.Input, Is.EqualTo("profile prompt"));
                Assert.That(call.Timeout, Is.EqualTo(TimeSpan.FromSeconds(180)));
                Assert.That(call.Arguments.Take(3), Is.EqualTo(new[] { "-p", "--output-format", "json" }));
                Assert.That(call.Arguments, Does.Contain("--no-session-persistence").And.Contain("--strict-mcp-config")
                    .And.Contain("--disable-slash-commands").And.Contain("dontAsk"));
                Assert.That(After(call.Arguments, "--tools"), Is.Empty);
                Assert.That(call.Arguments.Contains("--json-schema"), Is.EqualTo(expectsSchema));
                Assert.That(call.Arguments.Contains("--model"), Is.EqualTo(!string.IsNullOrEmpty(model)));
                if (string.IsNullOrWhiteSpace(effort))
                    Assert.That(call.Arguments, Does.Not.Contain("--effort"));
                else
                    Assert.That(After(call.Arguments, "--effort"), Is.EqualTo(effort));
                if (expectsSchema)
                {
                    Assert.That(After(call.Arguments, "--model"), Is.EqualTo(model));
                    Assert.That(After(call.Arguments, "--json-schema"), Is.EqualTo(AnalysisReportParser.Schema));
                }
                var settings = Path.Combine(call.Directory, After(call.Arguments, "--settings"));
                Assert.That(File.ReadAllText(settings), Does.Contain("\"disableAllHooks\":true"));
                return new CliProcessResult(0, "{\"is_error\":false,\"structured_output\":" + AnalysisTestData.ValidReport + "}");
            });
            var provider = new ClaudeCliProvider(Locator(), runner, executable);

            Assert.That(provider.Request(new AIAnalysisRequest("profile prompt", model, effort, TimeSpan.FromSeconds(180)), CancellationToken.None),
                Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(Directory.Exists(workingDirectory), Is.False);
        }

        [TestCase("gpt-model", "high")]
        [TestCase("", null)]
        public void CodexReadsReportFileAndPassesSchemaModelAndStdin(string model, string effort)
        {
            var executable = MakeFile("codex.cmd");
            string workingDirectory = null;
            var runner = new FakeCliRunner(call =>
            {
                workingDirectory = call.Directory;
                Assert.That(call.Executable, Is.EqualTo(executable));
                Assert.That(call.Arguments.First(), Is.EqualTo("exec"));
                Assert.That(call.Arguments.Last(), Is.EqualTo("-"));
                Assert.That(call.Input, Is.EqualTo("profile prompt"));
                Assert.That(call.Arguments, Does.Contain("--ephemeral").And.Contain("--skip-git-repo-check").And.Contain("--ignore-user-config"));
                Assert.That(After(call.Arguments, "-s"), Is.EqualTo("read-only"));
                Assert.That(After(call.Arguments, "--disable"), Is.EqualTo("shell_tool"));
                Assert.That(call.Arguments.Count(argument => argument == "-c"), Is.EqualTo(effort == null ? 1 : 2));
                Assert.That(call.Arguments, Does.Not.Contain("approval_policy=never"));
                Assert.That(call.Arguments.Any(argument => argument.StartsWith("windows.sandbox=", StringComparison.Ordinal)), Is.False);
                if (effort == null)
                    Assert.That(call.Arguments.Any(argument => argument.StartsWith("model_reasoning_effort=", StringComparison.Ordinal)), Is.False);
                else
                    Assert.That(call.Arguments.SkipWhile(argument => argument != "web_search=disabled").Skip(1).Take(2),
                        Is.EqualTo(new[] { "-c", "model_reasoning_effort=high" }));
                Assert.That(call.StdoutLimit, Is.EqualTo(1024 * 1024));
                Assert.That(call.Arguments.Contains("--model"), Is.EqualTo(model.Length != 0));
                if (model.Length != 0)
                    Assert.That(After(call.Arguments, "--model"), Is.EqualTo(model));
                var schema = Path.Combine(call.Directory, After(call.Arguments, "--output-schema"));
                Assert.That(File.ReadAllText(schema), Is.EqualTo(AnalysisReportParser.Schema));
                File.WriteAllText(Path.Combine(call.Directory, After(call.Arguments, "--output-last-message")), AnalysisTestData.ValidReport);
                return new CliProcessResult(0, "unrelated stdout");
            });
            var provider = new CodexCliProvider(Locator(), runner, executable,
                () => throw new AssertionException("Source-disabled requests must not read Codex config."));

            Assert.That(provider.Request(new AIAnalysisRequest("profile prompt", model, effort, TimeSpan.FromSeconds(180)), CancellationToken.None),
                Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(Directory.Exists(workingDirectory), Is.False);
        }

        [TestCase(AIChannel.ClaudeCli, "claude.exe", true, null, null)]
        [TestCase(AIChannel.ClaudeCli, "claude.exe", false, null, null)]
        [TestCase(AIChannel.ClaudeCli, "claude.cmd", true, null, null)]
        [TestCase(AIChannel.ClaudeCli, "claude.bat", true, null, null)]
        [TestCase(AIChannel.CodexCli, "codex.cmd", true, "[windows]\nsandbox = \"elevated\"", "elevated")]
        [TestCase(AIChannel.CodexCli, "codex.cmd", true, null, "unelevated")]
        [TestCase(AIChannel.CodexCli, "codex.cmd", true, "[windows]\nsandbox = \"invalid\"", "unelevated")]
        [TestCase(AIChannel.CodexCli, "codex.cmd", false, null, null)]
        public void CliUsesExistingProjectRoot(AIChannel channel, string binary, bool rootExists, string config, string expectedMode)
        {
            var projectRoot = Path.Combine(directory, "Project & %value% ^ (源码)");
            if (rootExists)
                Directory.CreateDirectory(projectRoot);
            var source = new ProjectSourceAccess(projectRoot);

            var claude = channel == AIChannel.ClaudeCli;
            var claudeBatch = claude && CliExecutableLocator.IsBatchScript(binary);
            var canRead = rootExists && !claudeBatch;
            var expectSandboxOption = !claude && canRead && Environment.OSVersion.Platform == PlatformID.Win32NT;
            var configReads = 0;
            var request = new AIAnalysisRequest("profile prompt", "chosen-model", "high", TimeSpan.FromSeconds(10), source);
            var runner = new FakeCliRunner(call =>
            {
                var args = call.Arguments;
                Assert.That(call.Directory, Is.Not.EqualTo(projectRoot));
                Assert.That(Directory.GetFileSystemEntries(call.Directory).Select(Path.GetFileName),
                    Is.EqualTo(new[] { claude ? "claude-settings.json" : "report-schema.json" }));
                if (canRead)
                {
                    Assert.That(call.Input, Does.StartWith(request.Prompt + "\n\n## Project source access\n")
                        .And.Contain("Project root: " + projectRoot)
                        .And.Contain("You may inspect any file within the project root.")
                        .And.Contain("access anything outside the project root")
                        .And.Contain("Assets/Scripts/Foo.cs")
                        .And.Contain(claude ? "Read, Grep, and Glob" : "rg, Get-Content, and Get-ChildItem"));
                }
                else
                    Assert.That(call.Input, Is.EqualTo(request.Prompt));

                if (claude)
                {
                    Assert.That(args.Contains("--json-schema"), Is.EqualTo(!claudeBatch));
                    if (!claudeBatch)
                        Assert.That(After(args, "--json-schema"), Is.EqualTo(request.Schema));
                    Assert.That(After(args, "--tools"), Is.EqualTo(canRead ? "Read,Grep,Glob" : ""));
                    var toolsIndex = Array.IndexOf(args.ToArray(), "--tools");
                    Assert.That(args[toolsIndex + 2], Is.EqualTo("--disable-slash-commands"));
                    var addDirIndex = Array.IndexOf(args.ToArray(), "--add-dir");
                    if (canRead)
                    {
                        Assert.That(addDirIndex, Is.GreaterThanOrEqualTo(0));
                        Assert.That(args.Skip(addDirIndex + 1).Take(2), Is.EqualTo(new[] { projectRoot, "--tools" }));
                    }
                    else
                        Assert.That(addDirIndex, Is.EqualTo(-1));
                    Assert.That(After(args, "--permission-mode"), Is.EqualTo("dontAsk"));
                    Assert.That(args, Does.Not.Contain("--allowedTools").And.Not.Contain("--dangerously-skip-permissions"));
                    return new CliProcessResult(0, "{\"structured_output\":" + AnalysisTestData.ValidReport + "}");
                }

                Assert.That(args.Contains("shell_tool"), Is.EqualTo(!canRead));
                Assert.That(After(args, "-s"), Is.EqualTo("read-only"));
                if (canRead)
                {
                    var approvalIndex = Array.IndexOf(args.ToArray(), "approval_policy=never");
                    Assert.That(approvalIndex, Is.GreaterThan(0));
                    Assert.That(args[approvalIndex - 1], Is.EqualTo("-c"));
                    if (expectSandboxOption)
                        Assert.That(args.Skip(approvalIndex + 1).Take(2), Is.EqualTo(new[] { "-c", "windows.sandbox=" + expectedMode }));
                }
                else
                    Assert.That(args, Does.Not.Contain("approval_policy=never"));
                Assert.That(args.Count(arg => arg.StartsWith("windows.sandbox=", StringComparison.Ordinal)),
                    Is.EqualTo(expectSandboxOption ? 1 : 0));
                Assert.That(args, Does.Contain("--ephemeral").And.Contain("--skip-git-repo-check")
                    .And.Contain("--ignore-user-config").And.Contain("--ignore-rules").And.Contain("--no-subagents")
                    .And.Contain("hooks").And.Contain("plugins").And.Contain("web_search=disabled")
                    .And.Not.Contain("--add-dir").And.Not.Contain("-C"));
                var schema = Path.Combine(call.Directory, After(args, "--output-schema"));
                Assert.That(File.ReadAllText(schema), Is.EqualTo(request.Schema));
                File.WriteAllText(Path.Combine(call.Directory, After(args, "--output-last-message")), AnalysisTestData.ValidReport);
                return new CliProcessResult(0);
            });
            var executable = MakeFile(binary);
            IAIProvider provider = claude
                ? new ClaudeCliProvider(Locator(), runner, executable)
                : new CodexCliProvider(Locator(), runner, executable, () =>
                {
                    configReads++;
                    return config;
                });

            Assert.That(provider.Request(request, CancellationToken.None), Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(configReads, Is.EqualTo(expectSandboxOption ? 1 : 0));
        }

        [TestCase("[windows]\nsandbox=\"elevated\"", "elevated")]
        [TestCase(" [windows] \r\n sandbox = 'unelevated'  # comment\r\n", "unelevated")]
        [TestCase("[windows]\nsandbox = \"elevated\"# comment", "elevated")]
        [TestCase("[other]\nsandbox = 'elevated'\n[windows]\nsandbox = 'unelevated'", "unelevated")]
        [TestCase("[windows]\n[other]\nsandbox = \"elevated\"", null)]
        [TestCase("[windows.other]\nsandbox = 'elevated'", null)]
        [TestCase("sandbox = 'elevated'", null)]
        [TestCase("[windows]\n# sandbox = 'elevated'", null)]
        [TestCase("[windows]\nsandbox = 'invalid'", null)]
        [TestCase("[windows]\nsandbox = \"elevated'", null)]
        [TestCase("[windows]\nsandbox = elevated", null)]
        [TestCase("[windows]", null)]
        [TestCase("", null)]
        [TestCase(null, null)]
        public void ParsesOnlyValidSandboxModesFromWindowsTable(string config, string expected)
        {
            Assert.That(CodexCliProvider.ParseWindowsSandbox(config), Is.EqualTo(expected));
        }

        [TestCase(AIChannel.ClaudeCli, "high;rm")]
        [TestCase(AIChannel.ClaudeCli, "-x")]
        [TestCase(AIChannel.ClaudeCli, "HIGH")]
        [TestCase(AIChannel.CodexCli, "high;rm")]
        [TestCase(AIChannel.CodexCli, "-x")]
        [TestCase(AIChannel.CodexCli, "HIGH")]
        [TestCase(AIChannel.CodexCli, "abcdefghijklmnopq")]
        public void InvalidEffortIsRejectedBeforeStartingEitherCli(AIChannel channel, string effort)
        {
            var runner = new FakeCliRunner(_ => throw new AssertionException("Invalid effort must not launch a CLI."));
            var provider = Create(channel, runner, MakeFile(channel.ToString()));

            var error = Assert.Throws<AIProviderException>(() =>
                provider.Request(new AIAnalysisRequest("p", null, effort, TimeSpan.FromSeconds(1)), CancellationToken.None));
            Assert.That(error.Message, Is.EqualTo("The configured reasoning effort is invalid."));
        }

        [Test]
        public void ClaudeReturnsModelAliasesAndEffortsWithoutStartingTheCli()
        {
            var runner = new FakeCliRunner(_ => throw new AssertionException("Claude has a fixed model list."));
            IAIModelCatalogSource provider = new ClaudeCliProvider(Locator(), runner);

            var catalog = provider.FetchModels(TimeSpan.FromSeconds(1), CancellationToken.None);

            Assert.That(catalog.Models.Select(model => model.Id), Is.EqualTo(new[] { "fable", "opus", "sonnet", "haiku" }));
            Assert.That(provider.Efforts, Is.EqualTo(new[] { "low", "medium", "high", "xhigh", "max" }));
            foreach (var model in catalog.Models)
            {
                Assert.That(model.DefaultEffort, Is.Null);
                Assert.That(model.Efforts, Is.EqualTo(provider.Efforts));
            }
        }

        [Test]
        public void CodexReadsVisibleModelsAndTheirReasoningLevels()
        {
            const string output = "{\"models\":[{\"slug\":\"visible-model\",\"visibility\":\"list\"," +
                "\"default_reasoning_level\":\"low\",\"supported_reasoning_levels\":[{\"effort\":\"low\",\"description\":\"Fast\"}," +
                "{\"effort\":\"high\"}],\"base_instructions\":\"ignored\"}," +
                "{\"slug\":\"hidden-model\",\"visibility\":\"hide\"}," +
                "{\"slug\":\"custom/visible-model\",\"visibility\":\"list\"}]}";
            var executable = MakeFile("codex.cmd");
            var timeout = TimeSpan.FromSeconds(7);
            string workingDirectory = null;
            var runner = new FakeCliRunner(call =>
            {
                workingDirectory = call.Directory;
                Assert.That(call.Executable, Is.EqualTo(executable));
                Assert.That(call.Arguments, Is.EqualTo(new[] { "debug", "models" }));
                Assert.That(call.Input, Is.Null);
                Assert.That(call.Timeout, Is.EqualTo(timeout));
                Assert.That(call.StdoutLimit, Is.EqualTo(8 * 1024 * 1024));
                Assert.That(Directory.GetFileSystemEntries(workingDirectory), Is.Empty);
                return new CliProcessResult(0, output);
            });
            IAIModelCatalogSource provider = new CodexCliProvider(Locator(), runner, executable);

            var catalog = provider.FetchModels(timeout, CancellationToken.None);

            Assert.That(Directory.Exists(workingDirectory), Is.False);
            Assert.That(provider.Efforts, Is.EqualTo(new[] { "low", "medium", "high", "xhigh" }));
            var model = catalog.Models.Single();
            Assert.That(model.Id, Is.EqualTo("visible-model"));
            Assert.That(model.DefaultEffort, Is.EqualTo("low"));
            Assert.That(model.Efforts, Is.EqualTo(new[] { "low", "high" }));
        }

        [TestCase(7, "{\"models\":[]}")]
        [TestCase(0, "private CLI diagnostic")]
        [TestCase(0, "{}")]
        public void CodexRejectsFailedOrMalformedModelLists(int exitCode, string output)
        {
            var runner = new FakeCliRunner(_ => new CliProcessResult(exitCode, output, "private CLI diagnostic"));
            var provider = new CodexCliProvider(Locator(), runner, MakeFile("codex.cmd"));

            var error = Assert.Throws<AIProviderException>(() => provider.FetchModels(TimeSpan.FromSeconds(1), CancellationToken.None));
            Assert.That(error.Message, Is.EqualTo("Codex CLI returned an unexpected model list."));
        }

        [TestCase(AIChannel.ClaudeCli, "claude auth login")]
        [TestCase(AIChannel.CodexCli, "codex login")]
        public void BothCliProvidersCheckInstalledAndSignedInStatus(AIChannel channel, string command)
        {
            var claude = channel == AIChannel.ClaudeCli;
            var runner = new FakeCliRunner(call => throw new AssertionException("No CLI should run when the executable is missing."));
            Assert.That(Create(channel, runner, null).GetStatus(CancellationToken.None).Availability, Is.EqualTo(AIAvailability.NotInstalled));

            var binary = MakeFile(channel.ToString());
            var statusCode = 0;
            runner = new FakeCliRunner(call =>
            {
                Assert.That(call.Arguments, Is.EqualTo(claude ? new[] { "auth", "status", "--json" } : new[] { "login", "status" }));
                Assert.That(call.Timeout, Is.EqualTo(TimeSpan.FromSeconds(10)));
                Assert.That(call.Input, Is.Null);
                return claude
                    ? new CliProcessResult(statusCode, statusCode == 0 ? "{\"loggedIn\":true}" : "{\"loggedIn\":false}")
                    : new CliProcessResult(statusCode, stderr: statusCode == 0 ? "Logged in using ChatGPT" : "Not logged in");
            });

            var provider = Create(channel, runner, binary);
            Assert.That(provider.GetStatus(CancellationToken.None).Availability, Is.EqualTo(AIAvailability.Available));
            statusCode = 1;
            var status = provider.GetStatus(CancellationToken.None);
            Assert.That(status.Availability, Is.EqualTo(AIAvailability.NotSignedIn));
            Assert.That(status.Message, Does.Contain(command));
        }

        [TestCase(AIChannel.ClaudeCli)]
        [TestCase(AIChannel.CodexCli)]
        public void BothCliProvidersReportExitTimeoutAndCancellation(AIChannel channel)
        {
            var binary = MakeFile(channel.ToString());
            var timeout = TimeSpan.FromSeconds(2);
            var runner = new FakeCliRunner(_ => new CliProcessResult(7, stderr: "private CLI diagnostic"));
            var provider = Create(channel, runner, binary);
            Assert.That(Assert.Throws<AIProviderException>(() => provider.Request(new AIAnalysisRequest("p", null, null, timeout), CancellationToken.None)).Message,
                Does.Contain("exited with code 7").And.Not.Contain("private CLI diagnostic"));

            provider = Create(channel, new FakeCliRunner(_ => throw new TimeoutException()), binary);
            Assert.That(Assert.Throws<AIProviderException>(() => provider.Request(new AIAnalysisRequest("p", null, null, timeout), CancellationToken.None)).Message,
                Does.Contain("timed out"));

            using var cancellation = new CancellationTokenSource();
            provider = Create(channel, new FakeCliRunner(call =>
            {
                cancellation.Cancel();
                Assert.That(call.Cancellation, Is.EqualTo(cancellation.Token));
                call.Cancellation.ThrowIfCancellationRequested();
                return null;
            }), binary);
            Assert.Throws<OperationCanceledException>(() => provider.Request(new AIAnalysisRequest("p", null, null, timeout), cancellation.Token));
        }

        [TestCase("{\"is_error\":true,\"result\":\"private error\"}", "reported an analysis error")]
        [TestCase("[{\"type\":\"result\",\"is_error\":true,\"subtype\":\"error_max_structured_output_retries\"}]", "output schema")]
        [TestCase("{\"is_error\":false}", "no report")]
        [TestCase("plain output", "unrecognized JSON response")]
        public void ClaudeRejectsCliErrorsAndMissingReports(string output, string expected)
        {
            var provider = Create(AIChannel.ClaudeCli, new FakeCliRunner(_ => new CliProcessResult(0, output)), MakeFile("claude"));
            Assert.That(Assert.Throws<AIProviderException>(() => provider.Request(new AIAnalysisRequest("p", null, null, TimeSpan.FromSeconds(1)), CancellationToken.None)).Message,
                Does.Contain(expected).And.Not.Contain("private error"));
        }

        [Test]
        public void ClaudeReadsResultTextFromBatchWrapperAndStructuredOutputFromArray()
        {
            const string invalidReport = "{\"title\":\"incomplete\"}";
            var output = "{\"result\":\"{\\\"title\\\":\\\"incomplete\\\"}\"}";
            var provider = Create(AIChannel.ClaudeCli, new FakeCliRunner(_ => new CliProcessResult(0, output)), MakeFile("claude.cmd"));
            var raw = provider.Request(new AIAnalysisRequest("p", null, null, TimeSpan.FromSeconds(1)), CancellationToken.None);
            Assert.That(raw, Is.EqualTo(invalidReport));
            Assert.Throws<AIProviderException>(() => AnalysisReportParser.Parse(raw));

            output = "[{\"type\":\"system\"},{\"type\":\"result\",\"structured_output\":" + AnalysisTestData.ValidReport + "}]";
            Assert.That(provider.Request(new AIAnalysisRequest("p", null, null, TimeSpan.FromSeconds(1)), CancellationToken.None),
                Is.EqualTo(AnalysisTestData.ValidReport));
        }

        [Test]
        public void CodexRejectsMissingReportAndLeavesValidationToTheReportParser()
        {
            var binary = MakeFile("codex.cmd");
            var provider = Create(AIChannel.CodexCli, new FakeCliRunner(_ => new CliProcessResult(0)), binary);
            Assert.That(Assert.Throws<AIProviderException>(() => provider.Request(new AIAnalysisRequest("p", null, null, TimeSpan.FromSeconds(1)), CancellationToken.None)).Message,
                Does.Contain("did not write a report"));

            provider = Create(AIChannel.CodexCli, new FakeCliRunner(call =>
            {
                File.WriteAllText(Path.Combine(call.Directory, After(call.Arguments, "--output-last-message")), "not a report");
                return new CliProcessResult(0);
            }), binary);
            var raw = provider.Request(new AIAnalysisRequest("p", null, null, TimeSpan.FromSeconds(1)), CancellationToken.None);
            Assert.Throws<AIProviderException>(() => AnalysisReportParser.Parse(raw));
        }

        private string MakeFile(string relative)
        {
            var path = Path.GetFullPath(Path.Combine(directory, relative));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, string.Empty);
            return path;
        }

        private static CliExecutableLocator Locator()
        {
            return new CliExecutableLocator(false, string.Empty, null, Array.Empty<string>());
        }

        private static IAIProvider Create(AIChannel channel, ICliProcessRunner runner, string path)
        {
            return channel == AIChannel.ClaudeCli
                ? (IAIProvider)new ClaudeCliProvider(Locator(), runner, path)
                : new CodexCliProvider(Locator(), runner, path);
        }

        private static string After(IReadOnlyList<string> arguments, string flag)
        {
            var index = Array.IndexOf(arguments.ToArray(), flag);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), flag);
            return arguments[index + 1];
        }

        private sealed class FakeCliRunner : ICliProcessRunner
        {
            private readonly Func<(string Executable, IReadOnlyList<string> Arguments, string Input, string Directory,
                TimeSpan Timeout, CancellationToken Cancellation, int StdoutLimit), CliProcessResult> run;

            public FakeCliRunner(Func<(string Executable, IReadOnlyList<string> Arguments, string Input, string Directory,
                TimeSpan Timeout, CancellationToken Cancellation, int StdoutLimit), CliProcessResult> run)
            {
                this.run = run;
            }

            public CliProcessResult Run(string executable, IReadOnlyList<string> arguments, string input,
                string workingDirectory, TimeSpan timeout, CancellationToken cancellation, int stdoutLimit,
                bool tolerateInvalidUtf8, IReadOnlyDictionary<string, string> environment)
            {
                return run((executable, arguments, input, workingDirectory, timeout, cancellation, stdoutLimit));
            }
        }
    }
}
