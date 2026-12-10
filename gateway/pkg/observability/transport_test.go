// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package observability

import (
	"context"
	"net/http"
	"net/http/httptest"
	"net/url"
	"strings"
	"testing"

	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/codes"
	"go.opentelemetry.io/otel/propagation"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	"go.opentelemetry.io/otel/sdk/trace/tracetest"
	semconv "go.opentelemetry.io/otel/semconv/v1.26.0"
	"go.opentelemetry.io/otel/trace"
)

func TestRedactURL(t *testing.T) {
	tests := []struct {
		name string
		raw  string
		want string
	}{
		{
			name: "no query",
			raw:  "https://example.com/cloudsave/v1/records",
			want: "https://example.com/cloudsave/v1/records",
		},
		{
			name: "single value",
			raw:  "https://example.com/oauth?code=secret",
			want: "https://example.com/oauth?code=REDACTED",
		},
		{
			name: "several parameters",
			raw:  "https://example.com/oauth?code=secret&state=other-secret",
			want: "https://example.com/oauth?code=REDACTED&state=REDACTED",
		},
		{
			name: "repeated parameter",
			raw:  "https://example.com/oauth?token=one&token=two",
			want: "https://example.com/oauth?token=REDACTED",
		},
		{
			name: "user info",
			raw:  "https://alice:s3cret@example.com/records?code=secret",
			want: "https://example.com/records?code=REDACTED",
		},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			u, err := url.Parse(tt.raw)
			if err != nil {
				t.Fatalf("parse %q: %v", tt.raw, err)
			}
			if got := redactURL(u); got != tt.want {
				t.Errorf("redactURL(%q) = %q, want %q", tt.raw, got, tt.want)
			}
		})
	}
}

func TestRedactURLNil(t *testing.T) {
	if got := redactURL(nil); got != "" {
		t.Errorf("redactURL(nil) = %q, want empty", got)
	}
}

func TestRedactURLLeavesTheOriginalUnchanged(t *testing.T) {
	const raw = "https://alice:s3cret@example.com/oauth?code=secret"
	u, err := url.Parse(raw)
	if err != nil {
		t.Fatalf("parse %q: %v", raw, err)
	}

	redactURL(u)

	if got := u.String(); got != raw {
		t.Errorf("original URL = %q, want %q", got, raw)
	}
}

// useRecorder installs a tracer provider that records spans, and the trace context propagator,
// for the duration of the test.
func useRecorder(t *testing.T) *tracetest.SpanRecorder {
	t.Helper()

	recorder := tracetest.NewSpanRecorder()
	previousTP, previousProp := otel.GetTracerProvider(), otel.GetTextMapPropagator()
	otel.SetTracerProvider(sdktrace.NewTracerProvider(sdktrace.WithSpanProcessor(recorder)))
	otel.SetTextMapPropagator(propagation.TraceContext{})
	t.Cleanup(func() {
		otel.SetTracerProvider(previousTP)
		otel.SetTextMapPropagator(previousProp)
	})

	return recorder
}

func get(t *testing.T, client *http.Client, ctx context.Context, rawURL string) *http.Response {
	t.Helper()

	req, err := http.NewRequestWithContext(ctx, http.MethodGet, rawURL, nil)
	if err != nil {
		t.Fatal(err)
	}
	resp, err := client.Do(req)
	if err != nil {
		t.Fatal(err)
	}

	return resp
}

func TestRoundTripTracesARequest(t *testing.T) {
	recorder := useRecorder(t)

	var traceparent string
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		traceparent = r.Header.Get("traceparent")
	}))
	defer server.Close()

	resp := get(t, &http.Client{Transport: NewTracingRoundTripper()}, context.Background(), server.URL+"/records?code=secret")
	_ = resp.Body.Close()

	spans := recorder.Ended()
	if len(spans) != 1 || spans[0].SpanKind() != trace.SpanKindClient {
		t.Fatalf("want 1 CLIENT span, got %d", len(spans))
	}
	span := spans[0]
	for _, kv := range span.Attributes() {
		if kv.Key == semconv.URLFullKey && kv.Value.AsString() != server.URL+"/records?code=REDACTED" {
			t.Errorf("url.full = %q, want the query redacted", kv.Value.AsString())
		}
	}
	if span.Status().Code != codes.Unset {
		t.Errorf("status = %v for a 200 response, want Unset", span.Status().Code)
	}
	if !strings.Contains(traceparent, span.SpanContext().SpanID().String()) {
		t.Errorf("outgoing traceparent = %q, want it to carry the request span", traceparent)
	}
}

