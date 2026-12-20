using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Storage;
using Tsui.ProfilerInsight.Tests.AI;
using Tsui.ProfilerInsight.Tests.Core;

namespace Tsui.ProfilerInsight.Tests.Storage
{
    internal sealed class ProfilerInsightPersistenceTests
    {
        private readonly List<string> warnings = new List<string>();
        private string root;

        [SetUp]
        public void SetUp()
        {
            root = Path.Combine(Path.GetTempPath(), "ProfilerInsight-" + Guid.NewGuid().ToString("N"));
            warnings.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }

        [Test]
        public void AIReportIsStoredIndexedAndOverwrittenOnlyAfterSuccessfulAnalysis()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 70, 1250);
            var output = AnalysisTestData.ValidReport;
            var fake = new TestAIProvider { Analyze = (_, _) => output };
            string sessionId;
            using (var storage = new InsightStorage(root, warnings.Add))
            using (var original = new ProfilerInsightDataProvider(source, storage: storage, ai: CreateAI(fake)))
            {
                var record = original.CaptureFrame(4);
                sessionId = record.SessionId;
                Assert.That(original.CanRequestAnalysis, Is.True);
                original.RequestAnalysis(record);
                Assert.That(original.GetAnalysisStatus(record).State, Is.EqualTo(AIAnalysisState.Running));

                AIAnalysisServiceTests.PumpUntil(() => !original.IsAnalysisRunning, original.ProcessAnalysisCallbacks);
                Assert.That(original.GetReport(record).Title, Is.EqualTo("CPU spike"));
                Assert.That(record.HasAIReport, Is.True);

                output = "invalid report";
                original.RequestAnalysis(record);
                AIAnalysisServiceTests.PumpUntil(() => !original.IsAnalysisRunning, original.ProcessAnalysisCallbacks);
                Assert.That(original.GetAnalysisStatus(record).State, Is.EqualTo(AIAnalysisState.Failed));
                Assert.That(original.GetAnalysisStatus(record).Message, Does.Contain("Invalid AI report"));
                Assert.That(original.GetReport(record).Title, Is.EqualTo("CPU spike"));

                output = AnalysisTestData.ValidReport.Replace("CPU spike", "New report");
                original.RequestAnalysis(record);
                AIAnalysisServiceTests.PumpUntil(() => !original.IsAnalysisRunning, original.ProcessAnalysisCallbacks);
                storage.Flush();
                Assert.That(storage.ReadSession(sessionId).Records.Single().HasAIReport, Is.True);
                Assert.That(File.Exists(Path.Combine(SessionPath(sessionId), "1.report.pinsight")), Is.True);
            }

