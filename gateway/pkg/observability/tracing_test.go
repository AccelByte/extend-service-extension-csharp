// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package observability

import (
	"context"
	"log/slog"
	"slices"
	"testing"
	"time"

	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	"go.opentelemetry.io/otel/trace"
)

// clearOTLPEnv stops settings on the machine running the tests from changing the result.
func clearOTLPEnv(t *testing.T) {
	t.Helper()

	t.Setenv("OTEL_EXPORTER_OTLP_ENDPOINT", "")
	t.Setenv("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT", "")
	t.Setenv("OTEL_EXPORTER_OTLP_PROTOCOL", "")
}

func restoreTracerProvider(t *testing.T) {
	t.Helper()

	previous := otel.GetTracerProvider()
	t.Cleanup(func() { otel.SetTracerProvider(previous) })
}

func TestResourceCarriesNamespace(t *testing.T) {
	res, err := newResource(context.Background(), "test-app", "test", AppTypeServiceExtension, "my-game")
	if err != nil {
		t.Fatalf("newResource: %v", err)
	}

	got, ok := res.Set().Value(attribute.Key(AttrAGSNamespace))
	if !ok {
		t.Fatalf("resource has no %s attribute", AttrAGSNamespace)
	}
	if got.AsString() != "my-game" {
		t.Errorf("%s = %q, want my-game", AttrAGSNamespace, got.AsString())
	}
}

func TestInitTracingWithoutEndpoint(t *testing.T) {
	clearOTLPEnv(t)
	restoreTracerProvider(t)
	previous := otel.GetTracerProvider()

	shutdown, err := InitTracing(context.Background(), "test-app", "test", AppTypeServiceExtension, "test-namespace")
	if err != nil {
		t.Fatalf("InitTracing: %v", err)
	}
	if got := otel.GetTracerProvider(); got != previous {
		t.Errorf("tracer provider changed to %T with no endpoint configured", got)
	}
	if err := shutdown(context.Background()); err != nil {
		t.Errorf("shutdown: %v", err)
	}

	fields := otel.GetTextMapPropagator().Fields()
	for _, want := range []string{"traceparent", "baggage", "x-b3-traceid"} {
		if !slices.Contains(fields, want) {
			t.Errorf("propagator fields %v do not include %q", fields, want)
		}
	}
}

func TestInitTracingWithEndpoint(t *testing.T) {
	clearOTLPEnv(t)
	restoreTracerProvider(t)
	t.Setenv("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:4317")

	shutdown, err := InitTracing(context.Background(), "test-app", "test", AppTypeServiceExtension, "test-namespace")
	if err != nil {
		t.Fatalf("InitTracing: %v", err)
	}
	if got, ok := otel.GetTracerProvider().(*sdktrace.TracerProvider); !ok {
		t.Errorf("tracer provider = %T, want *sdktrace.TracerProvider", got)
	}

	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	if err := shutdown(ctx); err != nil {
		t.Errorf("shutdown: %v", err)
	}
}

func TestInitTracingWithUnsupportedProtocol(t *testing.T) {
	clearOTLPEnv(t)
	restoreTracerProvider(t)
	previous := otel.GetTracerProvider()
	t.Setenv("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:4317")
	t.Setenv("OTEL_EXPORTER_OTLP_PROTOCOL", "thrift")

	shutdown, err := InitTracing(context.Background(), "test-app", "test", AppTypeServiceExtension, "test-namespace")
	if err == nil {
		t.Fatal("InitTracing returned no error for an unsupported protocol")
	}
	if got := otel.GetTracerProvider(); got != previous {
		t.Errorf("tracer provider changed to %T after a failed init", got)
	}
	if err := shutdown(context.Background()); err != nil {
		t.Errorf("shutdown after a failed init: %v", err)
	}
}

func TestDetachContextOutlivesTheRequest(t *testing.T) {
	restoreTracerProvider(t)
	otel.SetTracerProvider(sdktrace.NewTracerProvider())

	logger := slog.New(slog.DiscardHandler)
	request, cancel := context.WithTimeout(context.Background(), time.Minute)
	request = ContextWithLogger(request, logger)
	request, span := StartSpan(request, "Service.Handle")
	defer span.End()

	detached := DetachContext(request)
	cancel()

	if err := detached.Err(); err != nil {
		t.Errorf("detached context was cancelled with the request: %v", err)
	}
	if _, ok := detached.Deadline(); ok {
		t.Error("detached context kept the request deadline")
	}
	if got := trace.SpanContextFromContext(detached); got.SpanID() != span.SpanContext().SpanID() {
		t.Errorf("detached context span = %s, want the request span %s", got.SpanID(), span.SpanContext().SpanID())
	}
	if LoggerFromContext(detached) != logger {
		t.Error("detached context lost the request logger")
	}
}
