// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Collections.Generic;
using System.Diagnostics;

using Microsoft.Extensions.Logging;

namespace AccelByte.Extend.ServiceExtension.Server.Observability
{
    /// <summary>
    /// Helpers for creating spans and reporting errors the same way in every Extend app.
    ///
    /// <para>Built on <see cref="ActivitySource"/> / <see cref="Activity"/>, the native .NET
    /// tracing API. ASP.NET Core instrumentation emits Activities too, so
    /// <see cref="Activity.Current"/> is the right span inside a request whoever created it.</para>
    /// </summary>
    public static class Obs
    {
        /// <summary>
        /// The one way to create a manual span. Name it <c>[package.]Type.Method</c>, using the
        /// proto method name where one exists, so the versions of this app in other languages emit
        /// identical span names. Never put an ID in the name: that belongs in an attribute.
        ///
        /// <para>Returns null when tracing is off. Always use it with <c>using var</c>, and
        /// null-check every call on the result:</para>
        ///
        /// <code>
        /// using var activity = Obs.StartSpan("GuildService.CreateOrUpdateGuildProgress");
        /// activity?.SetTag(Telemetry.GuildId, guildId);
        /// </code>
        /// </summary>
        public static Activity? StartSpan(string name, ActivityKind kind = ActivityKind.Internal) =>
            Telemetry.ActivitySource.StartActivity(name, kind);

        /// <summary>
        /// Starts a span parented to a context captured earlier with <see cref="CurrentContext"/>,
        /// for work that outlives the request that scheduled it.
        /// </summary>
        public static Activity? StartSpan(string name, ActivityContext parent, ActivityKind kind = ActivityKind.Internal) =>
            Telemetry.ActivitySource.StartActivity(name, kind, parent);

        /// <summary>The active span, for annotating one that instrumentation started.</summary>
        public static Activity? CurrentSpan() => Activity.Current;

        /// <summary>
        /// Captures the current trace context, so background work stays linked to the trace.
        ///
        /// <para>The request's span has usually ended by the time background work runs. Capture
        /// the context first and start the background span from it, with a fresh cancellation
        /// token rather than the request's:</para>
        ///
        /// <code>
        /// var parent = Obs.CurrentContext();
        /// _ = Task.Run(async () =>
        /// {
        ///     using var activity = Obs.StartSpan("GuildService.publishProgressEvent", parent);
        ///     await publisher.PublishAsync(evt, CancellationToken.None);
        /// });
        /// </code>
        /// </summary>
        public static ActivityContext CurrentContext() => Activity.Current?.Context ?? default;

        /// <summary>
        /// Reports a fault: sets the span status to Error, records the exception and
        /// <c>error.type</c> on the span, and writes exactly one ERROR log line. URLs in the
        /// exception's message and stack trace are redacted on the span; the JSON log formatter
        /// redacts the message it writes.
        ///
        /// <para>Log once: the layer that handles the error calls this. Layers that only wrap and
        /// rethrow it must not.</para>
        /// </summary>
        /// <param name="message">A constant string. Variable detail belongs in <paramref name="fields"/>.</param>
        public static void RecordError(
            ILogger logger,
            Exception? exception,
            string message,
            params (string Key, object? Value)[] fields)
        {
            var activity = Activity.Current;
            activity?.SetStatus(ActivityStatusCode.Error, message);

            if (exception is not null && activity is not null)
            {
                RecordException(activity, exception);
                activity.SetTag(Telemetry.ErrorType, ErrorType(exception));
            }

            using (logger.BeginScope(ToScope(fields)))
            {
                logger.LogError(exception, "{Message}", message);
            }
        }

        /// <summary>
        /// Reports an expected client error, such as a missing or invalid argument: a valid
        /// outcome for the request, not a fault in the app.
        ///
        /// <para>Leaves the span status unset and logs at Warning. Marking these Error would
        /// turn traces red for traffic that is working as designed.</para>
        /// </summary>
        public static void RecordClientError(
            ILogger logger,
            Exception? exception,
            string message,
            params (string Key, object? Value)[] fields)
        {
            var activity = Activity.Current;

            if (exception is not null)
            {
                activity?.AddEvent(new ActivityEvent(message, tags: new ActivityTagsCollection
                {
                    { Telemetry.ErrorType, ErrorType(exception) },
                }));
            }
            else
            {
                activity?.AddEvent(new ActivityEvent(message));
            }

            using (logger.BeginScope(ToScope(fields)))
            {
                logger.LogWarning(exception, "{Message}", message);
            }
        }

        /// <summary>The value written as <c>error.type</c>: the exception's type name.</summary>
        public static string ErrorType(Exception exception) => exception.GetType().Name;

        /// <summary>
        /// The exception's message with any URL in it redacted: the text to put in a log field, a
        /// span, or an error returned to the caller.
        /// </summary>
        public static string ErrorText(Exception exception) => Redact.Text(exception.Message);

        /// <summary>
        /// Adds the standard <c>exception</c> event, like <c>Activity.AddException</c>, but with URLs
        /// redacted in the message and the stack trace, since an exception can quote the URL of a
        /// failed call.
        /// </summary>
        private static void RecordException(Activity activity, Exception exception)
        {
            activity.AddEvent(new ActivityEvent("exception", tags: new ActivityTagsCollection
            {
                { "exception.type", exception.GetType().FullName ?? exception.GetType().Name },
                { "exception.message", ErrorText(exception) },
                { "exception.stacktrace", Redact.Text(exception.ToString()) },
            }));
        }

        private static Dictionary<string, object?> ToScope((string Key, object? Value)[] fields)
        {
            var scope = new Dictionary<string, object?>(fields.Length);
            foreach (var (key, value) in fields)
            {
                scope[key] = value;
            }
            return scope;
        }
    }
}
