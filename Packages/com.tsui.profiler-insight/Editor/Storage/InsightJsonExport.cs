using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Storage
{
    internal static class InsightJsonExport
    {
        public static string Format(CaptureRecord record, FrameAnalysis frame)
        {
            var json = new StringBuilder();
            json.Append(FormattableString.Invariant($"{{\"record\":{{\"id\":{record.Id},\"sessionId\":"));
            WriteString(json, record.SessionId);
            json.Append(",\"source\":");
            WriteString(json, record.Source.ToString());
            json.Append(FormattableString.Invariant($",\"timeSeconds\":{Number(record.TimeSeconds)}"));
            json.Append(FormattableString.Invariant($",\"startFrame\":{record.StartFrame},\"endFrame\":{record.EndFrame},\"peakFrame\":{record.PeakFrame}"));
            json.Append(FormattableString.Invariant($",\"frameStartMs\":{Number(record.FrameStartMs)},\"peakDurationMs\":{Number(record.PeakDurationMs)}"));
            json.Append(FormattableString.Invariant($",\"baselineMs\":{Number(record.BaselineMs)},\"hasAIReport\":{Boolean(record.HasAIReport)}}}"));
            json.Append(FormattableString.Invariant($",\"analysis\":{{\"frameIndex\":{frame.FrameIndex}"));
            json.Append(FormattableString.Invariant($",\"frameMs\":{Number(frame.FrameMs)},\"editorLoopMs\":{Number(frame.EditorLoopMs)}"));
            json.Append(FormattableString.Invariant($",\"baselineMs\":{Number(frame.BaselineMs)},\"hasBaseline\":{Boolean(frame.HasBaseline)}"));
            json.Append(FormattableString.Invariant($",\"gcAllocBytes\":{frame.GcAllocBytes},\"isTruncated\":{Boolean(frame.IsTruncated)},\"topMarkers\":["));
            for (var index = 0; index < frame.TopMarkers.Count; index++)
            {
                if (index > 0)
                    json.Append(',');
                var marker = frame.TopMarkers[index];
                json.Append("{\"name\":");
                WriteString(json, marker.Name);
                json.Append(FormattableString.Invariant($",\"selfMs\":{Number(marker.SelfMs)},\"baselineSelfMs\":{Number(marker.BaselineSelfMs)}"));
                json.Append(FormattableString.Invariant($",\"deltaMs\":{Number(marker.DeltaMs)},\"calls\":{marker.Calls},\"gcAllocBytes\":{marker.GcAllocBytes}}}"));
            }

            json.Append("],\"roots\":");
            WriteNodes(json, frame.Roots);
            return json.Append("}}\n").ToString();
        }

        private static void WriteNodes(StringBuilder json, IReadOnlyList<SampleNode> nodes)
        {
            json.Append('[');
            for (var index = 0; index < nodes.Count; index++)
            {
                if (index > 0)
                    json.Append(',');
                var node = nodes[index];
                json.Append("{\"name\":");
                WriteString(json, node.Name);
                json.Append(FormattableString.Invariant($",\"totalMs\":{Number(node.TotalMs)},\"selfMs\":{Number(node.SelfMs)}"));
                json.Append(FormattableString.Invariant($",\"calls\":{node.Calls},\"gcAllocBytes\":{node.GcAllocBytes},\"children\":"));
                WriteNodes(json, node.Children);
                json.Append('}');
            }
            json.Append(']');
        }

        private static string Number(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? "null" : value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string Boolean(bool value) => value ? "true" : "false";

        private static void WriteString(StringBuilder json, string value)
        {
            if (value == null)
            {
                json.Append("null");
                return;
            }

            json.Append('"');
            foreach (var character in value)
            {
                if (character == '"' || character == '\\')
                    json.Append('\\').Append(character);
                else if (char.IsControl(character) || char.IsSurrogate(character))
                    json.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                else
                    json.Append(character);
            }
            json.Append('"');
        }
    }
}
