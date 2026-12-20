using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Tests.AI
{
    internal sealed class LocalCliSmokeTests
    {
        [Test, Explicit, Category("LocalCli")]
        public void LogBothCliStatuses()
        {
            foreach (var provider in CreateProviders())
                _ = ReadStatus(provider);
        }

        [Test, Explicit, Category("LocalCli")]
        public void AnalyzeSyntheticFrameWithFirstAvailableCli()
        {
            foreach (var provider in CreateProviders())
            {
                if (ReadStatus(provider).Availability != AIAvailability.Available)
                    continue;

                var record = AnalysisTestData.CreateRecord();
                var prompt = AnalysisPrompt.Build(record.FrameCount, AnalysisTestData.CreateFrame());
                var output = provider.Request(new AIAnalysisRequest(prompt, null, null, TimeSpan.FromSeconds(180)), CancellationToken.None);
                var report = AnalysisReportParser.Parse(output);
                TestContext.WriteLine($"Validated a report from {provider.DisplayName}.");
                Assert.That(report.Title, Is.Not.Empty);
                return;
            }

            Assert.Ignore("Install and sign in to Claude Code CLI or Codex CLI to run this test.");
        }

        [Test, Explicit, Category("LocalCli")]
        public void AnalyzeSyntheticFrameWithProjectSourceUsingClaudeCli()
        {
            AnalyzeSyntheticFrameWithProjectSource(new ClaudeCliProvider(new CliExecutableLocator(), new CliProcessRunner()));
        }

        [Test, Explicit, Category("LocalCli")]
        public void AnalyzeSyntheticFrameWithProjectSourceUsingCodexCli()
        {
            AnalyzeSyntheticFrameWithProjectSource(new CodexCliProvider(new CliExecutableLocator(), new CliProcessRunner()));
        }

        [Test, Explicit, Category("LocalCli")]
        public void TracesTheProblemIntroducerWithFirstAvailableCli()
        {
            var provider = CreateProviders().FirstOrDefault(candidate => ReadStatus(candidate).Availability == AIAvailability.Available);
            if (provider == null)
                Assert.Ignore("Install and sign in to Claude Code CLI or Codex CLI to run this test.");

            const string relativeFile = "Assets/Scripts/SpikeMaker.cs";
            const string introducer = "Vera Vector";
            var root = HistoryTestRepository.CreateDirectory();
            try
            {
                var repository = new HistoryTestRepository(root);
                repository.Require("git");
                repository.Git("init");
                var file = Path.Combine(root, relativeFile);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                const string before = "using UnityEngine;\n\npublic sealed class SpikeMaker : MonoBehaviour\n" +
                    "{\n    private string label;\n\n    private void Awake()\n    {\n        label = string.Empty;\n    }\n}\n";
                const string expensive = "        for (var i = 0; i < 10000; i++)\n            label += i.ToString();\n";
                File.WriteAllText(file, before, CliProcessRunner.Utf8);
                repository.Git("add", ".");
                repository.GitCommit("Remy Render", "Add a label update");
                var introduced = before.Replace("void Awake()", "void Update()")
                    .Replace("        label = string.Empty;\n", "        label = string.Empty;\n" + expensive);
                File.WriteAllText(file, introduced, CliProcessRunner.Utf8);
                repository.Git("add", ".");
                repository.GitCommit(introducer, "Build the label from ten thousand entries every frame");
                File.WriteAllText(file, introduced.Replace("            label +=", "                label +="), CliProcessRunner.Utf8);
                repository.Git("add", ".");
                repository.GitCommit("Finn Format", "Adjust indentation only");

                var frame = AnalysisTestData.CreateFrame();
                frame.TopMarkers = new[]
                {
                    new MarkerDelta { Name = "SpikeMaker.Update()", SelfMs = 65, Calls = 1, GcAllocBytes = 2048 }
                };
                var options = new AIAnalysisOptions(provider.Channel, timeoutSeconds: 180);
                using var service = new AIAnalysisService(new[] { provider }, options, () => root);
                AIAnalysisReport report = null;
                string error = null;
                Assert.That(service.TryStart(AnalysisTestData.CreateRecord(), frame, TestContext.WriteLine,
                    (result, message) => { report = result; error = message; }), Is.True);
                var wait = Stopwatch.StartNew();
                while (service.IsRunning && wait.Elapsed < TimeSpan.FromMinutes(7))
                {
                    service.ProcessCallbacks();
                    if (service.IsRunning)
                        Thread.Sleep(25);
                }
                Assert.That(service.IsRunning, Is.False, "The analysis and trace did not complete.");
                Assert.That(error, Is.Null);
                Assert.That(report, Is.Not.Null);
                foreach (var reference in report.CodeReferences)
                    TestContext.WriteLine($"{reference.File}:{reference.Line} {reference.Author} {reference.TraceNote}");
                Assert.That(report.CodeReferences.Any(reference => reference.File == relativeFile && reference.Author == introducer), Is.True);
            }
            finally
            {
                HistoryTestRepository.DeleteDirectory(root);
            }
        }

        private static void AnalyzeSyntheticFrameWithProjectSource(IAIProvider provider)
        {
            if (ReadStatus(provider).Availability != AIAvailability.Available)
                Assert.Ignore($"Install and sign in to {provider.DisplayName} to run this test.");

            const string relativeFile = "Assets/Scripts/SpikeMaker.cs";
            var projectRoot = Path.Combine(Path.GetTempPath(), "ProfilerInsight-Smoke-" + Guid.NewGuid().ToString("N"));
            var file = Path.Combine(projectRoot, relativeFile);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, "using UnityEngine;\n\npublic sealed class SpikeMaker : MonoBehaviour\n" +
                    "{\n    private string label;\n\n    private void Update()\n    {\n" +
                    "        label = string.Empty;\n        for (var i = 0; i < 10000; i++)\n" +
                    "            label += i.ToString();\n    }\n}\n", CliProcessRunner.Utf8);

                var record = AnalysisTestData.CreateRecord();
                var frame = AnalysisTestData.CreateFrame();
                frame.TopMarkers = new[]
                {
                    new MarkerDelta { Name = "SpikeMaker.Update()", SelfMs = 65, Calls = 1, GcAllocBytes = 2048 }
                };
                var source = new ProjectSourceAccess(projectRoot);
                string excerpts = null;
                if (provider is ClaudeCliProvider claude && CliExecutableLocator.IsBatchScript(claude.LocateExecutable().Path))
                {
                    // 批处理入口只能使用摘录，其余入口通过源码工具发现文件。
                    excerpts = SourceExcerpts.Build(frame, source, CancellationToken.None);
                    TestContext.WriteLine("Claude batch wrapper: validating prompt excerpts.");
                }

                var prompt = AnalysisPrompt.Build(record.FrameCount, frame, sourceAllowed: true, sourceExcerpts: excerpts);
                var request = new AIAnalysisRequest(prompt, null, null, TimeSpan.FromSeconds(180), source);
                var report = AnalysisReportParser.Parse(provider.Request(request, CancellationToken.None));
                TestContext.WriteLine($"Code references from {provider.DisplayName}");
                foreach (var reference in report.CodeReferences)
                    TestContext.WriteLine($"{reference.File}:{reference.Line} {reference.Note}");
                Assert.That(report.CodeReferences.Any(reference => reference.File == relativeFile), Is.True);
            }
            finally
            {
                if (Directory.Exists(projectRoot))
                    Directory.Delete(projectRoot, recursive: true);
            }
        }

        private static AIProviderStatus ReadStatus(IAIProvider provider)
        {
            try
            {
                var status = provider.GetStatus(CancellationToken.None);
                TestContext.WriteLine($"{provider.DisplayName}: {status.Availability}. {status.Message}");
                return status;
            }
            catch (AIProviderException error)
            {
                TestContext.WriteLine($"{provider.DisplayName}: {error.Message}");
                return new AIProviderStatus(AIAvailability.NotInstalled, error.Message);
            }
        }

        private static IAIProvider[] CreateProviders()
        {
            var locator = new CliExecutableLocator();
            var runner = new CliProcessRunner();
            return new IAIProvider[] { new ClaudeCliProvider(locator, runner), new CodexCliProvider(locator, runner) };
        }
    }
}
