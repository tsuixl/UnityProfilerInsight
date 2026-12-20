using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using UnityEngine;

namespace Tsui.ProfilerInsight.Tests.AI
{
    internal sealed class FakeHttpTransport : IHttpTransport
    {
        public readonly List<(string Url, string Method, string Authorization, string Body, TimeSpan Timeout)> Requests =
            new List<(string, string, string, string, TimeSpan)>();
        public Func<HttpResult> Respond;

        public HttpResult Send(string url, string method, string authorization, string jsonBody,
            TimeSpan timeout, CancellationToken cancellation)
        {
            Requests.Add((url, method, authorization, jsonBody, timeout));
            return Respond();
        }

        public static string Completion(string content)
        {
            return "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":" +
                JsonUtility.ToJson(new Message { content = content }) + "}]}";
        }

        [Serializable]
        private sealed class Message
        {
            public string content;
        }
    }

    internal sealed class OpenAICompatibleProviderTests
    {
        private const string FakeKey = "fake-profiler-insight-api-key";
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

        [TestCase("https://example.invalid/v1///", "https://example.invalid/v1/chat/completions")]
        [TestCase("https://example.invalid/custom", "https://example.invalid/custom/chat/completions")]
        public void PostsAnEscapedJsonCompletionRequest(string baseUrl, string expectedUrl)
        {
            const string model = "fake-model\"quoted";
            const string prompt = "Report in JSON.\nMarker \"A\\B\" \u4e2d\t.";
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, FakeHttpTransport.Completion(AnalysisTestData.ValidReport)) };
            var provider = Create(http, baseUrl);

            var report = provider.Request(new AIAnalysisRequest(prompt, model, null, Timeout), CancellationToken.None);

