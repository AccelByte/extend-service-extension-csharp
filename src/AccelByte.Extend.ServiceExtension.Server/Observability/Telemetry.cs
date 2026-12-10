// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Diagnostics;

namespace AccelByte.Extend.ServiceExtension.Server.Observability
{
    /// <summary>
    /// Single definition site for the app's ActivitySource and every attribute key it uses.
    /// Adding a key means adding it here, never a string literal at a call site.
    /// </summary>
    public static class Telemetry
    {
        public const string DefaultServiceName = "extend-app-service-extension";

        /// <summary>
        /// <c>service.name</c>: <c>OTEL_SERVICE_NAME</c> exactly as given, so the Go, Java, Python
        /// and C# versions of an app report the same name. The Extend platform sets it to the app
        /// name. Also the name of the app's single instrumentation scope.
        /// </summary>
        public static readonly string ServiceName = ResolveServiceName(
            Environment.GetEnvironmentVariable("OTEL_SERVICE_NAME"));

        /// <summary>
        /// The app's single ActivitySource. It must be registered with <c>AddSource(ServiceName)</c>
        /// in the tracer builder, or every activity it creates is null.
        /// </summary>
        public static readonly ActivitySource ActivitySource = new(ServiceName);

        public static string ResolveServiceName(string? value) =>
            string.IsNullOrWhiteSpace(value) ? DefaultServiceName : value.Trim();

        // ---- Tier 1: OpenTelemetry semantic conventions ------------------------------------
        //
        // Most Tier 1 keys are set by instrumentation and must not be set by hand. Only the ones
        // the app owns are declared here.

        public const string ErrorType = "error.type";

        // Set on the gRPC SERVER span; see ServiceCollectionExtensions.EnrichGrpcServerSpan.
        public const string RpcSystem = "rpc.system";
        public const string RpcService = "rpc.service";
        public const string RpcMethod = "rpc.method";
        public const string RpcGrpcStatusCode = "rpc.grpc.status_code";

        public const string DbSystemName = "db.system.name";
        public const string DbOperationName = "db.operation.name";
        public const string DbCollectionName = "db.collection.name";

        // Declared here rather than taken from a semconv package, so the key does not move when
        // that package is upgraded.
        public const string DeploymentEnvironmentName = "deployment.environment.name";

        // ---- Tier 2: ags.*, AGS platform identity -------------------------------------------

        public const string AgsNamespace = "ags.namespace";
        public const string AgsStudioNamespace = "ags.studio_namespace";
        public const string AgsPublisherNamespace = "ags.publisher_namespace";
        public const string AgsUserId = "ags.user.id";
        public const string AgsSessionId = "ags.session.id";

        /// <summary>
        /// The AGS <c>X-Ab-TraceID</c> header. This is NOT the OTel trace ID and must never be
        /// written as the <c>trace_id</c> log field.
        /// </summary>
        public const string AgsTraceId = "ags.trace_id";

        // ---- Tier 3: extend.*, app domain ----------------------------------------------------

        public const string ExtendAppType = "extend.app.type";
        public const string ExtendOperation = "extend.operation";

        public const string GuildId = "extend.guild.id";
        public const string GuildObjectiveCount = "extend.guild.objective_count";

        // ---- App type values -----------------------------------------------------------------

        public const string AppTypeServiceExtension = "service-extension";
        public const string AppTypeFunctionOverride = "function-override";
        public const string AppTypeEventHandler = "event-handler";

        // ---- Registry ---------------------------------------------------------------------------

        /// <summary>
        /// Every key declared above. A test walks it to check the key format, that no key is
        /// declared twice, and that none collides with a reserved platform label.
        /// </summary>
        public static readonly string[] Registry =
        [
            ErrorType,
            RpcSystem,
            RpcService,
            RpcMethod,
            RpcGrpcStatusCode,
            DbSystemName,
            DbOperationName,
            DbCollectionName,
            DeploymentEnvironmentName,
            AgsNamespace,
            AgsStudioNamespace,
            AgsPublisherNamespace,
            AgsUserId,
            AgsSessionId,
            AgsTraceId,
            ExtendAppType,
            ExtendOperation,
            GuildId,
            GuildObjectiveCount,
        ];

        /// <summary>
        /// Labels the Extend platform sets itself. Anything the app sends under these names is
        /// overwritten, so the app never sets them.
        /// </summary>
        public static readonly string[] ReservedPlatformLabels =
        [
            "environment_name",
            "product",
            "scenario",
            "union_namespace",
            "game_namespace",
            "app_name",
            "job",
            "instance",
        ];
    }
}
