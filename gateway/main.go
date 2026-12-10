// Copyright (c) 2023 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package main

import (
	"bytes"
	"context"
	"encoding/json"
	"flag"
	"fmt"
	"log"
	"log/slog"
	"net/http"
	_ "net/http/pprof"
	"os"
	"os/signal"
	"path/filepath"
	"syscall"
	"time"

	_ "golang.org/x/net/trace"

	common "extend-grpc-gateway/pkg/common"
	"extend-grpc-gateway/pkg/observability"

	"github.com/go-openapi/loads"
	"github.com/golang/glog"
	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"
)

var (
	grpcAddr        = flag.String("grpc-addr", "localhost:6565", "listen grpc address")
	gatewayHttpPort = flag.Int("http-port", 8000, "listen http port")
	// service.name is OTEL_SERVICE_NAME verbatim, the same name the C# gRPC server reports, so
	// the gateway's spans and the server's spans belong to one service. The Extend platform sets
	// it to the app name.
	serviceName = common.GetEnv("OTEL_SERVICE_NAME", "extend-app-service-extension")
	appVersion  = common.GetEnv("APP_VERSION", "dev")
	namespace   = common.GetEnv("AB_NAMESPACE", "accelbyte")
	logLevel    = common.GetEnv("LOG_LEVEL", "info")
	logFormat   = common.GetEnv("LOG_FORMAT", "json")
	basePath    string
)

func newGRPCGatewayHTTPServer(
	addr string, handler http.Handler, logger *slog.Logger, swaggerDir string,
) *http.Server {
	// Create a new ServeMux
	mux := http.NewServeMux()

	// Add the gRPC-Gateway handler
	mux.Handle("/", handler)

	// Serve Swagger UI and JSON
	serveSwaggerUI(mux)
	serveSwaggerJSON(mux, swaggerDir)

	loggedMux := loggingMiddleware(logger, mux)

	// Wrap with otelhttp so the gateway's HTTP hop gets a SERVER span and inbound
	// W3C/B3 trace headers are extracted.
	// It must wrap loggedMux, not the other way around, so the span is already in the
	// request context by the time loggingMiddleware logs the trace_id.
	tracedMux := otelhttp.NewHandler(loggedMux, "extend-gateway")

	// Add CORS middleware as the outermost layer so that browser preflight
	// (OPTIONS) requests are answered here before reaching the gateway mux.
	// It is inert unless CORS_ENABLED=true, so behavior is unchanged by default.
	corsConfig := common.LoadCORSConfigFromEnv()
	corsHandler := common.NewCORSMiddleware(corsConfig, logger)(tracedMux)
	if corsConfig.Active() {
		logger.Info("CORS enabled",
			"allowedOrigins", corsConfig.AllowedOrigins,
			"allowCredentials", corsConfig.AllowCredentials)
	}

	return &http.Server{
		Addr:     addr,
		Handler:  corsHandler,
		ErrorLog: log.New(os.Stderr, "httpSrv: ", log.LstdFlags), // Configure the logger for the HTTP server
	}
}

func loggingMiddleware(logger *slog.Logger, next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		start := time.Now()
		next.ServeHTTP(w, r)
		duration := time.Since(start)
		// InfoContext, not Info: the context carries the otelhttp span, which is how the line
		// gets its trace_id and span_id.
		logger.InfoContext(r.Context(), "HTTP request",
			slog.String("method", r.Method),
			slog.String("path", r.URL.Path),
			slog.Duration("duration", duration))
	})
}

func serveSwaggerUI(mux *http.ServeMux) {
	swaggerUIDir := "third_party/swagger-ui"
	fileServer := http.FileServer(http.Dir(swaggerUIDir))
	swaggerUiPath := fmt.Sprintf("%s/apidocs/", basePath)
	mux.Handle(swaggerUiPath, http.StripPrefix(swaggerUiPath, fileServer))
}

func serveSwaggerJSON(mux *http.ServeMux, swaggerDir string) {
	fileHandler := http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		swagger, err := loads.Spec(filepath.Join(swaggerDir, "service.swagger.json"))
		if err != nil {
			http.Error(w, "Error parsing Swagger JSON file", http.StatusInternalServerError)
			return
		}

		// Update the base path
		swagger.Spec().BasePath = basePath

		updatedSwagger, err := swagger.Spec().MarshalJSON()
		if err != nil {
			http.Error(w, "Error serializing updated Swagger JSON", http.StatusInternalServerError)
			return
		}
		var prettySwagger bytes.Buffer
		err = json.Indent(&prettySwagger, updatedSwagger, "", "  ")
		if err != nil {
			http.Error(w, "Error formatting updated Swagger JSON", http.StatusInternalServerError)
			return
		}

		_, err = w.Write(prettySwagger.Bytes())
		if err != nil {
			http.Error(w, "Error writing Swagger JSON response", http.StatusInternalServerError)
			return
		}
	})
	apidocsPath := fmt.Sprintf("%s/apidocs/api.json", basePath)
	mux.Handle(apidocsPath, fileHandler)
}

func main() {
	flag.Parse()
	defer glog.Flush()

	logger := observability.InitLogging(logFormat, logLevel)

	// Read after InitLogging, so a missing or invalid BASE_PATH is reported as a JSON log line.
	basePath = common.GetBasePath()

	logger.Info("starting gRPC-Gateway",
		slog.String("service", serviceName),
		slog.Int("port", *gatewayHttpPort),
		slog.String("base_path", basePath))

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()

	// Observability never blocks boot: InitTracing starts the gateway normally with tracing
	// disabled when no OTLP endpoint is configured.
	shutdownTracing, err := observability.InitTracing(ctx, serviceName, appVersion, observability.AppTypeServiceExtension, namespace)
	if err != nil {
		logger.WarnContext(ctx, "tracing disabled", slog.String("error", err.Error()))
	}
	defer func() {
		shutdownCtx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
		defer cancel()
		if err := shutdownTracing(shutdownCtx); err != nil {
			logger.WarnContext(shutdownCtx, "tracing shutdown failed", slog.String("error", err.Error()))
		}
	}()

	// Create a new HTTP server for the gRPC-Gateway
	grpcGateway, err := common.NewGateway(ctx, *grpcAddr, basePath)
	if err != nil {
		logger.Error("failed to create gRPC-Gateway", slog.String("error", err.Error()))
		os.Exit(1)
	}

	// Start the gRPC-Gateway HTTP server
	go func() {
		swaggerDir := "apidocs" // Path to swagger directory
		grpcGatewayHTTPServer := newGRPCGatewayHTTPServer(fmt.Sprintf(":%d", *gatewayHttpPort), grpcGateway, logger, swaggerDir)
		if err := grpcGatewayHTTPServer.ListenAndServe(); err != nil && err != http.ErrServerClosed {
			logger.Error("failed to run gRPC-Gateway HTTP server", slog.String("error", err.Error()))
			os.Exit(1)
		}
	}()

	logger.Info("gRPC-Gateway started", slog.String("service", serviceName))

	ctx, stop := signal.NotifyContext(ctx, os.Interrupt, syscall.SIGTERM)
	defer stop()
	<-ctx.Done()
	logger.Info("SIGTERM received")
}
