using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Models;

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
        public Func<string, string, TimeSpan, CancellationToken, string> Analyze { get; set; } =
            (_, _, _, _) => AnalysisTestData.ValidReport;

        public AIProviderStatus GetStatus(CancellationToken cancellation) => Status(cancellation);

        public string Request(string prompt, string model, TimeSpan timeout, CancellationToken cancellation)
        {
            return Analyze(prompt, model, timeout, cancellation);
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
                Analyze = (_, model, timeout, _) =>
                {
                    calls.Add($"Claude {model} {timeout.TotalSeconds:0}");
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
                Analyze = (_, model, timeout, _) =>
                {
                    calls.Add($"Codex {model} {timeout.TotalSeconds:0}");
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
            var http = new TestAIProvider(AIChannel.DeepSeek);
            using var service = new AIAnalysisService(new[] { claude, codex, http }, new AIAnalysisOptions(AIChannel.Auto));
            string error = null;
            Assert.That(Start(service, (_, message) => error = message), Is.True);

            PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);

            Assert.That(error, Does.Contain("Install and sign in").And.Contain("Claude status timed out").And.Contain("Codex is missing"));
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
                Analyze = (_, _, _, _) =>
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
                Analyze = (_, _, _, token) =>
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
    }
}
