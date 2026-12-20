using System;
using System.Collections.Generic;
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
            string model = "test-model", string key = FakeKey)
        {
            return new OpenAICompatibleProvider(AIChannel.OpenAICompatible, http, url, model, new ResolvedApiKey(key));
        }

        private static void AssertSafeError(OpenAICompatibleProvider provider, string expected)
        {
            var error = Assert.Throws<AIProviderException>(() => provider.Request(new AIAnalysisRequest("JSON please", null, null, Timeout), CancellationToken.None));
            Assert.That(error.Message, Does.Contain(expected).And.Not.Contain(FakeKey));
            Assert.That(error.InnerException, Is.Null);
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
