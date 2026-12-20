using System;
using System.Collections.Generic;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Core
{
    internal interface IInsightDataProvider
    {
        event Action RecordsChanged;
        event Action<CaptureRecord> AnalysisStateChanged;
        IReadOnlyList<CaptureRecord> Records { get; }
        IReadOnlyList<SessionInfo> Sessions { get; }
        string ViewedSessionId { get; }
        bool CanRequestAnalysis { get; }
        IAIChoiceSource AnalysisChoices { get; }
        bool IsAnalysisRunning { get; }
        void ViewSession(string sessionId);
        CaptureRecord CaptureFrame(long frameIndex);
        bool IsFrameAvailable(CaptureRecord record);
        FrameAnalysis GetAnalysis(CaptureRecord record);
        string ExportJson(CaptureRecord record);
        AIAnalysisReport GetReport(CaptureRecord record);
        AIAnalysisStatus GetAnalysisStatus(CaptureRecord record);
        void RequestAnalysis(CaptureRecord record, AIAnalysisChoice? choice = null);
        void CancelAnalysis();
        void DeleteRecord(CaptureRecord record);
    }
}
