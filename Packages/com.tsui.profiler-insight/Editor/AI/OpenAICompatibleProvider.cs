using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading;
using UnityEngine;

namespace Tsui.ProfilerInsight.AI
{
    internal readonly struct ResolvedApiKey
    {
        public ResolvedApiKey(string value, string configurationError = null)
        {
            Value = value;
            ConfigurationError = configurationError;
        }

        public string Value { get; }
        public string ConfigurationError { get; }
    }

    internal sealed class OpenAICompatibleProvider : IAIProvider, IAIModelCatalogSource
    {
        public const string DeepSeekBaseUrl = "https://api.deepseek.com";
        public const string DefaultDeepSeekModel = "deepseek-flash";

        private static readonly IReadOnlyList<string> DeepSeekEfforts = Array.AsReadOnly(new[] { "none", "low", "high", "max" });
        private static readonly IReadOnlyList<string> OpenAICompatibleEfforts = Array.AsReadOnly(new[] { "low", "medium", "high" });
        private readonly IHttpTransport transport;
        private readonly string baseUrl;
        private readonly string model;
        private readonly ResolvedApiKey key;

        public OpenAICompatibleProvider(AIChannel channel, IHttpTransport transport, string baseUrl,
            string model, ResolvedApiKey key)
        {
            Channel = channel;
            this.transport = transport;
            this.baseUrl = (channel == AIChannel.DeepSeek ? DeepSeekBaseUrl : baseUrl)?.TrimEnd('/');
            this.model = channel == AIChannel.DeepSeek && string.IsNullOrWhiteSpace(model) ? DefaultDeepSeekModel : model;
            this.key = key;
        }

        public AIChannel Channel { get; }
        public string DisplayName => Channel == AIChannel.DeepSeek ? "DeepSeek API" : "OpenAI Compatible API";

        public AIProviderStatus GetStatus(CancellationToken cancellation)
        {
            ThrowIfCanceled(cancellation);
            var problem = ConfigurationError(model, needsModel: true);
            return problem == null
                ? new AIProviderStatus(AIAvailability.Available, $"{DisplayName} is configured.")
                : new AIProviderStatus(AIAvailability.NotConfigured, $"{DisplayName}: {problem}");
        }

