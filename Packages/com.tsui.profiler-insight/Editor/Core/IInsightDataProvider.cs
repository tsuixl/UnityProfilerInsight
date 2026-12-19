using System.Collections.Generic;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Core
{
    internal interface IInsightDataProvider
    {
        IReadOnlyList<CaptureRecord> Records { get; }
        bool CanRequestAnalysis { get; }
        CaptureRecord CaptureFrame(long frameIndex);
        FrameAnalysis GetAnalysis(CaptureRecord record);
        AIAnalysisReport GetReport(CaptureRecord record);
        AIAnalysisReport RequestAnalysis(CaptureRecord record);
    }
}
