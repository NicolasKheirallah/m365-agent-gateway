using System.Globalization;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Policy")]
public sealed class PolicyEvaluationInputCultureTests
{
    [Fact]
    public void Policy_time_window_input_is_culture_invariant()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var culture = (CultureInfo)CultureInfo.GetCultureInfo("fi-FI").Clone();
            culture.DateTimeFormat.TimeSeparator = ".";
            CultureInfo.CurrentCulture = culture;
            var context = PolicyTestData.BaseContext() with { NowUtc = new DateTimeOffset(2026, 12, 19, 12, 34, 56, TimeSpan.Zero) };
            var json = PolicyEvaluationInput.SerializeRequest(context);
            Assert.Contains("\"nowTimeUtc\":\"12:34\"", json);
            Assert.Equal("12:34", PolicyEvaluationInput.FormatTimeUtc(context.NowUtc));
            Assert.Contains("\"nowUtc\":\"2026-12-19T12:34:56.0000000Z\"", json);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
