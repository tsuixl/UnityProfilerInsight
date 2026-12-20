using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Settings;
using Tsui.ProfilerInsight.Tests.Settings;

namespace Tsui.ProfilerInsight.Tests.AI
{
    internal sealed class TestAIProvider : IAIProvider
    {
        public TestAIProvider(AIChannel channel = AIChannel.ClaudeCli)
        {
            Channel = channel;
        }

        public AIChannel Channel { get; }
        public string DisplayName => Channel.ToString();
        public Func<CancellationToken, AIProviderStatus> Status { get; set; } =
            _ => new AIProviderStatus(AIAvailability.Available, "Ready");
        public Func<AIAnalysisRequest, CancellationToken, string> Analyze { get; set; } =
            (_, _) => AnalysisTestData.ValidReport;

        public AIProviderStatus GetStatus(CancellationToken cancellation) => Status(cancellation);

        public string Request(AIAnalysisRequest request, CancellationToken cancellation)
        {
            return Analyze(request, cancellation);
        }
    }

    internal sealed class AIAnalysisServiceTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void AutoChecksClaudeFirstAndFallsBackToCodexOnlyWhenUnavailable(bool claudeAvailable)
        {
            var calls = new List<string>();
            var claude = new TestAIProvider
            {
                Status = _ =>
                {
                    calls.Add("Claude status");
                    return new AIProviderStatus(claudeAvailable ? AIAvailability.Available : AIAvailability.NotSignedIn, "Sign in");
                },
                Analyze = (request, _) =>
                {
                    calls.Add($"Claude {request.Model} {request.Timeout.TotalSeconds:0}");
                    return AnalysisTestData.ValidReport;
                }
            };
            var codex = new TestAIProvider(AIChannel.CodexCli)
            {
                Status = _ =>
                {
                    calls.Add("Codex status");
                    return new AIProviderStatus(AIAvailability.Available, "Ready");
                },
                Analyze = (request, _) =>
                {
                    calls.Add($"Codex {request.Model} {request.Timeout.TotalSeconds:0}");
                    return AnalysisTestData.ValidReport;
                }
            };
            using var service = new AIAnalysisService(new[] { codex, claude }, new AIAnalysisOptions(AIChannel.Auto, "ClaudeModel", "CodexModel", 20));
            AIAnalysisReport report = null;
            Assert.That(Start(service, (result, _) => report = result), Is.True);

            PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);

            Assert.That(calls, Is.EqualTo(claudeAvailable
                ? new[] { "Claude status", "Claude ClaudeModel 20" }
                : new[] { "Claude status", "Codex status", "Codex CodexModel 20" }));
            Assert.That(report, Is.Not.Null);
            Assert.That(report.FrameIndex, Is.EqualTo(42));
            Assert.That(report.ProviderName, Is.EqualTo(claudeAvailable ? claude.DisplayName : codex.DisplayName));
            Assert.That(report.ModelName, Is.EqualTo(claudeAvailable ? "ClaudeModel" : "CodexModel"));
            Assert.That(report.GeneratedAtUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
        }

        [Test]
        public void PassesTheConfiguredTimeoutIntoTheSourcePrompt()
        {
            AIAnalysisRequest received = null;
            var provider = new TestAIProvider
            {
                Analyze = (request, _) =>
                {
                    received = request;
                    return AnalysisTestData.ValidReport;
                }
            };
            var options = new AIAnalysisOptions(AIChannel.Auto, timeoutSeconds: 73);
            using var service = new AIAnalysisService(new[] { provider }, options, Path.GetTempPath);

            Complete(service);

            Assert.That(received.Source, Is.Not.Null);
            Assert.That(received.Timeout, Is.EqualTo(TimeSpan.FromSeconds(73)));
            Assert.That(received.Prompt, Does.Contain("You have about 73 seconds in total"));
        }

        [TestCase(AIChannel.ClaudeCli, " opus ", "high", "opus (high)")]
        [TestCase(AIChannel.CodexCli, null, "xhigh", "CLI default (xhigh)")]
        [TestCase(AIChannel.DeepSeek, "deepseek-flash", "max", "deepseek-flash (max)")]
        [TestCase(AIChannel.OpenAICompatible, "custom", null, "custom")]
        public void UsesTheSelectedChannelsEffortAndRecordsItInTheReport(
            AIChannel channel, string model, string expectedEffort, string reportModel)
        {
            var settings = new InsightSettingsValues
            {
                defaultAIChannel = channel,
                claudeModel = model,
                codexModel = model,
                deepSeekModel = model,
                openAICompatibleModel = model,
                claudeEffort = " high ",
                codexEffort = " xhigh ",
                deepSeekEffort = " max ",
                openAICompatibleEffort = " \t "
            };
            string receivedEffort = null;
            var provider = new TestAIProvider(channel)
            {
                Analyze = (request, _) =>
                {
                    receivedEffort = request.Effort;
                    return AnalysisTestData.ValidReport;
                }
            };
            using var service = new AIAnalysisService(new[] { provider }, settings.GetAIAnalysisOptions());

            var report = Complete(service);

            Assert.That(receivedEffort, Is.EqualTo(expectedEffort));
            Assert.That(report.ModelName, Is.EqualTo(reportModel));
        }

