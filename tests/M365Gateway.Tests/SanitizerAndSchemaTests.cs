using System.Text.Json;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Tools;
using Xunit;

namespace M365Gateway.Tests;

public sealed class SanitizerAndSchemaTests
{
    [Fact]
    public void Response_sanitizer_strips_credentials_content_and_redacts_token_shaped_strings()
    {
        var jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefghijk";
        var raw = JsonSerializer.SerializeToElement(new
        {
            id = "keep",
            access_token = "secret-access",
            refreshToken = "secret-refresh",
            client_secret = "secret-client",
            clientCertificate = "secret-certificate",
            certificatePassword = "secret-certificate-password",
            sharedSecret = "secret-shared",
            nested = new
            {
                password = "secret-password",
                authorization = "Bearer abc.def.ghi",
                safe = "visible",
            },
            body = "private body",
            bodyPreview = "private preview",
            bodyText = "private body text",
            body_text = "private body text snake",
            htmlBody = "private html body",
            rawContent = "private raw content",
            mimeContent = "private mime content",
            encryptedContent = "private encrypted content",
            bodyContent = "private body content",
            rawBody = "private raw body",
            attachment = "private singular attachment",
            uniqueBody = new { contentType = "text", content = "private unique body" },
            attachments = new[] { "private attachment" },
            contentBytes = "cHJpdmF0ZQ==",
            note = "prefix Bearer super-secret-token suffix",
            jwtLike = "token " + jwt + " end",
            list = new[] { new { access_token = "hidden", keep = 1 } },
            count = 3,
            ok = true,
        });

        var sanitized = ResponseSanitizer.Sanitize(raw);
        var json = sanitized.GetRawText();
        Assert.Equal("keep", sanitized.GetProperty("id").GetString());
        Assert.False(sanitized.TryGetProperty("access_token", out _));
        Assert.False(sanitized.TryGetProperty("refreshToken", out _));
        Assert.False(sanitized.TryGetProperty("client_secret", out _));
        Assert.False(sanitized.TryGetProperty("clientCertificate", out _));
        Assert.False(sanitized.TryGetProperty("certificatePassword", out _));
        Assert.False(sanitized.TryGetProperty("sharedSecret", out _));
        Assert.False(sanitized.TryGetProperty("body", out _));
        Assert.False(sanitized.TryGetProperty("bodyPreview", out _));
        Assert.False(sanitized.TryGetProperty("bodyText", out _));
        Assert.False(sanitized.TryGetProperty("body_text", out _));
        Assert.False(sanitized.TryGetProperty("htmlBody", out _));
        Assert.False(sanitized.TryGetProperty("rawContent", out _));
        Assert.False(sanitized.TryGetProperty("mimeContent", out _));
        Assert.False(sanitized.TryGetProperty("encryptedContent", out _));
        Assert.False(sanitized.TryGetProperty("bodyContent", out _));
        Assert.False(sanitized.TryGetProperty("rawBody", out _));
        Assert.False(sanitized.TryGetProperty("attachment", out _));
        Assert.False(sanitized.TryGetProperty("uniqueBody", out _));
        Assert.False(sanitized.TryGetProperty("attachments", out _));
        Assert.False(sanitized.TryGetProperty("contentBytes", out _));
        var nested = sanitized.GetProperty("nested");
        Assert.False(nested.TryGetProperty("password", out _));
        Assert.False(nested.TryGetProperty("authorization", out _));
        Assert.Equal("visible", nested.GetProperty("safe").GetString());
        Assert.Equal("[REDACTED]", sanitized.GetProperty("note").GetString()!.Split(' ')[1]);
        Assert.DoesNotContain("super-secret-token", json, StringComparison.Ordinal);
        Assert.DoesNotContain(jwt, json, StringComparison.Ordinal);
        Assert.False(sanitized.GetProperty("list")[0].TryGetProperty("access_token", out _));
        Assert.Equal(1, sanitized.GetProperty("list")[0].GetProperty("keep").GetInt32());
        Assert.DoesNotContain("secret-", json, StringComparison.Ordinal);
        Assert.DoesNotContain("private", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Response_sanitizer_enforces_bounds()
    {
        var tooMany = JsonSerializer.SerializeToElement(Enumerable.Range(0, 250).Select(i => new { i }).ToArray());
        var manyError = Assert.Throws<ProviderException>(() => ResponseSanitizer.Sanitize(tooMany));
        Assert.Equal("response_too_large", manyError.Code);

        var manyProperties = Enumerable.Range(0, 2001).Select(i => new KeyValuePair<string, int>($"field{i}", i)).ToDictionary();
        var wideError = Assert.Throws<ProviderException>(() =>
            ResponseSanitizer.Sanitize(JsonSerializer.SerializeToElement(manyProperties)));
        Assert.Equal("response_too_large", wideError.Code);

        var longKey = new Dictionary<string, int> { [new string('k', 513)] = 1 };
        var longKeyError = Assert.Throws<ProviderException>(() =>
            ResponseSanitizer.Sanitize(JsonSerializer.SerializeToElement(longKey)));
        Assert.Equal("response_too_large", longKeyError.Code);

        var largeFields = new Dictionary<string, string>();
        for (var i = 0; i < 100; i++) largeFields[$"field{i}"] = new string('z', 8192);
        var sizeError = Assert.Throws<ProviderException>(() =>
            ResponseSanitizer.Sanitize(JsonSerializer.SerializeToElement(largeFields)));
        Assert.Equal("response_too_large", sizeError.Code);

        var huge = JsonSerializer.SerializeToElement(new { text = new string('x', 600_000) });
        var hugeSanitized = ResponseSanitizer.Sanitize(huge);
        Assert.True(hugeSanitized.GetProperty("text").GetString()!.Length <= 8193);

        var longString = JsonSerializer.SerializeToElement(new { text = new string('y', 12_000) });
        var bounded = ResponseSanitizer.Sanitize(longString);
        Assert.True(bounded.GetProperty("text").GetString()!.Length <= 8193);
    }

    [Fact]
    public void Schema_validator_rejects_missing_extra_and_malformed_fields_without_echoing_input()
    {
        var emailTool = ToolCatalog.Get("m365_send_email");
        static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);

        var missing = JsonSchemaValidation.Validate(emailTool.InputSchema, Args(new { subject = "hello", body_text = "text" }));
        Assert.False(missing.IsValid);
        Assert.Contains("to", missing.Error, StringComparison.OrdinalIgnoreCase);

        const string secret = "SENSITIVE-PAYLOAD-VALUE-12345";
        var extra = JsonSchemaValidation.Validate(emailTool.InputSchema, Args(new
        {
            to = new[] { "valid@contoso.example" },
            subject = "hello",
            body_text = "text",
            unexpected = secret,
        }));
        Assert.False(extra.IsValid);
        Assert.DoesNotContain(secret, extra.Error, StringComparison.Ordinal);

        var invalidEmail = JsonSchemaValidation.Validate(emailTool.InputSchema, Args(new
        {
            to = new[] { "not-an-email" },
            subject = "hello",
            body_text = "text",
        }));
        Assert.False(invalidEmail.IsValid);

        var tooLong = JsonSchemaValidation.Validate(emailTool.InputSchema, Args(new
        {
            to = new[] { "valid@contoso.example" },
            subject = new string('s', 201),
            body_text = "text",
        }));
        Assert.False(tooLong.IsValid);

        var valid = JsonSchemaValidation.Validate(emailTool.InputSchema, Args(new
        {
            to = new[] { "valid@contoso.example" },
            subject = "hello",
            body_text = "plain text",
        }));
        Assert.True(valid.IsValid, valid.Error);
    }

    [Fact]
    public void Output_contract_validation_rejects_malformed_provider_data()
    {
        var profile = ToolCatalog.Get("m365_user_profile");
        var valid = JsonSerializer.SerializeToElement(new { id = "u1", displayName = "Adele", userPrincipalName = "adele@contoso.example" });
        JsonSchemaValidation.EnsureValidToolOutput(profile, valid);

        var invalid = JsonSerializer.SerializeToElement(new { id = "u1", displayName = "Adele" });
        var error = Assert.Throws<ProviderException>(() => JsonSchemaValidation.EnsureValidToolOutput(profile, invalid));
        Assert.Equal("invalid_provider_response", error.Code);
    }

    [Fact]
    public void All_catalog_tools_have_valid_input_and_output_schemas_and_declared_contract_fields()
    {
        Assert.Equal(20, ToolCatalog.All.Count);
        Assert.Equal(ToolCatalog.All.Count, ToolCatalog.All.Select(t => t.Name).Distinct(StringComparer.Ordinal).Count());
        foreach (var tool in ToolCatalog.All)
        {
            Assert.True(M365Gateway.Core.Policy.PolicyToolPatterns.IsValidPattern(tool.Name));
            using var input = JsonDocument.Parse(tool.InputSchema);
            Assert.Equal("object", input.RootElement.GetProperty("type").GetString());
            Assert.True(input.RootElement.GetProperty("additionalProperties").GetBoolean() == false);
            Assert.False(string.IsNullOrWhiteSpace(tool.OutputSchema));
            using var output = JsonDocument.Parse(tool.OutputSchema!);
            Assert.Equal("object", output.RootElement.GetProperty("type").GetString());
            Assert.NotEmpty(tool.Description);
            Assert.NotEmpty(tool.RequiredDelegatedPermissions);
            Assert.NotEmpty(tool.SupportedAuthenticationModes);
            Assert.False(string.IsNullOrWhiteSpace(tool.Provider));
            Assert.True(tool.TimeoutSeconds is > 0 and <= 120);
            if (tool.Operation == Core.Tools.ToolOperation.Write)
            {
                Assert.True(tool.RequiresApproval);
                Assert.DoesNotContain(Core.Auth.AuthenticationMode.Application, tool.SupportedAuthenticationModes);
            }
        }
    }
}
