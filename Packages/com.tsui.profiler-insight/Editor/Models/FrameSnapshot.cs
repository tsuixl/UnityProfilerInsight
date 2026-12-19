using System;
using System.Collections.Generic;

namespace Tsui.ProfilerInsight.Models
{
    internal sealed class FrameSnapshot
    {
        public long FrameIndex { get; set; }
        public double FrameMs { get; set; }
        public double FrameStartMs { get; set; }
        public double EditorLoopMs { get; set; }
        public long GcAllocBytes { get; set; }
        public IReadOnlyList<SampleNode> Roots { get; set; } = Array.Empty<SampleNode>();
        public bool IsTruncated { get; set; }
    }
}