func TestRoundTripMarksErrorResponses(t *testing.T) {
	for _, status := range []int{http.StatusNotFound, http.StatusInternalServerError} {
		t.Run(http.StatusText(status), func(t *testing.T) {
			recorder := useRecorder(t)
			server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				w.WriteHeader(status)
			}))
			defer server.Close()

			resp := get(t, &http.Client{Transport: NewTracingRoundTripper()}, context.Background(), server.URL)
			_ = resp.Body.Close()

			if got := recorder.Ended()[0].Status(); got.Code != codes.Error {
				t.Errorf("status = %v, want Error", got.Code)
			}
		})
	}
}

func TestRoundTripRedactsTheURLInTransportErrors(t *testing.T) {
	recorder := useRecorder(t)

	// Nothing listens on port 1, so the request fails before any response.
	req, err := http.NewRequest(http.MethodGet, "http://127.0.0.1:1/link?code=secret", nil)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := (&http.Client{Transport: NewTracingRoundTripper()}).Do(req); err == nil {
		t.Fatal("request to a closed port succeeded")
	}

	span := recorder.Ended()[0]
	if span.Status().Code != codes.Error || span.Status().Description != "HTTP request failed" {
		t.Errorf("status = %+v, want Error with a fixed description", span.Status())
	}
	for _, ev := range span.Events() {
		for _, kv := range ev.Attributes {
			if strings.Contains(kv.Value.Emit(), "secret") {
				t.Errorf("event %q attribute %s leaks the query: %q", ev.Name, kv.Key, kv.Value.Emit())
			}
		}
	}
}

func TestRoundTripLeavesProtocolSwitchBodiesUntouched(t *testing.T) {
	useRecorder(t)

	body := &switchedConn{}
	base := roundTripperFunc(func(*http.Request) (*http.Response, error) {
		return &http.Response{StatusCode: http.StatusSwitchingProtocols, Body: body}, nil
	})
	rt := &tracingRoundTripper{base: base}

	req, err := http.NewRequest(http.MethodGet, "http://example.com/socket", nil)
	if err != nil {
		t.Fatal(err)
	}
	resp, err := rt.RoundTrip(req)
	if err != nil {
		t.Fatal(err)
	}
	if resp.Body != body {
		t.Error("the body of a 101 response was wrapped; it must stay the raw connection")
	}
}

func TestRoundTripAddsNoSpanToARequestOtelHTTPTraces(t *testing.T) {
	recorder := useRecorder(t)
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {}))
	defer server.Close()

	client := &http.Client{Transport: otelhttp.NewTransport(NewTracingRoundTripper())}
	resp := get(t, client, context.Background(), server.URL)
	_ = resp.Body.Close()

	if spans := recorder.Ended(); len(spans) != 1 {
		t.Errorf("want 1 CLIENT span (otelhttp's), got %d", len(spans))
	}
}

func TestRoundTripTracesARequestInsideAnotherClientSpan(t *testing.T) {
	recorder := useRecorder(t)

	var traceparent string
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		traceparent = r.Header.Get("traceparent")
	}))
	defer server.Close()

	// An operation traced as a CLIENT span by app code (a storage call, say), with the HTTP request
	// made inside it.
	ctx, storage := otel.Tracer("app").Start(context.Background(), "Storage.Save", trace.WithSpanKind(trace.SpanKindClient))
	resp := get(t, &http.Client{Transport: NewTracingRoundTripper()}, ctx, server.URL+"/records")
	_ = resp.Body.Close()
	storage.End()

	spans := recorder.Ended()
	if len(spans) != 2 {
		t.Fatalf("want the storage span and the request's own CLIENT span, got %d spans", len(spans))
	}
	request := spans[0]
	if request.Parent().SpanID() != storage.SpanContext().SpanID() {
		t.Errorf("request span parent = %s, want the storage span %s", request.Parent().SpanID(), storage.SpanContext().SpanID())
	}
	if !strings.Contains(traceparent, request.SpanContext().SpanID().String()) {
		t.Errorf("outgoing traceparent = %q, want it to carry the request span", traceparent)
	}
}

// switchedConn stands in for the connection a 101 response hands back as its body: readable,
// writable and closable.
type switchedConn struct{}

func (*switchedConn) Read([]byte) (int, error)    { return 0, nil }
func (*switchedConn) Write(p []byte) (int, error) { return len(p), nil }
func (*switchedConn) Close() error                { return nil }

type roundTripperFunc func(*http.Request) (*http.Response, error)

func (f roundTripperFunc) RoundTrip(r *http.Request) (*http.Response, error) { return f(r) }
