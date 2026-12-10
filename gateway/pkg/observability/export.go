// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package observability

import (
	"context"
	"net/url"

	"go.opentelemetry.io/otel/attribute"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
)

// redactedURLKeys are the span attributes that hold a full URL: url.full and its older name
// http.url.
var redactedURLKeys = map[attribute.Key]bool{
	"url.full": true,
	"http.url": true,
}

// redactingExporter redacts the URL attributes of every span before passing the batch to the real
// exporter, so query values and user info never leave the process, whichever instrumentation
// created the span (otelhttp in the AGS SDK, this package's round tripper, or any other).
type redactingExporter struct {
	sdktrace.SpanExporter
}

func newRedactingExporter(next sdktrace.SpanExporter) sdktrace.SpanExporter {
	return redactingExporter{SpanExporter: next}
}

func (e redactingExporter) ExportSpans(ctx context.Context, spans []sdktrace.ReadOnlySpan) error {
	var out []sdktrace.ReadOnlySpan
	for i, span := range spans {
		attrs, changed := redactURLAttributes(span.Attributes())
		if !changed {
			if out != nil {
				out = append(out, span)
			}
			continue
		}
		if out == nil {
			// The batch is copied only once a span needs redacting; clean batches pass through as is.
			out = append(make([]sdktrace.ReadOnlySpan, 0, len(spans)), spans[:i]...)
		}
		out = append(out, redactedSpan{ReadOnlySpan: span, attrs: attrs})
	}
	if out == nil {
		out = spans
	}

	return e.SpanExporter.ExportSpans(ctx, out)
}

// redactedSpan is a span with redacted attributes; everything else is the original span's.
type redactedSpan struct {
	sdktrace.ReadOnlySpan
	attrs []attribute.KeyValue
}

func (s redactedSpan) Attributes() []attribute.KeyValue { return s.attrs }

// redactURLAttributes returns attrs with the URL attributes redacted, and whether anything
// changed. The input slice is never modified.
func redactURLAttributes(attrs []attribute.KeyValue) ([]attribute.KeyValue, bool) {
	var out []attribute.KeyValue
	for i, kv := range attrs {
		if !redactedURLKeys[kv.Key] || kv.Value.Type() != attribute.STRING {
			continue
		}
		raw := kv.Value.AsString()
		redacted := redactURLString(raw)
		if redacted == raw {
			continue
		}
		if out == nil {
			out = append([]attribute.KeyValue(nil), attrs...)
		}
		out[i] = attribute.String(string(kv.Key), redacted)
	}
	if out == nil {
		return attrs, false
	}

	return out, true
}

// redactURLString redacts a URL given as a string. A string that does not parse as a URL is
// replaced entirely, since its secrets cannot be located reliably.
func redactURLString(raw string) string {
	u, err := url.Parse(raw)
	if err != nil {
		return "REDACTED"
	}

	return redactURL(u)
}
