using System;
using System.Threading;

namespace Tsui.ProfilerInsight.AI
{
    internal enum AIChannel
    {
        Auto,
        ClaudeCli,
        CodexCli,
        DeepSeek,
        OpenAICompatible
    }

    internal enum AIAvailability
    {
        NotInstalled,
        NotSignedIn,
        Available,
        NotConfigured
    }

    internal readonly struct AIProviderStatus
    {
        public AIProviderStatus(AIAvailability availability, string message)
        {
            Availability = availability;
            Message = message;
        }

        public AIAvailability Availability { get; }
        public string Message { get; }
    }

    internal sealed class AIAnalysisRequest
    {
        public AIAnalysisRequest(string prompt, string model, string effort, TimeSpan timeout,
            ProjectSourceAccess source = null)
        {
            Prompt = prompt;
            Model = model;
            Effort = effort;
            Timeout = timeout;
            Source = source;
        }

        public string Prompt { get; }
        public string Model { get; }
        public string Effort { get; }
        public TimeSpan Timeout { get; }
        public ProjectSourceAccess Source { get; }
        public string Schema => AnalysisReportParser.GetSchema(Source != null);
    }

    internal interface IAIProvider
    {
        AIChannel Channel { get; }
        string DisplayName { get; }
        AIProviderStatus GetStatus(CancellationToken cancellation);
        string Request(AIAnalysisRequest request, CancellationToken cancellation);
    }

    internal interface ICliExecutableSource
    {
        // 查询实际使用的可执行文件，涉及磁盘访问，应在后台线程调用。
        CliExecutableLocation LocateExecutable();
    }

    internal sealed class AIProviderException : Exception
    {
        public AIProviderException(string message) : base(message)
        {
        }
    }
}
