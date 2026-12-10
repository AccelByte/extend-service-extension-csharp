# Observability in this Extend app

This app is instrumented for distributed tracing and structured logging with
[OpenTelemetry](https://opentelemetry.io/), and exports traces over OTLP. This document explains
what the app produces, how to configure it, what changed from earlier versions of this template,
and the conventions to follow as you add your own endpoints and logic.

The conventions are part of AccelByte Extend's observability guidelines, which apply to every
Extend app type (service extension, function override, event handler) and every language the
templates are offered in. Following them means your app's telemetry lines up with the rest of the
platform, and with the Go, Java and Python versions of this template.

## What you get

- **One trace per request, across every hop.** A REST call enters through the grpc-gateway (a Go
  process in the same container), crosses into the C# gRPC server, and fans out to AccelByte
  Gaming Services (AGS) through the SDK. Each of those hops is instrumented and carries the trace
  context forward, so the whole request appears as a single trace:

  ```
  extend-gateway                                          SERVER    inbound REST request (gateway)
  └── service.Service/CreateOrUpdateGuildProgress         CLIENT    gateway → gRPC server
      └── service.Service/CreateOrUpdateGuildProgress     SERVER    C# gRPC server
          ├── POST                                        CLIENT    the AGS SDK's token check (/iam/v3/oauth/verify)
          └── GuildService.CreateOrUpdateGuildProgress    INTERNAL  your handler
              └── CloudsaveStorage.SaveGuildProgress      CLIENT    storage layer
                  └── POST                                CLIENT    the AGS SDK's HTTP call (HttpClient)
  ```

  The token check runs in `AuthorizationInterceptor` before your handler, and the AGS SDK makes an
  HTTP call for it, so it shows as its own CLIENT span. The first request after startup also shows
  the SDK logging in (`/iam/v3/oauth/token`).

- **Logs that join to their trace.** Logs from both processes are JSON on stdout. Every line logged
  while a span is active carries `trace_id` and `span_id`, so you can jump from a log line to its
  trace and back:

  ```json
  {"timestamp":"2026-11-02T08:15:30.1234567+00:00","level":"error","message":"cloudsave get guild progress failed","logger":"AccelByte.Extend.ServiceExtension.Server.Storage.CloudsaveStorage","trace_id":"4bf92f3577b34da6a3ce929d0e0e4736","span_id":"00f067aa0ba902b7","error":"...","error.type":"HttpResponseException"}
  ```

- **Interoperable context propagation.** The app reads and writes W3C Trace Context, W3C Baggage
  and B3 (multi-header) headers, so traces stay connected whether the caller or callee is another
  Extend app, an AGS service, or your own system.

- **Consistent identity and attributes.** Every span carries the same `service.name` the platform
  uses for your app, plus a fixed, documented set of attribute keys that dashboards can filter on.

## Configuration

Tracing stays **disabled until an OTLP endpoint is configured**, so the app always boots normally.
Observability never blocks startup. The gRPC server and the gateway read the same variables.

| Variable | Default | Purpose |
|---|---|---|
| `OTEL_EXPORTER_OTLP_ENDPOINT` | *(unset: tracing off)* | OTLP collector endpoint, e.g. `http://localhost:4317`. Setting it turns tracing on. `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` also works if you want a traces-only endpoint. |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `grpc` | `grpc` (port 4317) or `http/protobuf` (port 4318). |
| `OTEL_SERVICE_NAME` | `extend-app-service-extension` | Reported as `service.name`, exactly as given, by both the gRPC server and the gateway. The Extend platform sets it to your app's name; set it yourself when running locally. |
| `AB_NAMESPACE` | `accelbyte` | The namespace the app is deployed to. Reported as `ags.namespace`. |
| `DEPLOYMENT_ENVIRONMENT` | *(unset)* | Reported as `deployment.environment.name`, e.g. `local`, `dev`. Optional. |
| `APP_VERSION` | `dev` | Reported as `service.version`. |
| `LOG_LEVEL` | `info` | `debug`, `info`, `warn` or `error`. Applies to the app's own logs, and overrides the `Logging:LogLevel` levels in `appsettings.json`; a few third-party loggers stay at a fixed level whatever it is set to (see [A few choices explained](#a-few-choices-explained)). |
| `LOG_FORMAT` | `json` | `json`, or `text` for easier reading during local development. Use `json` anywhere the logs are collected: only the JSON format redacts URLs in exception messages (see [Redaction](#redaction)). |

The exporters also honour the other standard `OTEL_EXPORTER_OTLP_*` variables (headers, TLS,
timeouts), as described in the
[OpenTelemetry exporter configuration](https://opentelemetry.io/docs/specs/otel/protocol/exporter/).

Propagators are set in code, in `Observability/ServiceCollectionExtensions.cs` and
`gateway/pkg/observability/tracing.go`. This app ignores `OTEL_PROPAGATORS`, so any value set for
it, including the one the Extend platform provides, has no effect here.

> **Deployed apps:** support for OTLP trace export on the Extend platform is still being rolled
> out. Until it reaches your environment, tracing stays disabled in deployed apps built from this
> version of the template, and the app runs normally.

To view traces while developing locally, see
[Test Observability](../README.md#test-observability) in the README.

## What changed from earlier versions of this template

Earlier versions of this template exported traces in Zipkin format, from `AddZipkinExporter()` in
`Program.cs` and from `gateway/pkg/common/tracerProvider.go` in the gateway. This version adopts the
Extend observability guidelines. If you built your app from an earlier version, these are the
differences:

| Area | Before | Now |
|---|---|---|
| Trace export | Zipkin, to `OTEL_EXPORTER_ZIPKIN_ENDPOINT` | OTLP, to `OTEL_EXPORTER_OTLP_ENDPOINT` (gRPC by default). `OTEL_EXPORTER_ZIPKIN_ENDPOINT` is no longer read, and the `OpenTelemetry.Exporter.Zipkin` and `OpenTelemetry.Exporter.Console` packages are removed. |
| Tracing when no endpoint is set | Tried to export to `http://localhost:9411` by default | Disabled cleanly; propagators are still installed |
| `service.name` | gRPC server: `extend-app-se-` plus the lowercased `OTEL_SERVICE_NAME`. Gateway: `OTEL_SERVICE_NAME`, defaulting to `ExtendCustomServiceGrpcGateway` | `OTEL_SERVICE_NAME` exactly as given, in both processes, which on the Extend platform is the app name with no prefix. The same in every language. The Prometheus `application` label and the SDK's `ServiceName` use the same name. |
| Resource attributes | `service.name`, `service.version` (assembly version) and the SDK defaults | Also `extend.app.type`, `ags.namespace` and optionally `deployment.environment.name`; `service.version` comes from `APP_VERSION` |
| Propagators | gRPC server: B3 single-header only. Gateway: B3 single-header, then W3C | W3C Trace Context, W3C Baggage, then B3 **multi-header**, in both processes |
| REST gateway | Not instrumented: the REST leg had no span, and the caller's trace context was dropped before it reached the gRPC server | Instrumented on both sides of the gateway → gRPC hop, so a REST call and its caller share one trace |
| gRPC SERVER span | `POST /service.Service/GetGuildProgress`, no gRPC status, never marked as failed | `service.Service/GetGuildProgress`, the same name as Go, with `rpc.system`, `rpc.service`, `rpc.method` and `rpc.grpc.status_code`, marked as failed for server faults only |
| Health checks, reflection and `/metrics` | Traced | Not traced; they are called constantly and say nothing about app traffic |
| URLs in spans, logs and errors | `url.full` recorded by the 1.9 HttpClient instrumentation; exception messages recorded and returned to the caller as-is | Query-parameter values and user info removed from `url.full`, and from any URL in an exception message, wherever it is recorded, logged or returned (see [Redaction](#redaction)) |
| Log output | ASP.NET Core's default console text; logrus text in the gateway | JSON on stdout in both processes: `timestamp` (UTC), `level` (`debug`/`info`/`warn`/`error`), `message`, `logger`, plus `trace_id` and `span_id` while a span is active |
| Log level | `Logging:LogLevel` in `appsettings.json` | `LOG_LEVEL`, defaulting to `info`, except a few third-party loggers held at a fixed level |
| Request logging | `DebugLoggerServerInterceptor` logged every request's and response's headers at `Information`, the caller's bearer token included | It logs the method name only, at `Debug` |
| Error reporting | Logged in up to three places for one failure; every exception, a rejected token included, was returned as `Internal` | `Obs.RecordError` / `Obs.RecordClientError`, with each fault recorded exactly once. A status chosen by the code that threw it, such as `Unauthenticated` (HTTP 401), is returned unchanged |
| Code location | `Program.cs`, `gateway/pkg/common/tracerProvider.go` | `src/AccelByte.Extend.ServiceExtension.Server/Observability`, `gateway/pkg/observability` |

### Upgrading an app built from an earlier version

1. Copy the [`Observability`](../src/AccelByte.Extend.ServiceExtension.Server/Observability) folder
   into your app, and update the package references as in this template's
   [`.csproj`](../src/AccelByte.Extend.ServiceExtension.Server/AccelByte.Extend.ServiceExtension.Server.csproj):
   remove `OpenTelemetry.Exporter.Zipkin` and `OpenTelemetry.Exporter.Console`, and move the
   `OpenTelemetry.Extensions.Hosting` and `OpenTelemetry.Instrumentation.*` packages to 1.15.
2. In `Program.cs`, remove the `B3Propagator` line and the `AddOpenTelemetry()` block, and call
   `builder.Logging.AddExtendLogging(...)` and `builder.Services.AddExtendObservability(...)` as in
   this template's [`Program.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Program.cs).
   `AddExtendObservability` sets the propagators, and they can only be set once.
3. Update `ExceptionHandlingInterceptor.cs` and `DebugLoggerServerInterceptor.cs` as in this
   template, so an error is reported once and no request headers are logged.
4. In the gateway, copy [`gateway/pkg/observability`](../gateway/pkg/observability), delete
   `gateway/pkg/common/tracerProvider.go`, and follow this template's
   [`gateway/main.go`](../gateway/main.go) and
   [`gateway/pkg/common/gateway.go`](../gateway/pkg/common/gateway.go).
5. Replace `OTEL_EXPORTER_ZIPKIN_ENDPOINT` with `OTEL_EXPORTER_OTLP_ENDPOINT` in your local `.env`
   and `docker-compose.yaml`.
6. If you have dashboards, alerts or saved queries that filter on `service_name="extend-app-se-…"`,
   or on the Prometheus `application` label, update them to the bare app name. Traces and metrics
   recorded before and after the upgrade carry different service names.
7. If you parse your app's logs, they are now one JSON object per line.
8. Move your own spans and log calls onto the conventions below.

## Where the code lives

All C# paths are under `src/AccelByte.Extend.ServiceExtension.Server/`.

| File | What it holds |
|---|---|
| [`Program.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Program.cs) | Logging and tracing setup at startup |
| [`Observability/ServiceCollectionExtensions.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Observability/ServiceCollectionExtensions.cs) | `AddExtendObservability` (exporter, resource, propagators, instrumentation, the gRPC SERVER span enrichment) and `AddExtendLogging` (log format, `LOG_LEVEL`, the fixed levels for third-party loggers) |
| [`Observability/Obs.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Observability/Obs.cs) | `StartSpan`, `CurrentContext`, `RecordError`, `RecordClientError` |
| [`Observability/Redact.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Observability/Redact.cs) | `Redact.Url`, `Redact.Text`: removes query values and user info from URLs in error text |
| [`Observability/ExtendJsonConsoleFormatter.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Observability/ExtendJsonConsoleFormatter.cs) | The JSON log line format |
| [`Observability/Telemetry.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Observability/Telemetry.cs) | The `ActivitySource`, the attribute key registry and the platform's reserved labels (checked by [`TelemetryTests.cs`](../src/AccelByte.Extend.ServiceExtension.Server.Tests/TelemetryTests.cs)) |
| [`Services/MyService.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Services/MyService.cs) | The example gRPC handlers |
| [`Storage/CloudsaveStorage.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Storage/CloudsaveStorage.cs) | The example CloudSave storage layer |
| [`Classes/ExceptionHandlingInterceptor.cs`](../src/AccelByte.Extend.ServiceExtension.Server/Classes/ExceptionHandlingInterceptor.cs) | Reports exceptions nothing else handled, once |
| [`gateway/main.go`](../gateway/main.go) | The gateway's logging and tracing setup and its traced HTTP handler |
| [`gateway/pkg/common/gateway.go`](../gateway/pkg/common/gateway.go) | The gateway's instrumented dial to the gRPC server |
| [`gateway/pkg/observability`](../gateway/pkg/observability) | The gateway's tracing and logging helpers, shared with the Go version of this template |

Tests are in [`src/AccelByte.Extend.ServiceExtension.Server.Tests`](../src/AccelByte.Extend.ServiceExtension.Server.Tests);
run them with `dotnet test src/`.

## Conventions at a glance

| # | What it requires | Where it's applied here |
|---|---|---|
| 0 — span budget | Sample everything in the app; spend span detail on errors, not happy-path noise | `AddExtendObservability`: `AlwaysOnSampler`. The platform applies its own sampling downstream, so the app itself keeps every span |
| 1 — service identity | `service.name` from `OTEL_SERVICE_NAME`, as-is; `deployment.environment.name` (not a bare `environment` key); never set the platform's reserved labels | `AddExtendObservability` sets `service.name`, `service.version`, `extend.app.type`, `ags.namespace` (the namespace the app is deployed to, from `AB_NAMESPACE`) and, if configured, `deployment.environment.name`. It sets no reserved labels (`environment_name`, `product`, `scenario`, `union_namespace`, `game_namespace`, `app_name`, `job`, `instance`): the platform sets those itself and overwrites anything the app sends |
| 2 — exporter & propagation | OTLP exporter; propagators `tracecontext, baggage, b3multi`; startup never blocks on tracing | `AddExtendObservability` leaves tracing off when no OTLP endpoint is configured, and installs propagators either way |
| 3 — instrumentation scope | One tracer per app, not one per module or class | `Telemetry.ActivitySource`: a single `ActivitySource` for the app's own spans, named for the app. Spans from the ASP.NET Core and HttpClient instrumentations report those libraries' own scopes |
| 4 — span naming | `[package.]Type.Method`, using the proto method name, low-cardinality, never an interpolated ID | `MyService.cs`: `GuildService.CreateOrUpdateGuildProgress`, `GuildService.GetGuildProgress`. `CloudsaveStorage.cs`: `CloudsaveStorage.{Save,Get}GuildProgress`. The names are identical in every language version of this app |
| 5 — attributes | One registry, named constants only, no secrets or PII | `Telemetry.cs` is the single definition site; `TelemetryTests.cs` enforces key syntax, uniqueness, and no collision with the reserved labels. Query values and user info are kept out of spans, logs and returned errors (see [Redaction](#redaction)), checked by `RedactionTests.cs` |
| 6 — events vs. attributes vs. spans | An attribute for a fact, an event for a timestamped moment, a child span for work that can fail on its own | Storage calls get CLIENT child spans (`CloudsaveStorage.cs`). No ad-hoc events yet; add one when a step is worth timestamping (a cache miss, a retry) but not worth its own span |
| 7 — errors & status | Exactly one error record per fault; the layer that *handles* the error records it, wrapping layers do not; expected client errors leave span status `UNSET` | `CloudsaveStorage.cs` calls `Obs.RecordError` where the failure occurs and throws `StorageException`; `MyService.cs` turns that into a gRPC status **without** recording it again. A missing namespace goes through `Obs.RecordClientError` |
| 8 — context propagation | Inbound via instrumentation; outbound clients instrumented; the grpc-gateway HTTP hop instrumented; background work starts from `Obs.CurrentContext()` | `gateway/main.go`: `otelhttp.NewHandler` wraps the gateway mux. `gateway/pkg/common/gateway.go`: an `otelgrpc` client handler on the dial to the gRPC server. `AddAspNetCoreInstrumentation` reads the inbound context; `AddHttpClientInstrumentation` injects it into every outbound HTTP call, the AGS SDK's included |
| 9 — structured logging | JSON to stdout; `trace_id`/`span_id` in snake_case, omitted when no span is active | `AddExtendLogging` installs `ExtendJsonConsoleFormatter` for every logger in the process, framework and third-party ones included. The formatter reads `Activity.Current` itself, so any `ILogger` call inside a request is correlated. `LOG_LEVEL` never opens up the third-party loggers that would log secrets or duplicate errors (see [A few choices explained](#a-few-choices-explained)) |

## Logging

Inject an `ILogger<T>` and log as usual: the formatter adds `trace_id` and `span_id` from the
active span. Keep the message constant, and put variable detail in a logging scope keyed by the
`Telemetry` constants, so log fields and span attributes line up. The formatter writes scope
fields as top-level JSON fields:

```csharp
using (_Logger.BeginScope(new Dictionary<string, object?>
{
    [Telemetry.GuildId] = guildId,
}))
{
    _Logger.LogInformation("guild progress saved");
}
```

Only scope keys shaped like attribute keys (`extend.guild.id`, lowercase and dotted) are written.
That keeps out the scopes ASP.NET Core adds on its own (`TraceId`, `SpanId`, `RequestPath`, …),
which would repeat `trace_id` under other names.

## Logging a failure exactly once

Each fault is recorded one time, by the layer that handles it. A layer that only wraps an error
and rethrows it must **not** record it again; otherwise one failure becomes several ERROR log
lines and several recorded exceptions.

In this app, `CloudsaveStorage.cs` records a CloudSave failure at the point it occurs (it has the
active client span and the most context), then throws `StorageException`. `MyService.cs` catches it
and throws an `RpcException` with `Internal`, without calling `Obs.RecordError` again.

`ExceptionHandlingInterceptor` passes an `RpcException` through unchanged, since whoever threw it
chose the status and reported the error. Any other exception reaching it was handled by nobody, so
it records that one with `Obs.RecordError`, on the gRPC SERVER span, and returns `Internal`.
`DebugLoggerServerInterceptor` does not log errors.

`Obs.StartSpan` does not record exceptions thrown inside it, and the ASP.NET Core instrumentation
does not record exceptions either (its `RecordException` option is off). A failure therefore shows
exactly one `exception` event, on the span where it was handled.

Error status can still appear on several spans, and that is expected. `Obs.RecordError` is called
once, but the instrumentation sets status on its own spans from the result: for a gRPC `Internal`,
the gRPC SERVER and CLIENT spans are marked, the AGS SDK's HTTP span is marked when the AGS service
returned an error, and `extend-gateway` is marked because the gateway returns a 500.

## Redaction

Query strings and user info (`user:password@`) can carry tokens, codes and credentials. They are
kept out of everything the app exports, logs or returns:

| Where a URL can appear | How it is redacted |
|---|---|
| `url.full` on outbound HTTP CLIENT spans | By the HttpClient instrumentation itself: it removes user info and replaces every query value with `Redacted` |
| An exception's message and stack trace, on the span (`Obs.RecordError`) | `Redact.Text`: query values become `REDACTED`, keys are kept, user info is removed |
| The `error` field of a JSON log line, from any logger | `Redact.Text`, in `ExtendJsonConsoleFormatter` |
| The gRPC error detail returned to the caller | `Obs.ErrorText`, in `MyService.cs` and `ExceptionHandlingInterceptor.cs` |

These are the same rules as the Go and Python versions. `RedactionTests.cs` checks each row,
including that the HttpClient instrumentation still redacts `url.full`, so a package upgrade that
changed that default would fail the build.

`LOG_FORMAT=text` uses .NET's built-in console formatter, which prints exceptions unchanged. It is
meant for reading logs locally; use the default `json` anywhere logs are collected.

When you return an error message to a caller yourself, pass the exception through
`Obs.ErrorText`, not `exception.Message`.

## A few choices explained

1. **Two processes, one service.** The gRPC server is C#, but the REST gateway in front of it is a
   small Go program in the same container. Both report the same `service.name`, so Tempo shows one
   service, and the gateway uses the same tracing and logging helpers as the Go version of this
   template. The gateway's `otelgrpc` client handler is what carries the trace across the hop
   between them; without it a single REST request shows up as two disconnected traces.

2. **The gRPC SERVER span is finished by the app.** ASP.NET Core hosts the gRPC endpoints, so the
   SERVER span comes from the ASP.NET Core instrumentation, which sees each call as an HTTP `POST`
   that returns 200, even when the call fails. Its gRPC support is experimental, and when enabled it
   marks every non-OK code as a failure, client errors included. Instead,
   `EnrichGrpcServerSpan` in `ServiceCollectionExtensions.cs` uses the gRPC method and status that
   Grpc.AspNetCore records on the request to name the span `service.Service/<Method>` (the name Go
   uses), add the `rpc.*` attributes, and set status Error only for server-fault codes.

3. **Client errors stay off the error dashboards.** The gRPC SERVER span is marked as an error only
   for server-fault codes (`Unknown`, `DeadlineExceeded`, `Unimplemented`, `Internal`,
   `Unavailable`, `DataLoss`). Client-fault codes such as `InvalidArgument`, `Unauthenticated` and
   `NotFound` leave it `UNSET`, and `Obs.RecordClientError` does the same for the app's own span, so
   a request rejected for a missing namespace or a bad token produces a WARN line and no error
   status on the server spans. The gateway's CLIENT span to the gRPC server still marks any non-OK
   code as an error: that is how Go's otelgrpc client works, and the gateway is the same in every
   language version of this template.

4. **`LOG_LEVEL` does not reach every library.** On its own, `LOG_LEVEL=debug` would turn on debug
   output from every library in the process. `AddExtendLogging` holds these loggers at a fixed level
   instead (`LibraryLogFloors` in `ServiceCollectionExtensions.cs`):

   | Logger | Held at | Why |
   |---|---|---|
   | `Microsoft.AspNetCore` | `Warning` | At `Information` it logs a line per request and per routing step |
   | `System.Net.Http.HttpClient` | `Warning` | At `Trace` it logs request and response headers, `Authorization: Bearer …` included |
   | `Grpc` | `Warning` | At `Information` it logs every non-OK gRPC status, a second line for an error the app already reported |

   Nothing is lost: every outbound call is still recorded as a CLIENT span, and every failure as
   one `Obs.RecordError` line. This matches the Go and Python versions, where `LOG_LEVEL` applies
   to the app's own logs. If you add a library that logs secrets or request bodies, add it to
   `LibraryLogFloors`.

## Patterns not used yet, and when to add them

This app is small, so a few parts of the toolkit aren't exercised yet. Reach for them when your
code grows into them:

- **Span events** (convention 6): add one the first time a handler has a moment worth timestamping
  but not worth a span of its own, such as a cache miss or a retry.
- **`Obs.CurrentContext()`** (convention 8): use it for fire-and-forget or background work (for
  example, publishing an event after the response is already sent). Capture the context before
  starting the work and pass it to `Obs.StartSpan`, so the work stays attached to the trace without
  holding on to a span that has already ended.
- **`Obs.RecordClientError` for storage outcomes** (convention 7): today every CloudSave error is
  treated as a genuine fault. Once a not-found or already-exists outcome becomes distinguishable,
  record it with `Obs.RecordClientError` and return `NotFound` / `AlreadyExists` instead.
