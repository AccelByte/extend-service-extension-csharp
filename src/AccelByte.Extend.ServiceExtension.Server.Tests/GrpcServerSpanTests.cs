// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System.Diagnostics;

using Microsoft.AspNetCore.Http;

using Xunit;

using AccelByte.Extend.ServiceExtension.Server.Observability;

namespace AccelByte.Extend.ServiceExtension.Server.Tests
{
    /// <summary>
    /// The gRPC SERVER span: named like Go's, carries rpc.* attributes, and is marked failed for
    /// server faults only, never for client errors.
    /// </summary>
    public class GrpcServerSpanTests
    {
        private static Activity GrpcRequest(string statusCode)
        {
            // The tags Grpc.AspNetCore puts on the request's activity.
            var activity = new Activity("Microsoft.AspNetCore.Hosting.HttpRequestIn");
            activity.DisplayName = "POST /service.Service/GetGuildProgress";
            activity.SetTag("grpc.method", "/service.Service/GetGuildProgress");
            activity.SetTag("grpc.status_code", statusCode);
            return activity;
        }

        private static void Enrich(Activity activity) =>
            ServiceCollectionExtensions.EnrichGrpcServerSpan(activity, new DefaultHttpContext().Response);

        [Fact]
        public void The_span_is_named_and_attributed_like_the_other_languages()
        {
            var activity = GrpcRequest("0");

            Enrich(activity);

            Assert.Equal("service.Service/GetGuildProgress", activity.DisplayName);
            Assert.Equal("grpc", activity.GetTagItem(Telemetry.RpcSystem));
            Assert.Equal("service.Service", activity.GetTagItem(Telemetry.RpcService));
            Assert.Equal("GetGuildProgress", activity.GetTagItem(Telemetry.RpcMethod));
            Assert.Equal(0, activity.GetTagItem(Telemetry.RpcGrpcStatusCode));
            Assert.Null(activity.GetTagItem("grpc.method"));
            Assert.Null(activity.GetTagItem("grpc.status_code"));
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        }

        [Theory]
        [InlineData("2")]
        [InlineData("4")]
        [InlineData("12")]
        [InlineData("13")]
        [InlineData("14")]
        [InlineData("15")]
        public void A_server_fault_marks_the_span_as_failed(string statusCode)
        {
            var activity = GrpcRequest(statusCode);

            Enrich(activity);

            Assert.Equal(ActivityStatusCode.Error, activity.Status);
        }

        [Theory]
        [InlineData("3")]  // InvalidArgument
        [InlineData("5")]  // NotFound
        [InlineData("7")]  // PermissionDenied
        [InlineData("16")] // Unauthenticated
        public void A_client_error_leaves_the_status_unset(string statusCode)
        {
            var activity = GrpcRequest(statusCode);

            Enrich(activity);

            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        }

        [Fact]
        public void A_plain_HTTP_request_is_left_alone()
        {
            var activity = new Activity("Microsoft.AspNetCore.Hosting.HttpRequestIn");
            activity.DisplayName = "GET /metrics";

            Enrich(activity);

            Assert.Equal("GET /metrics", activity.DisplayName);
            Assert.Null(activity.GetTagItem(Telemetry.RpcSystem));
        }
    }
}
