using System;

namespace Tsui.ProfilerInsight.Models
{
    internal sealed class SessionInfo
    {
        public SessionInfo(string id, DateTime createdAtUtc, int recordCount, bool isCurrent)
        {
            Id = id;
            CreatedAtUtc = createdAtUtc;
            RecordCount = recordCount;
            IsCurrent = isCurrent;
        }

        public string Id { get; }
        public DateTime CreatedAtUtc { get; }
        public int RecordCount { get; }
        public bool IsCurrent { get; }
    }
}
