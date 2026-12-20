using System.Net;
using System.Text;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-SPO-007 at the reader and the gate. Learn documents the label read as
/// <c>POST /drives/{drive-id}/items/{item-id}/extractSensitivityLabels</c> with no body, returning
/// <c>{"value":{"labels":[{"sensitivityLabelId":...}]}}</c>. Its least-privileged delegated permission is Files.Read.All, not
/// Files.Read. The gate fails closed: a label that cannot be determined, or a blocked label, refuses the read.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SensitivityLabelTests
{
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string DriveId = "b-drive-1";
    private const string ItemId = "01ITEM-1";
    private const string LabelA = "5feba255-812e-446a-ac59-a7044ef827b5";
    private const string LabelB = "fa781fdf-68c8-43ec-ae08-c4813deb2144";

    [Fact]
    public async Task Reading_posts_once_to_the_extract_action_with_the_bearer_token_and_no_body()
    {
        var transport = new ScriptedGraphTransport(Step(HttpStatusCode.OK, Labels(LabelA.ToUpperInvariant())));

        var reading = await SensitivityLabelReader.ReadAsync(Invoker(transport), new Uri(GraphBase), DriveId, ItemId, "token-abc", CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/v1.0/drives/b-drive-1/items/01ITEM-1/extractSensitivityLabels", request.Uri.AbsolutePath);
        Assert.Equal("Bearer token-abc", Assert.Single(transport.Authorizations));
        Assert.Null(Assert.Single(transport.Bodies));
        Assert.True(reading.Determined);
        Assert.Equal(new[] { LabelA }, reading.LabelIds);
    }

    [Fact]
    public async Task Path_identifiers_are_escaped_so_a_slash_cannot_reach_another_resource()
    {
        var transport = new ScriptedGraphTransport(Step(HttpStatusCode.OK, Labels()));

        await SensitivityLabelReader.ReadAsync(Invoker(transport), new Uri(GraphBase), DriveId, "a/b", "t", CancellationToken.None);

        Assert.Contains("/items/a%2Fb/extractSensitivityLabels", transport.Requests.Single().Uri.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_with_no_labels_is_determined_and_has_no_ids()
    {
        var transport = new ScriptedGraphTransport(Step(HttpStatusCode.OK, Labels()));

        var reading = await SensitivityLabelReader.ReadAsync(Invoker(transport), new Uri(GraphBase), DriveId, ItemId, "t", CancellationToken.None);

        Assert.True(reading.Determined);
        Assert.Empty(reading.LabelIds);
    }

    [Theory]
    [InlineData(HttpStatusCode.Locked)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Any_answer_other_than_success_leaves_the_label_undetermined(HttpStatusCode status)
    {
        var transport = new ScriptedGraphTransport(Step(status, """{"error":{"code":"fileDoubleKeyEncrypted"}}"""));

        var reading = await SensitivityLabelReader.ReadAsync(Invoker(transport), new Uri(GraphBase), DriveId, ItemId, "t", CancellationToken.None);

        Assert.False(reading.Determined);
        Assert.Empty(reading.LabelIds);
    }

    [Theory]
    [InlineData("""{"value":{}}""")]
    [InlineData("""{"value":{"labels":"not-an-array"}}""")]
    [InlineData("""{"labels":[]}""")]
    [InlineData("""{"value":{"labels":[{"assignmentMethod":"standard"}]}}""")]
    [InlineData("""{"value":{"labels":[{"sensitivityLabelId":"not-a-guid"}]}}""")]
    [InlineData("not json at all")]
    public async Task Malformed_answers_leave_the_label_undetermined(string body)
    {
        var transport = new ScriptedGraphTransport(Step(HttpStatusCode.OK, body));

        var reading = await SensitivityLabelReader.ReadAsync(Invoker(transport), new Uri(GraphBase), DriveId, ItemId, "t", CancellationToken.None);

        Assert.False(reading.Determined);
    }

    [Fact]
    public async Task More_than_the_label_bound_leaves_the_label_undetermined()
    {
        var ids = Enumerable.Range(0, SensitivityLabelReader.MaxLabelsPerItem + 1).Select(_ => Guid.NewGuid().ToString());
        var transport = new ScriptedGraphTransport(Step(HttpStatusCode.OK, Labels(ids.ToArray())));

        var reading = await SensitivityLabelReader.ReadAsync(Invoker(transport), new Uri(GraphBase), DriveId, ItemId, "t", CancellationToken.None);

        Assert.False(reading.Determined);
    }

    [Fact]
    public async Task With_enforcement_off_the_gate_never_reads_the_label()
    {
        var calls = 0;
        var settings = new SensitivityLabelSettings { Enforce = false, BlockedLabelIds = [LabelA] };

        var check = await SensitivityLabelGate.EnforceAsync(settings, _ => { calls++; return Task.FromResult(new SensitivityLabelReading(true, [LabelA])); }, CancellationToken.None);

        Assert.Equal(SensitivityLabelGate.NotEnforced, check);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task With_enforcement_on_and_no_labels_the_gate_passes()
    {
        var check = await SensitivityLabelGate.EnforceAsync(
            new SensitivityLabelSettings { BlockedLabelIds = [LabelA] },
            _ => Task.FromResult(new SensitivityLabelReading(true, [])),
            CancellationToken.None);

        Assert.Equal(SensitivityLabelGate.Passed, check);
    }

    [Fact]
    public async Task With_enforcement_on_a_label_that_is_not_blocked_passes()
    {
        var check = await SensitivityLabelGate.EnforceAsync(
            new SensitivityLabelSettings { BlockedLabelIds = [LabelB] },
            _ => Task.FromResult(new SensitivityLabelReading(true, [LabelA])),
            CancellationToken.None);

        Assert.Equal(SensitivityLabelGate.Passed, check);
    }

    [Fact]
    public async Task A_blocked_label_refuses_even_when_written_in_another_case_or_among_others()
    {
        var error = await Assert.ThrowsAsync<ProviderException>(() => SensitivityLabelGate.EnforceAsync(
            new SensitivityLabelSettings { BlockedLabelIds = [LabelB.ToUpperInvariant()] },
            _ => Task.FromResult(new SensitivityLabelReading(true, [LabelA, LabelB])),
            CancellationToken.None));

        Assert.Equal(SensitivityLabelGate.BlockedCode, error.Code);
    }

    [Fact]
    public async Task An_undetermined_label_refuses_when_enforcement_is_on()
    {
        var error = await Assert.ThrowsAsync<ProviderException>(() => SensitivityLabelGate.EnforceAsync(
            new SensitivityLabelSettings(),
            _ => Task.FromResult(new SensitivityLabelReading(false, [])),
            CancellationToken.None));

        Assert.Equal(SensitivityLabelGate.UndeterminableCode, error.Code);
    }

    [Fact]
    public async Task A_failed_label_call_is_not_treated_as_no_label()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() => SensitivityLabelGate.EnforceAsync(
            new SensitivityLabelSettings(),
            _ => throw new HttpRequestException("network"),
            CancellationToken.None));
    }

    [Fact]
    public void File_text_settings_are_off_by_default_and_bounded()
    {
        var settings = new GatewaySettings().FileText;

        Assert.False(settings.Enabled);
        Assert.Equal(262144, settings.MaxBytes);
        Assert.Equal(32768, settings.MaxCharacters);
        Assert.True(settings.SensitivityLabels.Enforce);
        Assert.Empty(settings.SensitivityLabels.BlockedLabelIds);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("5feba255-812e-446a-ac59-a7044ef827")]
    public void A_blocked_label_that_is_not_a_guid_fails_configuration(string blocked)
    {
        var settings = new GatewaySettings();
        settings.FileText.SensitivityLabels.BlockedLabelIds = [blocked];

        var errors = M365Gateway.Infrastructure.Configuration.GatewayConfigurationValidator.Validate(
            settings, new TestHostEnvironment("Development"), null);

        Assert.Contains(errors, e => e.Contains("BlockedLabelIds", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 32768)]
    [InlineData(1048577, 32768)]
    [InlineData(262144, 0)]
    [InlineData(262144, 65537)]
    public void Out_of_range_file_text_caps_fail_configuration(int maxBytes, int maxCharacters)
    {
        var settings = new GatewaySettings();
        settings.FileText.MaxBytes = maxBytes;
        settings.FileText.MaxCharacters = maxCharacters;

        var errors = M365Gateway.Infrastructure.Configuration.GatewayConfigurationValidator.Validate(
            settings, new TestHostEnvironment("Development"), null);

        Assert.Contains(errors, e => e.Contains("Gateway:FileText:Max", StringComparison.Ordinal));
    }

    private static HttpMessageInvoker Invoker(ScriptedGraphTransport transport) => new(transport, disposeHandler: false);

    private static ScriptedGraphStep Step(HttpStatusCode status, string body) => new(status, body, null, null);

    private static string Labels(params string[] ids)
    {
        var builder = new StringBuilder("{\"value\":{\"@odata.type\":\"microsoft.graph.extractSensitivityLabelsResult\",\"labels\":[");
        builder.Append(string.Join(",", ids.Select(id => $"{{\"sensitivityLabelId\":\"{id}\",\"assignmentMethod\":\"standard\",\"tenantId\":\"fed495cb-8c27-41ea-8749-00b0a084bc3d\"}}")));
        builder.Append("]}}");
        return builder.ToString();
    }
}
