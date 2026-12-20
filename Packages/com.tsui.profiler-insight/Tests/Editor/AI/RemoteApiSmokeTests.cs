using System;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Tests.AI
{
    internal sealed class RemoteApiSmokeTests
    {
        [Test, Explicit, Category("RemoteApi")]
        public void DeepSeekListsModelsAndAnalyzesASyntheticFrame()
        {
            var key = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
            if (string.IsNullOrWhiteSpace(key))
                Assert.Ignore("Set DEEPSEEK_API_KEY to run this test.");

            var model = OpenAICompatibleProvider.DefaultDeepSeekModel;
            var provider = new OpenAICompatibleProvider(AIChannel.DeepSeek, new HttpWebRequestTransport(),
                null, model, new ResolvedApiKey(key.Trim()));
            var timeout = TimeSpan.FromSeconds(180);
            var models = provider.FetchModels(timeout, CancellationToken.None).Models;
            Assert.That(models, Is.Not.Empty);
            if (!models.Any(entry => entry.Id == model))
                model = models[0].Id;

            var frame = new FrameAnalysis { FrameIndex = 1, FrameMs = 70, HasBaseline = true, BaselineMs = 16 };
            var prompt = AnalysisPrompt.Build(1, frame);
            var report = AnalysisReportParser.Parse(provider.Request(new AIAnalysisRequest(prompt, model, null, timeout), CancellationToken.None));
            Assert.That(report.Title, Is.Not.Empty);
        }
    }
}
