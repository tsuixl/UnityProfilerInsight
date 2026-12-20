using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.AI
{
    internal readonly struct AIAnalysisChoice
    {
        public AIAnalysisChoice(AIChannel channel, string model, string effort)
        {
            Channel = channel;
            Model = model;
            Effort = effort;
        }

        public AIChannel Channel { get; }
        public string Model { get; }
        public string Effort { get; }
    }

    internal interface IAIChoiceSource
    {
        AIAnalysisOptions ReadOptions();
        IAIProvider CreateProvider(AIChannel channel);
    }

    internal readonly struct AIAnalysisOptions
    {
        public AIAnalysisOptions(AIChannel channel, string claudeModel = null, string codexModel = null,
            int timeoutSeconds = DefaultTimeoutSeconds, string deepSeekModel = null, string openAICompatibleModel = null,
            AIReportLanguage language = AIReportLanguage.English, string claudeEffort = null, string codexEffort = null,
            string deepSeekEffort = null, string openAICompatibleEffort = null, bool allowSourceAccess = true,
            bool traceAuthors = true)
        {
            Channel = channel;
            ClaudeModel = claudeModel;
            CodexModel = codexModel;
            DeepSeekModel = deepSeekModel;
            OpenAICompatibleModel = openAICompatibleModel;
            ClaudeEffort = claudeEffort;
            CodexEffort = codexEffort;
            DeepSeekEffort = deepSeekEffort;
            OpenAICompatibleEffort = openAICompatibleEffort;
            Language = language;
            Timeout = TimeSpan.FromSeconds(timeoutSeconds > 0 ? timeoutSeconds : DefaultTimeoutSeconds);
            AllowSourceAccess = allowSourceAccess;
            TraceAuthors = traceAuthors;
        }

        private AIAnalysisOptions(AIAnalysisOptions options, AIAnalysisChoice choice)
        {
            Channel = choice.Channel;
            ClaudeModel = Channel == AIChannel.ClaudeCli ? choice.Model : options.ClaudeModel;
            CodexModel = Channel == AIChannel.CodexCli ? choice.Model : options.CodexModel;
            DeepSeekModel = Channel == AIChannel.DeepSeek ? choice.Model : options.DeepSeekModel;
            OpenAICompatibleModel = Channel == AIChannel.OpenAICompatible ? choice.Model : options.OpenAICompatibleModel;
            ClaudeEffort = Channel == AIChannel.ClaudeCli ? choice.Effort : options.ClaudeEffort;
            CodexEffort = Channel == AIChannel.CodexCli ? choice.Effort : options.CodexEffort;
            DeepSeekEffort = Channel == AIChannel.DeepSeek ? choice.Effort : options.DeepSeekEffort;
            OpenAICompatibleEffort = Channel == AIChannel.OpenAICompatible ? choice.Effort : options.OpenAICompatibleEffort;
            Language = options.Language;
            Timeout = options.Timeout;
            AllowSourceAccess = options.AllowSourceAccess;
            TraceAuthors = options.TraceAuthors;
        }

        public AIAnalysisOptions With(AIAnalysisChoice choice) => new AIAnalysisOptions(this, choice);

        public const int DefaultTimeoutSeconds = 300;
        public AIChannel Channel { get; }
        public string ClaudeModel { get; }
        public string CodexModel { get; }
        public string DeepSeekModel { get; }
        public string OpenAICompatibleModel { get; }
        public string ClaudeEffort { get; }
        public string CodexEffort { get; }
        public string DeepSeekEffort { get; }
        public string OpenAICompatibleEffort { get; }
        public AIReportLanguage Language { get; }
        public TimeSpan Timeout { get; }
        public bool AllowSourceAccess { get; }
        public bool TraceAuthors { get; }

        public string ModelFor(AIChannel channel)
        {
            return (channel switch
            {
                AIChannel.ClaudeCli => ClaudeModel,
                AIChannel.CodexCli => CodexModel,
                AIChannel.DeepSeek => DeepSeekModel,
                AIChannel.OpenAICompatible => OpenAICompatibleModel,
                _ => null
            })?.Trim();
        }

        public string EffortFor(AIChannel channel)
        {
            var effort = channel switch
            {
                AIChannel.ClaudeCli => ClaudeEffort,
                AIChannel.CodexCli => CodexEffort,
                AIChannel.DeepSeek => DeepSeekEffort,
                AIChannel.OpenAICompatible => OpenAICompatibleEffort,
                _ => null
            };
            return string.IsNullOrWhiteSpace(effort) ? null : effort.Trim();
        }
    }

    internal sealed class AIAnalysisService : IAIChoiceSource, IDisposable
    {
        internal static IReadOnlyList<AIChannel> AutoOrder { get; } = Array.AsReadOnly(new[]
            { AIChannel.ClaudeCli, AIChannel.CodexCli, AIChannel.DeepSeek, AIChannel.OpenAICompatible });
        private readonly Func<IEnumerable<IAIProvider>> createProviders;
        private readonly Func<AIAnalysisOptions> readOptions;
        private readonly Func<string> projectRoot;
        private readonly IProjectHistoryAccess history;
        private readonly ConcurrentQueue<Action> mainThread = new ConcurrentQueue<Action>();
        private CancellationTokenSource cancellation;
        private Task worker;
        private bool disposed;

        public AIAnalysisService(IEnumerable<IAIProvider> providers, AIAnalysisOptions options, Func<string> projectRoot = null,
            IProjectHistoryAccess history = null)
            : this(() => providers, () => options, projectRoot, history)
        {
        }

        public AIAnalysisService(Func<IEnumerable<IAIProvider>> createProviders, Func<AIAnalysisOptions> readOptions,
            Func<string> projectRoot = null, IProjectHistoryAccess history = null)
        {
            this.createProviders = createProviders;
            this.readOptions = readOptions;
            this.projectRoot = projectRoot;
            this.history = history ?? new ProjectHistoryAccess();
        }

        public AIAnalysisOptions ReadOptions() => readOptions();

        public IAIProvider CreateProvider(AIChannel channel) =>
            createProviders().FirstOrDefault(provider => provider.Channel == channel);

        public bool IsRunning => cancellation != null;

        public string InitialMessage => "Checking AI provider availability…";

        // 状态切换、回调与释放由编辑器主线程驱动。
        public bool TryStart(CaptureRecord record, FrameAnalysis frame, Action<string> progress,
            Action<AIAnalysisReport, string> completed, AIAnalysisChoice? choice = null)
        {
            if (disposed || IsRunning)
                return false;

            var options = ReadOptions();
            if (choice.HasValue)
                options = options.With(choice.Value);
            var root = options.AllowSourceAccess ? projectRoot?.Invoke() : null;
            var providers = createProviders().ToDictionary(provider => provider.Channel);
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
                    var provider = SelectProvider(providers, options.Channel, source.Token);
                    var model = options.ModelFor(provider.Channel);
                    var effort = options.EffortFor(provider.Channel);
                    mainThread.Enqueue(() =>
                    {
                        if (!source.IsCancellationRequested)
                            progress?.Invoke($"Analyzing with {provider.DisplayName}…");
                    });
                    var access = string.IsNullOrWhiteSpace(root) ? null : new ProjectSourceAccess(root);
                    var excerpts = access == null ? null : SourceExcerpts.Build(frame, access, source.Token);
                    var prompt = AnalysisPrompt.Build(segmentFrames, frame, options.Language, access != null, excerpts, options.Timeout);
                    var request = new AIAnalysisRequest(prompt, model, effort, options.Timeout, access);
                    var output = provider.Request(request, source.Token);
                    report = AnalysisReportParser.Parse(output, access != null);
                    report.UsedSource = access != null;
                    report.FrameIndex = frameIndex;
                    report.ProviderName = provider.DisplayName;
                    report.ModelName = string.IsNullOrEmpty(model) ? "CLI default" : model;
                    if (effort != null)
                        report.ModelName += $" ({effort})";
                    report.GeneratedAtUtc = DateTime.UtcNow;
                    if (options.TraceAuthors && access != null && report.CodeReferences.Count > 0)
                    {
                        mainThread.Enqueue(() =>
                        {
                            if (!source.IsCancellationRequested)
                                progress?.Invoke("Tracing who introduced the problem…");
                        });
                        report.CodeReferences = AuthorTrace.Run(report.CodeReferences, access.ProjectRoot, history, provider,
                            request, options.Language, source.Token);
                    }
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
                    error = "AI analysis failed unexpectedly. Check your AI settings and try again.";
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

        private static IAIProvider SelectProvider(IReadOnlyDictionary<AIChannel, IAIProvider> providers,
            AIChannel selectedChannel, CancellationToken token)
        {
            if (selectedChannel != AIChannel.Auto)
            {
                if (!providers.TryGetValue(selectedChannel, out var fixedProvider))
                    throw new AIProviderException("The selected AI provider is unavailable. Check your AI settings or select Auto.");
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

            throw new AIProviderException("No AI provider is available. Install and sign in to a local CLI or configure an API channel in Preferences."
                + (reasons.Count > 0 ? "\n\n" + string.Join("\n", reasons) : string.Empty));
        }
    }
}
