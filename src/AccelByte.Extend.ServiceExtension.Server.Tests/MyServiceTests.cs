// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Grpc.Core;
using Xunit;

using AccelByte.Extend.ServiceExtension.Server.Model;
using AccelByte.Extend.ServiceExtension.Server.Observability;
using AccelByte.Extend.ServiceExtension.Server.Services;
using AccelByte.Extend.ServiceExtension.Server.Storage;

namespace AccelByte.Extend.ServiceExtension.Server.Tests
{
    /// <summary>Span names, and how the handler reports client errors and storage failures.</summary>
    public class MyServiceTests
    {
        private sealed class FakeStorage : CloudsaveStorage
        {
            public Exception? Failure { get; set; }

            public FakeStorage() : base(null!, NullLogger<CloudsaveStorage>.Instance) { }

            public override Task<GuildProgressData> GetGuildProgressAsync(string ns, string key) =>
                Failure is null
                    ? Task.FromResult(new GuildProgressData { GuildId = key, Namespace = ns })
                    : Task.FromException<GuildProgressData>(Failure);

            public override Task<GuildProgressData> SaveGuildProgressAsync(string ns, string key, GuildProgressData value) =>
                Failure is null ? Task.FromResult(value) : Task.FromException<GuildProgressData>(Failure);
        }

        [Fact]
        public async Task GetGuildProgress_emits_the_span_name_shared_by_every_language()
        {
            using var spans = new SpanCollector();
            var service = new MyService(new ListLogger<MyService>(), new FakeStorage());

            await service.GetGuildProgress(new GetGuildProgressRequest { Namespace = "ns", GuildId = "g-1" }, null!);

            var span = Assert.Single(spans.Stopped);
            Assert.Equal("GuildService.GetGuildProgress", span.OperationName);
            Assert.Equal("GetGuildProgress", span.GetTagItem(Telemetry.ExtendOperation));
            Assert.Equal("g-1", span.GetTagItem(Telemetry.GuildId));
        }

        [Fact]
        public async Task CreateOrUpdateGuildProgress_emits_the_span_name_shared_by_every_language()
        {
            using var spans = new SpanCollector();
            var service = new MyService(new ListLogger<MyService>(), new FakeStorage());

            var request = new CreateOrUpdateGuildProgressRequest
            {
                Namespace = "ns",
                GuildProgress = new GuildProgress { GuildId = " g-1 " },
            };
            request.GuildProgress.Objectives.Add("level", 3);

            var response = await service.CreateOrUpdateGuildProgress(request, null!);

            Assert.Equal("g-1", response.GuildProgress.GuildId);
            var span = Assert.Single(spans.Stopped);
            Assert.Equal("GuildService.CreateOrUpdateGuildProgress", span.OperationName);
            Assert.Equal("g-1", span.GetTagItem(Telemetry.GuildId));
            Assert.Equal(1, span.GetTagItem(Telemetry.GuildObjectiveCount));
        }

        [Fact]
        public async Task A_missing_namespace_is_a_client_error_not_a_fault()
        {
            using var spans = new SpanCollector();
            var log = new ListLogger<MyService>();
            var service = new MyService(log, new FakeStorage());

            var thrown = await Assert.ThrowsAsync<RpcException>(() =>
                service.GetGuildProgress(new GetGuildProgressRequest { GuildId = "g-1" }, null!));

            Assert.Equal(StatusCode.InvalidArgument, thrown.StatusCode);
            Assert.Equal(ActivityStatusCode.Unset, Assert.Single(spans.Stopped).Status);
            Assert.Equal(LogLevel.Warning, Assert.Single(log.Entries).Level);
        }

        [Fact]
        public async Task A_storage_failure_becomes_Internal_without_being_reported_again()
        {
            using var spans = new SpanCollector();
            var log = new ListLogger<MyService>();
            var storage = new FakeStorage
            {
                Failure = new StorageException("record not found", new InvalidOperationException("404")),
            };
            var service = new MyService(log, storage);

            var thrown = await Assert.ThrowsAsync<RpcException>(() =>
                service.GetGuildProgress(new GetGuildProgressRequest { Namespace = "ns", GuildId = "g-1" }, null!));

            Assert.Equal(StatusCode.Internal, thrown.StatusCode);
            Assert.Equal("record not found", thrown.Status.Detail);
            // The storage layer already reported it: the handler logs nothing and leaves its own
            // span unset.
            Assert.Empty(log.Entries);
            var span = Assert.Single(spans.Stopped);
            Assert.Equal(ActivityStatusCode.Unset, span.Status);
            Assert.Empty(span.Events);
        }
    }
}
