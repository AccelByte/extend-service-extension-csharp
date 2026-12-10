// Copyright (c) 2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System.Linq;
using System.Text.RegularExpressions;

using Xunit;

using AccelByte.Extend.ServiceExtension.Server.Observability;

namespace AccelByte.Extend.ServiceExtension.Server.Tests
{
    /// <summary>The attribute registry: key format, uniqueness, and no reserved platform labels.</summary>
    public class TelemetryTests
    {
        private static readonly Regex KeyFormat = new(@"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)+$");

        [Fact]
        public void Every_key_has_the_attribute_key_format()
        {
            var invalid = Telemetry.Registry.Where(key => !KeyFormat.IsMatch(key)).ToList();
            Assert.Empty(invalid);
        }

        [Fact]
        public void No_key_is_declared_twice()
        {
            var duplicates = Telemetry.Registry.GroupBy(key => key).Where(g => g.Count() > 1).Select(g => g.Key);
            Assert.Empty(duplicates);
        }

        [Fact]
        public void No_key_is_a_reserved_platform_label()
        {
            Assert.Empty(Telemetry.Registry.Intersect(Telemetry.ReservedPlatformLabels));
        }

        [Theory]
        [InlineData(null, "extend-app-service-extension")]
        [InlineData("", "extend-app-service-extension")]
        [InlineData("   ", "extend-app-service-extension")]
        [InlineData("e2e-extend-ready", "e2e-extend-ready")]
        [InlineData(" My-App ", "My-App")]
        public void Service_name_is_OTEL_SERVICE_NAME_as_given(string? value, string expected)
        {
            Assert.Equal(expected, Telemetry.ResolveServiceName(value));
        }
    }
}
