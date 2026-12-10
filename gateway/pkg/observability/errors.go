// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package observability

import (
	"context"
	"errors"
	"fmt"
	"log/slog"
	"net/url"
	"strconv"
	"strings"

	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/codes"
	semconv "go.opentelemetry.io/otel/semconv/v1.26.0"
	"go.opentelemetry.io/otel/trace"
)

// RecordError is the one way to report a fault. It does exactly three things, so they
// cannot drift apart:
//
//  1. sets span status to ERROR with a short, low-cardinality description;
//  2. records the exception and error.type on the span;
//  3. emits exactly one ERROR log line, carrying trace_id.
//
// Log once: the layer that handles the error calls this. Layers that wrap and return MUST NOT
// also call it, so one failure produces one log line.
//
// msg must be a constant string — put the variable detail in attrs.
func RecordError(ctx context.Context, err error, msg string, attrs ...slog.Attr) {
	span := trace.SpanFromContext(ctx)
	span.SetStatus(codes.Error, msg)

	if err != nil {
		recordException(span, err)
		span.SetAttributes(attribute.String(AttrErrorType, errorType(err)))
		attrs = append(attrs, slog.String("error", errorText(err)))
	}

	LoggerFromContext(ctx).LogAttrs(ctx, slog.LevelError, msg, attrs...)
}

// RecordClientError records an *expected* client-fault outcome — NOT_FOUND, ALREADY_EXISTS,
// INVALID_ARGUMENT, any 4xx that is a valid result rather than a bug.
//
// It leaves span status UNSET and logs at WARN, so traffic that is working as designed does not
// show up as failures. The outcome is still visible on the span as an event plus error.type.
func RecordClientError(ctx context.Context, err error, msg string, attrs ...slog.Attr) {
	span := trace.SpanFromContext(ctx)

	if err != nil {
		span.AddEvent(msg, trace.WithAttributes(
			attribute.String(AttrErrorType, errorType(err)),
		))
		attrs = append(attrs, slog.String("error", errorText(err)))
	} else {
		span.AddEvent(msg)
	}

	LoggerFromContext(ctx).LogAttrs(ctx, slog.LevelWarn, msg, attrs...)
}

// recordException adds the standard "exception" event to span, with the error text redacted by
// errorText.
func recordException(span trace.Span, err error) {
	span.AddEvent(semconv.ExceptionEventName, trace.WithAttributes(
		semconv.ExceptionType(errorType(err)),
		semconv.ExceptionMessage(errorText(err)),
	))
}

// errorText returns err's message for logs and spans. When the error comes from an HTTP call, its
// message contains the request URL; that URL is redacted the same way as url.full, so query
// values and user info do not leak through error messages.
func errorText(err error) string {
	text := err.Error()

	var urlErr *url.Error
	if errors.As(err, &urlErr) && urlErr.URL != "" {
		// url.Error quotes the URL in its message.
		text = strings.ReplaceAll(text, strconv.Quote(urlErr.URL), strconv.Quote(redactURLString(urlErr.URL)))
	}

	return text
}

// errorType returns the concrete type name of the error, which is low cardinality and safe as a
// span attribute. The error *message* is not: it often embeds IDs and free text.
func errorType(err error) string {
	return fmt.Sprintf("%T", err)
}