            Assert.That(report, Is.EqualTo(AnalysisTestData.ValidReport));
            var request = http.Requests[0];
            Assert.That(http.Requests, Has.Count.EqualTo(1));
            Assert.That(request.Url, Is.EqualTo(expectedUrl));
            Assert.That(request.Method, Is.EqualTo("POST"));
            Assert.That(request.Authorization, Is.EqualTo("Bearer " + FakeKey));
            Assert.That(request.Body, Does.Not.Contain(FakeKey));
            var fields = JsonFields.ReadObject(request.Body);
            Assert.That(fields["stream"], Is.EqualTo("false"));
            Assert.That(fields.ContainsKey("max_tokens"), Is.False);
            Assert.That(fields.ContainsKey("reasoning_effort"), Is.False);
            Assert.That(JsonFields.ReadObject(fields["response_format"])["type"], Is.EqualTo("\"json_object\""));
            var decoded = JsonUtility.FromJson<RequestFields>(request.Body);
            Assert.That(decoded.model, Is.EqualTo(model));
            Assert.That(decoded.messages, Has.Length.EqualTo(2));
            Assert.That(decoded.messages[0].role, Is.EqualTo("system"));
            Assert.That(decoded.messages[0].content, Does.Contain("JSON"));
            Assert.That(decoded.messages[1].role, Is.EqualTo("user"));
            Assert.That(decoded.messages[1].content, Is.EqualTo(prompt));
        }

        [Test]
        public void DeepSeekUsesThePresetUrlAndModelWhenTheModelIsBlank()
        {
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, FakeHttpTransport.Completion(AnalysisTestData.ValidReport)) };
            var provider = new OpenAICompatibleProvider(AIChannel.DeepSeek, http, null, "", new ResolvedApiKey(FakeKey));

            Assert.That(provider.GetStatus(CancellationToken.None).Availability, Is.EqualTo(AIAvailability.Available));
            provider.Request(new AIAnalysisRequest("JSON please", null, null, Timeout), CancellationToken.None);

            Assert.That(http.Requests[0].Url, Is.EqualTo("https://api.deepseek.com/chat/completions"));
            Assert.That(JsonUtility.FromJson<RequestFields>(http.Requests[0].Body).model, Is.EqualTo("deepseek-flash"));
        }

        [Test]
        public void RetriesOnceWithoutResponseFormatAndWithinTheOriginalTimeout()
        {
            var results = new Queue<HttpResult>(new[]
            {
                new HttpResult(400, "{\"error\":{\"message\":\"Unsupported response_format\"}}"),
                new HttpResult(200, FakeHttpTransport.Completion(AnalysisTestData.ValidReport))
            });
            var http = new FakeHttpTransport { Respond = results.Dequeue };

            Assert.That(Create(http).Request(new AIAnalysisRequest("JSON please", null, "low", Timeout), CancellationToken.None),
                Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(http.Requests, Has.Count.EqualTo(2));
            var initial = JsonFields.ReadObject(http.Requests[0].Body);
            Assert.That(initial["reasoning_effort"], Is.EqualTo("\"low\""));
            Assert.That(initial.ContainsKey("max_tokens"), Is.False);
            Assert.That(initial.Remove("response_format"), Is.True);
            Assert.That(JsonFields.ReadObject(http.Requests[1].Body), Is.EqualTo(initial));
            Assert.That(http.Requests[1].Timeout, Is.LessThanOrEqualTo(http.Requests[0].Timeout));
        }

        [TestCase("REASONING_EFFORT")]
        [TestCase("response_format and reasoning_\\u0065ffort")]
        public void ReasoningEffortRejectionTakesPriorityAndDoesNotRetry(string rejectedFields)
        {
            var http = new FakeHttpTransport { Respond = () => new HttpResult(400, rejectedFields + " " + FakeKey) };
            var provider = Create(http);

            var error = Assert.Throws<AIProviderException>(() =>
                provider.Request(new AIAnalysisRequest("JSON please", null, "low", Timeout), CancellationToken.None));

            Assert.That(error.Message, Is.EqualTo(
                "OpenAI Compatible API rejected the reasoning effort. Set Reasoning Effort to Default for this model."));
            Assert.That(http.Requests, Has.Count.EqualTo(1));
        }

        [TestCase("low;")]
        [TestCase("LOW")]
        [TestCase("l\u00f6w")]
        public void InvalidEffortIsRejectedBeforeSendingTheRequest(string effort)
        {
            var http = new FakeHttpTransport();
            var provider = Create(http);

            var error = Assert.Throws<AIProviderException>(() =>
                provider.Request(new AIAnalysisRequest("JSON please", null, effort, Timeout), CancellationToken.None));

            Assert.That(error.Message, Is.EqualTo("The configured reasoning effort is invalid."));
            Assert.That(http.Requests, Is.Empty);
        }

        [Test]
        public void ASecondResponseFormatErrorDoesNotRetryAgain()
        {
            var http = new FakeHttpTransport { Respond = () => new HttpResult(400, "unsupported response_format " + FakeKey) };

            AssertSafeError(Create(http), "HTTP 400");
            Assert.That(http.Requests, Has.Count.EqualTo(2));
        }

        [TestCase(400, "rejected")]
        [TestCase(401, "key is invalid")]
        [TestCase(403, "lacks permission")]
        [TestCase(429, "quota")]
        [TestCase(502, "could not complete")]
        public void HttpErrorsAreMappedWithoutEchoingTheKeyOrRetrying(int status, string expected)
        {
            var http = new FakeHttpTransport { Respond = () => new HttpResult(status, "Server echoed " + FakeKey) };

            AssertSafeError(Create(http), expected);
            Assert.That(http.Requests, Has.Count.EqualTo(1));
        }

        [TestCase(WebExceptionStatus.Timeout, "timed out")]
        [TestCase(WebExceptionStatus.ConnectFailure, "Could not reach")]
        public void TransportFailuresDoNotExposeTheOriginalException(WebExceptionStatus status, string expected)
        {
            var http = new FakeHttpTransport { Respond = () => throw new WebException(FakeKey, status) };

            AssertSafeError(Create(http), expected);
        }

        [Test]
        public void ATimeoutExceptionFromTheTransportIsMapped()
        {
            var http = new FakeHttpTransport { Respond = () => throw new TimeoutException(FakeKey) };

            AssertSafeError(Create(http), "timed out");
        }

        [Test]
        public void ACancelledRequestDoesNotExposeTheTransportError()
        {
            using var cancellation = new CancellationTokenSource();
            var http = new FakeHttpTransport
            {
                Respond = () =>
                {
                    cancellation.Cancel();
                    throw new WebException(FakeKey, WebExceptionStatus.RequestCanceled);
                }
            };
            var error = Assert.Throws<OperationCanceledException>(() =>
                Create(http).Request(new AIAnalysisRequest("JSON please", null, null, Timeout), cancellation.Token));
            Assert.That(error.Message, Does.Contain("cancelled").And.Not.Contain(FakeKey));
            Assert.That(error.CancellationToken, Is.EqualTo(cancellation.Token));
        }

        [TestCase("{\"choices\":[{\"finish_reason\":\"length\",\"message\":{\"content\":null}}]}", "truncated")]
        [TestCase("{\"choices\":[]}", "unexpected completion")]
        [TestCase("{\"choices\":[{\"message\":{\"content\":42}}]}", "unexpected completion")]
        [TestCase("{\"choices\":[{\"message\":{}}]}", "unexpected completion")]
        [TestCase("malformed", "unexpected completion")]
        public void InvalidOrTruncatedResponsesReturnAnError(string body, string expected)
        {
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, body) };

            AssertSafeError(Create(http), expected);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AReportThatEchoesTheKeyCannotBePersistedOrExported(bool escaped)
        {
            var echo = escaped ? "\\u0066" + FakeKey.Substring(1) : FakeKey;
            var report = AnalysisTestData.ValidReport.Replace("CPU spike", echo);
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, FakeHttpTransport.Completion(report)) };

            AssertSafeError(Create(http), "containing credentials");
        }

        [TestCase(AIChannel.DeepSeek)]
        [TestCase(AIChannel.OpenAICompatible)]
        public void BothChannelsReplayTheRawAssistantMessageAndSendAllToolResults(AIChannel channel)
        {
            const string line = "    Log(\"A\\B\");";
            using var project = new SourceProject("class Spike {\n" + line + "\n}");
            var assistant = AssistantCalls(
                ToolCall("read-id", "read_file", "{\"path\":\"Assets/Spike.cs\"}"),
                ToolCall("search-id", "search_code", "{\"query\":\"\\\"A\\\\B\\\"\"}"));
            var http = WithResponses(ToolCompletion(assistant), Report());
            var provider = new OpenAICompatibleProvider(channel, http, "https://example.invalid/v1",
                "test-model", new ResolvedApiKey(FakeKey));
            const string prompt = "JSON with \"quotes\", a \\ and control \u0001.\n中文";
            var request = new AIAnalysisRequest(prompt, "source-\"model\"", "low", Timeout, project.Access);

            Assert.That(provider.Request(request, CancellationToken.None), Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(http.Requests, Has.Count.EqualTo(2));
            var first = JsonFields.ReadObject(http.Requests[0].Body);
            Assert.That(JsonFields.ReadString(first["model"]), Is.EqualTo("source-\"model\""));
            Assert.That(first["tools"], Is.EqualTo(SourceTools.OpenAIToolsJson));
            Assert.That(first["stream"], Is.EqualTo("false"));
            Assert.That(first["response_format"], Is.EqualTo("{\"type\":\"json_object\"}"));
            Assert.That(first["reasoning_effort"], Is.EqualTo("\"low\""));
            var initialMessages = JsonFields.ReadArray(first["messages"]);
            Assert.That(initialMessages, Has.Count.EqualTo(2));
            Assert.That(JsonFields.ReadString(JsonFields.ReadObject(initialMessages[0])["content"]), Is.EqualTo(
                "Use the provided tools to inspect project source when it helps. " +
                "When you are done, respond only with a JSON object matching the requested schema."));
            Assert.That(JsonFields.ReadString(JsonFields.ReadObject(initialMessages[1])["content"]), Is.EqualTo(prompt));

            var messages = Messages(http, 1);
            Assert.That(messages, Has.Count.EqualTo(5));
            Assert.That(messages[0], Is.EqualTo(initialMessages[0]));
            Assert.That(messages[1], Is.EqualTo(initialMessages[1]));
            Assert.That(messages[2], Is.EqualTo(assistant));
            AssertToolMessage(messages[3], "read-id", "Assets/Spike.cs (3 lines)\n1: class Spike {\n2: " + line + "\n3: }\n");
            AssertToolMessage(messages[4], "search-id", "Assets/Spike.cs:2: " + line.Trim() + "\n");
        }

        [Test]
        public void ToolRoundsContinuePastTwentyWhileThereIsTime()
        {
            using var project = new SourceProject();
            var elapsed = TimeSpan.Zero;
            var http = new FakeHttpTransport();
            http.Respond = () =>
            {
                elapsed += TimeSpan.FromSeconds(1);
                return http.Requests.Count <= 25 ? ToolCompletion(ReadCall()) : Report();
            };
            var request = new AIAnalysisRequest("JSON please", null, null, TimeSpan.FromMinutes(5), project.Access);

            Assert.That(Create(http, sourceTimestamp: () => elapsed).Request(request, CancellationToken.None),
                Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(http.Requests, Has.Count.EqualTo(26));
            Assert.That(http.Requests.All(round => !JsonFields.ReadObject(round.Body).ContainsKey("tool_choice")), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RemainingTimeDisablesToolsAndRequiresAReport(bool callsAgain)
        {
            using var project = new SourceProject();
            var elapsed = TimeSpan.Zero;
            var http = new FakeHttpTransport();
            http.Respond = () =>
            {
                if (http.Requests.Count == 1)
                {
                    elapsed = TimeSpan.FromSeconds(61);
                    return ToolCompletion(ReadCall());
                }
                return callsAgain ? ToolCompletion(ReadCall()) : Report();
            };
            var request = new AIAnalysisRequest("JSON please", null, null, TimeSpan.FromSeconds(120), project.Access);
            var provider = Create(http, sourceTimestamp: () => elapsed);

            if (callsAgain)
            {
                var error = Assert.Throws<AIProviderException>(() => provider.Request(request, CancellationToken.None));
                Assert.That(error.Message, Is.EqualTo("OpenAI Compatible API did not produce a report after reading source."));
            }
            else
            {
                Assert.That(provider.Request(request, CancellationToken.None), Is.EqualTo(AnalysisTestData.ValidReport));
            }

            Assert.That(http.Requests, Has.Count.EqualTo(2));
            Assert.That(JsonFields.ReadObject(http.Requests[0].Body).ContainsKey("tool_choice"), Is.False);
            var last = JsonFields.ReadObject(http.Requests[1].Body);
            Assert.That(last["tool_choice"], Is.EqualTo("\"none\""));
            Assert.That(last["tools"], Is.EqualTo(SourceTools.OpenAIToolsJson));
            Assert.That(http.Requests[1].Timeout, Is.EqualTo(TimeSpan.FromSeconds(59)));
        }

        [Test]
        public void ReportOnlyRoundRetriesResponseFormatRejectionOnce()
        {
            using var project = new SourceProject();
            var elapsed = TimeSpan.Zero;
            var http = new FakeHttpTransport();
            http.Respond = () =>
            {
                if (http.Requests.Count == 1)
                {
                    elapsed = TimeSpan.FromSeconds(61);
                    return ToolCompletion(ReadCall());
                }
                return new HttpResult(400, "unsupported response_format");
            };
            var request = new AIAnalysisRequest("JSON please", null, null, TimeSpan.FromSeconds(120), project.Access);

            var error = Assert.Throws<AIProviderException>(() =>
                Create(http, sourceTimestamp: () => elapsed).Request(request, CancellationToken.None));
            Assert.That(error.Message, Does.Contain("HTTP 400"));
            Assert.That(http.Requests, Has.Count.EqualTo(3));
            var initial = JsonFields.ReadObject(http.Requests[1].Body);
            Assert.That(initial["tool_choice"], Is.EqualTo("\"none\""));
            Assert.That(initial.Remove("response_format"), Is.True);
            Assert.That(JsonFields.ReadObject(http.Requests[2].Body), Is.EqualTo(initial));
        }

        [TestCase(400, 100)]
        [TestCase(180, 60)]
        [TestCase(20, 10)]
        public void ReserveUsesAQuarterOfTheTimeoutWithAFloorAndAHalfTimeCap(int timeout, int expected)
        {
            Assert.That(OpenAICompatibleProvider.ReportReserve(TimeSpan.FromSeconds(timeout)), Is.EqualTo(TimeSpan.FromSeconds(expected)));
        }

        [Test]
        public void ToolLoopDoesNotRetryAReasoningEffortRejection()
        {
            using var project = new SourceProject();
            var http = WithResponses(new HttpResult(400, "reasoning_\\u0065ffort, response_format and tools " + FakeKey));

            var error = Assert.Throws<AIProviderException>(() => RequestWithSource(http, project));
            Assert.That(error.Message, Does.Contain("rejected the reasoning effort").And.Not.Contain(FakeKey));
            Assert.That(http.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void ToolLoopDropsResponseFormatForTheRetryAndLaterRounds()
        {
            using var project = new SourceProject();
            var http = WithResponses(new HttpResult(400, "response_format with tools is unsupported"),
                ToolCompletion(ReadCall()), Report());

            Assert.That(RequestWithSource(http, project), Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(http.Requests, Has.Count.EqualTo(3));
            var initial = JsonFields.ReadObject(http.Requests[0].Body);
            Assert.That(initial.Remove("response_format"), Is.True);
            Assert.That(JsonFields.ReadObject(http.Requests[1].Body), Is.EqualTo(initial));
            var final = JsonFields.ReadObject(http.Requests[2].Body);
            Assert.That(final.ContainsKey("response_format"), Is.False);
            Assert.That(final["tools"], Is.EqualTo(SourceTools.OpenAIToolsJson));
            Assert.That(Messages(http, 2), Has.Count.EqualTo(4));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FirstRoundToolRejectionFallsBackToTheOriginalRequest(bool rejectedFormat)
        {
            using var project = new SourceProject();
            var responses = new List<HttpResult>();
            if (rejectedFormat)
                responses.Add(new HttpResult(400, "unsupported response_format"));
            responses.Add(new HttpResult(400, "unsupported TOOL_CALLS"));
            responses.Add(Report());
            var http = WithResponses(responses.ToArray());

            Assert.That(RequestWithSource(http, project), Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(http.Requests, Has.Count.EqualTo(responses.Count));
            var original = rejectedFormat
                ? WithResponses(new HttpResult(400, "unsupported response_format"), Report())
                : WithResponses(Report());
            Assert.That(Create(original).Request(new AIAnalysisRequest("JSON please", null, "low", Timeout), CancellationToken.None),
                Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(http.Requests.Last().Body, Is.EqualTo(original.Requests.Last().Body));
        }

        [Test]
        public void LaterRoundToolRejectionIsReportedWithoutFallback()
        {
            using var project = new SourceProject();
            var http = WithResponses(ToolCompletion(ReadCall()), new HttpResult(400, "unsupported tools " + FakeKey));

            var error = Assert.Throws<AIProviderException>(() => RequestWithSource(http, project));
            Assert.That(error.Message, Does.Contain("HTTP 400").And.Not.Contain(FakeKey));
            Assert.That(http.Requests, Has.Count.EqualTo(2));
        }

        [Test]
        public void ToolRoundsShareOneTimeout()
        {
            using var project = new SourceProject();
            var elapsed = TimeSpan.Zero;
            var timeout = TimeSpan.FromSeconds(100);
            var http = new FakeHttpTransport();
            http.Respond = () =>
            {
                elapsed = http.Requests.Count == 1 ? TimeSpan.FromSeconds(10) : timeout;
                return http.Requests.Count == 1 ? ToolCompletion(ReadCall()) : Report();
            };
            var request = new AIAnalysisRequest("JSON please", null, null, timeout, project.Access);

            var error = Assert.Throws<AIProviderException>(() =>
                Create(http, sourceTimestamp: () => elapsed).Request(request, CancellationToken.None));
            Assert.That(error.Message, Is.EqualTo("OpenAI Compatible API request timed out."));
            Assert.That(http.Requests, Has.Count.EqualTo(2));
            Assert.That(http.Requests[1].Timeout, Is.EqualTo(TimeSpan.FromSeconds(90)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ToolExecutionDistinguishesDeadlineFromUserCancellation(bool userCancels)
        {
            using var project = new SourceProject();
            using var cancellation = new CancellationTokenSource();
            var elapsed = TimeSpan.Zero;
            var http = WithResponses(ToolCompletion(ReadCall()));
            var request = new AIAnalysisRequest("JSON please", null, null, Timeout, project.Access);
            var provider = Create(http, sourceTimestamp: () => elapsed, executeSourceTool: (source, name, arguments, token) =>
            {
                Assert.That(token.CanBeCanceled, Is.True);
                Assert.That(token, Is.Not.EqualTo(cancellation.Token));
                if (userCancels)
                    cancellation.Cancel();
                else
                    elapsed = Timeout;

                return SourceTools.Execute(source, name, arguments, token);
            });

            if (userCancels)
            {
                var error = Assert.Throws<OperationCanceledException>(() => provider.Request(request, cancellation.Token));
                Assert.That(error.Message, Is.EqualTo("OpenAI Compatible API request was cancelled."));
                Assert.That(error.CancellationToken, Is.EqualTo(cancellation.Token));
            }
            else
            {
                var error = Assert.Throws<AIProviderException>(() => provider.Request(request, cancellation.Token));
                Assert.That(error.Message, Is.EqualTo("OpenAI Compatible API request timed out."));
            }

            Assert.That(http.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void CancellationBetweenToolRoundsStopsProcessingTheResponse()
        {
            using var project = new SourceProject();
            using var cancellation = new CancellationTokenSource();
            var http = new FakeHttpTransport
            {
                Respond = () =>
                {
                    cancellation.Cancel();
                    return ToolCompletion(ReadCall());
                }
            };

            var error = Assert.Throws<OperationCanceledException>(() => RequestWithSource(http, project, cancellation.Token));
            Assert.That(error.Message, Is.EqualTo("OpenAI Compatible API request was cancelled."));
            Assert.That(error.CancellationToken, Is.EqualTo(cancellation.Token));
            Assert.That(http.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void ToolContentsContainingTheKeyAreReplacedBeforeSending()
        {
            using var project = new SourceProject("// " + FakeKey);
            var http = WithResponses(ToolCompletion(ReadCall()), Report());

            Assert.That(RequestWithSource(http, project), Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(http.Requests[1].Body, Does.Not.Contain(FakeKey));
            AssertToolMessage(Messages(http, 1)[3], "read-id", "Error: this content cannot be sent.");
        }

        [TestCase("{}")]
        [TestCase("[{}]")]
        [TestCase("[{\"id\":\"read-id\"}]")]
        [TestCase("[{\"id\":1,\"function\":{\"name\":\"read_file\",\"arguments\":\"{}\"}}]")]
        [TestCase("[{\"id\":\"read-id\",\"function\":{\"name\":null,\"arguments\":\"{}\"}}]")]
        [TestCase("[{\"id\":\"read-id\",\"function\":{\"name\":\"read_file\",\"arguments\":{}}}]")]
        public void InvalidToolCallEnvelopesReturnAnUnexpectedCompletionError(string calls)
        {
            using var project = new SourceProject();
            var http = WithResponses(ToolCompletion("{\"content\":null,\"tool_calls\":" + calls + "}"));

            var error = Assert.Throws<AIProviderException>(() => RequestWithSource(http, project));
            Assert.That(error.Message, Is.EqualTo("OpenAI Compatible API returned an unexpected completion response."));
            Assert.That(http.Requests, Has.Count.EqualTo(1));
        }

        [TestCase("null")]
        [TestCase("[]")]
        public void EmptyToolCallsAllowTheFinalReport(string calls)
        {
            using var project = new SourceProject();
            var http = WithResponses(new HttpResult(200, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":" +
                JsonFields.WriteString(AnalysisTestData.ValidReport) + ",\"tool_calls\":" + calls + "}}]}"));

            Assert.That(RequestWithSource(http, project), Is.EqualTo(AnalysisTestData.ValidReport));
            Assert.That(http.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void FetchesModelIdsWithoutRequiringASelectedModel()
        {
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, "{\"data\":[{\"id\":\"test-a\"},{\"id\":\"test-\\u0062\",\"extra\":1}]}") };
            var catalog = Create(http, "https://example.invalid/v1/", model: null).FetchModels(Timeout, CancellationToken.None);

            Assert.That(catalog.Models.Select(model => model.Id), Is.EqualTo(new[] { "test-a", "test-b" }));
            var request = http.Requests[0];
            Assert.That(request.Url, Is.EqualTo("https://example.invalid/v1/models"));
            Assert.That(request.Method, Is.EqualTo("GET"));
            Assert.That(request.Authorization, Is.EqualTo("Bearer " + FakeKey));
            Assert.That(request.Body, Is.Null);
        }

        [TestCase(AIChannel.DeepSeek, "none,low,high,max")]
        [TestCase(AIChannel.OpenAICompatible, "low,medium,high")]
        public void ModelCatalogProvidesChannelEffortsWithoutAssumingModelSupport(AIChannel channel, string efforts)
        {
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, "{\"data\":[{\"id\":\"test-model\"}]}") };
            IAIModelCatalogSource provider = new OpenAICompatibleProvider(channel, http, "https://example.invalid/v1",
                null, new ResolvedApiKey(FakeKey));

            var catalog = provider.FetchModels(Timeout, CancellationToken.None);

            Assert.That(provider.Efforts, Is.EqualTo(efforts.Split(',')));
            var model = catalog.Models.Single();
            Assert.That(model.DefaultEffort, Is.Null);
            Assert.That(model.Efforts, Is.Empty);
        }

        [Test]
        public void ParsesAnEmptyModelList()
        {
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, "{\"data\":[]}") };
            Assert.That(Create(http).FetchModels(Timeout, CancellationToken.None).Models, Is.Empty);
        }

        [TestCase("{\"data\":{}}")]
        [TestCase("{\"data\":[{\"id\":123}]}")]
        [TestCase("{\"data\":[{}]}")]
        [TestCase("{\"data\":[{\"id\":\"" + FakeKey + "\"}]}")]
        [TestCase("{}")]
        public void MalformedModelListsReturnAnError(string body)
        {
            var http = new FakeHttpTransport { Respond = () => new HttpResult(200, body) };
            Assert.That(Assert.Throws<AIProviderException>(() => Create(http).FetchModels(Timeout, CancellationToken.None)).Message,
                Does.Contain("unexpected model list").And.Not.Contain(FakeKey));
        }

        [TestCase(false, "https://example.invalid/v1", "model", "API key")]
        [TestCase(true, "", "model", "Base URL")]
        [TestCase(true, "https://example.invalid/v1", "", "Model")]
        [TestCase(true, "https://example.invalid/v1", "model", null)]
        public void ConfigurationStatusDoesNotContactTheServer(bool hasKey, string url, string model, string missing)
        {
            var http = new FakeHttpTransport();
            var provider = Create(http, url, model, hasKey ? FakeKey : null);
            var status = provider.GetStatus(CancellationToken.None);

            Assert.That(status.Availability, Is.EqualTo(missing == null ? AIAvailability.Available : AIAvailability.NotConfigured));
            Assert.That(status.Message, Does.Contain(missing ?? "configured").And.Not.Contain(FakeKey));
            Assert.That(http.Requests, Is.Empty);
        }

        private static OpenAICompatibleProvider Create(IHttpTransport http, string url = "https://example.invalid/v1",
            string model = "test-model", string key = FakeKey, Func<TimeSpan> sourceTimestamp = null,
            Func<ProjectSourceAccess, string, string, CancellationToken, string> executeSourceTool = null)
        {
            return new OpenAICompatibleProvider(AIChannel.OpenAICompatible, http, url, model, new ResolvedApiKey(key),
                sourceTimestamp, executeSourceTool);
        }

        private static void AssertSafeError(OpenAICompatibleProvider provider, string expected)
        {
            var error = Assert.Throws<AIProviderException>(() => provider.Request(new AIAnalysisRequest("JSON please", null, null, Timeout), CancellationToken.None));
            Assert.That(error.Message, Does.Contain(expected).And.Not.Contain(FakeKey));
            Assert.That(error.InnerException, Is.Null);
        }

        private static FakeHttpTransport WithResponses(params HttpResult[] responses) =>
            new FakeHttpTransport { Respond = new Queue<HttpResult>(responses).Dequeue };

        private static HttpResult Report() => new HttpResult(200, FakeHttpTransport.Completion(AnalysisTestData.ValidReport));

        private static string RequestWithSource(FakeHttpTransport http, SourceProject project,
            CancellationToken cancellation = default) =>
            Create(http).Request(new AIAnalysisRequest("JSON please", null, "low", Timeout, project.Access), cancellation);

        private static List<string> Messages(FakeHttpTransport http, int index) =>
            JsonFields.ReadArray(JsonFields.ReadObject(http.Requests[index].Body)["messages"]);

        private static void AssertToolMessage(string raw, string id, string content)
        {
            var message = JsonFields.ReadObject(raw);
            Assert.That(JsonFields.ReadString(message["role"]), Is.EqualTo("tool"));
            Assert.That(JsonFields.ReadString(message["tool_call_id"]), Is.EqualTo(id));
            Assert.That(JsonFields.ReadString(message["content"]), Is.EqualTo(content));
        }

        private static string ToolCall(string id, string name, string arguments) =>
            "{\"id\":" + JsonFields.WriteString(id) + ",\"type\":\"function\",\"function\":{\"name\":" +
            JsonFields.WriteString(name) + ",\"arguments\":" + JsonFields.WriteString(arguments) + "}}";

        private static string AssistantCalls(params string[] calls) =>
            "{ \"role\":\"assistant\", \"content\":null, \"reasoning_content\":\"Inspect source \\u0066irst.\\n\", " +
            "\"tool_calls\":[" + string.Join(",", calls) + "] }";

        private static string ReadCall() =>
            AssistantCalls(ToolCall("read-id", "read_file", "{\"path\":\"Assets/Spike.cs\"}"));

        private static HttpResult ToolCompletion(string assistant) =>
            new HttpResult(200, "{\"choices\":[{\"finish_reason\":\"tool_calls\",\"message\":" + assistant + "}]}");

        private sealed class SourceProject : IDisposable
        {
            public SourceProject(string contents = "class Spike {}")
            {
                var root = Path.Combine(Path.GetTempPath(), "ProfilerInsight-" + Guid.NewGuid().ToString("N"));
                Access = new ProjectSourceAccess(root);
                Directory.CreateDirectory(Path.Combine(root, "Assets"));
                try
                {
                    File.WriteAllText(Path.Combine(root, "Assets", "Spike.cs"), contents);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public ProjectSourceAccess Access { get; }
            public void Dispose() => Directory.Delete(Access.ProjectRoot, recursive: true);
        }

        [Serializable]
        private sealed class RequestFields
        {
            public string model;
            public MessageFields[] messages;
        }

        [Serializable]
        private sealed class MessageFields
        {
            public string role;
            public string content;
        }
    }
}
