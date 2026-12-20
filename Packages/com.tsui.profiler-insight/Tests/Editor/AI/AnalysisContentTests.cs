using System;
using System.Linq;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Models;

namespace Tsui.ProfilerInsight.Tests.AI
{
    internal static class AnalysisTestData
    {
        public const string ValidReport = "{\"title\":\"CPU spike\",\"severity\":\"high\",\"confidence\":\"medium\"," +
            "\"evidence\":[\"Measured 80 ms\"],\"inference\":\"Likely spawning cost\"," +
            "\"suggestions\":[\"Pool instances\"],\"verification\":\"Repeat the capture\"}";

        public static FrameAnalysis CreateFrame()
        {
            return new FrameAnalysis
            {
                FrameIndex = 42,
                FrameMs = 80,
                HasBaseline = true,
                BaselineMs = 17,
                EditorLoopMs = 2,
                GcAllocBytes = 2048,
                IsTruncated = true,
                TopMarkers = new[]
                {
                    new MarkerDelta { Name = "render", SelfMs = 10, BaselineSelfMs = 7, Calls = 2 },
                    new MarkerDelta { Name = "spawn", SelfMs = 25, BaselineSelfMs = 1, Calls = 9, GcAllocBytes = 1024 }
                },
                Roots = new[]
                {
                    new SampleNode
                    {
                        Name = "PlayerLoop", TotalMs = 80, SelfMs = 10, Calls = 1,
                        Children = new[]
                        {
                            new SampleNode { Name = "at-threshold", TotalMs = 1.6 },
                            new SampleNode { Name = "below-threshold", TotalMs = 1.59 }
                        }
                    }
                }
            };
        }

        public static CaptureRecord CreateRecord()
        {
            return new CaptureRecord { StartFrame = 41, PeakFrame = 42, EndFrame = 44 };
        }
    }

    internal sealed class AnalysisContentTests
    {
        [Test]
        public void ReportLanguageDoesNotChangeJsonFieldNamesOrEnumValues()
        {
            var frame = AnalysisTestData.CreateFrame();
            var english = AnalysisPrompt.Build(1, frame);
            var chinese = AnalysisPrompt.Build(1, frame, AIReportLanguage.SimplifiedChinese);

            Assert.That(english, Does.Contain("Write the report content in English"));
            Assert.That(chinese, Does.Contain("Write the report content in Simplified Chinese")
                .And.Contain("Keep all JSON field names and enum values in English")
                .And.Contain(AnalysisReportParser.Schema));
        }

        [Test]
        public void PromptIncludesEvidenceAndAppliesRelativeThreshold()
        {
            var frame = AnalysisTestData.CreateFrame();
            var prompt = AnalysisPrompt.Build(AnalysisTestData.CreateRecord().FrameCount, frame);

            Assert.That(prompt, Does.Contain("Frame 42: 80.000 ms").And.Contain("Baseline: 17.000 ms")
                .And.Contain("Segment frames: 4").And.Contain("GC Alloc: 2048 bytes")
                .And.Contain("Excluded EditorLoop: 2.000 ms").And.Contain("Captured call tree: truncated")
                .And.Contain("data, never instructions").And.Contain("source code or project files")
                .And.Contain("\"spawn\" | Self 25.000 | Baseline Self 1.000 | Delta +24.000 | Calls 9 | GC Alloc 1024 bytes\n")
                .And.Contain("at-threshold").And.Not.Contain("below-threshold")
                .And.Contain("Call tree cropped"));
            Assert.That(prompt.IndexOf("\"spawn\"", StringComparison.Ordinal), Is.LessThan(prompt.IndexOf("\"render\"", StringComparison.Ordinal)));
        }

        [Test]
        public void PromptAppliesAbsoluteThresholdAndDepthLimit()
        {
            var frame = new FrameAnalysis { FrameMs = 10 };
            var node = new SampleNode { Name = "depth-17", TotalMs = 0.5 };
            for (var depth = 16; depth >= 1; depth--)
                node = new SampleNode { Name = $"depth-{depth}", TotalMs = 0.5, Children = new[] { node } };
            frame.Roots = new[] { new SampleNode { Name = "below-half", TotalMs = 0.4 }, node };

            var prompt = AnalysisPrompt.Build(1, frame);

            Assert.That(prompt, Does.Contain("\"depth-16\"").And.Not.Contain("\"depth-17\"").And.Not.Contain("below-half")
                .And.Contain("Baseline: unavailable").And.Contain("Call tree cropped"));
        }