            using var reopenedStorage = new InsightStorage(root, warnings.Add);
            using var reopened = new ProfilerInsightDataProvider(source, storage: reopenedStorage);
            reopened.ViewSession(sessionId);
            var restored = reopened.Records.Single();
            Assert.That(reopened.GetReport(restored).Title, Is.EqualTo("New report"));
            Assert.That(restored.HasAIReport, Is.True);
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public void TrimmingARecordDeletesItsReport()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 70, 1250);
            source.AddFrame(5, 80, 1350);
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, maxRecords: 1, storage: storage,
                ai: CreateAI(new TestAIProvider()));

            provider.CaptureStutter(new StutterSegment(4, 4, 4, 70, 0, false));
            var record = provider.Records.Single();
            provider.RequestAnalysis(record);
            AIAnalysisServiceTests.PumpUntil(() => !provider.IsAnalysisRunning, provider.ProcessAnalysisCallbacks);
            storage.Flush();
            var reportPath = Path.Combine(SessionPath(record.SessionId), "1.report.pinsight");
            Assert.That(File.Exists(reportPath), Is.True);

            provider.CaptureStutter(new StutterSegment(5, 5, 5, 80, 0, false));
            storage.Flush();

            Assert.That(provider.Records.Single().PeakFrame, Is.EqualTo(5));
            Assert.That(File.Exists(reportPath), Is.False);
            Assert.That(storage.ReadReport(record), Is.Null);
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public void AIReportIsAvailableInMemoryWithoutStorage()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(6, 60, 1600);
            using var provider = new ProfilerInsightDataProvider(source, ai: CreateAI(new TestAIProvider()));
            var record = provider.CaptureFrame(6);
            provider.RequestAnalysis(record);

            AIAnalysisServiceTests.PumpUntil(() => !provider.IsAnalysisRunning, provider.ProcessAnalysisCallbacks);

            Assert.That(record.HasAIReport, Is.True);
            Assert.That(provider.GetReport(record).FrameIndex, Is.EqualTo(6));
        }

        [Test]
        public void ReopenedProviderRecoversTheReportWhenItsIndexFlagIsStale()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 70, 1250);
            string sessionId;
            using (var storage = new InsightStorage(root, warnings.Add))
            using (var original = new ProfilerInsightDataProvider(source, storage: storage))
            {
                var record = original.CaptureFrame(4);
                sessionId = record.SessionId;
                var report = AnalysisReportParser.Parse(AnalysisTestData.ValidReport);
                report.FrameIndex = record.PeakFrame;
                report.ProviderName = "Claude Code CLI";
                report.ModelName = "CLI default";
                report.GeneratedAtUtc = DateTime.UtcNow;
                Assert.That(storage.WriteReport(record, report), Is.True);
            }

            using var reader = new InsightStorage(root, warnings.Add);
            using var reopened = new ProfilerInsightDataProvider(source, storage: reader);
            reopened.ViewSession(sessionId);
            var restored = reopened.Records.Single();
            Assert.That(restored.HasAIReport, Is.False);
            Assert.That(reopened.GetReport(restored).Title, Is.EqualTo("CPU spike"));
            Assert.That(restored.HasAIReport, Is.True);
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public void DeletingARecordRemovesItsFilesAndKeepsTheOthersAfterReload()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 70, 1250);
            source.AddFrame(5, 80, 1350);
            string sessionId;
            string snapshotPath;
            string reportPath;
            using (var storage = new InsightStorage(root, warnings.Add))
            using (var provider = new ProfilerInsightDataProvider(source, storage: storage))
            {
                var first = provider.CaptureFrame(4);
                var second = provider.CaptureFrame(5);
                sessionId = first.SessionId;
                var report = AnalysisReportParser.Parse(AnalysisTestData.ValidReport);
                report.FrameIndex = first.PeakFrame;
                report.ProviderName = "Claude Code CLI";
                report.ModelName = "CLI default";
                report.GeneratedAtUtc = DateTime.UtcNow;
                Assert.That(storage.WriteReport(first, report), Is.True);
                storage.Flush();
                snapshotPath = Path.Combine(SessionPath(sessionId), "1.pinsight");
                reportPath = Path.Combine(SessionPath(sessionId), "1.report.pinsight");
                Assert.That(File.Exists(snapshotPath), Is.True);
                Assert.That(File.Exists(reportPath), Is.True);
                var changes = 0;
                provider.RecordsChanged += () => changes++;

                provider.DeleteRecord(first);
                storage.Flush();

                Assert.That(changes, Is.EqualTo(1));
                Assert.That(provider.Records.Single(), Is.SameAs(second));
                Assert.That(provider.GetAnalysis(first), Is.Null);
                Assert.That(provider.GetReport(first), Is.Null);
                Assert.That(File.Exists(snapshotPath), Is.False);
                Assert.That(File.Exists(reportPath), Is.False);
            }

            using var reopenedStorage = new InsightStorage(root, warnings.Add);
            using var reopened = new ProfilerInsightDataProvider(source, storage: reopenedStorage);
            reopened.ViewSession(sessionId);
            var restored = reopened.Records.Single();
            Assert.That(restored.PeakFrame, Is.EqualTo(5));
            Assert.That(reopened.GetAnalysis(restored), Is.Not.Null);
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public void DeletingTheLastRecordOfTheCurrentSessionRemovesItFromDiskAndLaterCapturesRewriteIt()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 70, 1250);
            source.AddFrame(5, 80, 1350);
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage);
            var record = provider.CaptureFrame(4);
            var sessionId = provider.CurrentSessionId;
            storage.Flush();
            Assert.That(Directory.Exists(SessionPath(sessionId)), Is.True);

            provider.DeleteRecord(record);
            storage.Flush();

            Assert.That(provider.Records, Is.Empty);
            Assert.That(provider.CurrentSessionId, Is.EqualTo(sessionId));
            Assert.That(Directory.Exists(SessionPath(sessionId)), Is.False);

            var next = provider.CaptureFrame(5);
            storage.Flush();

            Assert.That(next.Id, Is.Not.EqualTo(record.Id));
            Assert.That(provider.Records.Single(), Is.SameAs(next));
            Assert.That(storage.ReadSession(sessionId).Records.Single().PeakFrame, Is.EqualTo(5));
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public void DeletingTheLastRecordOfAHistorySessionRemovesItAndSwitchesBackToTheCurrentSession()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 70, 1250);
            string previousId;
            using (var storage = new InsightStorage(root, warnings.Add))
            using (var original = new ProfilerInsightDataProvider(source, storage: storage))
                previousId = original.CaptureFrame(4).SessionId;

            using var reopenedStorage = new InsightStorage(root, warnings.Add);
            using var reopened = new ProfilerInsightDataProvider(source, storage: reopenedStorage);
            reopened.ViewSession(previousId);
            Assert.That(reopened.ViewedSessionId, Is.EqualTo(previousId));

            reopened.DeleteRecord(reopened.Records.Single());
            reopenedStorage.Flush();

            Assert.That(reopened.Sessions.Select(session => session.Id), Is.EqualTo(new[] { reopened.CurrentSessionId }));
            Assert.That(reopened.ViewedSessionId, Is.EqualTo(reopened.CurrentSessionId));
            Assert.That(Directory.Exists(SessionPath(previousId)), Is.False);
            Assert.That(warnings, Is.Empty);
        }

        [Test]
        public void DeletingTheRecordBeingAnalyzedCancelsItAndNeverWritesTheReportBack()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 70, 1250);
            using var workerEntered = new System.Threading.ManualResetEventSlim();
            var fake = new TestAIProvider
            {
                Analyze = (_, token) =>
                {
                    workerEntered.Set();
                    token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                    return AnalysisTestData.ValidReport;
                }
            };
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage, ai: CreateAI(fake));
            var record = provider.CaptureFrame(4);
            var sessionId = record.SessionId;
            provider.RequestAnalysis(record);
            Assert.That(workerEntered.Wait(TimeSpan.FromSeconds(5)), Is.True);

            provider.DeleteRecord(record);
            AIAnalysisServiceTests.PumpUntil(() => !provider.IsAnalysisRunning, provider.ProcessAnalysisCallbacks);
            storage.Flush();

            Assert.That(provider.IsAnalysisRunning, Is.False);
            Assert.That(provider.GetAnalysisStatus(record).State, Is.EqualTo(AIAnalysisState.None));
            Assert.That(provider.GetReport(record), Is.Null);
            Assert.That(record.HasAIReport, Is.False);
            Assert.That(storage.ReadReport(record), Is.Null);
            Assert.That(Directory.Exists(SessionPath(sessionId)), Is.False);
            Assert.That(warnings, Is.Empty);
        }

        private static AIAnalysisService CreateAI(TestAIProvider provider)
        {
            return new AIAnalysisService(new[] { provider }, new AIAnalysisOptions(AIChannel.Auto, "test-model"));
        }

        [Test]
        public void ReopenedProviderListsHistoryAndReadsTheSavedAnalysis()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 70, 1250, 5).Roots = new[]
            {
                new SampleNode { Name = "Parent", TotalMs = 60, SelfMs = 20, Children = new[]
                    { new SampleNode { Name = "Child", TotalMs = 40, SelfMs = 40 } } }
            };
            string previousId;
            using (var storage = new InsightStorage(root, warnings.Add))
            using (var original = new ProfilerInsightDataProvider(source, storage: storage))
                previousId = original.CaptureFrame(4).SessionId;

            using var reopenedStorage = new InsightStorage(root, warnings.Add);
            using var reopened = new ProfilerInsightDataProvider(source, storage: reopenedStorage);
            Assert.That(reopened.ViewedSessionId, Is.Not.EqualTo(previousId));
            Assert.That(reopened.Records, Is.Empty);
            Assert.That(reopened.Sessions.Select(session => session.Id),
                Is.EqualTo(new[] { reopened.CurrentSessionId, previousId }));
            Assert.That(reopened.Sessions.Select(session => session.RecordCount), Is.EqualTo(new[] { 0, 1 }));

            reopened.ViewSession(previousId);
            var restored = reopened.Records.Single();
            var analysis = reopened.GetAnalysis(restored);
            Assert.That(restored.FrameStartMs, Is.EqualTo(1250));
            Assert.That(analysis.EditorLoopMs, Is.EqualTo(5));
            Assert.That(analysis.TopMarkers.Select(marker => marker.Name), Is.EqualTo(new[] { "Child", "Parent" }));
            Assert.That(analysis.Roots.Single().Children.Single().Name, Is.EqualTo("Child"));
            Assert.That(reopened.ExportJson(restored), Does.Contain("\"frameIndex\":4"));
            Assert.That(Directory.Exists(SessionPath(reopened.CurrentSessionId)), Is.False);
            Assert.That(warnings, Is.Empty);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ResumeKeepsTheTimeOriginAndNextRecordId(bool peakAlreadyOverwritten)
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(3, 16, 1000);
            source.AddFrame(4, 60, 1250);
            var previous = PersistFirstCapture(source, 4);
            source.RemoveFrame(3);
            if (peakAlreadyOverwritten)
                source.RemoveFrame(4);
            source.AddFrame(5, 75, 1500);

            using var storage = new InsightStorage(root, warnings.Add);
            using var resumed = new ProfilerInsightDataProvider(source, storage: storage, resumeSessionId: previous.SessionId);
            Assert.That(resumed.ViewedSessionId, Is.EqualTo(previous.SessionId));
            Assert.That(resumed.Records.Single().Id, Is.EqualTo(previous.Id));

            var next = resumed.CaptureFrame(5);
            Assert.That(next.Id, Is.EqualTo(previous.Id + 1));
            Assert.That(next.TimeSeconds, Is.EqualTo(0.5));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ResumeStartsANewSessionWhenTheBufferContradictsTheIndex(bool peakFrameReused)
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 60, 1250);
            var previous = PersistFirstCapture(source, 4);
            source.RemoveFrame(4);
            source.AddFrame(peakFrameReused ? 4 : 3, 62, 2000);

            using var storage = new InsightStorage(root, warnings.Add);
            using var restarted = new ProfilerInsightDataProvider(source, storage: storage, resumeSessionId: previous.SessionId);
            Assert.That(restarted.ViewedSessionId, Is.Not.EqualTo(previous.SessionId));
            Assert.That(restarted.Records, Is.Empty);
            restarted.ViewSession(previous.SessionId);
            Assert.That(restarted.Records.Single().Id, Is.EqualTo(previous.Id));
        }

        [Test]
        public void EmptyCurrentSessionDoesNotCreateFilesEvenAfterReset()
        {
            var source = new TestProfilerDataSource();
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, maxRecords: 0, storage: storage);
            var beforeReset = provider.CurrentSessionId;
            source.ClearFrames();
            source.AddFrame(2, 60, 1250);
            CaptureStutter(provider, 2);
            storage.Flush();

            Assert.That(provider.CurrentSessionId, Is.Not.EqualTo(beforeReset));
            Assert.That(provider.Sessions.Single().RecordCount, Is.Zero);
            Assert.That(Directory.Exists(root), Is.False);
        }

        [Test]
        public void HistoryIndexesAreReadLazilyAndInvalidSessionsAreSkipped()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 60, 1250);
            var previous = PersistFirstCapture(source, 4);
            var corrupt = SessionPath("20200101-000000");
            Directory.CreateDirectory(corrupt);
            File.WriteAllBytes(Path.Combine(corrupt, "session.pinsight"), new byte[3]);

            using var storage = new InsightStorage(root, warnings.Add);
            using var resumed = new ProfilerInsightDataProvider(source, storage: storage, resumeSessionId: previous.SessionId);
            Assert.That(resumed.Records.Single().Id, Is.EqualTo(previous.Id));
            Assert.That(warnings, Is.Empty);

            Assert.That(resumed.Sessions.Single().Id, Is.EqualTo(previous.SessionId));
            Assert.That(warnings.Count, Is.EqualTo(1));
        }

        [Test]
        public void ResetWhileViewingHistoryKeepsTheSelectionAndManualCaptureReturnsToCurrent()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(4, 60, 1250);
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage);
            var old = provider.CaptureFrame(4);
            source.ClearFrames();
            Assert.That(provider.ViewedSessionId, Is.EqualTo(provider.CurrentSessionId));
            Assert.That(provider.Records, Is.Empty);
            provider.ViewSession(old.SessionId);

            source.ClearFrames();
            source.AddFrame(5, 75, 1500);
            CaptureStutter(provider, 5);
            Assert.That(provider.Records.Single(), Is.SameAs(old));
            source.AddFrame(6, 15, 1560);

            var manual = provider.CaptureFrame(6);
            Assert.That(provider.ViewedSessionId, Is.EqualTo(provider.CurrentSessionId));
            Assert.That(provider.Records.Select(record => record.PeakFrame), Is.EqualTo(new[] { 5L, 6L }));
            Assert.That(manual.SessionId, Is.EqualTo(provider.CurrentSessionId));
        }

        [Test]
        public void AvailabilityAndPeakDeduplicationRequireTheOriginalStartTime()
        {
            var source = new TestProfilerDataSource();
            using var storage = new InsightStorage(root, warnings.Add);
            source.AddFrame(4, 60, 1250);
            var old = PersistFirstCapture(source, 4);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage);
            provider.ViewSession(old.SessionId);
            var historical = provider.Records.Single();
            Assert.That(provider.IsFrameAvailable(historical), Is.True);
            var first = provider.CaptureFrame(4);
            Assert.That(provider.CaptureFrame(4), Is.SameAs(first));

            source.RemoveFrame(4);
            source.AddFrame(4, 70, 2000);

            Assert.That(provider.IsFrameAvailable(historical), Is.False);
            Assert.That(provider.IsFrameAvailable(first), Is.False);
            var replacement = provider.CaptureFrame(4);
            Assert.That(replacement, Is.Not.SameAs(first));
            Assert.That(provider.CaptureFrame(4), Is.SameAs(replacement));
            Assert.That(replacement.FrameStartMs, Is.EqualTo(2000));
            Assert.That(provider.IsFrameAvailable(replacement), Is.True);
        }

        [Test]
        public void SessionLimitDeletesTheOldestDirectory()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(1, 20, 10);
            var old = PersistFirstCapture(source, 1);
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage, maxSessions: 2);
            var middle = provider.CaptureFrame(1);
            source.ClearFrames();
            source.AddFrame(1, 30, 20);
            var latest = provider.CaptureFrame(1);
            storage.Flush();

            Assert.That(Directory.Exists(SessionPath(old.SessionId)), Is.False);
            Assert.That(Directory.Exists(SessionPath(middle.SessionId)), Is.True);
            Assert.That(Directory.Exists(SessionPath(latest.SessionId)), Is.True);
            Assert.That(provider.Sessions.Select(session => session.Id), Is.EqualTo(new[] { latest.SessionId, middle.SessionId }));
        }

        [Test]
        public void RetentionCanRunBeforeLoadingHistoricalRecords()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(1, 20, 10);
            var older = PersistFirstCapture(source, 1);
            var newer = PersistFirstCapture(source, 1);
            var indexPath = Path.Combine(SessionPath(newer.SessionId), "session.pinsight");
            using (var index = File.Open(indexPath, FileMode.Open, FileAccess.Write))
                index.SetLength(index.Length - 1);

            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage, maxSessions: 2);
            provider.CaptureFrame(1);
            storage.Flush();

            Assert.That(warnings, Is.Empty);
            Assert.That(Directory.Exists(SessionPath(older.SessionId)), Is.False);
            Assert.That(provider.Sessions.Single().Id, Is.EqualTo(provider.CurrentSessionId));
            Assert.That(warnings.Count, Is.EqualTo(1));
        }

        [Test]
        public void LoweredSessionLimitIsAppliedWhenHistoryIsListed()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(1, 20, 10);
            var older = PersistFirstCapture(source, 1);
            var newer = PersistFirstCapture(source, 1);
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage, maxSessions: 1);
            Assert.That(Directory.Exists(SessionPath(older.SessionId)), Is.True);

            Assert.That(provider.Sessions.Select(session => session.Id), Is.EqualTo(new[] { provider.CurrentSessionId, newer.SessionId }));
            storage.Flush();
            Assert.That(Directory.Exists(SessionPath(older.SessionId)), Is.False);
            Assert.That(Directory.Exists(SessionPath(newer.SessionId)), Is.True);
        }

        [Test]
        public void RecordLimitDeletesTheEvictedSnapshotAndRetainsManualRecords()
        {
            var source = new TestProfilerDataSource();
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, maxRecords: 2, storage: storage);
            source.AddFrame(1, 20, 10);
            source.AddFrame(2, 80, 20);
            source.AddFrame(3, 85, 30);
            var manual = provider.CaptureFrame(1);
            CaptureStutter(provider, 2);
            var evicted = provider.Records.Single(record => record.Source == CaptureSource.Detected);
            var path = Path.Combine(SessionPath(evicted.SessionId), evicted.Id + ".pinsight");
            storage.Flush();
            Assert.That(File.Exists(path), Is.True);

            CaptureStutter(provider, 3);
            Assert.That(provider.GetAnalysis(evicted), Is.Null);
            storage.Flush();
            Assert.That(File.Exists(path), Is.False);
            Assert.That(storage.ReadSession(manual.SessionId).Records.Select(record => record.PeakFrame),
                Is.EqualTo(new[] { 1L, 3L }));
        }

        [Test]
        public void SnapshotCacheKeepsTheMostRecentlyUsed32Analyses()
        {
            var source = new TestProfilerDataSource();
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage);
            source.AddFrame(0, 15, 0);
            var first = provider.CaptureFrame(0);
            var firstAnalysis = provider.GetAnalysis(first);
            source.AddFrame(1, 17, 20);
            var second = provider.CaptureFrame(1);
            var secondAnalysis = provider.GetAnalysis(second);
            for (var index = 2; index < 32; index++)
            {
                source.AddFrame(index, 20, index * 20);
                provider.CaptureFrame(index);
            }

            Assert.That(provider.GetAnalysis(first), Is.SameAs(firstAnalysis));
            source.AddFrame(32, 20, 640);
            provider.CaptureFrame(32);

            Assert.That(provider.GetAnalysis(first), Is.SameAs(firstAnalysis));
            var reloaded = provider.GetAnalysis(second);
            Assert.That(reloaded, Is.Not.Null.And.Not.SameAs(secondAnalysis));
            Assert.That(reloaded.FrameMs, Is.EqualTo(secondAnalysis.FrameMs));
        }

        [Test]
        public void ExportReturnsNullWhenTheSnapshotIsMissing()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(2, 60, 1250);
            var original = PersistFirstCapture(source, 2);
            File.Delete(Path.Combine(SessionPath(original.SessionId), original.Id + ".pinsight"));

            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage, resumeSessionId: original.SessionId);
            Assert.That(provider.ExportJson(provider.Records.Single()), Is.Null);
        }

        private CaptureRecord PersistFirstCapture(TestProfilerDataSource source, long frame)
        {
            using var storage = new InsightStorage(root, warnings.Add);
            using var provider = new ProfilerInsightDataProvider(source, storage: storage);
            return provider.CaptureFrame(frame);
        }

        private string SessionPath(string id) => Path.Combine(root, "Sessions", id);

        private static void CaptureStutter(ProfilerInsightDataProvider provider, long frame)
        {
            provider.CaptureStutter(new StutterSegment(frame, frame, frame, 80, 0, false));
        }
    }
}
