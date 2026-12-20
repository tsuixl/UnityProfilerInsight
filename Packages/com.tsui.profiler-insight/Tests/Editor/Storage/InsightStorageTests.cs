using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Storage;
using Tsui.ProfilerInsight.Tests.AI;
using UnityEngine;

namespace Tsui.ProfilerInsight.Tests.Storage
{
    internal sealed class InsightStorageTests
    {
        private const string SessionId = "20261219-123456";
        private readonly List<string> warnings = new List<string>();
        private string root;
        private string sessionDirectory;

        [SetUp]
        public void SetUp()
        {
            root = Path.Combine(Path.GetTempPath(), "ProfilerInsight-" + Guid.NewGuid().ToString("N"));
            sessionDirectory = Path.Combine(root, "Sessions", SessionId);
            warnings.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }

        [Test]
        public void ReportRoundTripsThroughStorageAndCanBeDeleted()
        {
            var record = CreateSession().Records.Single();
            var report = AnalysisReportParser.Parse(AnalysisTestData.ValidReport);
            report.FrameIndex = record.PeakFrame;
            report.ProviderName = "Claude Code CLI";
            report.ModelName = "Example model";
            report.GeneratedAtUtc = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            report.UsedSource = true;
            report.CodeReferences = new[]
            {
                new CodeReference("Assets/Foo.cs", 12, "Update allocates a temporary buffer.",
                    "Reuse the existing buffer.", "void Update()\n{\n    buffer.Clear();\n    Fill(buffer);\n}",
                    author: "Lin Example", revision: "a1b2c3d", date: "2026-12-20", traceNote: "Introduced by the buffer change.")
            };
            using (var writer = new InsightStorage(root, warnings.Add))
                Assert.That(writer.WriteReport(record, report), Is.True);

            using var reader = new InsightStorage(root, warnings.Add);
            var restored = reader.ReadReport(record);
            Assert.That(restored, Is.Not.Null);
            Assert.That(restored.ToMarkdown(), Is.EqualTo(report.ToMarkdown()));
            Assert.That(restored.Summary, Is.EqualTo(report.Summary));
            Assert.That(restored.Cause, Is.EqualTo(report.Cause));
            Assert.That(restored.Solution, Is.EqualTo(report.Solution));
            Assert.That(restored.Verification, Is.EqualTo(report.Verification));
            Assert.That(restored.GeneratedAtUtc, Is.EqualTo(report.GeneratedAtUtc));
            Assert.That(restored.GeneratedAtUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(restored.UsedSource, Is.True);
            var reference = restored.CodeReferences.Single();
            Assert.That(reference.File, Is.EqualTo("Assets/Foo.cs"));
            Assert.That(reference.Line, Is.EqualTo(12));
            Assert.That(reference.Note, Is.EqualTo(report.CodeReferences[0].Note));
            Assert.That(reference.Fix, Is.EqualTo(report.CodeReferences[0].Fix));
            Assert.That(reference.Code, Is.EqualTo(report.CodeReferences[0].Code));
            Assert.That(reference.Author, Is.EqualTo("Lin Example"));
            Assert.That(reference.Revision, Is.EqualTo("a1b2c3d"));
            Assert.That(reference.Date, Is.EqualTo("2026-12-20"));
            Assert.That(reference.TraceNote, Is.EqualTo("Introduced by the buffer change."));
            Assert.That(File.ReadAllBytes(Path.Combine(sessionDirectory, "7.report.pinsight"))[5], Is.EqualTo(5));
            reader.DeleteReport(record);
            reader.Flush();
            Assert.That(reader.ReadReport(record), Is.Null);
            Assert.That(warnings, Is.Empty);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        public void LegacyReportsReadAsCauseAndSolutionWithoutSummary(int version)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(0x534E4950u);
            writer.Write((byte)3);
            writer.Write((byte)version);
            writer.Write(42L);
            writer.Write(new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc).Ticks);
            WriteText("Provider");
            WriteText("Model");
            WriteText("Spike");
            WriteText("medium");
            WriteText("high");
            writer.Write(2);
            WriteText("Spawn Self was 25 ms.");
            WriteText("Frame time was 80 ms.");
            WriteText("Repeated spawning was the likely cause.");
            writer.Write(1);
            WriteText("Pool instances.");
            WriteText("Capture the same spawn wave.");
            if (version >= 3)
            {
                writer.Write(true);
                writer.Write(1);
                WriteText("Assets/Foo.cs");
                writer.Write(12);
                WriteText("Update allocates a temporary buffer.");
                if (version == 4)
                {
                    WriteText("Reuse the existing buffer.");
                    WriteText("buffer.Clear();");
                }
            }
            writer.Flush();
            stream.Position = 0;
            using var reader = new BinaryReader(stream);

            var report = InsightBinaryFormat.ReadReport(reader);
            Assert.That(report.Title, Is.EqualTo("Spike"));
            Assert.That(report.FrameIndex, Is.EqualTo(42));
            Assert.That(report.Summary, Is.Empty);
            Assert.That(report.Cause, Is.EqualTo("- Spawn Self was 25 ms.\n- Frame time was 80 ms.\n\nRepeated spawning was the likely cause."));
            Assert.That(report.Solution, Is.EqualTo(new[] { "Pool instances." }));
            Assert.That(report.Verification, Is.EqualTo("Capture the same spawn wave."));
            Assert.That(report.UsedSource, Is.EqualTo(version >= 3));
            if (version >= 3)
            {
                var reference = report.CodeReferences.Single();
                Assert.That(reference.File, Is.EqualTo("Assets/Foo.cs"));
                Assert.That(reference.Line, Is.EqualTo(12));
                Assert.That(reference.Note, Is.EqualTo("Update allocates a temporary buffer."));
                Assert.That(reference.Fix, Is.EqualTo(version == 4 ? "Reuse the existing buffer." : string.Empty));
                Assert.That(reference.Code, Is.EqualTo(version == 4 ? "buffer.Clear();" : string.Empty));
                Assert.That(reference.Author, Is.Empty);
                Assert.That(reference.Revision, Is.Empty);
                Assert.That(reference.Date, Is.Empty);
                Assert.That(reference.TraceNote, Is.Empty);
            }
            else
            {
                Assert.That(report.CodeReferences, Is.Empty);
            }
            Assert.That(stream.Position, Is.EqualTo(stream.Length));

            void WriteText(string value)
            {
                var bytes = Encoding.UTF8.GetBytes(value);
                writer.Write(bytes.Length);
                writer.Write(bytes);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CorruptOrUnsupportedReportIsIgnoredWithAWarning(bool unsupportedVersion)
        {
            var record = CreateSession().Records.Single();
            var name = record.Id.ToString(CultureInfo.InvariantCulture) + ".report.pinsight";
            Directory.CreateDirectory(sessionDirectory);
            var bytes = unsupportedVersion ? new byte[] { 0x50, 0x49, 0x4E, 0x53, 3, 6 } : new byte[] { 0 };
            File.WriteAllBytes(Path.Combine(sessionDirectory, name), bytes);
            using var storage = new InsightStorage(root, warnings.Add);

            Assert.That(storage.ReadReport(record), Is.Null);
            Assert.That(warnings.Single(), Does.Contain(name));
            if (unsupportedVersion)
                Assert.That(warnings.Single(), Does.Contain("Unsupported file format version"));
        }

        [Test]
        public void IndexAndDeepSnapshotRoundTripThroughDisk()
        {
            const int depth = 256;
            var session = CreateSession();
            var record = session.Records.Single();
            var frame = CreateAnalysis(depth);
            using (var writer = new InsightStorage(root, warnings.Add))
            {
                writer.WriteSnapshot(record, frame);
                writer.WriteSession(session);
            }

            Assert.That(File.ReadAllBytes(Path.Combine(sessionDirectory, "7.pinsight"))[5], Is.EqualTo(5));
            Assert.That(File.ReadAllBytes(Path.Combine(sessionDirectory, "session.pinsight"))[5], Is.EqualTo(5));
            using var reader = new InsightStorage(root, warnings.Add);
            var restoredSession = reader.ReadSession(SessionId);
            Assert.That(restoredSession, Is.Not.Null);
            Assert.That(restoredSession.Id, Is.EqualTo(session.Id));
            Assert.That(restoredSession.CreatedAtUtc, Is.EqualTo(session.CreatedAtUtc));
            Assert.That(restoredSession.CreatedAtUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(restoredSession.StartMs, Is.EqualTo(session.StartMs));
            Assert.That(restoredSession.NextRecordId, Is.EqualTo(session.NextRecordId));
            var restored = restoredSession.Records.Single();
            Assert.That(restored.SessionId, Is.EqualTo(record.SessionId));
            Assert.That(restored.Id, Is.EqualTo(record.Id));
            Assert.That(restored.Source, Is.EqualTo(record.Source));
            Assert.That(restored.TimeSeconds, Is.EqualTo(record.TimeSeconds));
            Assert.That(restored.StartFrame, Is.EqualTo(record.StartFrame));
            Assert.That(restored.EndFrame, Is.EqualTo(record.EndFrame));
            Assert.That(restored.PeakFrame, Is.EqualTo(record.PeakFrame));
            Assert.That(restored.FrameStartMs, Is.EqualTo(record.FrameStartMs));
            Assert.That(restored.PeakDurationMs, Is.EqualTo(record.PeakDurationMs));
            Assert.That(restored.BaselineMs, Is.EqualTo(record.BaselineMs));
            Assert.That(restored.HasAIReport, Is.True);

            var analysis = reader.ReadSnapshot(restored);
            Assert.That(analysis, Is.Not.Null);
            Assert.That(analysis.FrameIndex, Is.EqualTo(frame.FrameIndex));
            Assert.That(analysis.FrameMs, Is.EqualTo(frame.FrameMs));
            Assert.That(analysis.EditorLoopMs, Is.EqualTo(frame.EditorLoopMs));
            Assert.That(analysis.BaselineMs, Is.EqualTo(frame.BaselineMs));
            Assert.That(analysis.HasBaseline, Is.True);
            Assert.That(analysis.GcAllocBytes, Is.EqualTo(frame.GcAllocBytes));
            Assert.That(analysis.IsTruncated, Is.True);
            var marker = analysis.TopMarkers.Single();
            Assert.That(marker.Name, Is.EqualTo(frame.TopMarkers.Single().Name));
            Assert.That(marker.SelfMs, Is.EqualTo(12.5));
            Assert.That(marker.BaselineSelfMs, Is.EqualTo(2.25));
            Assert.That(marker.Calls, Is.EqualTo(4));
            Assert.That(marker.GcAllocBytes, Is.EqualTo(frame.TopMarkers.Single().GcAllocBytes));
            var nodes = analysis.Roots;
            for (var index = 1; index <= depth; index++)
            {
                var node = nodes.Single();
                Assert.That(node.Name, Is.SameAs(marker.Name));
                Assert.That(node.TotalMs, Is.EqualTo(index));
                Assert.That(node.SelfMs, Is.EqualTo(0.25));
                Assert.That(node.Calls, Is.EqualTo(3));
                Assert.That(node.GcAllocBytes, Is.EqualTo(64));
                nodes = node.Children;
            }

            Assert.That(nodes, Is.Empty);
            Assert.That(warnings, Is.Empty);
        }

        [TestCase(1, 0L)]
        [TestCase(2, 1024L)]
        public void LegacySnapshotsReadMarkerGcAccordingToVersion(int version, long markerGc)
        {
            const string name = "Legacy marker";
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(0x534E4950u);
            writer.Write((byte)2); // 快照类型
            writer.Write((byte)version); // 格式版本
            writer.Write(3L); // 帧号
            writer.Write(64.25); // 帧耗时
            writer.Write(9.25); // EditorLoop 耗时
            writer.Write(16.25); // 基线
            writer.Write(true); // 有基线
            writer.Write(128L); // 帧 GC 分配
            writer.Write(false); // 采集未截断
            writer.Write(1); // 名称数量
            var nameBytes = Encoding.UTF8.GetBytes(name);
            writer.Write(nameBytes.Length);
            writer.Write(nameBytes);
            writer.Write(1); // Marker 数量
            writer.Write(0); // 名称索引
            writer.Write(12.5); // Self 耗时
            writer.Write(2.25); // 基线 Self 耗时
            writer.Write(4); // Calls
            if (version >= 2)
                writer.Write(markerGc);
            writer.Write(0); // 调用树根节点数量
            writer.Flush();
            stream.Position = 0;
            using var reader = new BinaryReader(stream);

            var frame = InsightBinaryFormat.ReadSnapshot(reader);

            Assert.That(frame.GcAllocBytes, Is.EqualTo(128));
            Assert.That(frame.Roots, Is.Empty);
            var marker = frame.TopMarkers.Single();
            Assert.That(marker.Name, Is.EqualTo(name));
            Assert.That(marker.SelfMs, Is.EqualTo(12.5));
            Assert.That(marker.BaselineSelfMs, Is.EqualTo(2.25));
            Assert.That(marker.Calls, Is.EqualTo(4));
            Assert.That(marker.GcAllocBytes, Is.EqualTo(markerGc));
        }

        [Test]
        public void SnapshotWithNegativeMarkerGcAllocationIsRejected()
        {
            var bytes = InsightBinaryFormat.WriteSnapshot(CreateAnalysis(0));
            using var stream = new MemoryStream(bytes);
            using var writer = new BinaryWriter(stream);
            stream.Position = bytes.Length - sizeof(int) - sizeof(long);
            writer.Write(-1L);
            writer.Flush();
            stream.Position = 0;
            using var reader = new BinaryReader(stream);

            Assert.That(Assert.Throws<InvalidDataException>(() => InsightBinaryFormat.ReadSnapshot(reader)).Message,
                Does.Contain("Invalid marker GC allocation"));
        }

        [TestCase("magic")]
        [TestCase("version")]
        [TestCase("truncated")]
        [TestCase("count")]
        public void InvalidFilesAreSkippedWithOneWarningPerRead(string corruption)
        {
            using var storage = new InsightStorage(root, warnings.Add);
            var session = CreateSession();
            var record = session.Records.Single();
            storage.WriteSnapshot(record, CreateAnalysis(1));
            storage.WriteSession(session);
            storage.Flush();
            var indexPath = Path.Combine(sessionDirectory, "session.pinsight");
            var snapshotPath = Path.Combine(sessionDirectory, "7.pinsight");
            Corrupt(indexPath, corruption, 6);
            Corrupt(snapshotPath, corruption, 48);

            Assert.That(storage.ReadSession(SessionId), Is.Null);
            Assert.That(storage.ReadSnapshot(record), Is.Null);
            Assert.That(warnings.Count, Is.EqualTo(2));
            if (corruption == "version")
            {
                foreach (var warning in warnings)
                    Assert.That(warning, Does.Contain("Unsupported file format version"));
            }
        }

        [Test]
        public void SnapshotWithOverdeepTreeIsRejected()
        {
            using var storage = new InsightStorage(root, warnings.Add);
            var record = CreateSession().Records.Single();
            storage.WriteSnapshot(record, CreateAnalysis(256));
            storage.Flush();
            var path = Path.Combine(sessionDirectory, "7.pinsight");
            var bytes = File.ReadAllBytes(path);
            const int leafBytes = 36;
            using (var file = new BinaryWriter(File.Open(path, FileMode.Open, FileAccess.Write)))
            {
                file.BaseStream.Position = bytes.Length - sizeof(int);
                file.Write(1);
                file.Write(bytes, bytes.Length - leafBytes, leafBytes);
            }

            Assert.That(storage.ReadSnapshot(record), Is.Null);
            Assert.That(warnings.Single(), Does.Contain("too deep"));
        }

        [Test]
        public void FirstWriteCreatesDataDirectoryAndIgnoreFile()
        {
            using var storage = new InsightStorage(root, warnings.Add);
            var empty = new SessionIndex(SessionId, DateTime.UtcNow);
            storage.WriteSession(empty);
            storage.Flush();
            Assert.That(Directory.Exists(root), Is.False);

            var session = CreateSession();
            session.StartMs = null;
            storage.WriteSession(session);
            var record = session.Records.Single();
            storage.WriteSnapshot(record, CreateAnalysis(1));
            storage.Flush();

            Assert.That(storage.ReadSession(SessionId).StartMs, Is.Null);
            Assert.That(File.ReadAllText(Path.Combine(root, ".gitignore")), Is.EqualTo("*"));
            Assert.That(Directory.GetFiles(sessionDirectory).Select(Path.GetFileName),
                Is.EquivalentTo(new[] { "session.pinsight", "7.pinsight" }));
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public void LatestQueuedWriteIsReadableBeforeFlushAndWinsOnDisk()
        {
            using var storage = new InsightStorage(root, warnings.Add);
            var session = CreateSession();
            var record = session.Records.Single();
            var frame = CreateAnalysis(1);
            storage.WriteSession(session);
            storage.WriteSnapshot(record, frame);
            frame.FrameMs = 98.5;
            storage.WriteSnapshot(record, frame);
            session.NextRecordId = 10;
            storage.WriteSession(session);
            frame.FrameMs = 99;
            session.NextRecordId = 11;

            Assert.That(storage.GetSessionIds(), Does.Contain(SessionId));
            Assert.That(storage.ReadSnapshot(record).FrameMs, Is.EqualTo(98.5));
            Assert.That(storage.ReadSession(SessionId).NextRecordId, Is.EqualTo(10));
            storage.Flush();
            Assert.That(storage.ReadSnapshot(record).FrameMs, Is.EqualTo(98.5));
            Assert.That(storage.ReadSession(SessionId).NextRecordId, Is.EqualTo(10));
            Assert.That(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories), Is.Empty);
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public void WriteFailureWarnsAndFlushCompletes()
        {
            Directory.CreateDirectory(root);
            var notDirectory = Path.Combine(root, "blocked");
            File.WriteAllText(notDirectory, "file");
            using var storage = new InsightStorage(notDirectory, warnings.Add);
            storage.WriteSession(CreateSession());
            storage.Flush();

            Assert.That(warnings.Count, Is.EqualTo(1));
            Assert.That(File.ReadAllText(notDirectory), Is.EqualTo("file"));
        }

        [Test]
        public void JsonExportEscapesNamesAndKeepsNumbersInvariant()
        {
            var record = CreateSession().Records.Single();
            var frame = CreateAnalysis(2);
            var originalCulture = CultureInfo.CurrentCulture;
            string json;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                json = InsightJsonExport.Format(record, frame);
            }
            finally
            {
                CultureInfo.CurrentCulture = originalCulture;
            }

            var parsed = JsonUtility.FromJson<ExportedCapture>(json);
            Assert.That(parsed.record.id, Is.EqualTo(record.Id));
            Assert.That(parsed.record.sessionId, Is.EqualTo(record.SessionId));
            Assert.That(parsed.record.frameStartMs, Is.EqualTo(record.FrameStartMs));
            Assert.That(parsed.analysis.frameMs, Is.EqualTo(frame.FrameMs));
            Assert.That(parsed.analysis.topMarkers.Single().name, Is.EqualTo(frame.TopMarkers.Single().Name));
            Assert.That(parsed.analysis.topMarkers.Single().selfMs, Is.EqualTo(12.5));
            Assert.That(parsed.analysis.topMarkers.Single().gcAllocBytes, Is.EqualTo(frame.TopMarkers.Single().GcAllocBytes));
            Assert.That(parsed.analysis.roots.Single().children.Single().name, Is.EqualTo(frame.Roots.Single().Name));
        }

        private static SessionIndex CreateSession()
        {
            var session = new SessionIndex(SessionId, new DateTime(2026, 12, 19, 4, 34, 56, DateTimeKind.Utc))
            {
                StartMs = 1000.25,
                NextRecordId = 8
            };
            session.Records.Add(new CaptureRecord
            {
                Id = 7,
                SessionId = SessionId,
                TimeSeconds = 0.125,
                Source = CaptureSource.Manual,
                StartFrame = 1,
                EndFrame = 4,
                PeakFrame = 3,
                FrameStartMs = 1125.25,
                PeakDurationMs = 64.25,
                BaselineMs = 16.25,
                HasAIReport = true
            });
            return session;
        }

        private static FrameAnalysis CreateAnalysis(int depth)
        {
            const string name = "Marker \"quoted\" \\ \n \u0001 中 \U0001F680";
            var roots = Array.Empty<SampleNode>();
            for (var index = depth; index > 0; index--)
            {
                roots = new[]
                {
                    new SampleNode { Name = name, TotalMs = index, SelfMs = 0.25, Calls = 3, GcAllocBytes = 64, Children = roots }
                };
            }

            return new FrameAnalysis
            {
                FrameIndex = 3,
                FrameMs = 64.25,
                EditorLoopMs = 9.25,
                HasBaseline = true,
                BaselineMs = 16.25,
                GcAllocBytes = 2048,
                IsTruncated = true,
                TopMarkers = new[] { new MarkerDelta { Name = name, SelfMs = 12.5, BaselineSelfMs = 2.25, Calls = 4, GcAllocBytes = 64 } },
                Roots = roots
            };
        }

        private static void Corrupt(string path, string corruption, int countOffset)
        {
            var bytes = File.ReadAllBytes(path);
            switch (corruption)
            {
                case "magic":
                    bytes[0] = 0;
                    break;
                case "version":
                    bytes[5] = 255;
                    break;
                case "truncated":
                    Array.Resize(ref bytes, bytes.Length - 1);
                    break;
                case "count":
                    bytes[countOffset] = 0xff;
                    bytes[countOffset + 1] = 0xff;
                    bytes[countOffset + 2] = 0xff;
                    bytes[countOffset + 3] = 0x7f;
                    break;
            }

            File.WriteAllBytes(path, bytes);
        }

        [Serializable]
        private sealed class ExportedCapture
        {
            public ExportedRecord record = null;
            public ExportedAnalysis analysis = null;
        }

        [Serializable]
        private sealed class ExportedRecord
        {
            public int id = 0;
            public string sessionId = null;
            public double frameStartMs = 0;
        }

        [Serializable]
        private sealed class ExportedAnalysis
        {
            public double frameMs = 0;
            public ExportedMarker[] topMarkers = null;
            public ExportedNode[] roots = null;
        }

        [Serializable]
        private sealed class ExportedMarker
        {
            public string name = null;
            public double selfMs = 0;
            public long gcAllocBytes = 0;
        }

        [Serializable]
        private sealed class ExportedNode
        {
            public string name = null;
            public ExportedChild[] children = null;
        }

        [Serializable]
        private sealed class ExportedChild
        {
            public string name = null;
        }
    }
}
