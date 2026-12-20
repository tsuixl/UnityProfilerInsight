using System;
using System.Collections.Generic;
using NUnit.Framework;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Tests.Core
{
    internal sealed class InsightChartDataTests
    {
        [Test]
        public void FillsOnlyReadablePositiveFrameTimesAndCachesFailures()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(10, 12.5, 100);
            source.AddFrame(12, double.NaN, 120);
            source.AddFrame(13, double.PositiveInfinity, 130);
            source.AddFrame(14, 0, 140);
            source.AddFrame(15, -1, 150);
            source.AddFrame(16, 18, 160);
            using var chart = new InsightChartData(source, Array.Empty<CaptureRecord>);
            var times = new double[9];
            var stutter = new bool[times.Length];
            var missing = double.NaN;

            Assert.That(chart.Fill(9, times, stutter), Is.True);

            Assert.That(times, Is.EqualTo(new[] { missing, 12.5, missing, missing, missing, missing, missing, 18, missing }));
            Assert.That(source.TimingReads, Is.EqualTo(7));
            Assert.That(chart.Fill(9, times, stutter), Is.True);
            Assert.That(source.TimingReads, Is.EqualTo(7));
        }

        [Test]
        public void MarksOnlyDetectedRecordRangesWithMatchingBufferedPeaks()
        {
            var source = new TestProfilerDataSource();
            for (var frame = 10; frame <= 17; frame++)
                source.AddFrame(frame, 12, frame * 10);
            var records = new List<CaptureRecord>
            {
                new CaptureRecord { Source = CaptureSource.Detected, StartFrame = 8, EndFrame = 12, PeakFrame = 11, FrameStartMs = 110 },
                new CaptureRecord { Source = CaptureSource.Detected, StartFrame = 13, EndFrame = 14, PeakFrame = 14, FrameStartMs = 999 },
                new CaptureRecord { Source = CaptureSource.Detected, StartFrame = 7, EndFrame = 16, PeakFrame = 9, FrameStartMs = 90 },
                new CaptureRecord { Source = CaptureSource.Detected, StartFrame = 16, EndFrame = 16, PeakFrame = 16, FrameStartMs = 160 },
                new CaptureRecord { Source = CaptureSource.Manual, StartFrame = 14, EndFrame = 15, PeakFrame = 14, FrameStartMs = 140 }
            };
            using var chart = new InsightChartData(source, () => records);
            var times = new double[9];
            var stutter = new bool[times.Length];

            Assert.That(chart.Fill(9, times, stutter), Is.True);
            Assert.That(stutter, Is.EqualTo(new[] { false, true, true, true, false, false, false, true, false }));

            records.RemoveAt(0);
            records.Add(new CaptureRecord { Source = CaptureSource.Detected, StartFrame = 17, EndFrame = 19, PeakFrame = 17, FrameStartMs = 170 });
            Assert.That(chart.Fill(9, times, stutter), Is.True);
            Assert.That(stutter, Is.EqualTo(new[] { false, false, false, false, false, false, false, true, true }));
            Assert.That(source.TimingReads, Is.EqualTo(8));
        }

        [Test]
        public void ReadsNewestFramesFirstAndFinishesAtTheNextFill()
        {
            var source = new TestProfilerDataSource();
            var times = new double[300];
            var stutter = new bool[times.Length];
            for (var frame = 0; frame < times.Length; frame++)
                source.AddFrame(frame, frame + 1, frame);
            using var chart = new InsightChartData(source, Array.Empty<CaptureRecord>);

            Assert.That(chart.Fill(0, times, stutter), Is.False);
            Assert.That(source.TimingReads, Is.EqualTo(256));
            for (var i = 0; i < times.Length; i++)
                Assert.That(times[i], Is.EqualTo(i < 44 ? double.NaN : i + 1), $"帧 {i}");

            Assert.That(chart.Fill(0, times, stutter), Is.True);
            Assert.That(source.TimingReads, Is.EqualTo(300));
            for (var i = 0; i < times.Length; i++)
                Assert.That(times[i], Is.EqualTo(i + 1), $"帧 {i}");

            Assert.That(chart.Fill(0, times, stutter), Is.True);
            Assert.That(source.TimingReads, Is.EqualTo(300));
        }

        [Test]
        public void RereadsFrameNumbersReusedAfterReset()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(5, 12, 100);
            var oldRecord = new CaptureRecord { Source = CaptureSource.Detected, StartFrame = 5, EndFrame = 5, PeakFrame = 5, FrameStartMs = 100 };
            using var chart = new InsightChartData(source, () => new[] { oldRecord });
            var times = new double[1];
            var stutter = new bool[1];
            chart.Fill(5, times, stutter);
            Assert.That(stutter[0], Is.True);

            source.ClearFrames();
            source.AddFrame(5, 20, 200);

            Assert.That(chart.Fill(5, times, stutter), Is.True);
            Assert.That(times[0], Is.EqualTo(20));
            Assert.That(stutter[0], Is.False);
            Assert.That(source.TimingReads, Is.EqualTo(2));
        }

        [Test]
        public void EvictsFramesOutsideBothEndsOfTheBuffer()
        {
            var source = new TestProfilerDataSource();
            source.AddFrame(5, 12, 100);
            source.AddFrame(6, 13, 110);
            source.AddFrame(7, 14, 120);
            using var chart = new InsightChartData(source, Array.Empty<CaptureRecord>);
            var times = new double[3];
            var stutter = new bool[times.Length];
            chart.Fill(5, times, stutter);

            source.RemoveFrame(5);
            source.RemoveFrame(7);
            Assert.That(chart.Fill(5, times, stutter), Is.True);
            Assert.That(times, Is.EqualTo(new[] { double.NaN, 13, double.NaN }));
            Assert.That(source.TimingReads, Is.EqualTo(3));

            source.AddFrame(5, 20, 200);
            source.AddFrame(7, 22, 220);
            Assert.That(chart.Fill(5, times, stutter), Is.True);
            Assert.That(times, Is.EqualTo(new[] { 20d, 13, 22 }));
            Assert.That(source.TimingReads, Is.EqualTo(5));
        }
    }
}
