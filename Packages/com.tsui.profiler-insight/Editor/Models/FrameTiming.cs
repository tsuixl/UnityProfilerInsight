namespace Tsui.ProfilerInsight.Models
{
    internal readonly struct FrameTiming
    {
        public FrameTiming(double frameMs, double frameStartMs, double editorLoopMs)
        {
            FrameMs = frameMs;
            FrameStartMs = frameStartMs;
            EditorLoopMs = editorLoopMs;
        }

        // 已扣除被排除的 EditorLoop 时间。
        public double FrameMs { get; }
        public double FrameStartMs { get; }
        public double EditorLoopMs { get; }
    }
}
