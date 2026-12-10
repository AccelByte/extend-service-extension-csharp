// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Collections.Generic;
using System.Diagnostics;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace AccelByte.Extend.ServiceExtension.Server.Observability
{
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// Third-party loggers kept at a fixed minimum level, whatever <c>LOG_LEVEL</c> is set to.
        /// <c>LOG_LEVEL</c> is for the app's own logs. These libraries either log every request,
        /// log request headers (bearer token included) at debug and trace, or log an error the
        /// app has already logged.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, LogLevel> LibraryLogFloors =
            new Dictionary<string, LogLevel>
            {
                // A line per request and per routing step.
                ["Microsoft.AspNetCore"] = LogLevel.Warning,
                // Request and response headers at trace, including Authorization.
                ["System.Net.Http.HttpClient"] = LogLevel.Warning,
                // "Error status code raised" for every non-OK response, which the app has
                // already reported once where it handled the error.
                ["Grpc"] = LogLevel.Warning,
            };

        /// <summary>
        /// Wires tracing: the OTLP exporter, resource and propagators.
        ///
        /// <para>The app starts normally with tracing disabled when no OTLP endpoint is configured.
        /// Observability never blocks startup. Propagators are installed either way, so inbound
        /// trace context still reaches the logs and any instrumented downstream call.</para>
        /// </summary>
        /// <param name="version">Reported as <c>service.version</c>.</param>
        /// <param name="appType">Reported as <c>extend.app.type</c>.</param>
        /// <param name="agsNamespace">
        /// The namespace the app is deployed to, reported as <c>ags.namespace</c>. It is fixed for
        /// the process, so it goes on the resource; it is not the namespace in the request, which
        /// the caller chooses.
        /// </param>
        public static IServiceCollection AddExtendObservability(
            this IServiceCollection services,
            string version,
            string appType,
            string agsNamespace)
        {
            // tracecontext, baggage and b3, in that order. b3 uses the multi-header encoding,
            // which the Extend apps in every language read, so a trace continues across all of
            // them. This replaces the whole set, so it is set once, here.
            OpenTelemetry.Sdk.SetDefaultTextMapPropagator(new CompositeTextMapPropagator(
            [
                new TraceContextPropagator(),
                new BaggagePropagator(),
                new OpenTelemetry.Extensions.Propagators.B3Propagator(singleHeader: false),
            ]));

            if (!HasOtlpEndpoint())
            {
                return services;
            }

            services.AddOpenTelemetry()
                .ConfigureResource(resource =>
                {
                    resource.AddService(
                        Telemetry.ServiceName,
                        serviceVersion: version,
                        autoGenerateServiceInstanceId: false);

                    var attributes = new List<KeyValuePair<string, object>>
                    {
                        new(Telemetry.ExtendAppType, appType),
                        new(Telemetry.AgsNamespace, agsNamespace),
                    };

                    // Use deployment.environment.name, not a bare "environment" key. Never set the
                    // reserved platform labels (environment_name, app_name, game_namespace, ...):
                    // the platform sets those and overwrites anything sent here.
                    var environment = Environment.GetEnvironmentVariable("DEPLOYMENT_ENVIRONMENT");
                    if (!string.IsNullOrWhiteSpace(environment))
                    {
                        attributes.Add(new(Telemetry.DeploymentEnvironmentName, environment.Trim()));
                    }

                    resource.AddAttributes(attributes);
                })
                .WithTracing(tracing => tracing
                    // Without AddSource, every Obs.StartSpan returns null and the app's own spans
                    // are silently missing.
                    .AddSource(Telemetry.ServiceName)
                    // Keep every span here. The Extend platform applies its own sampling
                    // downstream; sampling here too would sample twice.
                    .SetSampler(new AlwaysOnSampler())
                    // The SERVER span for each gRPC call. ASP.NET Core hosts the gRPC endpoints.
                    .AddAspNetCoreInstrumentation(options =>
                    {
                        options.Filter = IsTraced;
                        options.EnrichWithHttpResponse = EnrichGrpcServerSpan;
                    })
                    // CLIENT spans for outbound HTTP calls, including the AGS SDK's. This also
                    // injects the trace headers, so AGS services continue the trace.
                    .AddHttpClientInstrumentation()
                    // Endpoint, protocol, headers and TLS come from the standard
                    // OTEL_EXPORTER_OTLP_* variables.
                    .AddOtlpExporter());

            return services;
        }

        /// <summary>
        /// Whether an OTLP endpoint is configured, which is what turns tracing on.
        /// </summary>
        public static bool HasOtlpEndpoint() =>
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"));

        // gRPC codes that mean the server failed, as opposed to a client error such as
        // Unauthenticated, InvalidArgument or NotFound. Only these mark a SERVER span as failed,
        // following the OpenTelemetry conventions for gRPC, as Go's otelgrpc does.
        private static readonly HashSet<int> ServerFaultCodes = new()
        {
            2,  // Unknown
            4,  // DeadlineExceeded
            12, // Unimplemented
            13, // Internal
            14, // Unavailable
            15, // DataLoss
        };

        /// <summary>
        /// Makes the ASP.NET Core SERVER span of a gRPC call look like the gRPC SERVER span in the
        /// other languages.
        ///
        /// <para>ASP.NET Core instrumentation sees a gRPC call as an HTTP POST that returns 200,
        /// even when the call fails. Without this, the span is named
        /// <c>POST /service.Service/GetGuildProgress</c>, has no gRPC status, and is never marked
        /// as failed. This names it <c>service.Service/GetGuildProgress</c>, like Go, adds the
        /// <c>rpc.*</c> attributes, and sets status Error for server-fault codes only. The gRPC
        /// details come from the <c>grpc.method</c> and <c>grpc.status_code</c> tags that
        /// Grpc.AspNetCore puts on the request's activity.</para>
        /// </summary>
        public static void EnrichGrpcServerSpan(Activity activity, HttpResponse response)
        {
            if (activity.GetTagItem("grpc.method") is not string grpcMethod)
            {
                return;
            }

            string fullMethod = grpcMethod.TrimStart('/');
            activity.DisplayName = fullMethod;
            activity.SetTag(Telemetry.RpcSystem, "grpc");

            int slash = fullMethod.IndexOf('/');
            if (slash > 0)
            {
                activity.SetTag(Telemetry.RpcService, fullMethod.Substring(0, slash));
                activity.SetTag(Telemetry.RpcMethod, fullMethod.Substring(slash + 1));
            }

            if (int.TryParse(activity.GetTagItem("grpc.status_code")?.ToString(), out int statusCode))
            {
                activity.SetTag(Telemetry.RpcGrpcStatusCode, statusCode);
                if (ServerFaultCodes.Contains(statusCode) && activity.Status != ActivityStatusCode.Error)
                {
                    activity.SetStatus(ActivityStatusCode.Error, ((Grpc.Core.StatusCode)statusCode).ToString());
                }
            }

            // Replaced by the rpc.* attributes above.
            activity.SetTag("grpc.method", null);
            activity.SetTag("grpc.status_code", null);
        }

        /// <summary>
        /// Health checks, reflection and metrics scrapes are not traced: infrastructure and tools
        /// call them constantly, and they say nothing about the requests the app serves.
        /// </summary>
        public static bool IsTraced(HttpContext context)
        {
            var path = context.Request.Path;
            return !path.StartsWithSegments("/grpc.health.v1.Health") &&
                   !(path.Value?.StartsWith("/grpc.reflection.", StringComparison.Ordinal) ?? false) &&
                   !path.StartsWithSegments("/metrics");
        }

        /// <summary>
        /// Replaces the default console logging with one JSON object per line, carrying
        /// <c>trace_id</c> and <c>span_id</c>. Call from <c>builder.Logging</c> in Program.cs.
        /// </summary>
        /// <param name="format"><c>LOG_FORMAT</c>: <c>json</c> (default), or <c>text</c> for easier reading locally.</param>
        /// <param name="level"><c>LOG_LEVEL</c>: <c>debug</c>, <c>info</c> (default), <c>warn</c> or <c>error</c>.</param>
        public static ILoggingBuilder AddExtendLogging(this ILoggingBuilder builder, string? format, string? level)
        {
            builder.ClearProviders();

            if (string.Equals(format?.Trim(), "text", StringComparison.OrdinalIgnoreCase))
            {
                builder.AddSimpleConsole(options =>
                {
                    options.SingleLine = true;
                    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
                    options.UseUtcTimestamp = true;
                });
            }
            else
            {
                builder.AddConsole(options => options.FormatterName = ExtendJsonConsoleFormatter.FormatterName);
                builder.AddConsoleFormatter<ExtendJsonConsoleFormatter, ConsoleFormatterOptions>(options =>
                {
                    // Scope fields are written as top-level JSON fields by the formatter.
                    options.IncludeScopes = true;
                });
            }

            // Added after the rules from appsettings.json, so LOG_LEVEL and the floors win over the
            // "Default" and "Microsoft.AspNetCore" entries there.
            builder.AddFilter((string?)null, ParseLevel(level));
            foreach (var (category, floor) in LibraryLogFloors)
            {
                builder.AddFilter(category, floor);
            }

            return builder;
        }

        /// <summary>
        /// Parses <c>LOG_LEVEL</c>. Unknown or empty values fall back to info rather than failing
        /// startup.
        /// </summary>
        public static LogLevel ParseLevel(string? level) => level?.Trim().ToLowerInvariant() switch
        {
            "trace" or "debug" => LogLevel.Debug,
            "warn" or "warning" => LogLevel.Warning,
            "error" => LogLevel.Error,
            "fatal" or "critical" => LogLevel.Critical,
            _ => LogLevel.Information,
        };
    }
}
