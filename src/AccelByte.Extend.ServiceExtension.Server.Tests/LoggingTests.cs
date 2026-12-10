// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Xunit;

using AccelByte.Extend.ServiceExtension.Server.Observability;

namespace AccelByte.Extend.ServiceExtension.Server.Tests
{
    /// <summary>The JSON log shape, and which loggers LOG_LEVEL opens.</summary>
    public class LoggingTests
    {
        private static JsonElement Parse(string line) => JsonDocument.Parse(line).RootElement;

        [Fact]
        public void A_line_has_the_required_fields_and_no_trace_fields_without_a_span()
        {
            var line = Parse(ExtendJsonConsoleFormatter.Format(
                LogLevel.Information, "app", "guild progress saved", null, null, null));

            Assert.Equal("info", line.GetProperty("level").GetString());
            Assert.Equal("guild progress saved", line.GetProperty("message").GetString());
            Assert.Equal("app", line.GetProperty("logger").GetString());
            Assert.True(DateTimeOffset.TryParse(line.GetProperty("timestamp").GetString(), out _));
            Assert.False(line.TryGetProperty("trace_id", out _));
            Assert.False(line.TryGetProperty("span_id", out _));
        }

        [Fact]
        public void A_line_logged_inside_a_span_carries_its_trace_id_and_span_id()
        {
            using var activity = new Activity("Test.Span").Start();

            var line = Parse(ExtendJsonConsoleFormatter.Format(
                LogLevel.Error, "app", "failed", new InvalidOperationException("boom"), null, activity));

            Assert.Equal(activity.TraceId.ToHexString(), line.GetProperty("trace_id").GetString());
            Assert.Equal(activity.SpanId.ToHexString(), line.GetProperty("span_id").GetString());
            Assert.Equal("error", line.GetProperty("level").GetString());
            Assert.Equal("boom", line.GetProperty("error").GetString());
            Assert.Equal("InvalidOperationException", line.GetProperty(Telemetry.ErrorType).GetString());
        }

        [Theory]
        [InlineData(LogLevel.Trace, "debug")]
        [InlineData(LogLevel.Debug, "debug")]
        [InlineData(LogLevel.Information, "info")]
        [InlineData(LogLevel.Warning, "warn")]
        [InlineData(LogLevel.Error, "error")]
        [InlineData(LogLevel.Critical, "error")]
        public void Levels_use_the_four_standard_names(LogLevel level, string expected)
        {
            Assert.Equal(expected, ExtendJsonConsoleFormatter.LevelName(level));
        }

        [Fact]
        public void Scope_fields_are_flattened_but_framework_scope_fields_are_dropped()
        {
            var scopes = new LoggerExternalScopeProvider();
            using var appScope = scopes.Push(new Dictionary<string, object?>
            {
                [Telemetry.GuildId] = "g-1",
                [Telemetry.ErrorType] = "ScopeValue",
            });
            // ASP.NET Core adds scopes like this one, which would repeat trace_id under other names.
            using var frameworkScope = scopes.Push(new Dictionary<string, object?>
            {
                ["TraceId"] = "abc",
                ["RequestPath"] = "/service.Service/GetGuildProgress",
            });

            var raw = ExtendJsonConsoleFormatter.Format(
                LogLevel.Error, "app", "failed", new InvalidOperationException("boom"), scopes, null);
            var line = Parse(raw);

            Assert.Equal("g-1", line.GetProperty(Telemetry.GuildId).GetString());
            Assert.False(line.TryGetProperty("TraceId", out _));
            Assert.False(line.TryGetProperty("RequestPath", out _));
            // A field written by the formatter is not written again by a scope.
            Assert.Single(line.EnumerateObject(), p => p.Name == Telemetry.ErrorType);
            Assert.Equal("InvalidOperationException", line.GetProperty(Telemetry.ErrorType).GetString());
        }

        [Theory]
        [InlineData("debug", LogLevel.Debug)]
        [InlineData("DEBUG", LogLevel.Debug)]
        [InlineData("info", LogLevel.Information)]
        [InlineData("warn", LogLevel.Warning)]
        [InlineData("warning", LogLevel.Warning)]
        [InlineData("error", LogLevel.Error)]
        [InlineData("", LogLevel.Information)]
        [InlineData(null, LogLevel.Information)]
        [InlineData("verbose", LogLevel.Information)]
        public void LOG_LEVEL_is_parsed_with_info_as_the_fallback(string? value, LogLevel expected)
        {
            Assert.Equal(expected, ServiceCollectionExtensions.ParseLevel(value));
        }

        private static ILoggerFactory LoggerFactory(string level)
        {
            // The same rules appsettings.json ships with, so the test also checks that LOG_LEVEL
            // overrides them.
            var appSettings = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Logging:LogLevel:Default"] = "Information",
                    ["Logging:LogLevel:Microsoft.AspNetCore"] = "Warning",
                })
                .Build();

            return new ServiceCollection()
                .AddLogging(builder =>
                {
                    builder.AddConfiguration(appSettings.GetSection("Logging"));
                    builder.AddExtendLogging("json", level);
                })
                .BuildServiceProvider()
                .GetRequiredService<ILoggerFactory>();
        }

        [Theory]
        [InlineData("debug")]
        [InlineData("info")]
        public void LOG_LEVEL_does_not_open_library_loggers(string level)
        {
            using var factory = LoggerFactory(level);

            foreach (var category in new[]
            {
                "System.Net.Http.HttpClient.Default.ClientHandler",
                "Microsoft.AspNetCore.Hosting.Diagnostics",
                "Grpc.AspNetCore.Server.ServerCallHandler",
            })
            {
                var logger = factory.CreateLogger(category);
                Assert.False(logger.IsEnabled(LogLevel.Information), category);
                Assert.True(logger.IsEnabled(LogLevel.Warning), category);
            }

            var app = factory.CreateLogger("AccelByte.Extend.ServiceExtension.Server.Services.MyService");
            Assert.Equal(level == "debug", app.IsEnabled(LogLevel.Debug));
            Assert.True(app.IsEnabled(LogLevel.Information));
        }

        [Fact]
        public void LOG_LEVEL_error_hides_the_apps_info_lines()
        {
            using var factory = LoggerFactory("error");

            var app = factory.CreateLogger("AccelByte.Extend.ServiceExtension.Server.Services.MyService");
            Assert.False(app.IsEnabled(LogLevel.Warning));
            Assert.True(app.IsEnabled(LogLevel.Error));
        }
    }
}
