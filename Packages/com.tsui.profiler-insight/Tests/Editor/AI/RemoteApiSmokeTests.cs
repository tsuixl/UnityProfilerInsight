using System;
using System.IO;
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

        [Test, Explicit, Category("RemoteApi")]
        public void DeepSeekAnalyzesASyntheticFrameWithProjectSource()
        {
            var key = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
            if (string.IsNullOrWhiteSpace(key))
                Assert.Ignore("Set DEEPSEEK_API_KEY to run this test.");

            var root = Path.Combine(Path.GetTempPath(), "ProfilerInsight-" + Guid.NewGuid().ToString("N"));
            var scripts = Path.Combine(root, "Assets", "Scripts");
            Directory.CreateDirectory(scripts);
            try
            {
                File.WriteAllText(Path.Combine(scripts, "SpikeMaker.cs"),
                    "using UnityEngine;\n\npublic sealed class SpikeMaker : MonoBehaviour\n{\n" +
                    "    private byte[] buffer;\n\n    private void Update()\n    {\n" +
                    "        for (var index = 0; index < 50000; index++)\n" +
                    "            buffer = new byte[4096];\n    }\n}\n");
                var access = new ProjectSourceAccess(root);
                var frame = new FrameAnalysis
                {
                    FrameIndex = 1,
                    FrameMs = 70,
                    HasBaseline = true,
                    BaselineMs = 16,
                    TopMarkers = new[] { new MarkerDelta { Name = "SpikeMaker.Update()", SelfMs = 52 } }
                };
                var model = OpenAICompatibleProvider.DefaultDeepSeekModel;
                var provider = new OpenAICompatibleProvider(AIChannel.DeepSeek, new HttpWebRequestTransport(),
                    null, model, new ResolvedApiKey(key.Trim()));
                var excerpts = SourceExcerpts.Build(frame, access, CancellationToken.None);
                var prompt = AnalysisPrompt.Build(1, frame, sourceAllowed: true, sourceExcerpts: excerpts);
                var request = new AIAnalysisRequest(prompt, model, null, TimeSpan.FromSeconds(180), access);
                var report = AnalysisReportParser.Parse(provider.Request(request, CancellationToken.None));

                Assert.That(report.Title, Is.Not.Empty);
                TestContext.WriteLine($"CodeReferences ({report.CodeReferences.Count})");
                foreach (var reference in report.CodeReferences)
                    TestContext.WriteLine($"{reference.File}:{reference.Line} {reference.Note}");
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
