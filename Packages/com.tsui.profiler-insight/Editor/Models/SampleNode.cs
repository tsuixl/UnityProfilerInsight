using System;
using System.Collections.Generic;

namespace Tsui.ProfilerInsight.Models
{
    internal sealed class SampleNode
    {
        public string Name { get; set; }
        public double TotalMs { get; set; }
        public double SelfMs { get; set; }
        public int Calls { get; set; }
        public long GcAllocBytes { get; set; }
        public IReadOnlyList<SampleNode> Children { get; set; } = Array.Empty<SampleNode>();
    }
}
