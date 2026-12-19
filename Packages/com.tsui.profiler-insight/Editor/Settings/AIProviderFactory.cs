using Tsui.ProfilerInsight.AI;

namespace Tsui.ProfilerInsight.Settings
{
    internal sealed class AIProviderFactory
    {
        private readonly CliExecutableLocator locator = new CliExecutableLocator();
        private readonly ICliProcessRunner runner = new CliProcessRunner();
        private readonly IHttpTransport transport;
        private readonly ApiKeys keys;

        public AIProviderFactory(ApiKeys keys, IHttpTransport transport = null)
        {
            this.keys = keys;
            this.transport = transport ?? new HttpWebRequestTransport();
        }

        // 在主线程读取 EditorPrefs，每次请求使用独立的通道配置。
        public IAIProvider[] CreateProviders(InsightSettingsValues settings)
        {
            return new[]
            {
                CreateProvider(AIChannel.ClaudeCli, settings),
                CreateProvider(AIChannel.CodexCli, settings),
                CreateProvider(AIChannel.DeepSeek, settings),
                CreateProvider(AIChannel.OpenAICompatible, settings)
            };
        }

        public IAIProvider CreateProvider(AIChannel channel, InsightSettingsValues settings)
        {
            return channel switch
            {
                AIChannel.ClaudeCli => new ClaudeCliProvider(locator, runner, settings.claudeExecutablePath),
                AIChannel.CodexCli => new CodexCliProvider(locator, runner, settings.codexExecutablePath),
                AIChannel.DeepSeek => new OpenAICompatibleProvider(channel, transport, null,
                    settings.deepSeekModel, keys.Resolve(channel, settings.deepSeekKeyEnvironmentVariable)),
                AIChannel.OpenAICompatible => new OpenAICompatibleProvider(channel, transport, settings.openAICompatibleBaseUrl,
                    settings.openAICompatibleModel, keys.Resolve(channel, settings.openAICompatibleKeyEnvironmentVariable)),
                _ => throw new System.ArgumentOutOfRangeException(nameof(channel))
            };
        }
    }
}
