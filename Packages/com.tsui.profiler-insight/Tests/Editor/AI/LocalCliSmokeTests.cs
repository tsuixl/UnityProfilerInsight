using System;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;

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
