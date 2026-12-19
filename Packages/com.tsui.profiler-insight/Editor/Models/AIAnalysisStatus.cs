namespace Tsui.ProfilerInsight.Models
{
    internal enum AIAnalysisState
    {
        None,
        Running,
        Failed
    }

    internal readonly struct AIAnalysisStatus
    {
        public AIAnalysisStatus(AIAnalysisState state, string message)
        {
            State = state;
            Message = message;
        }

        public AIAnalysisState State { get; }
        public string Message { get; }
    }
}
