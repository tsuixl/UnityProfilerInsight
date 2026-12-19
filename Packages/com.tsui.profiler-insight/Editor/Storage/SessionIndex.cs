using System;
using System.Collections.Generic;
using System.Globalization;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Storage
{
    internal sealed class SessionIndex
    {
        internal const string IdTimeFormat = "yyyyMMdd-HHmmss";

        public SessionIndex(string id, DateTime createdAtUtc)
        {
            Id = id;
            CreatedAtUtc = createdAtUtc;
        }

        public string Id { get; }
        public DateTime CreatedAtUtc { get; }
        public double? StartMs { get; set; }
        public int NextRecordId { get; set; } = 1;
        public List<CaptureRecord> Records { get; } = new List<CaptureRecord>();

        internal static bool TryParseId(string id, out DateTime localTime, out int sequence)
        {
            localTime = default;
            sequence = 1;
            const int dateLength = 15;
            if (id == null || id.Length < dateLength || id.Length > dateLength + 11 ||
                !DateTime.TryParseExact(id.Substring(0, dateLength), IdTimeFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal, out localTime))
                return false;

            if (id.Length == dateLength)
                return true;

            return id.Length > dateLength + 1 && id[dateLength] == '-' && id[dateLength + 1] != '0' &&
                int.TryParse(id.Substring(dateLength + 1), NumberStyles.None, CultureInfo.InvariantCulture,
                    out sequence) && sequence >= 2;
        }
    }
}
