// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package observability

import (
	"context"
	"log/slog"
	"os"
	"strings"
	"time"

	"go.opentelemetry.io/otel/trace"
)

type loggerKey struct{}

// InitLogging installs a JSON slog logger on stdout as the process default.
//
// Field names are normalised to the required shape: timestamp, level, message — plus trace_id
// and span_id, injected per record by traceHandler whenever a span is active.
//
// format is "json" (required in any deployed environment) or "text" (local development only).
func InitLogging(format, level string) *slog.Logger {
	opts := &slog.HandlerOptions{
		Level:       parseLevel(level),
		ReplaceAttr: normaliseAttr,
	}

	var base slog.Handler
	if strings.EqualFold(format, "text") {
		base = slog.NewTextHandler(os.Stdout, opts)
	} else {
		base = slog.NewJSONHandler(os.Stdout, opts)
	}

	logger := slog.New(traceHandler{Handler: base})
	slog.SetDefault(logger)

	return logger
}

func parseLevel(level string) slog.Level {
	switch strings.ToLower(level) {
	case "debug":
		return slog.LevelDebug
	case "warn", "warning":
		return slog.LevelWarn
	case "error", "fatal", "panic":
		return slog.LevelError
	default:
		return slog.LevelInfo
	}
}

func normaliseAttr(groups []string, a slog.Attr) slog.Attr {
	if len(groups) > 0 {
		return a
	}
	switch a.Key {
	case slog.TimeKey:
		a.Key = "timestamp"
		a.Value = slog.StringValue(a.Value.Time().UTC().Format(time.RFC3339Nano))
	case slog.MessageKey:
		a.Key = "message"
	case slog.LevelKey:
		a.Value = slog.StringValue(strings.ToLower(a.Value.String()))
	}
	return a
}

// traceHandler adds trace_id and span_id to every record that is logged with a context carrying
// an active span. When no span is active both fields are omitted rather than written as zeros.
//
// This is why business code MUST use the context-aware methods — InfoContext, WarnContext,
// ErrorContext, DebugContext — or go through RecordError. A bare logger.Info(...) cannot be
// correlated, because slog only hands the context to the handler on the ...Context variants.
//
// Do not call WithGroup on a logger whose lines must correlate with traces: slog puts every field
// added after WithGroup, trace_id and span_id included, inside the group.
type traceHandler struct{ slog.Handler }

func (h traceHandler) Handle(ctx context.Context, r slog.Record) error {
	if sc := trace.SpanContextFromContext(ctx); sc.IsValid() {
		r.AddAttrs(
			slog.String("trace_id", sc.TraceID().String()),
			slog.String("span_id", sc.SpanID().String()),
		)
	}
	return h.Handler.Handle(ctx, r)
}

func (h traceHandler) WithAttrs(attrs []slog.Attr) slog.Handler {
	return traceHandler{Handler: h.Handler.WithAttrs(attrs)}
}

func (h traceHandler) WithGroup(name string) slog.Handler {
	return traceHandler{Handler: h.Handler.WithGroup(name)}
}

// ContextWithLogger stores a logger on the context.
func ContextWithLogger(ctx context.Context, logger *slog.Logger) context.Context {
	return context.WithValue(ctx, loggerKey{}, logger)
}

// LoggerFromContext returns the context's logger, falling back to the process default.
//
// Business code obtains its logger this way so that fields bound further up the call stack
// (namespace, user, operation) travel with it:
//
//	observability.LoggerFromContext(ctx).InfoContext(ctx, "record updated",
//	    slog.String(observability.AttrAGSUserID, userID))
func LoggerFromContext(ctx context.Context) *slog.Logger {
	if logger, ok := ctx.Value(loggerKey{}).(*slog.Logger); ok && logger != nil {
		return logger
	}
	return slog.Default()
}

// LoggerWith binds fields onto the context's logger for the rest of the call stack. Use the Attr
// constants as keys so log fields and span attributes line up.
func LoggerWith(ctx context.Context, attrs ...slog.Attr) context.Context {
	args := make([]any, 0, len(attrs))
	for _, a := range attrs {
		args = append(args, a)
	}
	return ContextWithLogger(ctx, LoggerFromContext(ctx).With(args...))
}
