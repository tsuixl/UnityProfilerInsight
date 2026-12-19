using System.Collections.Generic;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Core
{
    internal interface IInsightDataProvider
    {
        IReadOnlyList<StutterEvent> Events { get; }
        FrameAnalysis GetEventAnalysis(StutterEvent stutter);
        FrameAnalysis GetFrameAnalysis(long frameIndex);
        AIAnalysisReport GetReport(long frameIndex);
        AIAnalysisReport RequestAnalysis(long frameIndex);
    }
}
