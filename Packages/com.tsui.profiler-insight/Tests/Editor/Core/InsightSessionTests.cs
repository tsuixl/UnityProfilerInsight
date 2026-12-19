using System.Linq;
using NUnit.Framework;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Tests.Core
{
    internal sealed class InsightSessionTests
    {
        [Test]
        public void CompletedStutterIsCapturedOnUpdateAndNotifiesTheList()
        {
            var source = new TestProfilerDataSource();
            using var session = CreateSession(source);
            var data = session.Data;
            var changes = 0;
            data.RecordsChanged += () => changes++;

            source.RecordFrame(10, 12);
            source.RecordFrame(11, 60, editorLoopMs: 120);
            source.RecordFrame(12, 80, editorLoopMs: 20);
            session.ProcessPendingStutter();
            Assert.That(data.Records, Is.Empty);
            source.RecordFrame(13, 11);
            Assert.That(source.SnapshotReads, Is.Zero);
            Assert.That(changes, Is.Zero);

            session.ProcessPendingStutter();

            var record = data.Records.Single();
            Assert.That(record.Source, Is.EqualTo(CaptureSource.Detected));
            Assert.That(record.StartFrame, Is.EqualTo(11));
            Assert.That(record.EndFrame, Is.EqualTo(12));
            Assert.That(record.PeakFrame, Is.EqualTo(12));
            Assert.That(record.PeakDurationMs, Is.EqualTo(80));
            Assert.That(record.BaselineMs, Is.EqualTo(12));
            var analysis = data.GetAnalysis(record);
            Assert.That(analysis.HasBaseline, Is.True);
            Assert.That(analysis.EditorLoopMs, Is.EqualTo(20));
            Assert.That(changes, Is.EqualTo(1));
        }

        [Test]
        public void CapturingAnExistingDetectedPeakReturnsTheSameRecord()
        {
            var source = new TestProfilerDataSource();
            using var session = CreateSession(source);
            source.RecordFrame(0, 60);
            source.RecordFrame(1, 10);
            session.ProcessPendingStutter();
            var detected = session.Data.Records.Single();

            Assert.That(session.Data.CaptureFrame(0), Is.SameAs(detected));
            Assert.That(session.Data.Records.Count, Is.EqualTo(1));
        }

        [Test]
        public void AManualPeakIsUpgradedInPlaceWhenTheStutterCompletes()
        {
            var source = new TestProfilerDataSource();
            using var session = CreateSession(source);
            var data = session.Data;
            var changes = 0;
            data.RecordsChanged += () => changes++;
            source.RecordFrame(0, 10);
            source.RecordFrame(1, 60);
            source.RecordFrame(2, 80);
            var manual = data.CaptureFrame(2);
            var id = manual.Id;
            Assert.That(manual.Source, Is.EqualTo(CaptureSource.Manual));
            Assert.That(data.GetAnalysis(manual).HasBaseline, Is.False);

            source.RecordFrame(3, 12);
            session.ProcessPendingStutter();

            Assert.That(data.Records.Single(), Is.SameAs(manual));
            Assert.That(manual.Id, Is.EqualTo(id));
            Assert.That(manual.Source, Is.EqualTo(CaptureSource.Detected));
            Assert.That(manual.StartFrame, Is.EqualTo(1));
            Assert.That(manual.EndFrame, Is.EqualTo(2));
            Assert.That(manual.BaselineMs, Is.EqualTo(10));
            Assert.That(data.GetAnalysis(manual).HasBaseline, Is.True);
            Assert.That(changes, Is.EqualTo(2));
        }

        [Test]
        public void BaselineSelectionAndReferencesTakePrecedenceOverTheDetectionBaseline()
        {
            var source = new TestProfilerDataSource();
            var settings = new DetectionSettings { Mode = DetectionMode.Fixed, BaselineWindow = 2 };
            using var session = new InsightSession(source, settings, 10, true);
            source.RecordFrame(0, 10);
            source.RecordFrame(1, 10);
            source.RecordFrame(2, 10);
            source.ReadSnapshot(0).Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = 3 } };
            source.ReadSnapshot(1).Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = 8 } };
            source.ReadSnapshot(2).Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = 10 } };
            source.RecordFrame(3, 30);
            source.ReadSnapshot(3).Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = 4 } };
            source.RecordFrame(4, 30);
            source.ReadSnapshot(4).Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = 5 } };
            source.RecordFrame(5, 60);
            source.ReadSnapshot(5).Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = 25 } };
            source.RecordFrame(6, 10);

            session.ProcessPendingStutter();

            var record = session.Data.Records.Single();
            Assert.That(record.BaselineMs, Is.EqualTo(10));
            Assert.That(session.Data.GetAnalysis(record).TopMarkers.Single().BaselineSelfMs, Is.EqualTo(5));
        }

        [Test]
        public void ExcludedEditorLoopTimeDoesNotCreateAStutterRecord()
        {
            var source = new TestProfilerDataSource();
            using var session = CreateSession(source);

            source.RecordFrame(0, 15);
            source.RecordFrame(1, 20, editorLoopMs: 120);
            source.RecordFrame(2, 15);
            session.ProcessPendingStutter();

            Assert.That(session.Data.Records, Is.Empty);
            Assert.That(source.SnapshotReads, Is.Zero);
        }

        [Test]
        public void EachUpdateProcessesOneSegmentAndTheLimitEvictsTheOldestDetectedRecord()
        {
            var source = new TestProfilerDataSource();
            using var session = CreateSession(source, maxRecords: 2);
            var data = session.Data;
            source.AddFrame(0, 10, 0);
            var manual = data.CaptureFrame(0);
            source.RecordFrame(1, 60);
            source.RecordFrame(2, 10);
            source.RecordFrame(3, 70);
            source.RecordFrame(4, 10);

            session.ProcessPendingStutter();
            var oldest = data.Records.Single(record => record.Source == CaptureSource.Detected);
            Assert.That(oldest.PeakFrame, Is.EqualTo(1));
            Assert.That(data.GetAnalysis(oldest), Is.Not.Null);

            session.ProcessPendingStutter();
            var latest = data.Records.Single(record => record.Source == CaptureSource.Detected);
            Assert.That(latest.PeakFrame, Is.EqualTo(3));
            Assert.That(latest.Id, Is.GreaterThan(oldest.Id));
            Assert.That(data.Records, Does.Contain(manual));
            Assert.That(data.GetAnalysis(oldest), Is.Null);
        }

        [Test]
        public void ResetInvalidatesOldFramesAndRestartsTheTimeAndDuplicateCheck()
        {
            var source = new TestProfilerDataSource();
            using var session = CreateSession(source);
            var data = session.Data;
            source.AddFrame(0, 10, 1000);
            source.AddFrame(1, 20, 1250);
            var oldRecord = data.CaptureFrame(1);
            Assert.That(oldRecord.TimeSeconds, Is.EqualTo(0.25));
            Assert.That(data.IsFrameAvailable(oldRecord), Is.True);

            source.RecordFrame(2, 60);
            source.RecordFrame(3, 10);
            source.ClearFrames();
            source.RecordFrame(0, 10, 5000);
            source.RecordFrame(1, 60, 5500);
            source.RecordFrame(2, 10, 5600);
            source.RecordFrame(3, 10, 5620);
            session.ProcessPendingStutter();
            session.ProcessPendingStutter();

            var newRecord = data.Records.Single(record => record.Source == CaptureSource.Detected);
            Assert.That(data.Records.Single(), Is.SameAs(newRecord));
            Assert.That(newRecord.PeakFrame, Is.EqualTo(oldRecord.PeakFrame));
            Assert.That(newRecord.SessionId, Is.Not.EqualTo(oldRecord.SessionId));
            Assert.That(newRecord.TimeSeconds, Is.EqualTo(0.5));
            Assert.That(data.IsFrameAvailable(newRecord), Is.True);
            Assert.That(data.IsFrameAvailable(oldRecord), Is.False);
            Assert.That(data.GetAnalysis(oldRecord), Is.Not.Null);
            data.ViewSession(oldRecord.SessionId);
            Assert.That(data.Records.Single(), Is.SameAs(oldRecord));
        }

        [Test]
        public void MissingPeakSnapshotIsDroppedWithoutANotification()
        {
            var source = new TestProfilerDataSource();
            using var session = CreateSession(source);
            var changes = 0;
            session.Data.RecordsChanged += () => changes++;
            source.RecordFrame(1, 60);
            source.RecordFrame(2, 10);
            source.RemoveFrame(1);

            Assert.DoesNotThrow(session.ProcessPendingStutter);

            Assert.That(session.Data.Records, Is.Empty);
            Assert.That(changes, Is.Zero);
        }

        private static InsightSession CreateSession(TestProfilerDataSource source, int maxRecords = 1000)
        {
            return new InsightSession(source, new DetectionSettings { Mode = DetectionMode.Fixed }, maxRecords, true);
        }
    }
}
