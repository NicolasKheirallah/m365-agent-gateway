using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using M365Gateway.Infrastructure.Notifications;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Infrastructure.Configuration;

/// <summary>
/// Startup configuration rules. Every failing rule is collected, so an operator fixes all of them in one
/// pass. Messages name the setting and the fix. They never include configured values, because the bootstrap
/// key is a secret. Rules marked Production apply only when the environment is Production.
/// </summary>
public static class GatewayConfigurationValidator
{
    public static IReadOnlyList<string> Validate(GatewaySettings settings, IHostEnvironment environment, string? allowedHosts)
    {
        var errors = new List<string>();
        var isProduction = environment.IsProduction();
        var isDevelopment = environment.IsDevelopment();

        if (!EntraAuthorityValidation.IsValidHttpsAuthority(settings.Entra.AuthorityHost))
        {
            errors.Add("Gateway:Entra:AuthorityHost must be an absolute HTTPS URL without credentials, query, or fragment, for example https://login.microsoftonline.com.");
        }
        if (settings.Entra.OboMaxPartitions is < EntraSettings.MinOboMaxPartitions or > EntraSettings.MaxOboMaxPartitions)
        {
            errors.Add($"Gateway:Entra:OboMaxPartitions must be between {EntraSettings.MinOboMaxPartitions} and {EntraSettings.MaxOboMaxPartitions}. Set a value in that range.");
        }

        // Production: exact hostnames only (Host-header allowlist).
        if (isProduction &&
            (string.IsNullOrWhiteSpace(allowedHosts) ||
             allowedHosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                 .Contains("*", StringComparer.Ordinal)))
        {
            errors.Add("AllowedHosts must list exact hostnames in Production; wildcard or empty values are refused. Set AllowedHosts to the exact public hostname, for example gateway.example.com.");
        }

        if (settings.AgentKeys.MaxAgeDays is < 0 or > 3650)
        {
            errors.Add("Gateway:AgentKeys:MaxAgeDays must be between 0 (disabled) and 3650. Set a value in that range.");
        }

        // Production: administrator tenant pin, encrypted key ring and agent key expiry.
        if (isProduction)
        {
            errors.AddRange(ProductionRequirements.FindMissing(settings));
        }

        // Enterprise scale & multi-replica HA guardrails (AGW-OPS-003, AGW-OPS-004, AGW-OPS-005).
        errors.AddRange(EnterpriseScaleValidator.Validate(settings));

        if (settings.AgentKeys.AllowedSourceCidrs.Any(entry => !ClientIpResolver.IsValidNetworkOrAddress(entry)))
        {
            errors.Add("Gateway:AgentKeys:AllowedSourceCidrs must contain valid IP addresses or CIDR prefixes. Correct or remove the invalid entry.");
        }

        if (settings.Concurrency.MaxInFlightPerAgent is < 0 or > 1000)
        {
            errors.Add("Gateway:Concurrency:MaxInFlightPerAgent must be between 0 (disabled) and 1000. Set a value in that range.");
        }

        if (settings.Http.PreAuthRequestsPerMinute is < 0 or > 100000)
        {
            errors.Add("Gateway:Http:PreAuthRequestsPerMinute must be between 0 (disabled) and 100000. Set a value in that range.");
        }

        if (settings.Approvals.MaxPendingPerUser is < 1 or > 1000)
        {
            errors.Add("Gateway:Approvals:MaxPendingPerUser must be between 1 and 1000. Set a value in that range.");
        }

        if (settings.Approvals.TwoApprover.MinimumRisk is not (M365Gateway.Core.Tools.ToolRisk.High or M365Gateway.Core.Tools.ToolRisk.Critical))
        {
            errors.Add("Gateway:Approvals:TwoApprover:MinimumRisk must be High or Critical. Set one of those values.");
        }

        if (settings.DelegatedOAuth.AllowedUserObjectIds.Any(id => !Guid.TryParse(id?.Trim(), out _)))
        {
            errors.Add("Gateway:DelegatedOAuth:AllowedUserObjectIds must contain only GUID user object IDs. Correct or remove the invalid entry.");
        }

        if (settings.Email.AllowedRecipientDomains.Any(domain =>
                string.IsNullOrWhiteSpace(domain) ||
                domain.Any(char.IsWhiteSpace) ||
                domain.Any(c => c is >= 'A' and <= 'Z') ||
                domain.StartsWith('.') || domain.EndsWith('.') ||
                !domain.Contains('.') ||
                domain.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '.')) ||
                domain.Split('.').Any(label => label.Length == 0 || label.Length > 63 || label.StartsWith('-') || label.EndsWith('-'))))
        {
            errors.Add("Gateway:Email:AllowedRecipientDomains must contain exact valid domain names in lower case, without whitespace or leading dots. Correct the invalid entry.");
        }

        var administratorRole = settings.Admin.AdministratorRole;
        if (string.IsNullOrWhiteSpace(administratorRole) ||
            !string.Equals(administratorRole, administratorRole.Trim(), StringComparison.Ordinal) ||
            string.Equals(administratorRole, M365Gateway.Core.Auth.GatewayRoles.Agent, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(administratorRole, M365Gateway.Core.Auth.GatewayRoles.Auditor, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(administratorRole, M365Gateway.Core.Auth.GatewayRoles.Approver, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(administratorRole, M365Gateway.Core.Auth.GatewayRoles.Operator, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Gateway:Admin:AdministratorRole must be a non-empty role name without surrounding whitespace and distinct (case-insensitively) from Gateway.Agent, Gateway.Auditor, Gateway.Approver and Gateway.Operator. Set a different role name.");
        }

        if (settings.McpOAuthMetadata.Enabled &&
            OAuthProtectedResourceMetadata.TryCreate(settings, isDevelopment, out _) is null)
        {
            errors.Add("Gateway:McpOAuthMetadata requires a canonical HTTPS Gateway:PublicBaseUrl (loopback HTTP only in Development), Gateway:Entra:GatewayAudience and Gateway:Entra:ApiScope. Set those values or disable McpOAuthMetadata.");
        }

        // Bootstrap administrator: the key is a secret, so messages never echo it.
        var bootstrapKey = settings.Admin.BootstrapKey;
        if (!string.IsNullOrWhiteSpace(bootstrapKey))
        {
            if (!AgentKeyService.IsPlausibleAdminKey(bootstrapKey))
            {
                errors.Add("Gateway:Admin:BootstrapKey is invalid. Use the 'm365adm_' prefix followed by at least 32 high-entropy characters, or remove the key.");
            }
            if (!settings.Admin.AllowBootstrapKey)
            {
                errors.Add("Gateway:Admin:BootstrapKey is set but Gateway:Admin:AllowBootstrapKey is false, so the key would be ignored. Set Gateway:Admin:AllowBootstrapKey to true to enable the bootstrap administrator, or remove the key and use Entra administrator roles.");
            }
        }

        if (isProduction)
        {
            if (!IsHttpsOrigin(settings.PublicBaseUrl))
            {
                errors.Add("Gateway:PublicBaseUrl must be an absolute HTTPS URL in Production, for example https://gateway.example.com. Set it to the public origin that clients reach behind your TLS terminator.");
            }

            if (IsDevelopmentOrDemoMode(settings.DeploymentMode))
            {
                errors.Add($"Gateway:DeploymentMode is '{settings.DeploymentMode}', a development or demo mode that seeds synthetic tenant data and a mock connection. Set it to a production deployment mode, for example SingleNode, DockerSingleNode or KubernetesSingleNode.");
            }

            if (PreviewFeatures.IsEnabled(settings, PreviewFeature.DelegatedOAuth) && !IsHttpsCallback(settings.DelegatedOAuth.RedirectUri))
            {
                errors.Add("Gateway:DelegatedOAuth:RedirectUri must be an absolute HTTPS URL without credentials, query, or fragment in Production while Gateway:DelegatedOAuth:Enabled is true. Register the HTTPS callback on the gateway API app and set it here, or disable delegated OAuth.");
            }
        }

        // Unknown engine names make every policy decision fail closed, so the gateway would start but refuse all tool calls.
        var policyEngine = settings.Policy.Engine?.Trim() ?? "BuiltIn";
        if (!string.Equals(policyEngine, "BuiltIn", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(policyEngine, "built-in", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(policyEngine, "Opa", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Gateway:Policy:Engine must be BuiltIn or Opa. Any other value denies every tool call; correct the value.");
        }

        if (PreviewFeatures.IsEnabled(settings, PreviewFeature.DelegatedOAuth) && settings.DelegatedOAuth.SessionTtlMinutes is < 5 or > 1440)
        {
            errors.Add("Gateway:DelegatedOAuth:SessionTtlMinutes must be between 5 and 1440 while delegated OAuth is enabled. Set a value in that range.");
        }

        if (PreviewFeatures.IsEnabled(settings, PreviewFeature.DelegatedOAuth) && settings.DelegatedOAuth.AuthorizationRequestTtlMinutes is < 1 or > 30)
        {
            errors.Add("Gateway:DelegatedOAuth:AuthorizationRequestTtlMinutes must be between 1 and 30 while delegated OAuth is enabled. Set a value in that range.");
        }

        AddApprovalWebhookErrors(settings.ApprovalWebhook, errors);
        AddShutdownErrors(settings.Shutdown, errors);
        AddAuditErrors(settings.Audit, errors);
        AddAuditSiemErrors(settings.AuditSiem, errors);
        AddFileTextErrors(settings.FileText, errors);
        AddFileWriteErrors(settings.FileWrite, errors);
        AddMailBodyErrors(settings.MailBody, errors);
        AddAgentAssertionErrors(settings.AgentAssertions, errors);

        return errors;
    }

    private static void AddAgentAssertionErrors(AgentAssertionSettings assertions, List<string> errors)
    {
        if (assertions.Audience.Length > 512)
        {
            errors.Add("Gateway:AgentAssertions:Audience must be at most 512 characters.");
        }
        if (assertions.MaxLifetimeSeconds is < 1 or > 300)
        {
            errors.Add("Gateway:AgentAssertions:MaxLifetimeSeconds must be between 1 and 300.");
        }
        if (assertions.ClockSkewSeconds is < 0 or > 60)
        {
            errors.Add("Gateway:AgentAssertions:ClockSkewSeconds must be between 0 and 60.");
        }
    }

    // AGW-FND-003. Messages name the setting and its range.
    private static void AddFileWriteErrors(FileWriteSettings fileWrite, List<string> errors)
    {
        if (fileWrite.MaxBytes is < 1 or > FileWriteSettings.MaxBytesCeiling)
        {
            errors.Add($"Gateway:FileWrite:MaxBytes must be between 1 and {FileWriteSettings.MaxBytesCeiling}. Set a value in that range.");
        }
    }

    private static void AddMailBodyErrors(MailBodySettings mailBody, List<string> errors)
    {
        if (mailBody.MaxCharacters is < 1 or > MailBodySettings.MaxCharactersCeiling)
        {
            errors.Add($"Gateway:MailBody:MaxCharacters must be between 1 and {MailBodySettings.MaxCharactersCeiling}. Set a value in that range.");
        }
    }

    private static void AddFileTextErrors(FileTextSettings fileText, List<string> errors)
    {
        if (fileText.MaxBytes is < 1 or > FileTextSettings.MaxBytesCeiling)
        {
            errors.Add($"Gateway:FileText:MaxBytes must be between 1 and {FileTextSettings.MaxBytesCeiling}. Set a value in that range.");
        }
        if (fileText.MaxCharacters is < 1 or > FileTextSettings.MaxCharactersCeiling)
        {
            errors.Add($"Gateway:FileText:MaxCharacters must be between 1 and {FileTextSettings.MaxCharactersCeiling}. Set a value in that range.");
        }
        if (fileText.SensitivityLabels.BlockedLabelIds.Any(id => !Guid.TryParse(id, out _)))
        {
            errors.Add("Gateway:FileText:SensitivityLabels:BlockedLabelIds must contain only sensitivity label GUIDs. Correct or remove the invalid entry.");
        }
    }

    private static void AddShutdownErrors(ShutdownSettings shutdown, List<string> errors)
    {
        if (shutdown.DrainSeconds is < ShutdownSettings.MinDrainSeconds or > ShutdownSettings.MaxDrainSeconds)
        {
            errors.Add($"Gateway:Shutdown:DrainSeconds must be between {ShutdownSettings.MinDrainSeconds} and {ShutdownSettings.MaxDrainSeconds}. Set a value in that range.");
        }
        if (shutdown.ForceStopGraceSeconds is < ShutdownSettings.MinForceStopGraceSeconds or > ShutdownSettings.MaxForceStopGraceSeconds)
        {
            errors.Add($"Gateway:Shutdown:ForceStopGraceSeconds must be between {ShutdownSettings.MinForceStopGraceSeconds} and {ShutdownSettings.MaxForceStopGraceSeconds}. Set a value in that range.");
        }
    }

    // AGW-OBS-003. Off by default. The URL follows the approval webhook rules. Messages name the setting and never echo the token.
    private static void AddAuditSiemErrors(AuditSiemSettings siem, List<string> errors)
    {
        if (siem.Enabled && !WebhookAddressPolicy.IsValidHttpsUrl(siem.Url, siem.AllowPrivateAddresses))
        {
            errors.Add("Gateway:AuditSiem:Url must be an absolute HTTPS URL to a public host, without credentials or a fragment. Loopback, private and link-local destinations need Gateway:AuditSiem:AllowPrivateAddresses=true.");
        }
        if (!string.IsNullOrEmpty(siem.BearerToken) && !Regex.IsMatch(siem.BearerToken, @"^[\x21-\x7E]{16,512}$", RegexOptions.CultureInvariant))
        {
            errors.Add("Gateway:AuditSiem:BearerToken must be 16 to 512 printable characters without spaces. Supply it from a secret store; it is never logged or returned.");
        }
        if (siem.TimeoutSeconds is < AuditSiemSettings.MinTimeoutSeconds or > AuditSiemSettings.MaxTimeoutSeconds)
        {
            errors.Add($"Gateway:AuditSiem:TimeoutSeconds must be between {AuditSiemSettings.MinTimeoutSeconds} and {AuditSiemSettings.MaxTimeoutSeconds}. Set a value in that range.");
        }
        if (siem.BatchSize is < AuditSiemSettings.MinBatchSize or > AuditSiemSettings.MaxBatchSize)
        {
            errors.Add($"Gateway:AuditSiem:BatchSize must be between {AuditSiemSettings.MinBatchSize} and {AuditSiemSettings.MaxBatchSize}. Set a value in that range.");
        }
        if (siem.PollSeconds is < AuditSiemSettings.MinPollSeconds or > AuditSiemSettings.MaxPollSeconds)
        {
            errors.Add($"Gateway:AuditSiem:PollSeconds must be between {AuditSiemSettings.MinPollSeconds} and {AuditSiemSettings.MaxPollSeconds}. Set a value in that range.");
        }
    }

    // AGW-OBS-002 and AGW-OBS-004. Retention is off by default; enabling it needs an archive directory. Messages name the setting.
    private static void AddAuditErrors(AuditSettings audit, List<string> errors)
    {
        var checkpoints = audit.Checkpoints;
        if (checkpoints.EveryEvents is < AuditCheckpointSettings.MinEveryEvents or > AuditCheckpointSettings.MaxEveryEvents)
        {
            errors.Add($"Gateway:Audit:Checkpoints:EveryEvents must be between {AuditCheckpointSettings.MinEveryEvents} and {AuditCheckpointSettings.MaxEveryEvents}. Set a value in that range.");
        }
        if (checkpoints.IntervalMinutes is < 1 or > 10080)
        {
            errors.Add("Gateway:Audit:Checkpoints:IntervalMinutes must be between 1 and 10080. Set a value in that range.");
        }
        if (!Regex.IsMatch(checkpoints.SigningKeyId ?? string.Empty, "^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant))
        {
            errors.Add("Gateway:Audit:Checkpoints:SigningKeyId must be 1 to 64 letters, digits, dots, underscores or hyphens.");
        }
        if (checkpoints.SigningKeyFile is not null && string.IsNullOrWhiteSpace(checkpoints.SigningKeyFile))
        {
            errors.Add("Gateway:Audit:Checkpoints:SigningKeyFile must be a file path or left unset.");
        }

        var retention = audit.Retention;
        if (retention.RetainDays is < 1 or > AuditRetentionSettings.MaxRetainDays)
        {
            errors.Add($"Gateway:Audit:Retention:RetainDays must be between 1 and {AuditRetentionSettings.MaxRetainDays}. Set a value in that range.");
        }
        if (retention.MaxEventsPerRun is < 1 or > AuditRetentionSettings.MaxRunEvents)
        {
            errors.Add($"Gateway:Audit:Retention:MaxEventsPerRun must be between 1 and {AuditRetentionSettings.MaxRunEvents}. Set a value in that range.");
        }
        if (retention.IntervalHours is < 1 or > 168)
        {
            errors.Add("Gateway:Audit:Retention:IntervalHours must be between 1 and 168. Set a value in that range.");
        }
        if (retention.Enabled && string.IsNullOrWhiteSpace(retention.ArchiveDirectory))
        {
            errors.Add("Gateway:Audit:Retention:ArchiveDirectory is required when Gateway:Audit:Retention:Enabled is true. Set a directory for the archive segments.");
        }
    }

    // AGW-APR-004. Messages name the setting. They never include the URL or the secret.
    private static void AddApprovalWebhookErrors(ApprovalWebhookSettings webhook, List<string> errors)
    {
        if (webhook.EscalateAfterMinutes is not null && !webhook.Enabled)
        {
            errors.Add("Gateway:ApprovalWebhook:EscalateAfterMinutes needs Gateway:ApprovalWebhook:Enabled=true, because escalation is sent only through the webhook. Remove the setting or enable the webhook.");
        }
        if (webhook.EscalateAfterMinutes is { } escalateAfter && (escalateAfter < 1 || escalateAfter > 10080))
        {
            errors.Add("Gateway:ApprovalWebhook:EscalateAfterMinutes must be between 1 and 10080 minutes (one week). Set a value in that range.");
        }
        if (!webhook.Enabled) return;

        if (!IsValidApprovalWebhookUrl(webhook.Url, webhook.AllowPrivateAddresses))
        {
            errors.Add("Gateway:ApprovalWebhook:Url must be an absolute HTTPS URL to a public host, without credentials or a fragment. Loopback, private and link-local destinations need Gateway:ApprovalWebhook:AllowPrivateAddresses=true.");
        }
        if (string.IsNullOrEmpty(webhook.Secret) || webhook.Secret.Length < ApprovalWebhookSettings.MinSecretLength)
        {
            errors.Add($"Gateway:ApprovalWebhook:Secret is required and must be at least {ApprovalWebhookSettings.MinSecretLength} characters while the webhook is enabled. Supply it from a secret store; it is never logged or returned.");
        }
        if (webhook.Format is not (ApprovalWebhookSettings.GenericFormat or ApprovalWebhookSettings.TeamsWorkflowFormat))
        {
            errors.Add("Gateway:ApprovalWebhook:Format must be generic or teamsWorkflow.");
        }
        if (webhook.TimeoutSeconds is < 1 or > 30)
        {
            errors.Add("Gateway:ApprovalWebhook:TimeoutSeconds must be between 1 and 30. Set a value in that range.");
        }
        if (webhook.MaxAttempts is < 1 or > 5)
        {
            errors.Add("Gateway:ApprovalWebhook:MaxAttempts must be between 1 and 5. Set a value in that range.");
        }
        if (webhook.QueueCapacity is < 1 or > 10000)
        {
            errors.Add("Gateway:ApprovalWebhook:QueueCapacity must be between 1 and 10000. Set a value in that range.");
        }
    }

    private static bool IsValidApprovalWebhookUrl(string? value, bool allowPrivate) =>
        WebhookAddressPolicy.IsValidHttpsUrl(value, allowPrivate);

    private static bool IsHttpsOrigin(string? value) =>
        value is not null &&
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        !string.IsNullOrEmpty(uri.Host) &&
        string.IsNullOrEmpty(uri.UserInfo);

    private static bool IsHttpsCallback(string? value)
    {
        var raw = value?.Trim() ?? string.Empty;
        return Uri.TryCreate(raw, UriKind.Absolute, out var uri) &&
               uri.Scheme == Uri.UriSchemeHttps &&
               string.IsNullOrEmpty(uri.UserInfo) &&
               string.IsNullOrEmpty(uri.Query) &&
               string.IsNullOrEmpty(uri.Fragment);
    }

    private static bool IsDevelopmentOrDemoMode(string? mode) =>
        string.Equals(mode, "LocalDeveloper", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mode, "Demo", StringComparison.OrdinalIgnoreCase);
}
