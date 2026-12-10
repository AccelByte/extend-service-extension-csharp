// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace AccelByte.Extend.ServiceExtension.Server.Observability
{
    /// <summary>
    /// Redaction of URLs inside error text before it is exported, logged or returned to a caller.
    ///
    /// <para>Query strings and user info can carry tokens, codes and credentials, which must never
    /// leave the process. An exception message can quote the URL of a failed call, so every piece of
    /// exception text goes through <see cref="Text"/>. The same rules as the Go and Python versions of
    /// this app: query keys are kept, their values replaced, and <c>user:password@</c> removed.</para>
    ///
    /// <para>The <c>url.full</c> attribute on HTTP CLIENT spans is redacted by the HttpClient
    /// instrumentation itself, which removes user info and replaces query values.</para>
    /// </summary>
    public static class Redact
    {
        public const string Redacted = "REDACTED";

        // A URL inside free text. Stops at whitespace and at the quotes and brackets that usually
        // surround a URL quoted in a message.
        private static readonly Regex UrlInText =
            new(@"[a-zA-Z][a-zA-Z0-9+.-]*://[^\s'""<>()\[\]]+", RegexOptions.Compiled);

        /// <summary>
        /// Renders a URL for logs and traces: every query-parameter value is replaced by
        /// <c>REDACTED</c>, keeping the keys for debugging, and any <c>user:password@</c> is removed.
        /// A string that does not parse as a URL is replaced entirely, since its secrets cannot be
        /// located reliably.
        /// </summary>
        public static string Url(string raw)
        {
            int schemeEnd = raw.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd <= 0)
            {
                return Redacted;
            }

            string scheme = raw.Substring(0, schemeEnd);
            string rest = raw.Substring(schemeEnd + 3);

            string fragment = "";
            int hash = rest.IndexOf('#');
            if (hash >= 0)
            {
                fragment = rest.Substring(hash);
                rest = rest.Substring(0, hash);
            }

            string query = "";
            int question = rest.IndexOf('?');
            if (question >= 0)
            {
                query = rest.Substring(question + 1);
                rest = rest.Substring(0, question);
            }

            int slash = rest.IndexOf('/');
            string authority = slash >= 0 ? rest.Substring(0, slash) : rest;
            string path = slash >= 0 ? rest.Substring(slash) : "";

            int at = authority.LastIndexOf('@');
            if (at >= 0)
            {
                authority = authority.Substring(at + 1);
            }

            if (!HasValidPort(authority))
            {
                return Redacted;
            }

            string result = $"{scheme}://{authority}{path}";
            if (query.Length > 0)
            {
                result += "?" + string.Join("&", query
                    .Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .Select(pair => pair.Split('=', 2)[0] + "=" + Redacted));
            }
            return result + fragment;
        }

        /// <summary>Redacts every URL found in free text, such as an error message from an HTTP call.</summary>
        public static string Text(string? text) =>
            string.IsNullOrEmpty(text) ? string.Empty : UrlInText.Replace(text, match => Url(match.Value));

        private static bool HasValidPort(string authority)
        {
            // An IPv6 host is bracketed, so the port separator is the colon after the bracket.
            int hostEnd = authority.StartsWith("[", StringComparison.Ordinal) ? authority.IndexOf(']') : 0;
            if (hostEnd < 0)
            {
                return false;
            }

            int colon = authority.IndexOf(':', hostEnd);
            if (colon < 0)
            {
                return true;
            }

            string port = authority.Substring(colon + 1);
            return port.Length == 0 || (port.All(char.IsAsciiDigit) && int.TryParse(port, out int value) && value <= 65535);
        }
    }
}