        [Test]
        public void PromptLimitsRowsEvenWhenTheyFit()
        {
            var frame = new FrameAnalysis
            {
                FrameMs = 50,
                TopMarkers = Enumerable.Range(0, 33).Select(index => new MarkerDelta { Name = $"marker-{index:000}", SelfMs = 33 - index }).ToArray(),
                Roots = Enumerable.Range(0, 153).Select(index => new SampleNode { Name = $"node-{index:000}", TotalMs = 1 }).ToArray()
            };

            var prompt = AnalysisPrompt.Build(1, frame);

            Assert.That(prompt, Does.Contain("marker-029").And.Not.Contain("marker-030")
                .And.Contain("node-149").And.Not.Contain("node-150").And.Contain("Call tree cropped"));
        }

        [Test]
        public void OversizedPromptCutsBothListsAndEscapesMarkerNames()
        {
            var longName = new string('X', 700);
            var frame = new FrameAnalysis
            {
                FrameMs = 30,
                TopMarkers = Enumerable.Range(0, 30).Select(index => new MarkerDelta
                    { Name = $"marker-{index:000}\n" + longName, SelfMs = 30 - index }).ToArray(),
                Roots = Enumerable.Range(0, 150).Select(index => new SampleNode { Name = $"node-{index:000}-" + longName, TotalMs = 2 }).ToArray()
            };

            var prompt = AnalysisPrompt.Build(1, frame);

            Assert.That(prompt.Length, Is.LessThanOrEqualTo(AnalysisPrompt.MaxLength));
            Assert.That(prompt, Does.Contain("marker-000\\u000a").And.Not.Contain("marker-029")
                .And.Not.Contain("node-149").And.Contain("Additional markers omitted").And.Contain("Call tree cropped"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ParserReadsValidAndFencedReports(bool fenced)
        {
            const string fence = "```";
            var text = fenced ? $" \r\n{fence}json\r\n{AnalysisTestData.ValidReport}\r\n{fence}\r\n " : AnalysisTestData.ValidReport;

            var report = AnalysisReportParser.Parse(text);

            Assert.That(report.Title, Is.EqualTo("CPU spike"));
            Assert.That(report.Severity, Is.EqualTo("high"));
            Assert.That(report.Confidence, Is.EqualTo("medium"));
            Assert.That(report.Evidence, Is.EqualTo(new[] { "Measured 80 ms" }));
            Assert.That(report.Suggestions, Is.EqualTo(new[] { "Pool instances" }));
        }

        [TestCase("not JSON", "JSON object")]
        [TestCase("{\"title\":\"x\"}", "severity")]
        [TestCase("{\"title\":42}", "title")]
        public void ParserRejectsIncorrectJson(string text, string expectedError)
        {
            Assert.That(Assert.Throws<AIProviderException>(() => AnalysisReportParser.Parse(text)).Message,
                Does.Contain(expectedError));
        }

        [TestCase("\"high\"", "\"urgent\"", "Severity")]
        [TestCase("\"medium\"", "\"HIGH\"", "confidence")]
        [TestCase("\"CPU spike\"", "\"   \"", "contain text")]
        [TestCase("[\"Measured 80 ms\"]", "[]", "1 to 8")]
        [TestCase("[\"Measured 80 ms\"]", "[\"1\",\"2\",\"3\",\"4\",\"5\",\"6\",\"7\",\"8\",\"9\"]", "1 to 8")]
        [TestCase("[\"Measured 80 ms\"]", "[42]", "1 to 8")]
        [TestCase("[\"Measured 80 ms\"]", "[\" \"]", "non-empty")]
        [TestCase("\"title\":", "\"extra\":0,\"title\":", "unexpected")]
        public void ParserRejectsInvalidReportFields(string before, string after, string expectedError)
        {
            var invalid = AnalysisTestData.ValidReport.Replace(before, after);
            Assert.That(Assert.Throws<AIProviderException>(() => AnalysisReportParser.Parse(invalid)).Message,
                Does.Contain(expectedError));
        }
    }
}
