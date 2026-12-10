// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace AccelByte.Extend.ServiceExtension.Server.Observability
{
    /// <summary>
    /// Writes each log record as one JSON line with <c>timestamp</c>, <c>level</c>,
    /// <c>message</c>, <c>logger</c>, <c>trace_id</c> and <c>span_id</c>.
    ///
    /// <para><c>trace_id</c> and <c>span_id</c> come from <see cref="Activity.Current"/>, and are
    /// left out when no span is active rather than written as zeros. The built-in
    /// <c>AddJsonConsole</c> cannot produce this shape: it writes <c>Timestamp</c>,
    /// <c>LogLevel</c> and <c>Message</c>, and nests trace IDs inside a scope object, so
    /// Grafana cannot link the line to its trace.</para>
    /// </summary>
    public sealed class ExtendJsonConsoleFormatter : ConsoleFormatter, IDisposable
    {
        public const string FormatterName = "extend-json";

        // Scope fields are written only when their key has the attribute-key shape, such as
        // extend.guild.id. That keeps out the scopes ASP.NET Core adds itself (TraceId, SpanId,
        // RequestId, RequestPath, ConnectionId), which would repeat trace_id and span_id under
        // other names.
        private static readonly Regex AttributeKey =
            new(@"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)+$", RegexOptions.Compiled);

        private readonly IDisposable? _optionsReloadToken;
        private ConsoleFormatterOptions _options;

        public ExtendJsonConsoleFormatter(IOptionsMonitor<ConsoleFormatterOptions> options)
            : base(FormatterName)
        {
            _options = options.CurrentValue;
            _optionsReloadToken = options.OnChange(opts => _options = opts);
        }

        public override void Write<TState>(
            in LogEntry<TState> logEntry,
            IExternalScopeProvider? scopeProvider,
            TextWriter textWriter)
        {
            var message = logEntry.Formatter?.Invoke(logEntry.State, logEntry.Exception);
            if (message is null && logEntry.Exception is null)
            {
                return;
            }

            textWriter.WriteLine(Format(
                logEntry.LogLevel,
                logEntry.Category,
                message,
                logEntry.Exception,
                _options.IncludeScopes ? scopeProvider : null,
                Activity.Current));
        }

        /// <summary>Builds one JSON log line. Separate from <see cref="Write"/> so tests can call it.</summary>
        public static string Format(
            LogLevel level,
            string category,
            string? message,
            Exception? exception,
            IExternalScopeProvider? scopeProvider,
            Activity? activity)
        {
            var written = new HashSet<string>(StringComparer.Ordinal);

            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();

                void Field(string key, string value)
                {
                    if (written.Add(key))
                    {
                        writer.WriteString(key, value);
                    }
                }

                Field("timestamp", DateTimeOffset.UtcNow.ToString("o"));
                Field("level", LevelName(level));
                Field("message", message ?? string.Empty);
                Field("logger", category);

                if (activity is not null)
                {
                    Field("trace_id", activity.TraceId.ToHexString());
                    Field("span_id", activity.SpanId.ToHexString());
                }

                if (exception is not null)
                {
                    // Redacted: the message can quote the URL of a failed HTTP call.
                    Field("error", Obs.ErrorText(exception));
                    Field(Telemetry.ErrorType, Obs.ErrorType(exception));
                }

                // Flatten scope fields to top level, so a Loki query sees extend.guild.id rather
                // than a nested object.
                scopeProvider?.ForEachScope(
                    (scope, _) =>
                    {
                        if (scope is not IEnumerable<KeyValuePair<string, object?>> pairs)
                        {
                            return;
                        }
                        foreach (var pair in pairs)
                        {
                            if (AttributeKey.IsMatch(pair.Key))
                            {
                                Field(pair.Key, pair.Value?.ToString() ?? string.Empty);
                            }
                        }
                    },
                    (object?)null);

                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        /// <summary>The level names used by every Extend app: debug, info, warn, error.</summary>
        public static string LevelName(LogLevel level) => level switch
        {
            LogLevel.Trace or LogLevel.Debug => "debug",
            LogLevel.Information => "info",
            LogLevel.Warning => "warn",
            LogLevel.Error or LogLevel.Critical => "error",
            _ => "info",
        };

        public void Dispose() => _optionsReloadToken?.Dispose();
    }
}
