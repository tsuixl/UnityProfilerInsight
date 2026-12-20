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
        private static readonly string ReportWithReference = AnalysisTestData.ValidReport.Insert(AnalysisTestData.ValidReport.Length - 1,
            ",\"codeReferences\":[{\"file\":\"Assets/Example.cs\",\"line\":11,\"note\":\"Allocates in the loop.\",\"fix\":\"\",\"code\":\"\"}]");

        [TestCase(false, true, true, "off")]
        [TestCase(true, false, false, "no source")]
        [TestCase(true, true, false, "no locations")]
        [TestCase(true, true, true, "no evidence")]
        public void SkipsTheSecondRequestWhenTracingCannotRun(bool traceEnabled, bool sourceEnabled, bool hasReference, string scenario)
        {
            var requests = 0;
            var history = new TestHistory { Evidence = new HistoryEvidence("No history") };
            var provider = new TestAIProvider
            {
                Analyze = (_, _) =>
                {
                    requests++;
                    return hasReference ? ReportWithReference : AnalysisTestData.ValidReport;
                }
            };
            var options = new AIAnalysisOptions(AIChannel.Auto, allowSourceAccess: sourceEnabled, traceAuthors: traceEnabled);
            using var service = new AIAnalysisService(new[] { provider }, options, Path.GetTempPath, history);

            var report = Complete(service);

            Assert.That(requests, Is.EqualTo(1));
            Assert.That(history.Calls, Is.EqualTo(scenario == "no evidence" ? 1 : 0));
            if (scenario == "no evidence")
                Assert.That(report.CodeReferences[0].TraceNote, Is.EqualTo("No history"));
            else if (hasReference)
                Assert.That(report.CodeReferences[0].TraceNote, Is.Empty);
            else
                Assert.That(report.CodeReferences, Is.Empty);
        }

        [TestCase(AIChannel.ClaudeCli)]
        [TestCase(AIChannel.CodexCli)]
        [TestCase(AIChannel.DeepSeek)]
        [TestCase(AIChannel.OpenAICompatible)]
        public void TracesInTheSameChannelWithNoSourceToolsAndReportsProgress(AIChannel channel)
        {
            var requests = new List<AIAnalysisRequest>();
            var progress = new List<string>();
            var history = new TestHistory();
            var provider = new TestAIProvider(channel)
            {
                Analyze = (request, _) =>
                {
                    requests.Add(request);
                    return requests.Count == 1 ? ReportWithReference :
                        "{\"traces\":[{\"index\":0,\"revision\":\"r12\",\"author\":\"\",\"note\":\"The allocation was added here.\"}]}";
                }
            };
            var options = new AIAnalysisOptions(channel, "selected-model", "selected-model", 10,
                "selected-model", "selected-model", AIReportLanguage.SimplifiedChinese, "high", "high", "high", "high");
            using var service = new AIAnalysisService(new[] { provider }, options, Path.GetTempPath, history);
            var thread = Thread.CurrentThread.ManagedThreadId;
            AIAnalysisReport report = null;
            string error = null;
            Assert.That(service.TryStart(AnalysisTestData.CreateRecord(), AnalysisTestData.CreateFrame(), message =>
            {
                Assert.That(Thread.CurrentThread.ManagedThreadId, Is.EqualTo(thread));
                progress.Add(message);
            }, (result, message) => { report = result; error = message; }), Is.True);

            PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);

            Assert.That(error, Is.Null);
            Assert.That(requests, Has.Count.EqualTo(2));
            Assert.That(requests[0].Source, Is.Not.Null);
            Assert.That(requests[1].Source, Is.Null);
            Assert.That(requests[1].Schema, Is.EqualTo(AuthorTrace.Schema));
            Assert.That(requests[1].Model, Is.EqualTo(requests[0].Model));
            Assert.That(requests[1].Effort, Is.EqualTo(requests[0].Effort));
            Assert.That(requests[1].Prompt, Does.Contain("Simplified Chinese").And.Contain("Assets/Example.cs:11"));
            Assert.That(requests[1].Timeout, Is.GreaterThan(TimeSpan.Zero).And.LessThanOrEqualTo(history.Timeout));
            Assert.That(history.Calls, Is.EqualTo(1));
            Assert.That(progress, Does.Contain("Tracing who introduced the problem…"));
            Assert.That(report.CodeReferences[0].Author, Is.EqualTo("Vera Vector"));
            Assert.That(report.CodeReferences[0].TraceNote, Is.EqualTo("The allocation was added here."));
        }

        [TestCase("provider", "AI provider could not complete")]
        [TestCase("json", "response was not valid")]
        [TestCase("timeout", "time limit was reached")]
        [TestCase("history timeout", "time limit was reached")]
        public void TraceFailureReturnsTheAnalysisWithAReportSafeReason(string scenario, string reason)
        {
            var requests = 0;
            var provider = new TestAIProvider
            {
                Analyze = (_, _) =>
                {
                    if (++requests == 1)
                        return ReportWithReference;
                    if (scenario == "provider")
                        throw new AIProviderException("token=private C:\\private\\configuration");
                    if (scenario == "timeout")
                        throw new TimeoutException();
                    return "not JSON";
                }
            };
            using var service = new AIAnalysisService(new[] { provider }, new AIAnalysisOptions(AIChannel.Auto),
                Path.GetTempPath, new TestHistory { TimesOut = scenario == "history timeout" });

            var report = Complete(service);

            Assert.That(requests, Is.EqualTo(scenario == "history timeout" ? 1 : 2));
            Assert.That(report.CodeReferences[0].TraceNote, Does.Contain(reason).And.Not.Contain("private"));
            Assert.That(report.CodeReferences[0].Author, Is.Empty);
        }

        [Test]
        public void CancelWhileTracingCancelsTheEntireAnalysis()
        {
            using var tracing = new ManualResetEventSlim();
            var provider = new TestAIProvider
            {
                Analyze = (request, cancellation) =>
                {
                    if (request.Source != null)
                        return ReportWithReference;
                    tracing.Set();
                    cancellation.WaitHandle.WaitOne();
                    cancellation.ThrowIfCancellationRequested();
                    return "";
                }
            };
            using var service = new AIAnalysisService(new[] { provider }, new AIAnalysisOptions(AIChannel.Auto),
                Path.GetTempPath, new TestHistory());
            var completed = false;
            Assert.That(Start(service, (report, error) =>
            {
                Assert.That(report, Is.Null);
                Assert.That(error, Is.Null);
                completed = true;
            }), Is.True);
            Assert.That(tracing.Wait(TimeSpan.FromSeconds(5)), Is.True);

            Assert.That(service.Cancel(), Is.True);
            PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);

            Assert.That(completed, Is.True);
        }

        private sealed class TestHistory : IProjectHistoryAccess
        {
            public HistoryEvidence Evidence = AuthorTraceTests.History();
            public int Calls;
            public TimeSpan Timeout;
            public bool TimesOut;

            public HistoryEvidence Read(string projectRoot, string relativeFile, int line, TimeSpan timeout,
                CancellationToken cancellation)
            {
                Calls++;
                Timeout = timeout;
                if (TimesOut)
                    throw new TimeoutException();
                return Evidence;
            }
        }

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

        [TestCase(null, AIChannel.DeepSeek, "configured-deepseek", "high")]
        [TestCase(AIChannel.Auto, AIChannel.ClaudeCli, "configured-claude", "low")]
        [TestCase(AIChannel.CodexCli, AIChannel.CodexCli, "chosen-model", "xhigh")]
        public void ChoiceOverridesOnlyTheRequestedChannel(AIChannel? selected, AIChannel expectedChannel,
            string expectedModel, string expectedEffort)
        {
            AIAnalysisRequest request = null;
            AIChannel? usedChannel = null;
            var providers = new[]
            {
                MakeProvider(AIChannel.ClaudeCli), MakeProvider(AIChannel.CodexCli), MakeProvider(AIChannel.DeepSeek)
            };
            var options = new AIAnalysisOptions(AIChannel.DeepSeek, claudeModel: "configured-claude",
                deepSeekModel: "configured-deepseek", claudeEffort: "low", deepSeekEffort: "high");
            using var service = new AIAnalysisService(providers, options);
            AIAnalysisChoice? choice = selected.HasValue
                ? new AIAnalysisChoice(selected.Value, "chosen-model", "xhigh") : (AIAnalysisChoice?)null;

            var report = Complete(service, choice);

            Assert.That(usedChannel, Is.EqualTo(expectedChannel));
            Assert.That(request.Model, Is.EqualTo(expectedModel));
            Assert.That(request.Effort, Is.EqualTo(expectedEffort));
            Assert.That(report.ProviderName, Is.EqualTo(expectedChannel.ToString()));
            Assert.That(report.ModelName, Is.EqualTo($"{expectedModel} ({expectedEffort})"));
            Assert.That(Complete(service).ModelName, Is.EqualTo("configured-deepseek (high)"));

            TestAIProvider MakeProvider(AIChannel channel) => new TestAIProvider(channel)
            {
                Analyze = (input, _) =>
                {
                    usedChannel = channel;
                    request = input;
                    return AnalysisTestData.ValidReport;
                }
            };
        }

        [TestCase(null)]
        [TestCase("")]
        public void ConcreteChoiceCanClearConfiguredModelAndEffort(string emptyValue)
        {
            AIAnalysisRequest request = null;
            var provider = new TestAIProvider
            {
                Analyze = (input, _) =>
                {
                    request = input;
                    return AnalysisTestData.ValidReport;
                }
            };
            using var service = new AIAnalysisService(new[] { provider },
                new AIAnalysisOptions(AIChannel.ClaudeCli, claudeModel: "configured", claudeEffort: "high"));

            var report = Complete(service, new AIAnalysisChoice(AIChannel.ClaudeCli, emptyValue, emptyValue));

            Assert.That(request.Model, Is.EqualTo(emptyValue));
            Assert.That(request.Effort, Is.Null);
            Assert.That(report.ModelName, Is.EqualTo("CLI default"));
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

        private static bool Start(AIAnalysisService service, Action<AIAnalysisReport, string> completed, AIAnalysisChoice? choice = null)
        {
            return service.TryStart(AnalysisTestData.CreateRecord(), AnalysisTestData.CreateFrame(), null, completed, choice);
        }

        private static AIAnalysisReport Complete(AIAnalysisService service, AIAnalysisChoice? choice = null)
        {
            AIAnalysisReport report = null;
            string error = null;
            Assert.That(Start(service, (result, message) => { report = result; error = message; }, choice), Is.True);
            PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);
            Assert.That(error, Is.Null);
            Assert.That(report, Is.Not.Null);
            return report;
        }
    }
}
