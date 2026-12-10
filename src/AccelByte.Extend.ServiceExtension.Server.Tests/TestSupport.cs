// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Collections.Generic;
using System.Diagnostics;

using Microsoft.Extensions.Logging;

using Xunit;

using AccelByte.Extend.ServiceExtension.Server.Observability;

// The span collector listens to the app's single ActivitySource, which is shared by every test, so
// tests run one at a time to keep each test's spans to itself.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AccelByte.Extend.ServiceExtension.Server.Tests
{
    public sealed record CapturedLog(LogLevel Level, string Message, Exception? Exception);

    /// <summary>A logger that keeps every entry, so a test can count ERROR lines.</summary>
    public sealed class ListLogger<T> : ILogger<T>
    {
        public List<CapturedLog> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(new CapturedLog(logLevel, formatter(state, exception), exception));
        }
    }

    /// <summary>Records every span the app's ActivitySource finishes while it is alive.</summary>
    public sealed class SpanCollector : IDisposable
    {
        private readonly ActivityListener _listener;

        public List<Activity> Stopped { get; } = new();

        public SpanCollector()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == Telemetry.ServiceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => Stopped.Add(activity),
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public void Dispose() => _listener.Dispose();
    }
}
