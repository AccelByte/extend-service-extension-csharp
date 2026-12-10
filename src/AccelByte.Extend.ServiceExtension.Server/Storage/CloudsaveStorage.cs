// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Diagnostics;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

using AccelByte.Sdk.Api;
using AccelByte.Extend.ServiceExtension.Server.Model;
using AccelByte.Extend.ServiceExtension.Server.Observability;

namespace AccelByte.Extend.ServiceExtension.Server.Storage
{
    /// <summary>
    /// A CloudSave call failed. The failure is already recorded on the span and logged, so
    /// whoever catches this must not report it again.
    /// </summary>
    public class StorageException : Exception
    {
        public StorageException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }

    /// <summary>Guild progress records in AGS CloudSave.</summary>
    public class CloudsaveStorage
    {
        public const string GuildProgressCollection = "guild-progress";

        private const string DbSystemName = "accelbyte.cloudsave";

        private readonly IAccelByteServiceProvider _ABProvider;

        private readonly ILogger<CloudsaveStorage> _Logger;

        public CloudsaveStorage(IAccelByteServiceProvider abProvider, ILogger<CloudsaveStorage> logger)
        {
            _ABProvider = abProvider;
            _Logger = logger;
        }

        public virtual async Task<GuildProgressData> SaveGuildProgressAsync(string ns, string key, GuildProgressData value)
        {
            using var activity = Obs.StartSpan("CloudsaveStorage.SaveGuildProgress", ActivityKind.Client);
            activity?.SetTag(Telemetry.DbSystemName, DbSystemName);
            activity?.SetTag(Telemetry.DbOperationName, "save");
            activity?.SetTag(Telemetry.DbCollectionName, GuildProgressCollection);
            activity?.SetTag(Telemetry.GuildId, value.GuildId);

            try
            {
                var response = await _ABProvider.Sdk.Cloudsave.AdminGameRecord.AdminPostGameRecordHandlerV1Op
                    .ExecuteAsync<GuildProgressData>(value, key, ns);
                return response?.Value ?? throw new InvalidOperationException("empty response from CloudSave");
            }
            catch (Exception ex)
            {
                throw RecordStorageError(ex, "cloudsave save guild progress failed");
            }
        }

        public virtual async Task<GuildProgressData> GetGuildProgressAsync(string ns, string key)
        {
            using var activity = Obs.StartSpan("CloudsaveStorage.GetGuildProgress", ActivityKind.Client);
            activity?.SetTag(Telemetry.DbSystemName, DbSystemName);
            activity?.SetTag(Telemetry.DbOperationName, "get");
            activity?.SetTag(Telemetry.DbCollectionName, GuildProgressCollection);

            try
            {
                var response = await _ABProvider.Sdk.Cloudsave.AdminGameRecord.AdminGetGameRecordHandlerV1Op
                    .ExecuteAsync<GuildProgressData>(key, ns);
                return response?.Value ?? throw new InvalidOperationException("empty response from CloudSave");
            }
            catch (Exception ex)
            {
                throw RecordStorageError(ex, "cloudsave get guild progress failed");
            }
        }

        /// <summary>
        /// Records a failed CloudSave call on the active CLIENT span and logs it once, then returns
        /// the exception for the caller to throw.
        /// </summary>
        private StorageException RecordStorageError(Exception ex, string message)
        {
            Obs.RecordError(_Logger, ex, message);
            // The message is returned to the caller as the gRPC error detail, so URLs in it are redacted.
            return new StorageException(Obs.ErrorText(ex), ex);
        }
    }
}