        public string Request(AIAnalysisRequest request, CancellationToken cancellation)
        {
            var model = (request.Model ?? this.model)?.Trim();
            RequireConfiguration(model, true, cancellation);
            var effort = CliAIProvider.ValidateEffort(request.Effort);
            var elapsed = Stopwatch.StartNew();
            var messages = new[]
            {
                new Message { role = "system", content = "Respond only with a JSON object matching the requested schema." },
                new Message { role = "user", content = request.Prompt }
            };
            var body = SerializeCompletion(new JsonCompletionRequest { model = model, messages = messages }, effort);
            var result = Send("/chat/completions", "POST", body, request.Timeout - elapsed.Elapsed, cancellation);
            if (ReadBadRequest(result)?.IndexOf("response_format", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                body = SerializeCompletion(new CompletionRequest { model = model, messages = messages }, effort);
                result = Send("/chat/completions", "POST", body, request.Timeout - elapsed.Elapsed, cancellation);
                ReadBadRequest(result);
            }
            EnsureSuccess(result);
            return ReadCompletion(result.Body);
        }

        public IReadOnlyList<string> Efforts => Channel == AIChannel.DeepSeek ? DeepSeekEfforts : OpenAICompatibleEfforts;

        public AIModelCatalog FetchModels(TimeSpan timeout, CancellationToken cancellation)
        {
            RequireConfiguration(null, false, cancellation);
            var result = Send("/models", "GET", null, timeout, cancellation);
            EnsureSuccess(result);
            try
            {
                var items = JsonFields.ReadArray(JsonFields.ReadObject(result.Body)["data"]);
                var models = new List<AIModelInfo>(items.Count);
                foreach (var item in items)
                {
                    var rawId = JsonFields.ReadObject(item)["id"];
                    if (rawId[0] != '"')
                        throw new FormatException();
                    var id = JsonUtility.FromJson<ModelFields>(item)?.id;
                    if (string.IsNullOrWhiteSpace(id) || ContainsKey(id))
                        throw new FormatException();
                    models.Add(new AIModelInfo(id));
                }
                return new AIModelCatalog(models);
            }
            catch (Exception error) when (IsJsonError(error))
            {
                throw new AIProviderException($"{DisplayName} returned an unexpected model list.");
            }
        }

        private static string SerializeCompletion(CompletionRequest request, string effort)
        {
            var body = JsonUtility.ToJson(request);
            // 等级已校验为 ASCII 小写字母，可直接作为 JSON 字符串写入。
            if (effort != null)
                body = body.Substring(0, body.Length - 1) + ",\"reasoning_effort\":\"" + effort + "\"}";
            return body;
        }

        private string ReadBadRequest(HttpResult result)
        {
            if (result.StatusCode != 400 || result.Body == null)
                return null;

            var error = JsonFields.DecodeEscapes(result.Body);
            if (error.IndexOf("reasoning_effort", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new AIProviderException($"{DisplayName} rejected the reasoning effort. Set Reasoning Effort to Default for this model.");
            return error;
        }

        private string ReadCompletion(string body)
        {
            try
            {
                var choices = JsonFields.ReadArray(JsonFields.ReadObject(body)["choices"]);
                if (choices.Count == 0)
                    throw new FormatException();
                var fields = JsonFields.ReadObject(choices[0]);
                var choice = JsonUtility.FromJson<ChoiceFields>(choices[0]);
                if (choice?.finish_reason == "length")
                    throw new AIProviderException($"{DisplayName} output was truncated.");
                var message = JsonFields.ReadObject(fields["message"]);
                var content = choice?.message?.content;
                if (message["content"][0] != '"' || string.IsNullOrWhiteSpace(content))
                    throw new FormatException();
                if (ContainsKey(content) || ContainsKey(JsonFields.DecodeEscapes(content)))
                    throw new AIProviderException($"{DisplayName} returned a report containing credentials.");
                return content;
            }
            catch (Exception error) when (IsJsonError(error))
            {
                throw new AIProviderException($"{DisplayName} returned an unexpected completion response.");
            }
        }

        private bool ContainsKey(string text) => text.IndexOf(key.Value, StringComparison.Ordinal) >= 0;

        private static bool IsJsonError(Exception error) =>
            error is FormatException || error is KeyNotFoundException || error is ArgumentException;

        private HttpResult Send(string path, string method, string body, TimeSpan timeout, CancellationToken cancellation)
        {
            ThrowIfCanceled(cancellation);
            try
            {
                if (timeout <= TimeSpan.Zero)
                    throw new TimeoutException();
                var result = transport.Send(baseUrl + path, method, "Bearer " + key.Value, body, timeout, cancellation);
                ThrowIfCanceled(cancellation);
                return result;
            }
            catch (Exception) when (cancellation.IsCancellationRequested)
            {
                throw new OperationCanceledException($"{DisplayName} request was cancelled.", cancellation);
            }
            catch (OperationCanceledException)
            {
                throw new OperationCanceledException($"{DisplayName} request was cancelled.", cancellation);
            }
            catch (Exception error) when (error is TimeoutException || error is WebException web && web.Status == WebExceptionStatus.Timeout)
            {
                throw new AIProviderException($"{DisplayName} request timed out.");
            }
            catch (Exception error) when (error is WebException || error is IOException)
            {
                throw new AIProviderException($"Could not reach {DisplayName}. Check the network and API endpoint.");
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is NotSupportedException)
            {
                throw new AIProviderException($"Could not send the {DisplayName} request. Check the API configuration.");
            }
        }

        private void EnsureSuccess(HttpResult result)
        {
            if (result.StatusCode >= 200 && result.StatusCode < 300)
                return;
            // 服务端错误可能回显请求头，界面只显示状态码和本地提示。
            var detail = result.StatusCode switch
            {
                400 => "The server rejected the request.",
                401 or 403 => "The API key is invalid or lacks permission.",
                429 => "The rate limit or API quota was exceeded.",
                >= 500 and < 600 => "The server could not complete the request.",
                _ => "The request failed."
            };
            throw new AIProviderException(FormattableString.Invariant($"{DisplayName} (HTTP {result.StatusCode}). {detail}"));
        }

        private void ThrowIfCanceled(CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested)
                throw new OperationCanceledException($"{DisplayName} request was cancelled.", cancellation);
        }

        private void RequireConfiguration(string requestModel, bool needsModel, CancellationToken cancellation)
        {
            ThrowIfCanceled(cancellation);
            var problem = ConfigurationError(requestModel, needsModel);
            if (problem != null)
                throw new AIProviderException($"{DisplayName}: {problem}");
        }

        private string ConfigurationError(string requestModel, bool needsModel)
        {
            if (string.IsNullOrWhiteSpace(key.Value))
                return key.ConfigurationError ?? "API key is not configured.";
            if (string.IsNullOrWhiteSpace(baseUrl))
                return "Base URL is not configured.";
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                return "Base URL must be an absolute HTTP or HTTPS endpoint without credentials, a query, or a fragment.";
            if (needsModel && string.IsNullOrWhiteSpace(requestModel))
                return "Model is not configured.";
            return null;
        }

        [Serializable]
        private sealed class Message
        {
            public string role;
            public string content;
        }

        [Serializable]
        private class CompletionRequest
        {
            public string model;
            public Message[] messages;
            public bool stream = false;
        }

        [Serializable]
        private sealed class JsonCompletionRequest : CompletionRequest
        {
            public ResponseFormat response_format = new ResponseFormat();
        }

        [Serializable]
        private sealed class ResponseFormat
        {
            public string type = "json_object";
        }

        [Serializable]
        private sealed class ChoiceFields
        {
            public string finish_reason;
            public Message message;
        }

        [Serializable]
        private sealed class ModelFields
        {
            public string id;
        }
    }
}
