// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

using Grpc.Core;
using Xunit;

using AccelByte.Extend.ServiceExtension.Server.Observability;

namespace AccelByte.Extend.ServiceExtension.Server.Tests
{
    /// <summary>
    /// Error reporting: one failure gives span status Error, one recorded exception and exactly
    /// one ERROR log line; an expected client error leaves the status unset and logs at Warning.
    /// </summary>
    public class ObsTests
    {
        [Fact]
        public void RecordError_marks_the_span_records_one_exception_and_logs_once()
        {
            using var spans = new SpanCollector();
            var log = new ListLogger<ObsTests>();

            using (Obs.StartSpan("Test.RecordError"))
            {
                Obs.RecordError(log, new InvalidOperationException("boom"), "operation failed");
            }

            var span = Assert.Single(spans.Stopped);
            Assert.Equal(ActivityStatusCode.Error, span.Status);
            Assert.Equal("operation failed", span.StatusDescription);
            Assert.Equal("InvalidOperationException", span.GetTagItem(Telemetry.ErrorType));

            var exceptionEvent = Assert.Single(span.Events);
            Assert.Equal("exception", exceptionEvent.Name);
            Assert.Contains(exceptionEvent.Tags, tag => tag.Key == "exception.message" && (string?)tag.Value == "boom");

            var entry = Assert.Single(log.Entries);
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.Equal("operation failed", entry.Message);
        }

        [Fact]
        public void RecordClientError_leaves_the_status_unset_and_logs_a_warning()
        {
            using var spans = new SpanCollector();
            var log = new ListLogger<ObsTests>();

            using (Obs.StartSpan("Test.RecordClientError"))
            {
                Obs.RecordClientError(log, null, "namespace is required");
            }

            var span = Assert.Single(spans.Stopped);
            Assert.Equal(ActivityStatusCode.Unset, span.Status);
            Assert.DoesNotContain(span.Events, e => e.Name == "exception");

            var entry = Assert.Single(log.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
        }

        [Fact]
        public async Task Interceptor_passes_an_RpcException_through_unchanged_without_logging()
        {
            var log = new ListLogger<ExceptionHandlingInterceptor>();
            var interceptor = new ExceptionHandlingInterceptor(log);

            var thrown = await Assert.ThrowsAsync<RpcException>(() => interceptor.UnaryServerHandler<string, string>(
                "request", null!, (_, _) => throw new RpcException(new Status(StatusCode.Unauthenticated, "Authorization required"))));

            Assert.Equal(StatusCode.Unauthenticated, thrown.StatusCode);
            Assert.Empty(log.Entries);
        }

        [Fact]
        public async Task Interceptor_reports_an_unhandled_exception_once_as_Internal()
        {
            using var spans = new SpanCollector();
            var log = new ListLogger<ExceptionHandlingInterceptor>();
            var interceptor = new ExceptionHandlingInterceptor(log);

            RpcException thrown;
            using (Obs.StartSpan("Test.Server", ActivityKind.Server))
            {
                thrown = await Assert.ThrowsAsync<RpcException>(() => interceptor.UnaryServerHandler<string, string>(
                    "request", null!, (_, _) => throw new InvalidOperationException("boom")));
            }

            Assert.Equal(StatusCode.Internal, thrown.StatusCode);
            Assert.Single(log.Entries, e => e.Level == LogLevel.Error);
            Assert.Equal(ActivityStatusCode.Error, Assert.Single(spans.Stopped).Status);
        }
    }
}
