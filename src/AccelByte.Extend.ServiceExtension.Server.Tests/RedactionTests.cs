// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

using Grpc.Core;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

using AccelByte.Extend.ServiceExtension.Server.Observability;

namespace AccelByte.Extend.ServiceExtension.Server.Tests
{
    /// <summary>
    /// No query value or user:password from a URL leaves the process: not in a span, not in a log
    /// line, not in the error returned to the caller.
    /// </summary>
    public class RedactionTests
    {
        private const string SecretUrl = "https://user:s3cretpass@example.com/cloudsave/v1/records?code=s3cretcode&state=abc#frag";

        private static void AssertNoSecrets(string? text)
        {
            Assert.NotNull(text);
            Assert.DoesNotContain("s3cret", text);
        }

        [Theory]
        [InlineData(SecretUrl, "https://example.com/cloudsave/v1/records?code=REDACTED&state=REDACTED#frag")]
        [InlineData("https://example.com/path", "https://example.com/path")]
        [InlineData("http://127.0.0.1:8080/x?token=t", "http://127.0.0.1:8080/x?token=REDACTED")]
        [InlineData("http://[::1]:8080/x?flag", "http://[::1]:8080/x?flag=REDACTED")]
        [InlineData("http://host:notaport/x?token=t", "REDACTED")]
        public void Url_keeps_the_query_keys_and_drops_values_and_user_info(string raw, string expected)
        {
            Assert.Equal(expected, Redact.Url(raw));
        }

        [Fact]
        public void Text_redacts_every_URL_and_leaves_the_rest_alone()
        {
            var text = $"GET \"{SecretUrl}\" failed; retried (http://a.example/?k=s3cretvalue) after 2s";

            var redacted = Redact.Text(text);

            AssertNoSecrets(redacted);
            Assert.StartsWith("GET \"https://example.com/cloudsave/v1/records?code=REDACTED", redacted);
            Assert.EndsWith("(http://a.example/?k=REDACTED) after 2s", redacted);
            Assert.Equal("record not found", Redact.Text("record not found"));
            Assert.Equal("", Redact.Text(null));
        }

        [Fact]
        public void RecordError_redacts_URLs_in_the_span_exception_event()
        {
            using var spans = new SpanCollector();

            using (Obs.StartSpan("Test.RecordError"))
            {
                Obs.RecordError(new ListLogger<RedactionTests>(), new HttpRequestException($"request to {SecretUrl} failed"), "call failed");
            }

            var exceptionEvent = Assert.Single(Assert.Single(spans.Stopped).Events);
            Assert.Equal("exception", exceptionEvent.Name);
            var tags = exceptionEvent.Tags.ToDictionary(t => t.Key, t => t.Value?.ToString());
            Assert.Equal("System.Net.Http.HttpRequestException", tags["exception.type"]);
            AssertNoSecrets(tags["exception.message"]);
            AssertNoSecrets(tags["exception.stacktrace"]);
            Assert.Contains("code=REDACTED", tags["exception.message"]);
        }

        [Fact]
        public void The_log_line_error_field_is_redacted()
        {
            var line = ExtendJsonConsoleFormatter.Format(
                LogLevel.Error, "app", "call failed", new HttpRequestException($"request to {SecretUrl} failed"), null, null);

            AssertNoSecrets(line);
            Assert.Contains("code=REDACTED", JsonDocument.Parse(line).RootElement.GetProperty("error").GetString());
        }

        [Fact]
        public async Task The_error_returned_to_the_caller_is_redacted()
        {
            var interceptor = new ExceptionHandlingInterceptor(new ListLogger<ExceptionHandlingInterceptor>());

            var thrown = await Assert.ThrowsAsync<RpcException>(() => interceptor.UnaryServerHandler<string, string>(
                "request", null!, (_, _) => throw new HttpRequestException($"request to {SecretUrl} failed")));

            AssertNoSecrets(thrown.Status.Detail);
        }

        private sealed class EndedSpans : BaseProcessor<Activity>
        {
            public List<Activity> Ended { get; } = new();

            public override void OnEnd(Activity data) => Ended.Add(data);
        }

        /// <summary>
        /// The HttpClient instrumentation redacts url.full itself; this guards against a package
        /// upgrade or setting that turns that off. Nothing listens on port 9, so the call fails
        /// fast without leaving the machine.
        /// </summary>
        [Fact]
        public async Task Outbound_HTTP_spans_do_not_record_query_values_or_user_info()
        {
            var ended = new EndedSpans();
            using (OpenTelemetry.Sdk.CreateTracerProviderBuilder()
                .AddHttpClientInstrumentation()
                .AddProcessor(ended)
                .Build())
            {
                using var client = new HttpClient();
                await Assert.ThrowsAsync<HttpRequestException>(() =>
                    client.GetAsync("http://user:s3cretpass@127.0.0.1:9/cloudsave/x?code=s3cretcode&state=abc"));
            }

            var urlFull = Assert.Single(ended.Ended).GetTagItem("url.full")?.ToString();
            AssertNoSecrets(urlFull);
            Assert.Equal("http://127.0.0.1:9/cloudsave/x?code=Redacted&state=Redacted", urlFull);
        }
    }
}
