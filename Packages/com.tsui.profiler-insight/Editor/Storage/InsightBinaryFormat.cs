using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Storage
{
    internal static class InsightBinaryFormat
    {
        internal const int MaxFileBytes = 64 * 1024 * 1024;
        private const uint Magic = 0x534E4950; // PINS
        private const byte LegacyVersion = 1;
        private const byte MarkerGcVersion = 2;
        private const byte SourceReportVersion = 3;
        private const byte FixReportVersion = 4;
        private const byte SummaryReportVersion = 5;
        private const byte Version = SummaryReportVersion;
        private const byte SessionType = 1;
        private const byte SnapshotType = 2;
        private const byte ReportType = 3;
        private const int MaxNodes = 20000;
        private const int MaxMarkerNameBytes = 1024 * 1024;
        // 采集与界面都使用有限深度的调用树。
        private const int MaxDepth = 256;
        private const int RecordBytes = 62;
        private const int LegacyMarkerBytes = 24;
        private const int MarkerBytes = LegacyMarkerBytes + sizeof(long);
        private const int NodeBytes = 36;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        public static byte[] WriteSession(SessionIndex session)
        {
            return Write(SessionType, writer =>
            {
                WriteString(writer, session.Id);
                writer.Write(session.CreatedAtUtc.Ticks);
                writer.Write(session.StartMs.HasValue);
                if (session.StartMs.HasValue)
                    writer.Write(session.StartMs.Value);
                writer.Write(session.NextRecordId);
                writer.Write(session.Records.Count);
                foreach (var record in session.Records)
                {
                    writer.Write(record.Id);
                    writer.Write((byte)record.Source);
                    writer.Write(record.TimeSeconds);
                    writer.Write(record.StartFrame);
                    writer.Write(record.EndFrame);
                    writer.Write(record.PeakFrame);
                    writer.Write(record.FrameStartMs);
                    writer.Write(record.PeakDurationMs);
                    writer.Write(record.BaselineMs);
                    writer.Write(record.HasAIReport);
                }
            });
        }

        public static SessionIndex ReadSessionHeader(BinaryReader reader, string expectedId)
        {
            ReadHeader(reader, SessionType);
            var id = ReadString(reader, 32);
            if (id != expectedId)
                throw new InvalidDataException("The session ID does not match its directory.");

            return new SessionIndex(id, new DateTime(reader.ReadInt64(), DateTimeKind.Utc));
        }

        public static SessionIndex ReadSession(BinaryReader reader, string expectedId)
        {
            var session = ReadSessionHeader(reader, expectedId);
            if (ReadBoolean(reader))
                session.StartMs = ReadNumber(reader);
            session.NextRecordId = reader.ReadInt32();
            var count = ReadCount(reader, int.MaxValue, RecordBytes);
            var previousId = 0;
            for (var index = 0; index < count; index++)
            {
                var record = new CaptureRecord
                {
                    Id = reader.ReadInt32(),
                    SessionId = session.Id,
                    Source = (CaptureSource)reader.ReadByte(),
                    TimeSeconds = ReadNumber(reader),
                    StartFrame = reader.ReadInt64(),
                    EndFrame = reader.ReadInt64(),
                    PeakFrame = reader.ReadInt64(),
                    FrameStartMs = ReadNumber(reader),
                    PeakDurationMs = ReadNumber(reader),
                    BaselineMs = ReadNumber(reader),
                    HasAIReport = ReadBoolean(reader)
                };
                if (record.Id <= previousId || record.Id >= session.NextRecordId ||
                    (record.Source != CaptureSource.Manual && record.Source != CaptureSource.Detected) ||
                    record.StartFrame < 0 || record.PeakFrame < record.StartFrame || record.EndFrame < record.PeakFrame)
                    throw new InvalidDataException("Invalid capture record.");
                previousId = record.Id;
                session.Records.Add(record);
            }

            if (session.NextRecordId < 1)
                throw new InvalidDataException("Invalid next record ID.");
            return session;
        }

        public static byte[] WriteSnapshot(FrameAnalysis frame)
        {
            var names = new List<string>();
            var indices = new Dictionary<string, int>(StringComparer.Ordinal);
            void AddName(string name)
            {
                if (indices.ContainsKey(name))
                    return;
                indices.Add(name, names.Count);
                names.Add(name);
            }

            var remaining = MaxNodes;
            void AddNodeNames(IReadOnlyList<SampleNode> nodes, int depth)
            {
                if (nodes.Count > remaining || (nodes.Count != 0 && depth > MaxDepth))
                    throw new InvalidDataException("The sample tree exceeds the snapshot limits.");
                remaining -= nodes.Count;
                foreach (var node in nodes)
                {
                    AddName(node.Name);
                    AddNodeNames(node.Children, depth + 1);
                }
            }

            if (frame.TopMarkers.Count > MaxNodes)
                throw new InvalidDataException("The marker list exceeds the snapshot limit.");
            foreach (var marker in frame.TopMarkers)
                AddName(marker.Name);
            AddNodeNames(frame.Roots, 1);

            return Write(SnapshotType, writer =>
            {
                writer.Write(frame.FrameIndex);
                writer.Write(frame.FrameMs);
                writer.Write(frame.EditorLoopMs);
                writer.Write(frame.BaselineMs);
                writer.Write(frame.HasBaseline);
                writer.Write(frame.GcAllocBytes);
                writer.Write(frame.IsTruncated);
                writer.Write(names.Count);
                foreach (var name in names)
                    WriteString(writer, name);
                writer.Write(frame.TopMarkers.Count);
                foreach (var marker in frame.TopMarkers)
                {
                    writer.Write(indices[marker.Name]);
                    writer.Write(marker.SelfMs);
                    writer.Write(marker.BaselineSelfMs);
                    writer.Write(marker.Calls);
                    writer.Write(marker.GcAllocBytes);
                }

                WriteNodes(writer, frame.Roots, indices);
            });
        }

        public static FrameAnalysis ReadSnapshot(BinaryReader reader)
        {
            var version = ReadHeader(reader, SnapshotType);
            var frame = new FrameAnalysis
            {
                FrameIndex = reader.ReadInt64(),
                FrameMs = ReadNumber(reader),
                EditorLoopMs = ReadNumber(reader),
                BaselineMs = ReadNumber(reader),
                HasBaseline = ReadBoolean(reader),
                GcAllocBytes = reader.ReadInt64(),
                IsTruncated = ReadBoolean(reader)
            };
            var names = new string[ReadCount(reader, MaxNodes * 2, sizeof(int))];
            for (var index = 0; index < names.Length; index++)
                names[index] = ReadString(reader, MaxMarkerNameBytes);

            var hasMarkerGc = version >= MarkerGcVersion;
            var markers = new MarkerDelta[ReadCount(reader, MaxNodes, hasMarkerGc ? MarkerBytes : LegacyMarkerBytes)];
            for (var index = 0; index < markers.Length; index++)
            {
                markers[index] = new MarkerDelta
                {
                    Name = ReadName(reader, names),
                    SelfMs = ReadNumber(reader),
                    BaselineSelfMs = ReadNumber(reader),
                    Calls = reader.ReadInt32(),
                    GcAllocBytes = hasMarkerGc ? reader.ReadInt64() : 0
                };
                if (markers[index].GcAllocBytes < 0)
                    throw new InvalidDataException("Invalid marker GC allocation.");
            }

            frame.TopMarkers = markers;
            var remaining = MaxNodes;
            frame.Roots = ReadNodes(reader, names, 1, ref remaining);
            return frame;
        }

        public static byte[] WriteReport(AIAnalysisReport report)
        {
            ValidateReport(report);
            return Write(ReportType, writer =>
            {
                writer.Write(report.FrameIndex);
                writer.Write(report.GeneratedAtUtc.Ticks);
                WriteString(writer, report.ProviderName);
                WriteString(writer, report.ModelName);
                WriteString(writer, report.Title);
                WriteString(writer, report.Severity);
                WriteString(writer, report.Confidence);
                WriteString(writer, report.Summary);
                WriteString(writer, report.Cause);
                WriteReportList(writer, report.Solution);
                WriteString(writer, report.Verification);
                writer.Write(report.UsedSource);
                writer.Write(report.CodeReferences.Count);
                foreach (var reference in report.CodeReferences)
                {
                    WriteString(writer, reference.File);
                    writer.Write(reference.Line);
                    WriteString(writer, reference.Note);
                    WriteString(writer, reference.Fix);
                    WriteString(writer, reference.Code);
                    WriteString(writer, reference.Author);
                    WriteString(writer, reference.Revision);
                    WriteString(writer, reference.Date);
                    WriteString(writer, reference.TraceNote);
                }
            });
        }

        public static AIAnalysisReport ReadReport(BinaryReader reader)
        {
            var version = ReadHeader(reader, ReportType);
            var report = new AIAnalysisReport
            {
                FrameIndex = reader.ReadInt64(),
                GeneratedAtUtc = new DateTime(reader.ReadInt64(), DateTimeKind.Utc),
                ProviderName = ReadString(reader, MaxMarkerNameBytes),
                ModelName = ReadString(reader, MaxMarkerNameBytes),
                Title = ReadString(reader, MaxMarkerNameBytes),
                Severity = ReadString(reader, 6),
                Confidence = ReadString(reader, 6)
            };
            var hasSummary = version >= SummaryReportVersion;
            if (hasSummary)
            {
                report.Summary = ReadString(reader, MaxMarkerNameBytes);
                report.Cause = ReadString(reader, MaxMarkerNameBytes);
            }
            else
            {
                var evidence = ReadReportList(reader);
                var inference = ReadString(reader, MaxMarkerNameBytes);
                if (evidence.Length == 0 || Array.Exists(evidence, string.IsNullOrWhiteSpace) || string.IsNullOrWhiteSpace(inference))
                    throw new InvalidDataException("Invalid legacy report evidence or inference.");
                report.Cause = "- " + string.Join("\n- ", evidence) + "\n\n" + inference;
            }
            report.Solution = ReadReportList(reader);
            report.Verification = ReadString(reader, MaxMarkerNameBytes);

            if (version >= SourceReportVersion)
            {
                report.UsedSource = ReadBoolean(reader);
                var hasFix = version >= FixReportVersion;
                var referenceBytes = (hasSummary ? 9 : hasFix ? 5 : 3) * sizeof(int);
                var references = new CodeReference[ReadCount(reader, AIAnalysisReport.MaxCodeReferences, referenceBytes)];
                for (var index = 0; index < references.Length; index++)
                    references[index] = new CodeReference(ReadString(reader, MaxMarkerNameBytes), reader.ReadInt32(),
                        ReadString(reader, MaxMarkerNameBytes),
                        hasFix ? ReadString(reader, MaxMarkerNameBytes) : string.Empty,
                        hasFix ? ReadString(reader, CodeReference.MaxCodeLength * 3) : string.Empty,
                        hasSummary ? ReadString(reader, MaxMarkerNameBytes) : string.Empty,
                        hasSummary ? ReadString(reader, MaxMarkerNameBytes) : string.Empty,
                        hasSummary ? ReadString(reader, MaxMarkerNameBytes) : string.Empty,
                        hasSummary ? ReadString(reader, MaxMarkerNameBytes) : string.Empty);
                report.CodeReferences = Array.AsReadOnly(references);
            }
            ValidateReport(report, allowEmptySummary: !hasSummary);
            return report;
        }

        private static void ValidateReport(AIAnalysisReport report, bool allowEmptySummary = false)
        {
            var error = report.ValidationError(allowEmptySummary);
            if (error != null)
                throw new InvalidDataException(error);
            if (report.FrameIndex < 0 || report.GeneratedAtUtc.Kind != DateTimeKind.Utc ||
                string.IsNullOrWhiteSpace(report.ProviderName) || string.IsNullOrWhiteSpace(report.ModelName))
                throw new InvalidDataException("Invalid report metadata.");
        }

        private static void WriteReportList(BinaryWriter writer, IReadOnlyList<string> items)
        {
            writer.Write(items.Count);
            foreach (var item in items)
                WriteString(writer, item);
        }

        private static string[] ReadReportList(BinaryReader reader)
        {
            var items = new string[ReadCount(reader, 8, sizeof(int))];
            for (var index = 0; index < items.Length; index++)
                items[index] = ReadString(reader, MaxMarkerNameBytes);
            return items;
        }

        private static byte[] Write(byte type, Action<BinaryWriter> write)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Utf8);
            writer.Write(Magic);
            writer.Write(type);
            writer.Write(Version);
            write(writer);
            if (stream.Length > MaxFileBytes)
                throw new InvalidDataException("The file exceeds the size limit.");
            return stream.ToArray();
        }

        private static byte ReadHeader(BinaryReader reader, byte expectedType)
        {
            if (reader.ReadUInt32() != Magic || reader.ReadByte() != expectedType)
                throw new InvalidDataException("Invalid file signature or type.");
            var version = reader.ReadByte();
            if (version < LegacyVersion || version > Version)
                throw new InvalidDataException("Unsupported file format version.");
            return version;
        }

        private static void WriteString(BinaryWriter writer, string value)
        {
            if (Utf8.GetByteCount(value) > MaxMarkerNameBytes)
                throw new InvalidDataException("The string exceeds the size limit.");
            var bytes = Utf8.GetBytes(value);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        private static string ReadString(BinaryReader reader, int maximum)
        {
            var length = ReadCount(reader, maximum, 1);
            var bytes = reader.ReadBytes(length);
            if (bytes.Length != length)
                throw new EndOfStreamException();
            return Utf8.GetString(bytes);
        }

        private static int ReadCount(BinaryReader reader, int maximum, int elementBytes)
        {
            var count = reader.ReadInt32();
            var remaining = reader.BaseStream.Length - reader.BaseStream.Position;
            if (count < 0 || count > maximum || count > remaining / elementBytes)
                throw new InvalidDataException("Invalid element count.");
            return count;
        }

        private static bool ReadBoolean(BinaryReader reader)
        {
            var value = reader.ReadByte();
            if (value > 1)
                throw new InvalidDataException("Invalid boolean.");
            return value == 1;
        }

        private static double ReadNumber(BinaryReader reader)
        {
            var value = reader.ReadDouble();
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new InvalidDataException("Invalid duration or timestamp.");
            return value;
        }

        private static string ReadName(BinaryReader reader, string[] names)
        {
            var index = reader.ReadInt32();
            if ((uint)index >= (uint)names.Length)
                throw new InvalidDataException("Invalid marker name index.");
            return names[index];
        }

        private static void WriteNodes(BinaryWriter writer, IReadOnlyList<SampleNode> nodes, Dictionary<string, int> names)
        {
            writer.Write(nodes.Count);
            foreach (var node in nodes)
            {
                writer.Write(names[node.Name]);
                writer.Write(node.TotalMs);
                writer.Write(node.SelfMs);
                writer.Write(node.Calls);
                writer.Write(node.GcAllocBytes);
                WriteNodes(writer, node.Children, names);
            }
        }

        private static IReadOnlyList<SampleNode> ReadNodes(BinaryReader reader, string[] names, int depth, ref int remaining)
        {
            var count = ReadCount(reader, remaining, NodeBytes);
            if (count == 0)
                return Array.Empty<SampleNode>();
            if (depth > MaxDepth)
                throw new InvalidDataException("The sample tree is too deep.");

            remaining -= count;
            var nodes = new SampleNode[count];
            for (var index = 0; index < count; index++)
            {
                nodes[index] = new SampleNode
                {
                    Name = ReadName(reader, names),
                    TotalMs = ReadNumber(reader),
                    SelfMs = ReadNumber(reader),
                    Calls = reader.ReadInt32(),
                    GcAllocBytes = reader.ReadInt64(),
                    Children = ReadNodes(reader, names, depth + 1, ref remaining)
                };
            }

            return nodes;
        }
    }
}
