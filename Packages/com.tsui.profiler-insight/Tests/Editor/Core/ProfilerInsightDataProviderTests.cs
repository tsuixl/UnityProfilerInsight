using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Profiler;

namespace Tsui.ProfilerInsight.Tests.Core
{
    internal sealed class ProfilerInsightDataProviderTests
    {
        [Test]
        public void CaptureAddsManualRecordWithFrameDataAndBaseline()
        {
            var source = new TestProfilerDataSource();
            for (var index = 10; index < 15; index++)
            {
                var earlier = source.AddFrame(index, index, 1000 + (index - 10) * 20, editorLoopMs: 60);
                earlier.Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = index } };
            }

            var target = source.AddFrame(15, 30, 1125, editorLoopMs: 70);
            target.GcAllocBytes = 2048;
            target.Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = 20 } };
            using var provider = new ProfilerInsightDataProvider(source);
            Assert.That(provider.Records, Is.Empty);

            var record = provider.CaptureFrame(15);

            Assert.That(provider.Records.Single(), Is.SameAs(record));
            Assert.That(record.Source, Is.EqualTo(CaptureSource.Manual));
            Assert.That(record.StartFrame, Is.EqualTo(15));
            Assert.That(record.EndFrame, Is.EqualTo(15));
            Assert.That(record.PeakFrame, Is.EqualTo(15));
            Assert.That(record.PeakDurationMs, Is.EqualTo(30));
            Assert.That(record.BaselineMs, Is.EqualTo(12));
            Assert.That(record.TimeSeconds, Is.EqualTo(0.125));
            var analysis = provider.GetAnalysis(record);
            Assert.That(analysis.HasBaseline, Is.True);
            Assert.That(analysis.FrameMs, Is.EqualTo(30));
            Assert.That(analysis.EditorLoopMs, Is.EqualTo(70));
            Assert.That(analysis.GcAllocBytes, Is.EqualTo(2048));
            Assert.That(analysis.TopMarkers.Single().BaselineSelfMs, Is.EqualTo(12));
        }

        [Test]
        public void CapturingSameFrameReturnsExistingRecord()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(5, 17, 1000);
            using var provider = new ProfilerInsightDataProvider(source);

            var record = provider.CaptureFrame(5);

            Assert.That(provider.CaptureFrame(5), Is.SameAs(record));
            Assert.That(provider.Records.Count, Is.EqualTo(1));
        }

        [Test]
        public void DeleteRecordRemovesItAndRaisesRecordsChangedOnce()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(5, 17, 1000);
            source.AddFrame(6, 20, 1100);
            using var provider = new ProfilerInsightDataProvider(source);
            var first = provider.CaptureFrame(5);
            var second = provider.CaptureFrame(6);
            var changes = 0;
            provider.RecordsChanged += () => changes++;

            provider.DeleteRecord(first);

            Assert.That(changes, Is.EqualTo(1));
            Assert.That(provider.Records.Single(), Is.SameAs(second));
            Assert.That(provider.GetAnalysis(first), Is.Null);
            Assert.That(provider.GetReport(first), Is.Null);
            Assert.That(provider.GetAnalysis(second), Is.Not.Null);
        }

        [Test]
        public void DeleteRecordIgnoresRecordsOutsideEverySession()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(5, 17, 1000);
            using var provider = new ProfilerInsightDataProvider(source);
            var record = provider.CaptureFrame(5);
            var changes = 0;
            provider.RecordsChanged += () => changes++;

            provider.DeleteRecord(new CaptureRecord { Id = 1, SessionId = provider.CurrentSessionId });
            provider.DeleteRecord(new CaptureRecord { Id = 2, SessionId = "20200101-000000" });
            provider.DeleteRecord(new CaptureRecord { Id = 3 });
            provider.DeleteRecord(null);

            Assert.That(changes, Is.Zero);
            Assert.That(provider.Records.Single(), Is.SameAs(record));
        }

        [Test]
        public void UnreadableFrameDoesNotAddRecord()
        {
            using var provider = new ProfilerInsightDataProvider(new TestProfilerDataSource());

            Assert.That(provider.CaptureFrame(5), Is.Null);
            Assert.That(provider.Records, Is.Empty);
            Assert.Throws<ArgumentOutOfRangeException>(() => provider.CaptureFrame(-1));
        }

        [Test]
        public void SkipsUnreadableEarlierFramesWhenCheckingMinimumBaselineSampleCount()
        {
            var source = new TestProfilerDataSource();
            for (var index = 0; index < 4; index++)
                source.AddFrame(index, 15, 1000 + index * 15);
            source.AddFrame(10, 40, 1150);
            using var provider = new ProfilerInsightDataProvider(source);

            var record = provider.CaptureFrame(10);

            Assert.That(record.BaselineMs, Is.Zero);
            Assert.That(provider.GetAnalysis(record).HasBaseline, Is.False);
        }

        [Test]
        public void SkipsAnUnreadableReferenceSnapshotWhileKeepingItsTimingInTheBaseline()
        {
            var source = new TestProfilerDataSource { UnreadableSnapshotIndex = 2 };
            var frameTimes = new[] { 10, 11, 12, 19, 20 };
            for (var index = 0; index < frameTimes.Length; index++)
            {
                var frame = source.AddFrame(index, frameTimes[index], 1000 + index * 20);
                frame.Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = 2 + 2 * index } };
            }

            var target = source.AddFrame(5, 40, 1100);
            target.Roots = new[] { new SampleNode { Name = "PlayerLoop", SelfMs = 20 } };
            using var provider = new ProfilerInsightDataProvider(source);

            var record = provider.CaptureFrame(5);
            var analysis = provider.GetAnalysis(record);

            Assert.That(analysis.HasBaseline, Is.True);
            Assert.That(record.BaselineMs, Is.EqualTo(12));
            Assert.That(analysis.TopMarkers.Single().BaselineSelfMs, Is.EqualTo(6));
        }

        [Test]
        public void BaselineUsesAtMostThePrevious120Frames()
        {
            var source = new TestProfilerDataSource();
            for (var index = 0; index <= 200; index++)
                source.AddFrame(index, index + 1, 1000 + index * 15);
            using var provider = new ProfilerInsightDataProvider(source);

            var record = provider.CaptureFrame(200);

            Assert.That(record.BaselineMs, Is.EqualTo(140.5));
            Assert.That(record.TimeSeconds, Is.EqualTo(3));
        }

        [Test]
        public void BufferOverwriteKeepsSavedAnalysisAndSessionStart()
        {
            var source = new TestProfilerDataSource();
            var frame = source.AddFrame(3, 50, 1000);
            frame.Roots = new[] { new SampleNode { Name = "PlayerLoop", Calls = 1, SelfMs = 20 } };
            using var provider = new ProfilerInsightDataProvider(source);
            var record = provider.CaptureFrame(3);
            var saved = provider.GetAnalysis(record);

            source.RemoveFrame(3);
            source.AddFrame(4, 20, 1250);

            Assert.That(source.ReadSnapshot(3), Is.Null);
            Assert.That(provider.IsFrameAvailable(record), Is.False);
            Assert.That(provider.GetAnalysis(record), Is.SameAs(saved));
            Assert.That(saved.Roots.Single().Name, Is.EqualTo("PlayerLoop"));
            Assert.That(provider.CaptureFrame(4).TimeSeconds, Is.EqualTo(0.25));
        }
    }

    internal sealed class TestProfilerDataSource : IProfilerDataSource
    {
        private readonly SortedDictionary<long, FrameSnapshot> frames = new SortedDictionary<long, FrameSnapshot>();

        public event Action<long> FrameRecorded;
        public event Action Reset;

        public long FirstFrameIndex => frames.Count == 0 ? -1 : frames.Keys.First();
        public long LastFrameIndex => frames.Count == 0 ? -1 : frames.Keys.Last();
        public int SnapshotReads { get; private set; }
        public int TimingReads { get; private set; }
        public long? UnreadableSnapshotIndex { get; set; }

        public FrameSnapshot AddFrame(long frameIndex, double frameMs, double frameStartMs, double editorLoopMs = 0)
        {
            var snapshot = new FrameSnapshot
            {
                FrameIndex = frameIndex,
                FrameMs = frameMs,
                FrameStartMs = frameStartMs,
                EditorLoopMs = editorLoopMs
            };
            frames.Add(frameIndex, snapshot);
            return snapshot;
        }

        public void RemoveFrame(long frameIndex)
        {
            frames.Remove(frameIndex);
        }

        public void RecordFrame(long frameIndex, double frameMs, double frameStartMs = 0, double editorLoopMs = 0)
        {
            AddFrame(frameIndex, frameMs, frameStartMs, editorLoopMs);
            FrameRecorded?.Invoke(frameIndex);
        }

        public void ClearFrames()
        {
            frames.Clear();
            Reset?.Invoke();
        }

        public bool TryReadFrameTime(long frameIndex, out FrameTiming timing)
        {
            TimingReads++;
            var found = frames.TryGetValue(frameIndex, out var frame);
            timing = found ? new FrameTiming(frame.FrameMs, frame.FrameStartMs, frame.EditorLoopMs) : default;
            return found;
        }

        public FrameSnapshot ReadSnapshot(long frameIndex)
        {
            SnapshotReads++;
            return frameIndex != UnreadableSnapshotIndex && frames.TryGetValue(frameIndex, out var frame) ? frame : null;
        }
    }
}
