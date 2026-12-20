using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Tsui.ProfilerInsight.AI
{
    internal sealed class HistoryRevision
    {
        public HistoryRevision(string revision, string author, string date, string message,
            string committer = null, string diff = "", string originalLocation = null)
        {
            Revision = revision;
            Author = author;
            Date = date;
            Message = message;
            Committer = committer;
            Diff = diff;
            OriginalLocation = originalLocation;
        }

        public string Revision { get; }
        public string Author { get; }
        public string Date { get; }
        public string Message { get; }
        public string Committer { get; }
        public string Diff { get; }
        private string OriginalLocation { get; }

        public string Attribution => $"{Revision} | Author: {Author} | Date: {Date}" +
            (Committer == null ? "" : $" | Committer: {Committer}") +
            (OriginalLocation == null ? "" : $" | Original location: {OriginalLocation}");
    }

    internal sealed class HistoryEvidence
    {
        internal const int LocationLimit = 16000;
        internal const int TotalLimit = 60000;
        internal const string TruncatedDiff = "… (diff truncated)";

        private readonly string context;
        private readonly IReadOnlyList<HistoryRevision> changes;

        public HistoryEvidence(string reason)
        {
            Reason = reason;
        }

        public HistoryEvidence(string context, IReadOnlyList<HistoryRevision> changes,
            IEnumerable<HistoryRevision> lineRevisions = null)
        {
            this.context = context;
            this.changes = changes;
            Revisions = changes.Concat(lineRevisions ?? Enumerable.Empty<HistoryRevision>())
                .GroupBy(change => change.Revision, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            MinimumLength = context.Length + changes.Sum(change => Metadata(change).Length +
                Math.Min(change.Diff.Length, TruncatedDiff.Length));
        }

        public string Reason { get; }
        public int MinimumLength { get; }
        public IReadOnlyDictionary<string, HistoryRevision> Revisions { get; }

        public string Render(int budget)
        {
            var text = new StringBuilder(context);
            var extra = budget - MinimumLength;
            var remainingDiffs = changes.Count(change => change.Diff.Length > TruncatedDiff.Length);
            foreach (var change in changes)
            {
                text.Append(Metadata(change));
                if (change.Diff.Length <= TruncatedDiff.Length)
                {
                    text.Append(change.Diff);
                    continue;
                }

                var allowance = extra / remainingDiffs--;
                if (change.Diff.Length <= allowance + TruncatedDiff.Length)
                {
                    text.Append(change.Diff);
                    extra -= change.Diff.Length - TruncatedDiff.Length;
                    continue;
                }

                if (allowance > 0 && char.IsHighSurrogate(change.Diff[allowance - 1]))
                    allowance--;
                text.Append(change.Diff, 0, allowance).Append(TruncatedDiff);
                extra -= allowance;
            }
            return text.ToString();
        }

        private static string Metadata(HistoryRevision change) => $"\n\n{change.Attribution}\n{change.Message}\n";
    }
}
