// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package observability

import (
	"context"
	"fmt"
	"os"
	"strings"

	"go.opentelemetry.io/contrib/propagators/b3"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/exporters/otlp/otlptrace"
	"go.opentelemetry.io/otel/exporters/otlp/otlptrace/otlptracegrpc"
	"go.opentelemetry.io/otel/exporters/otlp/otlptrace/otlptracehttp"
	"go.opentelemetry.io/otel/propagation"
	"go.opentelemetry.io/otel/sdk/resource"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	semconv "go.opentelemetry.io/otel/semconv/v1.26.0"
	"go.opentelemetry.io/otel/trace"
)

// tracerScope is the single instrumentation scope for this app. It is set to the
// service name by InitTracing; one tracer per app, never one per package.
var tracerScope = "extend-app"

// Tracer returns the app's single tracer.
func Tracer() trace.Tracer { return otel.Tracer(tracerScope) }

// InitTracing wires the OTLP exporter, resource and propagators, and returns a shutdown func.
//
// The app starts normally with tracing disabled when no OTLP endpoint is configured —
// observability never blocks boot. Propagators are installed either way, so inbound trace
// context still reaches the logs and any instrumented downstream.
func InitTracing(ctx context.Context, serviceName, version, appType, namespace string) (func(context.Context) error, error) {
	tracerScope = serviceName

	// Propagators: tracecontext, baggage and b3, in that order. b3 uses the multi-header encoding,
	// which the Extend apps in every language read, so a trace continues across all of them.
	otel.SetTextMapPropagator(propagation.NewCompositeTextMapPropagator(
		propagation.TraceContext{},
		propagation.Baggage{},
		b3.New(b3.WithInjectEncoding(b3.B3MultipleHeader)),
	))

	noop := func(context.Context) error { return nil }

	if os.Getenv("OTEL_EXPORTER_OTLP_ENDPOINT") == "" &&
		os.Getenv("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT") == "" {
		return noop, nil
	}

	exporter, err := newExporter(ctx)
	if err != nil {
		return noop, fmt.Errorf("creating OTLP trace exporter: %w", err)
	}

	res, err := newResource(ctx, serviceName, version, appType, namespace)
	if err != nil {
		return noop, fmt.Errorf("building otel resource: %w", err)
	}

	tp := sdktrace.NewTracerProvider(
		// URL attributes are redacted on export, whichever instrumentation created the span.
		sdktrace.WithBatcher(newRedactingExporter(exporter)),
		sdktrace.WithResource(res),
		// Keep every span here. The Extend platform applies its own sampling downstream; sampling
		// here too would sample twice.
		sdktrace.WithSampler(sdktrace.AlwaysSample()),
	)
	otel.SetTracerProvider(tp)

	// Shutdown exports the spans still buffered, then closes the exporter.
	return tp.Shutdown, nil
}

// newExporter honours OTEL_EXPORTER_OTLP_PROTOCOL (grpc, http/protobuf). Endpoint, headers and
// TLS settings are read from the standard OTEL_* environment by the exporter itself.
func newExporter(ctx context.Context) (*otlptrace.Exporter, error) {
	protocol := os.Getenv("OTEL_EXPORTER_OTLP_PROTOCOL")
	if protocol == "" {
		protocol = "grpc"
	}

	switch strings.ToLower(protocol) {
	case "grpc":
		return otlptracegrpc.New(ctx)
	case "http/protobuf", "http":
		return otlptracehttp.New(ctx)
	default:
		return nil, fmt.Errorf("unsupported OTEL_EXPORTER_OTLP_PROTOCOL %q", protocol)
	}
}

func newResource(ctx context.Context, serviceName, version, appType, namespace string) (*resource.Resource, error) {
	attrs := []attribute.KeyValue{
		semconv.ServiceName(serviceName),
		semconv.ServiceVersion(version),
		attribute.String(AttrExtendAppType, appType),
		// The namespace this app is deployed to, which is fixed for the process. It is not the
		// namespace in the request: the caller chooses that one.
		attribute.String(AttrAGSNamespace, namespace),
	}

	// Use deployment.environment.name, not a bare "environment" key. Never set the reserved
	// platform labels (environment_name, app_name, game_namespace, ...) — the platform injects
	// those and overwrites anything sent here.
	if env := os.Getenv("DEPLOYMENT_ENVIRONMENT"); env != "" {
		attrs = append(attrs, attribute.String(AttrDeploymentEnvironmentName, env))
	}

	return resource.Merge(
		resource.Default(),
		resource.NewSchemaless(attrs...),
	)
}

// StartSpan is the one way to create a manual span.
//
// Name it [package.]Type.Method, using the proto method name where one exists so versions of
// this app in other languages emit identical span names. Never interpolate an ID
// into the name — that belongs in an attribute.
func StartSpan(ctx context.Context, name string, opts ...trace.SpanStartOption) (context.Context, trace.Span) {
	return Tracer().Start(ctx, name, opts...)
}

// SpanFromContext returns the active span, for annotating a span someone else started (typically
// the otelgrpc SERVER span) rather than adding a redundant child.
func SpanFromContext(ctx context.Context) trace.Span { return trace.SpanFromContext(ctx) }

// DetachContext returns a context for fire-and-forget work that outlives the request: it keeps
// everything ctx carries (the active span, so the work stays in the request's trace, the logger
// and baggage) but drops ctx's cancellation and deadline. Give the work its own timeout:
//
//	detached := observability.DetachContext(ctx)
//	go func() {
//	    ctx, cancel := context.WithTimeout(detached, 10*time.Second)
//	    defer cancel()
//	    ...
//	}()
func DetachContext(ctx context.Context) context.Context {
	return context.WithoutCancel(ctx)
}

// InjectCarrier serialises the active trace context into a map suitable for a message or event
// payload field, for event-handler apps.
func InjectCarrier(ctx context.Context) map[string]string {
	carrier := propagation.MapCarrier{}
	otel.GetTextMapPropagator().Inject(ctx, carrier)
	return carrier
}

// LinkFromCarrier turns a carrier taken off a received message into a span link.
//
// Attach it as a link, not a parent: a consumer's lifetime is not the producer's.
func LinkFromCarrier(carrier map[string]string) trace.Link {
	extracted := otel.GetTextMapPropagator().Extract(context.Background(), propagation.MapCarrier(carrier))
	return trace.Link{SpanContext: trace.SpanContextFromContext(extracted)}
}
