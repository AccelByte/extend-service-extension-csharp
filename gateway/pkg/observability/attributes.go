// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

// Package observability holds the Extend Observability Standard implementation for this app.
//
// This file is the single definition site for every attribute and log-field key the app uses.
// Adding a key means adding it here — never a string literal at a call site.
package observability

// Tier 1 — OpenTelemetry semantic conventions.
//
// Most Tier 1 keys are set automatically by instrumentation (otelgrpc, otelhttp) and must not be
// set by hand. Only the ones the app genuinely owns are declared here.
const (
	AttrErrorType = "error.type"

	AttrDBSystemName     = "db.system.name"
	AttrDBOperationName  = "db.operation.name"
	AttrDBCollectionName = "db.collection.name"

	// Declared explicitly rather than via a semconv package constant so the key does not move
	// when the semconv module is upgraded.
	AttrDeploymentEnvironmentName = "deployment.environment.name"
)

// Tier 2 — ags.*, AGS platform identity.
const (
	AttrAGSNamespace          = "ags.namespace"
	AttrAGSStudioNamespace    = "ags.studio_namespace"
	AttrAGSPublisherNamespace = "ags.publisher_namespace"
	AttrAGSUserID             = "ags.user.id"
	AttrAGSSessionID          = "ags.session.id"
	// AttrAGSTraceID carries the AGS X-Ab-TraceID header. It is NOT the OTel trace ID and must
	// never be emitted as the log field trace_id.
	AttrAGSTraceID = "ags.trace_id"
)

// Tier 3 — extend.*, app domain.
const (
	AttrExtendAppType   = "extend.app.type"
	AttrExtendOperation = "extend.operation"

	// Domain keys for this app's entity: guild progress (pkg/pb.GuildProgress).
	AttrGuildID             = "extend.guild.id"
	AttrGuildObjectiveCount = "extend.guild.objective_count"
)

// App type values for AttrExtendAppType.
const (
	AppTypeServiceExtension = "service-extension"
	AppTypeFunctionOverride = "function-override"
	AppTypeEventHandler     = "event-handler"
)

// Registry lists every key declared above. The hygiene test walks it to assert the key regex,
// uniqueness, and non-collision with reserved platform labels.
var Registry = []string{
	AttrErrorType,
	AttrDBSystemName,
	AttrDBOperationName,
	AttrDBCollectionName,
	AttrDeploymentEnvironmentName,

	AttrAGSNamespace,
	AttrAGSStudioNamespace,
	AttrAGSPublisherNamespace,
	AttrAGSUserID,
	AttrAGSSessionID,
	AttrAGSTraceID,

	AttrExtendAppType,
	AttrExtendOperation,
	AttrGuildID,
	AttrGuildObjectiveCount,
}

// ReservedPlatformLabels are injected by the Extend platform. An app that sets one has it
// silently overwritten, so the hygiene test fails the build instead.
var ReservedPlatformLabels = []string{
	"environment_name",
	"product",
	"scenario",
	"union_namespace",
	"game_namespace",
	"app_name",
	"job",
	"instance",
}
