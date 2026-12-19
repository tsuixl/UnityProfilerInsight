using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace Tsui.ProfilerInsight.AI
{
    internal readonly struct HttpResult
    {
        public HttpResult(int statusCode, string body)
        {
            StatusCode = statusCode;
            Body = body;
        }

        public int StatusCode { get; }
        public string Body { get; }
    }

    internal interface IHttpTransport
    {
        HttpResult Send(string url, string method, string authorization, string jsonBody,
            TimeSpan timeout, CancellationToken cancellation);
    }

    internal sealed class HttpWebRequestTransport : IHttpTransport
    {
        private const int MaxResponseCharacters = 2 * 1024 * 1024;

        public HttpResult Send(string url, string method, string authorization, string jsonBody,
            TimeSpan timeout, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (timeout <= TimeSpan.Zero)
                throw new TimeoutException();

            var milliseconds = (int)Math.Min(int.MaxValue, Math.Ceiling(timeout.TotalMilliseconds));
            var request = WebRequest.CreateHttp(url);
            request.Method = method;
            request.AllowAutoRedirect = false;
            request.Accept = "application/json";
            request.Headers[HttpRequestHeader.Authorization] = authorization;
            request.Timeout = milliseconds;
            request.ReadWriteTimeout = milliseconds;

            using var deadline = new CancellationTokenSource(milliseconds);
            using var abort = CancellationTokenSource.CreateLinkedTokenSource(cancellation, deadline.Token);
            using var registration = abort.Token.Register(request.Abort);
            try
            {
                if (jsonBody != null)
                {
                    var bytes = Encoding.UTF8.GetBytes(jsonBody);
                    request.ContentType = "application/json; charset=utf-8";
                    request.ContentLength = bytes.Length;
                    using var output = request.GetRequestStream();
                    output.Write(bytes, 0, bytes.Length);
                }

                using var response = GetResponse(request);
                var result = new HttpResult((int)response.StatusCode, ReadBody(response));
                abort.Token.ThrowIfCancellationRequested();
                return result;
            }
            catch (Exception) when (cancellation.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellation);
            }
            catch (Exception) when (deadline.IsCancellationRequested)
            {
                throw new TimeoutException();
            }
        }

        private static HttpWebResponse GetResponse(HttpWebRequest request)
        {
            try
            {
                return (HttpWebResponse)request.GetResponse();
            }
            catch (WebException error) when (error.Response is HttpWebResponse)
            {
                return (HttpWebResponse)error.Response;
            }
        }

        private static string ReadBody(HttpWebResponse response)
        {
            using var stream = response.GetResponseStream();
            if (stream == null)
                return string.Empty;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var body = new StringBuilder();
            var buffer = new char[4096];
            int count;
            while ((count = reader.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (count > MaxResponseCharacters - body.Length)
                    throw new AIProviderException("The API response exceeded the size limit.");
                body.Append(buffer, 0, count);
            }
            return body.ToString();
        }
    }
}
