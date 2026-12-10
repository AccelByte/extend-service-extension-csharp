// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package observability

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"log/slog"
	"net/http"
	"strings"
	"testing"

	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/codes"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	"go.opentelemetry.io/otel/sdk/trace/tracetest"
)

// failedCall returns the error a failed HTTP call produces, wrapped the way a caller would. Its
// message contains the request URL.
func failedCall(t *testing.T) error {
	t.Helper()

	_, err := http.Get("http://alice:s3cret@127.0.0.1:1/link?code=secret")
	if err == nil {
		t.Fatal("request to a closed port succeeded")
	}

	return fmt.Errorf("linking the account: %w", err)
}

func TestRecordErrorRedactsURLsInTheErrorText(t *testing.T) {
	recorder := tracetest.NewSpanRecorder()
	previous := otel.GetTracerProvider()
	otel.SetTracerProvider(sdktrace.NewTracerProvider(sdktrace.WithSpanProcessor(recorder)))
	defer otel.SetTracerProvider(previous)

	var logs bytes.Buffer
	ctx, span := otel.Tracer("app").Start(context.Background(), "Account.Link")
	ctx = ContextWithLogger(ctx, slog.New(slog.NewJSONHandler(&logs, nil)))

	RecordError(ctx, failedCall(t), "linking the account failed")
	span.End()

	recorded := recorder.Ended()[0]
	if recorded.Status().Code != codes.Error || recorded.Status().Description != "linking the account failed" {
		t.Errorf("status = %+v, want Error with the given message", recorded.Status())
	}

	var exported strings.Builder
	for _, ev := range recorded.Events() {
		for _, kv := range ev.Attributes {
			exported.WriteString(kv.Value.Emit())
		}
	}
	for _, where := range []struct{ name, text string }{{"log line", logs.String()}, {"span event", exported.String()}} {
		if strings.Contains(where.text, "secret") || strings.Contains(where.text, "s3cret") {
			t.Errorf("%s leaks the URL's query or credentials: %s", where.name, where.text)
		}
		if !strings.Contains(where.text, "code=REDACTED") {
			t.Errorf("%s lost the redacted URL: %s", where.name, where.text)
		}
	}
}

func TestErrorTextKeepsOtherErrorsAsTheyAre(t *testing.T) {
	err := errors.New("record not found")
	if got := errorText(err); got != err.Error() {
		t.Errorf("errorText = %q, want %q", got, err.Error())
	}
}
