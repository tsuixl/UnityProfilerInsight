using System;
using System.Collections.Generic;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Core
{
    internal interface IInsightDataProvider
    {
        event Action RecordsChanged;
        IReadOnlyList<CaptureRecord> Records { get; }
        bool CanRequestAnalysis { get; }
        CaptureRecord CaptureFrame(long frameIndex);
        bool IsFrameAvailable(CaptureRecord record);
        FrameAnalysis GetAnalysis(CaptureRecord record);
        AIAnalysisReport GetReport(CaptureRecord record);
        AIAnalysisReport RequestAnalysis(CaptureRecord record);
    }
}
