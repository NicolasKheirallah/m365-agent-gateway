using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Tools;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-FND-008. One model names the preview features (FileText, FileWrite, MailBody, DelegatedOAuth) and their
/// configuration keys, and the gates ask it. These tests pin the behaviour the gates had before the model existed, so
/// the change is refactoring only: same keys, same defaults, same tool availability, same refusal reason codes.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PreviewFeatureModelTests
{
    [Fact]
    public void Every_preview_feature_is_off_by_default()
    {
        var settings = new GatewaySettings();

        foreach (var feature in PreviewFeatures.All)
        {
            Assert.False(PreviewFeatures.IsEnabled(settings, feature), feature.ToString());
        }
    }

    [Theory]
    [InlineData(PreviewFeature.FileText, "Gateway:FileText:Enabled")]
    [InlineData(PreviewFeature.FileWrite, "Gateway:FileWrite:Enabled")]
    [InlineData(PreviewFeature.MailBody, "Gateway:MailBody:Enabled")]
    [InlineData(PreviewFeature.DelegatedOAuth, "Gateway:DelegatedOAuth:Enabled")]
    [InlineData(PreviewFeature.WorkIq, "Gateway:WorkIq:Enabled")]
    [InlineData(PreviewFeature.WorkIqRetrieve, "Gateway:WorkIqRetrieve:Enabled")]
    public void Each_feature_has_the_configuration_key_the_gateway_already_binds(PreviewFeature feature, string key)
    {
        Assert.Equal(key, PreviewFeatures.ConfigurationKey(feature));

        // The key is the real binding path: setting only that key turns on only that feature.
        var settings = BindSingleKey(key);
        Assert.True(PreviewFeatures.IsEnabled(settings, feature));
        foreach (var other in PreviewFeatures.All.Where(candidate => candidate != feature))
        {
            Assert.False(PreviewFeatures.IsEnabled(settings, other), other.ToString());
        }
    }

    [Fact]
    public void Tool_availability_matches_the_previous_gate_rules_for_every_catalogue_tool()
    {
        // Thirty-two combinations of the five tool-gating features. The expected value is written out from the settings
        // properties directly, so it does not depend on the model under test.
        for (var mask = 0; mask < 32; mask++)
        {
            var fileText = (mask & 1) != 0;
            var fileWrite = (mask & 2) != 0;
            var mailBody = (mask & 4) != 0;
            var workIq = (mask & 8) != 0;
            var workIqRetrieve = (mask & 16) != 0;
            var settings = new GatewaySettings();
            settings.FileText.Enabled = fileText;
            settings.FileWrite.Enabled = fileWrite;
            settings.MailBody.Enabled = mailBody;
            settings.WorkIq.Enabled = workIq;
            settings.WorkIqRetrieve.Enabled = workIqRetrieve;

            foreach (var tool in ToolCatalog.All)
            {
                var expected = (!tool.RequiresFileTextEnabled || fileText)
                    && (!tool.RequiresFileWriteEnabled || fileWrite)
                    && (!tool.RequiresMailBodyEnabled || mailBody)
                    && (!tool.RequiresWorkIqEnabled || workIq)
                    && (!tool.RequiresWorkIqRetrieveEnabled || workIqRetrieve);
                Assert.True(
                    expected == PreviewFeatures.IsToolAvailable(settings, tool),
                    $"{tool.Name} with FileText={fileText}, FileWrite={fileWrite}, MailBody={mailBody}, WorkIq={workIq}, WorkIqRetrieve={workIqRetrieve}");
            }
        }
    }

    [Fact]
    public void A_gated_tool_names_its_first_disabled_feature_and_none_once_enabled()
    {
        var upload = ToolCatalog.Get("m365_upload_text_file");
        var settings = new GatewaySettings();

        Assert.Equal(PreviewFeature.FileWrite, PreviewFeatures.FirstDisabledFeature(settings, upload));
        settings.FileWrite.Enabled = true;
        Assert.Null(PreviewFeatures.FirstDisabledFeature(settings, upload));
        Assert.Null(PreviewFeatures.FirstDisabledFeature(new GatewaySettings(), ToolCatalog.Get("m365_user_profile")));
    }

    [Fact]
    public void Refusal_reason_codes_for_tool_features_are_unchanged()
    {
        Assert.Equal("file_text_disabled", PreviewFeatures.DisabledReasonCode(PreviewFeature.FileText));
        Assert.Equal("file_write_disabled", PreviewFeatures.DisabledReasonCode(PreviewFeature.FileWrite));
        Assert.Equal("mail_body_disabled", PreviewFeatures.DisabledReasonCode(PreviewFeature.MailBody));
    }

    private static GatewaySettings BindSingleKey(string key)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key] = "true" })
            .Build();
        var settings = new GatewaySettings();
        configuration.GetSection("Gateway").Bind(settings);
        return settings;
    }
}