        [Test]
        public void FixedUnavailableProviderReturnsItsStatusWithoutFallback()
        {
            var claudeChecks = 0;
            var claude = new TestAIProvider
            {
                Status = _ =>
                {
                    Interlocked.Increment(ref claudeChecks);
                    return new AIProviderStatus(AIAvailability.Available, "Ready");
                }
            };
            var codex = new TestAIProvider(AIChannel.CodexCli)
            {
                Status = _ => new AIProviderStatus(AIAvailability.NotSignedIn, "Run codex login.")
            };
            using var service = new AIAnalysisService(new[] { claude, codex }, new AIAnalysisOptions(AIChannel.CodexCli));
            string error = null;
            Assert.That(Start(service, (_, message) => error = message), Is.True);

            PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);

            Assert.That(error, Is.EqualTo("Run codex login."));
            Assert.That(claudeChecks, Is.Zero);
        }

        [Test]
        public void AutoIncludesInstallGuidanceWhenAllProvidersAreUnavailable()
        {
            var claude = new TestAIProvider { Status = _ => throw new AIProviderException("Claude status timed out.") };
            var codex = new TestAIProvider(AIChannel.CodexCli)
            {
                Status = _ => new AIProviderStatus(AIAvailability.NotInstalled, "Codex is missing.")
            };
            var http = new TestAIProvider(AIChannel.DeepSeek)
            {
                Status = _ => new AIProviderStatus(AIAvailability.NotConfigured, "DeepSeek API key is missing.")
            };
            using var service = new AIAnalysisService(new[] { claude, codex, http }, new AIAnalysisOptions(AIChannel.Auto));
            string error = null;
            Assert.That(Start(service, (_, message) => error = message), Is.True);

            PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);

            Assert.That(error, Does.Contain("Install and sign in").And.Contain("Claude status timed out")
                .And.Contain("Codex is missing").And.Contain("DeepSeek API key is missing"));
        }

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(false, false)]
        public void AutoAndFixedChannelsCanAnalyzeWithBothHttpProviders(bool auto, bool useDeepSeek)
        {
            const string compatibleUrl = "https://example.invalid/custom/v1";
            const string compatibleModel = "fake-compatible-model";
            var fakeKey = new ResolvedApiKey("fake-http-analysis-key");
            var calls = new List<AIChannel>();
            var claude = UnavailableCli(AIChannel.ClaudeCli);
            var codex = UnavailableCli(AIChannel.CodexCli);
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, FakeHttpTransport.Completion(AnalysisTestData.ValidReport)) };
            var deepSeek = new OpenAICompatibleProvider(AIChannel.DeepSeek, http, null, OpenAICompatibleProvider.DefaultDeepSeekModel,
                useDeepSeek || !auto ? fakeKey : default);
            var compatible = new OpenAICompatibleProvider(AIChannel.OpenAICompatible, http, compatibleUrl, compatibleModel, fakeKey);
            var selected = useDeepSeek ? AIChannel.DeepSeek : AIChannel.OpenAICompatible;
            var options = new AIAnalysisOptions(auto ? AIChannel.Auto : selected,
                deepSeekModel: OpenAICompatibleProvider.DefaultDeepSeekModel, openAICompatibleModel: compatibleModel);
            using var service = new AIAnalysisService(new IAIProvider[] { compatible, deepSeek, codex, claude }, options);

            var report = Complete(service);

            Assert.That(calls, Is.EqualTo(auto ? new[] { AIChannel.ClaudeCli, AIChannel.CodexCli } : Array.Empty<AIChannel>()));
            Assert.That(http.Requests, Has.Count.EqualTo(1));
            Assert.That(http.Requests[0].Url, Is.EqualTo((useDeepSeek ? OpenAICompatibleProvider.DeepSeekBaseUrl : compatibleUrl) + "/chat/completions"));
            Assert.That(report.ModelName, Is.EqualTo(useDeepSeek ? OpenAICompatibleProvider.DefaultDeepSeekModel : compatibleModel));
            Assert.That(report.ProviderName, Is.EqualTo(useDeepSeek ? deepSeek.DisplayName : compatible.DisplayName));

            TestAIProvider UnavailableCli(AIChannel channel)
            {
                return new TestAIProvider(channel)
                {
                    Status = _ =>
                    {
                        calls.Add(channel);
                        return new AIProviderStatus(AIAvailability.NotSignedIn, "Sign in");
                    }
                };
            }
        }

        [Test]
        public void NextRequestReadsTheCurrentSettingsAndCredentials()
        {
            var settings = new InsightSettingsValues
            {
                defaultAIChannel = AIChannel.DeepSeek,
                deepSeekModel = "first-model",
                aiRequestTimeoutSeconds = 20
            };
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, FakeHttpTransport.Completion(AnalysisTestData.ValidReport)) };
            var keys = new ApiKeys(new MemoryApiKeyStore(), _ => null);
            keys.Save(AIChannel.DeepSeek, "fake-first-key");
            var factory = new AIProviderFactory(keys, http);
            using var service = new AIAnalysisService(() => factory.CreateProviders(settings), settings.GetAIAnalysisOptions);

            Assert.That(Complete(service).ModelName, Is.EqualTo("first-model"));
            settings.defaultAIChannel = AIChannel.OpenAICompatible;
            settings.openAICompatibleBaseUrl = "https://example.invalid/custom";
            settings.openAICompatibleModel = "next-model";
            settings.aiRequestTimeoutSeconds = 30;
            settings.reportLanguage = AIReportLanguage.SimplifiedChinese;
            keys.Save(AIChannel.OpenAICompatible, "fake-next-key");

            Assert.That(Complete(service).ModelName, Is.EqualTo("next-model"));
            Assert.That(http.Requests[0].Body, Does.Contain("Write the report content in English"));
            Assert.That(http.Requests[0].Authorization, Is.EqualTo("Bearer fake-first-key"));
            Assert.That(http.Requests[1].Body, Does.Contain("Write the report content in Simplified Chinese").And.Contain("next-model"));
            Assert.That(http.Requests[1].Url, Is.EqualTo("https://example.invalid/custom/chat/completions"));
            Assert.That(http.Requests[1].Authorization, Is.EqualTo("Bearer fake-next-key"));
            Assert.That(http.Requests[1].Timeout, Is.GreaterThan(http.Requests[0].Timeout));
        }

        [Test]
        public void OnlyOneRequestRunsAndCallbacksWaitForTheMainThreadPump()
        {
            using var workerEntered = new ManualResetEventSlim();
            var mainThread = Thread.CurrentThread.ManagedThreadId;
            var workerThread = mainThread;
            var callbackThread = 0;
            var progressThread = 0;
            var fake = new TestAIProvider
            {
                Analyze = (_, _) =>
                {
                    workerThread = Thread.CurrentThread.ManagedThreadId;
                    workerEntered.Set();
                    return AnalysisTestData.ValidReport;
                }
            };
            using var service = new AIAnalysisService(new[] { fake }, new AIAnalysisOptions(AIChannel.Auto));
            Assert.That(service.TryStart(AnalysisTestData.CreateRecord(), AnalysisTestData.CreateFrame(),
                _ => progressThread = Thread.CurrentThread.ManagedThreadId,
                (_, _) => callbackThread = Thread.CurrentThread.ManagedThreadId), Is.True);
            Assert.That(workerEntered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(workerThread, Is.Not.EqualTo(mainThread));
            Assert.That(callbackThread, Is.Zero);
            Assert.That(progressThread, Is.Zero);
            Assert.That(Start(service, (_, _) => { }), Is.False);

            PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);

            Assert.That(progressThread, Is.EqualTo(mainThread));
            Assert.That(callbackThread, Is.EqualTo(mainThread));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CancellationStopsBackgroundWorkAndDoesNotDeliverAReport(bool dispose)
        {
            using var workerEntered = new ManualResetEventSlim();
            using var workerCanceled = new ManualResetEventSlim();
            var fake = new TestAIProvider
            {
                Analyze = (_, token) =>
                {
                    workerEntered.Set();
                    if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
                        workerCanceled.Set();
                    return AnalysisTestData.ValidReport;
                }
            };
            using var service = new AIAnalysisService(new[] { fake }, new AIAnalysisOptions(AIChannel.Auto));
            var completed = false;
            AIAnalysisReport report = null;
            string error = null;
            Assert.That(Start(service, (result, message) =>
            {
                completed = true;
                report = result;
                error = message;
            }), Is.True);
            Assert.That(workerEntered.Wait(TimeSpan.FromSeconds(5)), Is.True);

            if (dispose)
                service.Dispose();
            else
            {
                Assert.That(service.Cancel(), Is.True);
                PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);
            }

            Assert.That(workerCanceled.IsSet, Is.True);
            Assert.That(completed, Is.EqualTo(!dispose));
            Assert.That(report, Is.Null);
            Assert.That(error, Is.Null);
        }

        internal static void PumpUntil(Func<bool> done, Action pump)
        {
            var wait = Stopwatch.StartNew();
            while (!done() && wait.Elapsed < TimeSpan.FromSeconds(5))
            {
                pump();
                if (!done())
                    Thread.Sleep(5);
            }
            Assert.That(done(), Is.True, "The analysis did not complete.");
        }

        private static bool Start(AIAnalysisService service, Action<AIAnalysisReport, string> completed)
        {
            return service.TryStart(AnalysisTestData.CreateRecord(), AnalysisTestData.CreateFrame(), null, completed);
        }

        private static AIAnalysisReport Complete(AIAnalysisService service)
        {
            AIAnalysisReport report = null;
            string error = null;
            Assert.That(Start(service, (result, message) => { report = result; error = message; }), Is.True);
            PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);
            Assert.That(error, Is.Null);
            Assert.That(report, Is.Not.Null);
            return report;
        }
    }
}
