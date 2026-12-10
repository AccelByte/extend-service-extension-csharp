// Copyright (c) 2023-2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

using Grpc.Core;
using AccelByte.Extend.ServiceExtension.Server.Model;
using AccelByte.Extend.ServiceExtension.Server.Observability;
using AccelByte.Extend.ServiceExtension.Server.Storage;

namespace AccelByte.Extend.ServiceExtension.Server.Services
{
    public class MyService : Service.ServiceBase
    {
        private readonly ILogger<MyService> _Logger;

        private readonly CloudsaveStorage _Storage;

        public MyService(
            ILogger<MyService> logger,
            CloudsaveStorage storage)
        {
            _Logger = logger;
            _Storage = storage;
        }

        public static string FormatGuildProgressKey(string guildId) => $"guildProgress_{guildId}";

        public override async Task<CreateOrUpdateGuildProgressResponse> CreateOrUpdateGuildProgress(CreateOrUpdateGuildProgressRequest request, ServerCallContext context)
        {
            var guildProgress = request.GuildProgress ?? new GuildProgress();

            // Span name is [package.]Type.Method using the proto method name, identical across languages.
            using var activity = Obs.StartSpan("GuildService.CreateOrUpdateGuildProgress");
            activity?.SetTag(Telemetry.ExtendOperation, "CreateOrUpdateGuildProgress");
            activity?.SetTag(Telemetry.GuildObjectiveCount, guildProgress.Objectives.Count);

            if (string.IsNullOrEmpty(request.Namespace))
            {
                // An expected client error: logged at WARN, span status left unset.
                Obs.RecordClientError(_Logger, null, "namespace is required");
                throw new RpcException(new Status(StatusCode.InvalidArgument, "namespace is required"));
            }

            string guildId = guildProgress.GuildId.Trim();
            if (guildId == "")
                guildId = Guid.NewGuid().ToString().Replace("-", "");
            activity?.SetTag(Telemetry.GuildId, guildId);

            var value = GuildProgressData.FromGuildProgressGrpcData(guildProgress);
            value.GuildId = guildId;

            GuildProgressData savedData;
            try
            {
                savedData = await _Storage.SaveGuildProgressAsync(request.Namespace, FormatGuildProgressKey(guildId), value);
            }
            catch (StorageException ex)
            {
                // Already recorded and logged by the storage layer, which handled it. The detail goes
                // back to the caller, so URLs in it are redacted.
                throw new RpcException(new Status(StatusCode.Internal, Obs.ErrorText(ex)));
            }

            return new CreateOrUpdateGuildProgressResponse()
            {
                GuildProgress = savedData.ToGuildProgressGrpcData()
            };
        }

        public override async Task<GetGuildProgressResponse> GetGuildProgress(GetGuildProgressRequest request, ServerCallContext context)
        {
            // Span name is [package.]Type.Method using the proto method name, identical across languages.
            using var activity = Obs.StartSpan("GuildService.GetGuildProgress");
            activity?.SetTag(Telemetry.ExtendOperation, "GetGuildProgress");
            activity?.SetTag(Telemetry.GuildId, request.GuildId);

            if (string.IsNullOrEmpty(request.Namespace))
            {
                // An expected client error: logged at WARN, span status left unset.
                Obs.RecordClientError(_Logger, null, "namespace is required");
                throw new RpcException(new Status(StatusCode.InvalidArgument, "namespace is required"));
            }

            GuildProgressData savedData;
            try
            {
                savedData = await _Storage.GetGuildProgressAsync(request.Namespace, FormatGuildProgressKey(request.GuildId.Trim()));
            }
            catch (StorageException ex)
            {
                // Already recorded and logged by the storage layer, which handled it. The detail goes
                // back to the caller, so URLs in it are redacted.
                throw new RpcException(new Status(StatusCode.Internal, Obs.ErrorText(ex)));
            }

            return new GetGuildProgressResponse()
            {
                GuildProgress = savedData.ToGuildProgressGrpcData()
            };
        }
    }
}
