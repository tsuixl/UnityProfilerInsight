using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.AI
{
    internal readonly struct AIAnalysisOptions
    {
        public AIAnalysisOptions(AIChannel channel, string claudeModel = null, string codexModel = null, int timeoutSeconds = 180)
        {
            Channel = channel;
            ClaudeModel = claudeModel;
            CodexModel = codexModel;
            Timeout = TimeSpan.FromSeconds(timeoutSeconds > 0 ? timeoutSeconds : 180);
        }

        public AIChannel Channel { get; }
        public string ClaudeModel { get; }
        public string CodexModel { get; }
        public TimeSpan Timeout { get; }

        public string ModelFor(AIChannel channel)
        {
            return (channel == AIChannel.ClaudeCli ? ClaudeModel : channel == AIChannel.CodexCli ? CodexModel : null)?.Trim();
        }
    }

    internal sealed class AIAnalysisService : IDisposable
    {
        private static readonly AIChannel[] AutoOrder = { AIChannel.ClaudeCli, AIChannel.CodexCli };
        private readonly IReadOnlyDictionary<AIChannel, IAIProvider> providers;
        private readonly AIAnalysisOptions options;
        private readonly ConcurrentQueue<Action> mainThread = new ConcurrentQueue<Action>();
        private CancellationTokenSource cancellation;
        private Task worker;
        private bool disposed;

        public AIAnalysisService(IEnumerable<IAIProvider> providers, AIAnalysisOptions options)
        {
            this.providers = providers.ToDictionary(provider => provider.Channel);
            this.options = options;
        }

        public bool IsRunning => cancellation != null;

        public string InitialMessage
        {
            get
            {
                if (providers.TryGetValue(options.Channel, out var provider))
                    return $"Checking {provider.DisplayName} sign-in…";
                return options.Channel == AIChannel.Auto ? "Checking Claude Code CLI and Codex CLI availability…" : "Checking the selected AI provider…";
            }
        }

        // 状态切换、回调与释放由编辑器主线程驱动。
        public bool TryStart(CaptureRecord record, FrameAnalysis frame, Action<string> progress,
            Action<AIAnalysisReport, string> completed)
        {
            if (disposed || IsRunning)
                return false;

            var source = new CancellationTokenSource();
            cancellation = source;
            var frameIndex = frame.FrameIndex;
            var segmentFrames = record.FrameCount;
            worker = Task.Run(() =>
            {
                AIAnalysisReport report = null;
                string error = null;
                try
                {
                    var provider = SelectProvider(source.Token);
                    var model = options.ModelFor(provider.Channel);
                    mainThread.Enqueue(() =>
                    {
                        if (!source.IsCancellationRequested)
                            progress?.Invoke($"Analyzing with {provider.DisplayName}…");
                    });
                    var prompt = AnalysisPrompt.Build(segmentFrames, frame);
                    var output = provider.Request(prompt, model, options.Timeout, source.Token);
                    report = AnalysisReportParser.Parse(output);
                    report.FrameIndex = frameIndex;
                    report.ProviderName = provider.DisplayName;
                    report.ModelName = string.IsNullOrEmpty(model) ? "CLI default" : model;
                    report.GeneratedAtUtc = DateTime.UtcNow;
                }
                catch (OperationCanceledException) when (source.IsCancellationRequested)
                {
                }
                catch (AIProviderException failure)
                {
                    error = failure.Message;
                }
                catch (Exception)
                {
                    error = "AI analysis failed unexpectedly. Check the local CLI and try again.";
                }

                mainThread.Enqueue(() =>
                {
                    var wasCanceled = source.IsCancellationRequested;
                    cancellation = null;
                    source.Dispose();
                    completed?.Invoke(wasCanceled ? null : report, wasCanceled ? null : error);
                });
            });
            return true;
        }

        public bool Cancel()
        {
            if (cancellation == null || cancellation.IsCancellationRequested)
                return false;
            cancellation.Cancel();
            return true;
        }

        public void ProcessCallbacks()
        {
            while (!disposed && mainThread.TryDequeue(out var callback))
                callback();
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            Cancel();
            worker?.GetAwaiter().GetResult();
            cancellation?.Dispose();
            cancellation = null;
            while (mainThread.TryDequeue(out _))
            {
            }
        }

        private IAIProvider SelectProvider(CancellationToken token)
        {
            if (options.Channel != AIChannel.Auto)
            {
                if (!providers.TryGetValue(options.Channel, out var fixedProvider))
                    throw new AIProviderException("The selected AI provider is unavailable. Select Auto, Claude Code CLI, or Codex CLI.");
                var status = fixedProvider.GetStatus(token);
                if (status.Availability != AIAvailability.Available)
                    throw new AIProviderException(status.Message);
                return fixedProvider;
            }

            var reasons = new List<string>();
            foreach (var channel in AutoOrder)
            {
                token.ThrowIfCancellationRequested();
                if (!providers.TryGetValue(channel, out var provider))
                    continue;
                try
                {
                    var status = provider.GetStatus(token);
                    if (status.Availability == AIAvailability.Available)
                        return provider;
                    reasons.Add(status.Message);
                }
                catch (AIProviderException error)
                {
                    reasons.Add(error.Message);
                }
            }

            throw new AIProviderException("No AI provider is available. Install and sign in to Claude Code CLI or Codex CLI, then try again."
                + (reasons.Count > 0 ? "\n\n" + string.Join("\n", reasons) : string.Empty));
        }
    }
}
