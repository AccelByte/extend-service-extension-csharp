// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package observability

import (
	"io"
	"net/http"
	"net/url"
	"sync"

	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/codes"
	"go.opentelemetry.io/otel/propagation"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	semconv "go.opentelemetry.io/otel/semconv/v1.26.0"
	"go.opentelemetry.io/otel/trace"
)

// otelHTTPScope is the instrumentation scope name of otelhttp, the HTTP client instrumentation the
// AGS SDK wraps its calls in.
const otelHTTPScope = "go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"

// NewTracingRoundTripper returns an http.RoundTripper that traces outgoing HTTP calls: it starts a
// CLIENT span for each request and injects the trace context into the request headers, so the
// receiving service joins the same trace. Install it as http.DefaultTransport.
func NewTracingRoundTripper() http.RoundTripper {
	return &tracingRoundTripper{base: http.DefaultTransport}
}

type tracingRoundTripper struct {
	base http.RoundTripper
}

func (t *tracingRoundTripper) RoundTrip(req *http.Request) (*http.Response, error) {
	// A request already traced by otelhttp has its CLIENT span and its trace headers, so it is
	// sent as is: each call gets exactly one span.
	if isOtelHTTPClientSpan(trace.SpanFromContext(req.Context())) {
		return t.base.RoundTrip(req)
	}

	// The span name is just the method, so it stays low-cardinality; the path, which can embed
	// namespaces and record keys, goes in url.full.
	ctx, span := Tracer().Start(req.Context(), req.Method,
		trace.WithSpanKind(trace.SpanKindClient),
		trace.WithAttributes(
			semconv.HTTPRequestMethodKey.String(req.Method),
			semconv.URLFull(redactURL(req.URL)),
			semconv.ServerAddress(req.URL.Hostname()),
		),
	)

	// The trace headers go on a clone: a RoundTripper must not modify the caller's request.
	req = req.Clone(ctx)
	otel.GetTextMapPropagator().Inject(ctx, propagation.HeaderCarrier(req.Header))

	resp, err := t.base.RoundTrip(req)
	if err != nil {
		recordException(span, err)
		span.SetStatus(codes.Error, "HTTP request failed")
		span.End()
		return resp, err
	}

	span.SetAttributes(semconv.HTTPResponseStatusCodeKey.Int(resp.StatusCode))
	// For an outgoing call, every 4xx and 5xx response is an error of this call.
	if resp.StatusCode >= http.StatusBadRequest {
		span.SetStatus(codes.Error, http.StatusText(resp.StatusCode))
	}

	// The span ends when the caller closes the body, so it covers the whole response, including
	// the body transfer. A response with no body, or a protocol switch (101) whose body is the
	// connection itself, ends the span now and keeps the body untouched.
	if resp.Body == nil || resp.Body == http.NoBody || resp.StatusCode == http.StatusSwitchingProtocols {
		span.End()
		return resp, nil
	}
	resp.Body = &spanEndingBody{ReadCloser: resp.Body, span: span}

	return resp, nil
}

// isOtelHTTPClientSpan reports whether span is a recording CLIENT span started by otelhttp, which
// means the current request is already being traced by an otelhttp transport wrapping this one.
// A CLIENT span from any other instrumentation is a separate operation that the request runs
// inside, and the request still gets its own span.
func isOtelHTTPClientSpan(span trace.Span) bool {
	ro, ok := span.(sdktrace.ReadOnlySpan)

	return ok && span.IsRecording() &&
		ro.SpanKind() == trace.SpanKindClient &&
		ro.InstrumentationScope().Name == otelHTTPScope
}

// redactURL renders a URL for trace storage: every query-parameter value is replaced by
// "REDACTED", keeping the keys for debugging, and any user:password is removed. Query strings
// and user info can carry tokens, codes and credentials, which must never be exported.
func redactURL(u *url.URL) string {
	if u == nil {
		return ""
	}

	redacted := *u
	redacted.User = nil
	if redacted.RawQuery != "" {
		q := redacted.Query()
		for k := range q {
			q[k] = []string{"REDACTED"}
		}
		redacted.RawQuery = q.Encode()
	}

	return redacted.String()
}

// spanEndingBody ends the CLIENT span when the response body is closed, so the span covers the
// full response including body transfer, and records any error hit while reading the body.
type spanEndingBody struct {
	io.ReadCloser
	span trace.Span
	once sync.Once
}

func (b *spanEndingBody) Read(p []byte) (int, error) {
	n, err := b.ReadCloser.Read(p)
	if err != nil && err != io.EOF {
		recordException(b.span, err)
		b.span.SetStatus(codes.Error, "reading the HTTP response body failed")
	}
	return n, err
}

func (b *spanEndingBody) Close() error {
	err := b.ReadCloser.Close()
	b.once.Do(func() { b.span.End() })
	return err
}
