using System;
using System.Collections.Generic;

namespace Tsui.ProfilerInsight.Models
{
    internal sealed class FrameAnalysis
    {
        public long FrameIndex { get; set; }
        public double FrameMs { get; set; }
        public double EditorLoopMs { get; set; }
        public double BaselineMs { get; set; }
        public bool HasBaseline { get; set; }
        public long GcAllocBytes { get; set; }
        public bool IsTruncated { get; set; }
        public IReadOnlyList<MarkerDelta> TopMarkers { get; set; } = Array.Empty<MarkerDelta>();
        public IReadOnlyList<SampleNode> Roots { get; set; } = Array.Empty<SampleNode>();
    }
}
