using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Tools;

/// <summary>
/// Curated, code-reviewed tool catalog. There is deliberately no arbitrary Graph request tool.
/// Permission names describe the least-privileged delegated/application scopes required by each
/// operation; tenant consent is still required and is diagnosed separately.
/// </summary>
public static class ToolCatalog
{
    public const string CatalogVersion = "1.0.0";
    public const string GraphProviderFamily = "microsoftGraph";
    /// <summary>Provider family of the Work IQ MCP tools (AGW-WIQ-001). Their connection provider is "workiq".</summary>
    public const string WorkIqProviderFamily = "workIq";
    public const string MockTenantId = "11111111-1111-1111-1111-111111111111";
    public const string MockClientId = "22222222-2222-2222-2222-222222222222";
    public const string MockUserId = "33333333-3333-3333-3333-333333333333";
    public const string MockAdminId = "local-operator";

    private static readonly AuthenticationMode[] DelegatedReadModes =
    [
        AuthenticationMode.MockDelegated,
        AuthenticationMode.OnBehalfOf,
        AuthenticationMode.Delegated,
    ];

    private static readonly AuthenticationMode[] DelegatedAndApplicationModes =
    [
        AuthenticationMode.MockDelegated,
        AuthenticationMode.OnBehalfOf,
        AuthenticationMode.Delegated,
        AuthenticationMode.Application,
    ];

    private static readonly IReadOnlyList<ToolDefinition> Definitions =
    [
        new ToolDefinition
        {
            Name = "m365_user_profile",
            Title = "Get signed-in user profile",
            Description = "Returns basic profile fields for the authenticated Microsoft 365 user. Delegated only; never substitutes an application identity.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {},
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["id", "displayName", "userPrincipalName"],
                  "properties": {
                    "id": { "type": "string" },
                    "displayName": { "type": "string" },
                    "userPrincipalName": { "type": "string" },
                    "mail": { "type": ["string", "null"] },
                    "jobTitle": { "type": ["string", "null"] },
                    "officeLocation": { "type": ["string", "null"] },
                    "tenantId": { "type": "string" }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["User.Read"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Low,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Internal,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 10,
            ExampleArguments = "{}",
        },
        new ToolDefinition
        {
            Name = "m365_search_files",
            Title = "Search OneDrive files",
            Description = "Searches the signed-in user's OneDrive for files matching a short query and returns metadata only. Does not download file contents. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "query": { "type": "string", "minLength": 1, "maxLength": 200 },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "required": ["query"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["query", "count", "results"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "query": { "type": "string" },
                    "count": { "type": "integer", "minimum": 0 },
                    "results": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "name", "driveId", "isFolder"],
                        "properties": {
                          "id": { "type": "string" },
                          "name": { "type": "string" },
                          "driveId": { "type": "string" },
                          "siteId": { "type": ["string", "null"] },
                          "webUrl": { "type": ["string", "null"] },
                          "size": { "type": ["integer", "null"] },
                          "lastModifiedDateTime": { "type": ["string", "null"] },
                          "isFolder": { "type": "boolean" },
                          "mimeType": { "type": ["string", "null"] }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Files.Read"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "search",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ExampleArguments = """{"query":"quarterly","top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_search_sharepoint_files",
            Title = "Search SharePoint and OneDrive files",
            Description = "Searches the SharePoint document libraries and OneDrive items that the signed-in user can access, through Microsoft Search, and returns metadata only. Results are limited to what the user can already open. Does not download file contents. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "query": { "type": "string", "minLength": 1, "maxLength": 200 },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "required": ["query"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["query", "count", "results"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "query": { "type": "string" },
                    "count": { "type": "integer", "minimum": 0 },
                    "results": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "name", "driveId", "isFolder"],
                        "properties": {
                          "id": { "type": "string" },
                          "name": { "type": "string" },
                          "driveId": { "type": "string" },
                          "siteId": { "type": ["string", "null"] },
                          "webUrl": { "type": ["string", "null"] },
                          "size": { "type": ["integer", "null"] },
                          "lastModifiedDateTime": { "type": ["string", "null"] },
                          "isFolder": { "type": "boolean" },
                          "mimeType": { "type": ["string", "null"] }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Files.Read.All"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "search",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ExampleArguments = """{"query":"quarterly","top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_get_file_metadata",
            SupportsSitesSelected = true,
            Title = "Get file metadata",
            Description = "Returns metadata for a single OneDrive or SharePoint drive item by drive and item ID. Never returns file content or download URLs.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "drive_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" },
                    "item_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" }
                  },
                  "required": ["drive_id", "item_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["id", "name", "driveId", "isFolder"],
                  "properties": {
                    "id": { "type": "string" },
                    "name": { "type": "string" },
                    "driveId": { "type": "string" },
                    "siteId": { "type": ["string", "null"] },
                    "webUrl": { "type": ["string", "null"] },
                    "size": { "type": ["integer", "null"] },
                    "lastModifiedDateTime": { "type": ["string", "null"] },
                    "createdDateTime": { "type": ["string", "null"] },
                    "isFolder": { "type": "boolean" },
                    "mimeType": { "type": ["string", "null"] },
                    "createdBy": { "type": ["string", "null"] },
                    "modifiedBy": { "type": ["string", "null"] }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Files.Read"],
            RequiredApplicationPermissions = ["Files.Read.All"],
            SupportedAuthenticationModes = [.. DelegatedAndApplicationModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            ResourceArgument = "drive_id",
            Constraints = [new ToolConstraintDescriptor("drive_id", ToolConstraintType.Identifier)],
            ExampleArguments = """{"drive_id":"drv-contoso-finance","item_id":"file-budget-fy26"}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_sites",
            Title = "List SharePoint sites",
            Description = "Lists or searches SharePoint sites visible to the authenticated identity. Returns site metadata only. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "query": { "type": "string", "minLength": 1, "maxLength": 200 },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "sites"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "query": { "type": ["string", "null"] },
                    "count": { "type": "integer", "minimum": 0 },
                    "sites": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "name", "displayName"],
                        "properties": {
                          "id": { "type": "string" },
                          "name": { "type": "string" },
                          "displayName": { "type": "string" },
                          "webUrl": { "type": ["string", "null"] },
                          "description": { "type": ["string", "null"] }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Sites.Read.All"],
            RequiredApplicationPermissions = ["Sites.Read.All"],
            SupportedAuthenticationModes = [.. DelegatedAndApplicationModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Low,
            RequiresApproval = false,
            RateLimitCategory = "search",
            DataSensitivity = DataSensitivity.Internal,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ExampleArguments = """{"query":"finance","top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_get_site",
            SupportsSitesSelected = true,
            Title = "Get SharePoint site",
            Description = "Returns metadata for one SharePoint site by site ID.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "site_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" }
                  },
                  "required": ["site_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["id", "name", "displayName"],
                  "properties": {
                    "id": { "type": "string" },
                    "name": { "type": "string" },
                    "displayName": { "type": "string" },
                    "webUrl": { "type": ["string", "null"] },
                    "description": { "type": ["string", "null"] }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Sites.Read.All"],
            RequiredApplicationPermissions = ["Sites.Read.All"],
            SupportedAuthenticationModes = [.. DelegatedAndApplicationModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Low,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Internal,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            ResourceArgument = "site_id",
            Constraints = [new ToolConstraintDescriptor("site_id", ToolConstraintType.Identifier)],
            ExampleArguments = """{"site_id":"site-contoso-finance"}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_drives",
            SupportsSitesSelected = true,
            Title = "List site document libraries",
            Description = "Lists the document libraries (drives) for a SharePoint site. Returns drive metadata only. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "site_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "required": ["site_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["siteId", "count", "drives"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "siteId": { "type": "string" },
                    "count": { "type": "integer", "minimum": 0 },
                    "drives": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "name", "driveType"],
                        "properties": {
                          "id": { "type": "string" },
                          "name": { "type": "string" },
                          "driveType": { "type": "string" },
                          "webUrl": { "type": ["string", "null"] },
                          "owner": { "type": ["string", "null"] }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Files.Read"],
            RequiredApplicationPermissions = ["Files.Read.All"],
            SupportedAuthenticationModes = [.. DelegatedAndApplicationModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Low,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Internal,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            ResourceArgument = "site_id",
            Constraints = [new ToolConstraintDescriptor("site_id", ToolConstraintType.Identifier)],
            ExampleArguments = """{"site_id":"site-contoso-finance","top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_calendar_events",
            Title = "List calendar events",
            Description = "Lists calendar event metadata in a bounded UTC time range for the signed-in user. Does not retrieve event bodies or attachments. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "start": { "type": "string", "format": "date-time" },
                    "end": { "type": "string", "format": "date-time" },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "required": ["start", "end"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["start", "end", "count", "events"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "start": { "type": "string" },
                    "end": { "type": "string" },
                    "count": { "type": "integer", "minimum": 0 },
                    "events": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "subject", "start", "end", "isAllDay", "isCancelled"],
                        "properties": {
                          "id": { "type": "string" },
                          "subject": { "type": ["string", "null"] },
                          "start": { "type": "string" },
                          "end": { "type": "string" },
                          "isAllDay": { "type": "boolean" },
                          "isCancelled": { "type": "boolean" },
                          "isOnlineMeeting": { "type": "boolean" },
                          "location": { "type": ["string", "null"] },
                          "organizerName": { "type": ["string", "null"] }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Calendars.ReadBasic"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            Constraints = [new ToolConstraintDescriptor("start", ToolConstraintType.DateSpan, EndArgument: "end")],
            ExampleArguments = """{"start":"2026-12-18T00:00:00Z","end":"2026-12-25T00:00:00Z","top":10}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_mail_metadata",
            Title = "List mail metadata",
            Description = "Lists recent mailbox message metadata (sender, subject, timestamps) for the signed-in user. Never returns message bodies, previews, or attachments. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 },
                    "unread_only": { "type": "boolean", "default": false }
                  },
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "messages"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "count": { "type": "integer", "minimum": 0 },
                    "messages": {
                      "type": "array",
                      "items": { "$ref": "#/$defs/mailMetadata" }
                    }
                  },
                  "$defs": {
                    "mailMetadata": {
                      "type": "object",
                      "required": ["id", "isRead", "hasAttachments"],
                      "properties": {
                        "id": { "type": "string" },
                        "subject": { "type": ["string", "null"] },
                        "senderName": { "type": ["string", "null"] },
                        "senderAddress": { "type": ["string", "null"] },
                        "receivedDateTime": { "type": ["string", "null"] },
                        "isRead": { "type": "boolean" },
                        "importance": { "type": ["string", "null"] },
                        "hasAttachments": { "type": "boolean" },
                        "conversationId": { "type": ["string", "null"] }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Mail.ReadBasic"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ExampleArguments = """{"top":5,"unread_only":false}""",
        },
        new ToolDefinition
        {
            Name = "m365_get_message_metadata",
            Title = "Get mail metadata",
            Description = "Returns metadata for one mailbox message by ID for the signed-in user. Does not return body content, previews, or attachments.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "message_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" }
                  },
                  "required": ["message_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["id", "isRead", "hasAttachments"],
                  "properties": {
                    "id": { "type": "string" },
                    "subject": { "type": ["string", "null"] },
                    "senderName": { "type": ["string", "null"] },
                    "senderAddress": { "type": ["string", "null"] },
                    "receivedDateTime": { "type": ["string", "null"] },
                    "isRead": { "type": "boolean" },
                    "importance": { "type": ["string", "null"] },
                    "hasAttachments": { "type": "boolean" },
                    "conversationId": { "type": ["string", "null"] }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Mail.ReadBasic"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            ResourceArgument = "message_id",
            ExampleArguments = """{"message_id":"msg-welcome-001"}""",
        },
        new ToolDefinition
        {
            Name = "m365_send_email",
            Title = "Send email (approval required)",
            Description = "Sends a plain-text email from the signed-in user's mailbox. This is an irreversible write: every execution requires an unexpired, single-use human approval bound to the exact arguments. Application-only mode is not supported.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "to": {
                      "type": "array",
                      "minItems": 1,
                      "maxItems": 5,
                      "items": { "type": "string", "format": "email", "maxLength": 254 }
                    },
                    "subject": { "type": "string", "minLength": 1, "maxLength": 200 },
                    "body_text": { "type": "string", "minLength": 1, "maxLength": 5000 }
                  },
                  "required": ["to", "subject", "body_text"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["accepted", "submittedAt"],
                  "properties": {
                    "accepted": { "type": "boolean" },
                    "messageId": { "type": ["string", "null"] },
                    "submittedAt": { "type": "string" }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Mail.Send"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Write,
            Risk = ToolRisk.High,
            RequiresApproval = true,
            RateLimitCategory = "write",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.StructuredServiceMetadata,
            TimeoutSeconds = 20,
            Constraints = [new ToolConstraintDescriptor("to", ToolConstraintType.Recipients)],
            ExampleArguments = """{"to":["alex.wilber@contoso.example"],"subject":"Quarterly review follow-up","body_text":"Synthetic demo message. Replace with approved content before any live use."}""",
        },
        new ToolDefinition
        {
            Name = "m365_post_teams_message",
            Title = "Post Teams channel message (approval required)",
            Description = "Posts a plain-text message to a Microsoft Teams channel. Every execution requires an unexpired, single-use human approval bound to the exact arguments.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "team_id": { "type": "string", "minLength": 1, "maxLength": 128, "pattern": "^[A-Za-z0-9_.:@+=/-]+$" },
                    "channel_id": { "type": "string", "minLength": 1, "maxLength": 256, "pattern": "^[A-Za-z0-9_.:@+=/-]+$" },
                    "message_text": { "type": "string", "minLength": 1, "maxLength": 4000 }
                  },
                  "required": ["team_id", "channel_id", "message_text"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["accepted", "submittedAt"],
                  "properties": {
                    "accepted": { "type": "boolean" },
                    "messageId": { "type": ["string", "null"] },
                    "submittedAt": { "type": "string" }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["ChannelMessage.Send"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Write,
            Risk = ToolRisk.Medium,
            RequiresApproval = true,
            RateLimitCategory = "write",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.StructuredServiceMetadata,
            TimeoutSeconds = 20,
            ResourceArgument = "team_id",
            Constraints =
            [
                new ToolConstraintDescriptor("team_id", ToolConstraintType.Identifier),
                new ToolConstraintDescriptor("channel_id", ToolConstraintType.Identifier),
            ],
            ExampleArguments = """{"team_id":"44444444-4444-4444-4444-444444444444","channel_id":"19:general@thread.tacv2","message_text":"Synthetic demo update for the finance team."}""",
        },
        new ToolDefinition
        {
            Name = "m365_find_people",
            Title = "Find people in the directory",
            Description = "Finds people in the signed-in user's directory by display name and returns id, display name, mail and user principal name so an agent can resolve a recipient. Read-only. Matches the start of each word of a display name; email address lookup is not supported. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "query": { "type": "string", "minLength": 1, "maxLength": 100, "pattern": "^[A-Za-z0-9 .'\u00C0-\u024F-]{1,100}$" },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "required": ["query"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "people"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "count": { "type": "integer", "minimum": 0 },
                    "people": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "displayName"],
                        "properties": {
                          "id": { "type": "string" },
                          "displayName": { "type": "string" },
                          "mail": { "type": ["string", "null"] },
                          "userPrincipalName": { "type": ["string", "null"] }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["User.ReadBasic.All"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Low,
            RequiresApproval = false,
            RateLimitCategory = "search",
            DataSensitivity = DataSensitivity.Internal,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ExampleArguments = """{"query":"Alex","top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_joined_teams",
            Title = "List joined Teams",
            Description = "Lists the Microsoft Teams the signed-in user is a direct member of, with id, display name and archived state. Returns at most 500 teams per list. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "teams"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "count": { "type": "integer", "minimum": 0 },
                    "teams": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "displayName", "isArchived"],
                        "properties": {
                          "id": { "type": "string" },
                          "displayName": { "type": "string" },
                          "isArchived": { "type": "boolean" }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Team.ReadBasic.All"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Low,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Internal,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ExampleArguments = """{"top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_team_channels",
            Title = "List channels of a Team",
            Description = "Lists the channels of one Microsoft Teams team that the signed-in user can see, with id, display name, membership type and archived state. Use a returned channel id with m365_post_teams_message. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "team_id": { "type": "string", "minLength": 1, "maxLength": 64, "pattern": "^[A-Za-z0-9-]+$" },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "required": ["team_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "channels"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "count": { "type": "integer", "minimum": 0 },
                    "channels": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "displayName", "isArchived"],
                        "properties": {
                          "id": { "type": "string" },
                          "displayName": { "type": "string" },
                          "membershipType": { "type": ["string", "null"] },
                          "isArchived": { "type": "boolean" }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Channel.ReadBasic.All"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Low,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Internal,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ResourceArgument = "team_id",
            Constraints = [new ToolConstraintDescriptor("team_id", ToolConstraintType.Identifier)],
            ExampleArguments = """{"team_id":"44444444-4444-4444-4444-444444444444","top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_planner_tasks",
            Title = "List my Planner tasks",
            Description = "Lists the Microsoft Planner tasks assigned to the signed-in user, with task ID, title, plan and bucket IDs, progress, priority and dates. Returns no task descriptions, checklists or assignees, and never changes a task. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "tasks"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "count": { "type": "integer", "minimum": 0 },
                    "tasks": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "hasDescription"],
                        "properties": {
                          "id": { "type": "string" },
                          "title": { "type": ["string", "null"] },
                          "planId": { "type": ["string", "null"] },
                          "bucketId": { "type": ["string", "null"] },
                          "percentComplete": { "type": ["integer", "null"] },
                          "priority": { "type": ["integer", "null"] },
                          "startDateTime": { "type": ["string", "null"] },
                          "dueDateTime": { "type": ["string", "null"] },
                          "createdDateTime": { "type": ["string", "null"] },
                          "completedDateTime": { "type": ["string", "null"] },
                          "hasDescription": { "type": "boolean" }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Tasks.Read"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ExampleArguments = """{"top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_sharepoint_lists",
            Title = "List SharePoint lists",
            Description = "Lists the document libraries and lists of one SharePoint site by site ID, with each list's ID, name, display name and web URL. Hidden and system lists are not returned. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "site_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" },
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "required": ["site_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "lists"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "count": { "type": "integer", "minimum": 0 },
                    "lists": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id"],
                        "properties": {
                          "id": { "type": "string" },
                          "name": { "type": ["string", "null"] },
                          "displayName": { "type": ["string", "null"] },
                          "webUrl": { "type": ["string", "null"] }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Sites.Read.All"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Low,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Internal,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ResourceArgument = "site_id",
            Constraints = [new ToolConstraintDescriptor("site_id", ToolConstraintType.Identifier)],
            ExampleArguments = """{"site_id":"site-contoso-finance","top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_sharepoint_list_items",
            Title = "List SharePoint list items",
            Description = "Lists the items of one SharePoint list by site ID and list ID. Each item returns its ID, web URL, dates and up to 25 scalar field values; each text value is cut at 256 characters. Hidden, system and internal fields, and fields whose value is an object or a list (people, lookups, attachments), are not returned. Field values are text written by people in the tenant and are untrusted. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "site_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" },
                    "list_id": { "type": "string", "minLength": 1, "maxLength": 64, "pattern": "^[A-Za-z0-9-]+$" },
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "required": ["site_id", "list_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "items"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "count": { "type": "integer", "minimum": 0 },
                    "items": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "fieldsTruncated"],
                        "properties": {
                          "id": { "type": "string" },
                          "webUrl": { "type": ["string", "null"] },
                          "createdDateTime": { "type": ["string", "null"] },
                          "lastModifiedDateTime": { "type": ["string", "null"] },
                          "fieldsTruncated": { "type": "boolean" },
                          "fields": {
                            "type": "object",
                            "maxProperties": 25,
                            "additionalProperties": { "type": ["string", "number", "boolean", "null"], "maxLength": 256 }
                          }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Sites.Read.All"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ResourceArgument = "site_id",
            Constraints =
            [
                new ToolConstraintDescriptor("site_id", ToolConstraintType.Identifier),
                new ToolConstraintDescriptor("list_id", ToolConstraintType.Identifier),
            ],
            ExampleArguments = """{"site_id":"site-contoso-finance","list_id":"9d1a0c3e-1111-4a4b-9a10-000000000001","top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_get_free_busy",
            Title = "Get free/busy for people",
            Description = "Returns the free, busy, tentative and out-of-office time blocks of up to 10 email addresses within one UTC window of up to 14 days. Returns only each block's status and times: no subject, location, body or attendee details of any event. A schedule that cannot be read is reported as unavailable, never as free. Read only; it never creates or changes an event.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "addresses": {
                      "type": "array",
                      "minItems": 1,
                      "maxItems": 10,
                      "items": { "type": "string", "minLength": 3, "maxLength": 254, "pattern": "^[^\\s@]+@[^\\s@]+$" }
                    },
                    "start": { "type": "string", "format": "date-time" },
                    "end": { "type": "string", "format": "date-time" }
                  },
                  "required": ["addresses", "start", "end"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "schedules"],
                  "properties": {
                    "count": { "type": "integer", "minimum": 0 },
                    "schedules": {
                      "type": "array",
                      "maxItems": 10,
                      "items": {
                        "type": "object",
                        "required": ["address", "status", "items", "itemsTruncated"],
                        "properties": {
                          "address": { "type": "string", "maxLength": 254 },
                          "status": { "type": "string", "enum": ["ok", "unavailable"] },
                          "availabilityView": { "type": ["string", "null"], "maxLength": 1000 },
                          "items": {
                            "type": "array",
                            "maxItems": 100,
                            "items": {
                              "type": "object",
                              "required": ["status", "start", "end"],
                              "properties": {
                                "status": { "type": "string", "maxLength": 32 },
                                "start": { "type": "string" },
                                "end": { "type": "string" }
                              }
                            }
                          },
                          "itemsTruncated": { "type": "boolean" }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Calendars.ReadBasic"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.StructuredServiceMetadata,
            TimeoutSeconds = 20,
            Constraints =
            [
                new ToolConstraintDescriptor("addresses", ToolConstraintType.Recipients),
                new ToolConstraintDescriptor("start", ToolConstraintType.DateSpan, EndArgument: "end"),
            ],
            ExampleArguments = """{"addresses":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""",
        },
        new ToolDefinition
        {
            Name = "m365_suggest_meeting_times",
            Title = "Suggest meeting times",
            Description = "Suggests up to 10 meeting times, within one UTC window of up to 14 days, that suit the given attendees, with each attendee's availability for each time. Returns only times, order, confidence and availability: no locations, reasons, subjects or event details. It only suggests times. It never creates a meeting, sends an invitation or changes a calendar.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "attendees": {
                      "type": "array",
                      "minItems": 1,
                      "maxItems": 10,
                      "items": { "type": "string", "minLength": 3, "maxLength": 254, "pattern": "^[^\\s@]+@[^\\s@]+$" }
                    },
                    "start": { "type": "string", "format": "date-time" },
                    "end": { "type": "string", "format": "date-time" },
                    "duration_minutes": { "type": "integer", "minimum": 15, "maximum": 480, "default": 30 },
                    "max_suggestions": { "type": "integer", "minimum": 1, "maximum": 10, "default": 5 }
                  },
                  "required": ["attendees", "start", "end"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "hasSuggestions", "suggestions"],
                  "properties": {
                    "count": { "type": "integer", "minimum": 0 },
                    "hasSuggestions": { "type": "boolean" },
                    "suggestions": {
                      "type": "array",
                      "maxItems": 10,
                      "items": {
                        "type": "object",
                        "required": ["order", "start", "end"],
                        "properties": {
                          "order": { "type": ["integer", "null"] },
                          "confidence": { "type": ["number", "null"] },
                          "start": { "type": "string" },
                          "end": { "type": "string" },
                          "organizerAvailability": { "type": ["string", "null"], "maxLength": 32 },
                          "attendeeAvailability": {
                            "type": "array",
                            "maxItems": 10,
                            "items": {
                              "type": "object",
                              "required": ["address", "availability"],
                              "properties": {
                                "address": { "type": "string", "maxLength": 254 },
                                "availability": { "type": ["string", "null"], "maxLength": 32 }
                              }
                            }
                          }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Calendars.Read.Shared"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.StructuredServiceMetadata,
            TimeoutSeconds = 20,
            Constraints =
            [
                new ToolConstraintDescriptor("attendees", ToolConstraintType.Recipients),
                new ToolConstraintDescriptor("start", ToolConstraintType.DateSpan, EndArgument: "end"),
            ],
            ExampleArguments = """{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","duration_minutes":30,"max_suggestions":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_create_meeting",
            Title = "Create calendar meeting (approval required)",
            Description = "Creates a calendar event with 1 to 10 attendees in the signed-in user's default calendar, and Microsoft 365 sends an invitation to every attendee. No online meeting is created. The body is plain text only. Both times must carry an explicit UTC offset, and the meeting lasts 15 minutes to 24 hours. Every execution requires an unexpired, single-use human approval bound to the exact arguments. Delegated only; application-only mode is not supported.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "subject": { "type": "string", "minLength": 1, "maxLength": 200 },
                    "attendees": {
                      "type": "array",
                      "minItems": 1,
                      "maxItems": 10,
                      "items": { "type": "string", "format": "email", "maxLength": 254, "pattern": "^[^\\s@]+@[^\\s@]+$" }
                    },
                    "start": { "type": "string", "format": "date-time" },
                    "end": { "type": "string", "format": "date-time" },
                    "body_text": { "type": "string", "minLength": 1, "maxLength": 5000 }
                  },
                  "required": ["subject", "attendees", "start", "end"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["accepted", "submittedAt"],
                  "properties": {
                    "accepted": { "type": "boolean" },
                    "eventId": { "type": ["string", "null"] },
                    "submittedAt": { "type": "string" }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Calendars.ReadWrite"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Write,
            Risk = ToolRisk.High,
            RequiresApproval = true,
            RateLimitCategory = "write",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.StructuredServiceMetadata,
            TimeoutSeconds = 20,
            Constraints = [new ToolConstraintDescriptor("attendees", ToolConstraintType.Recipients)],
            ExampleArguments = """{"subject":"Synthetic planning meeting","attendees":["alex.wilber@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z","body_text":"Synthetic agenda. Replace with approved content before any live use."}""",
        },
        new ToolDefinition
        {
            Name = "m365_create_planner_task",
            Title = "Create Planner task (approval required)",
            Description = "Creates one task in an existing Planner plan; Microsoft Graph decides whether the signed-in user may add tasks to that plan. The task is created unassigned, so no assignment notifies anyone. An optional bucket and an optional due date in UTC may be given. Every execution requires an unexpired, single-use human approval bound to the exact arguments. Delegated only; application-only mode is not supported.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "plan_id": { "type": "string", "minLength": 1, "maxLength": 64, "pattern": "^[A-Za-z0-9_-]{1,64}$" },
                    "bucket_id": { "type": "string", "minLength": 1, "maxLength": 64, "pattern": "^[A-Za-z0-9_-]{1,64}$" },
                    "title": { "type": "string", "minLength": 1, "maxLength": 200 },
                    "due_date": { "type": "string", "format": "date-time" }
                  },
                  "required": ["plan_id", "title"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["accepted", "submittedAt"],
                  "properties": {
                    "accepted": { "type": "boolean" },
                    "taskId": { "type": ["string", "null"] },
                    "submittedAt": { "type": "string" }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Tasks.ReadWrite"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Write,
            Risk = ToolRisk.Medium,
            RequiresApproval = true,
            RateLimitCategory = "write",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.StructuredServiceMetadata,
            TimeoutSeconds = 20,
            ResourceArgument = "plan_id",
            Constraints = [new ToolConstraintDescriptor("plan_id", ToolConstraintType.Identifier)],
            ExampleArguments = """{"plan_id":"plan-synthetic-1","bucket_id":"bucket-synthetic-1","title":"Synthetic follow-up task","due_date":"2027-01-30T17:00:00Z"}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_my_groups",
            Title = "List my groups",
            Description = "Lists the groups the signed-in user is a direct member of, with id, display name and mail and security flags. Only group entries are returned. Names and flags may be null when Microsoft Graph does not return them. Returns at most 25 groups per page and at most 500 directory objects per list. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "cursor": { "type": "string", "minLength": 1, "maxLength": 8192 },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25, "default": 10 }
                  },
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["count", "groups"],
                  "properties": {
                    "nextCursor": { "type": ["string", "null"], "maxLength": 8192 },
                    "hasMore": { "type": "boolean" },
                    "count": { "type": "integer", "minimum": 0 },
                    "groups": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id"],
                        "properties": {
                          "id": { "type": "string" },
                          "displayName": { "type": ["string", "null"] },
                          "mailEnabled": { "type": ["boolean", "null"] },
                          "securityEnabled": { "type": ["boolean", "null"] }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["GroupMember.Read.All"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 20,
            ExampleArguments = """{"top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_read_file_text",
            Title = "Read plain-text file content",
            Description = "Returns the text of one plain-text OneDrive or SharePoint file (text/plain, text/csv, text/markdown or application/json). Delegated only. Off unless an administrator enables file text. The file's sensitivity label is checked first and the read is refused when a blocked label applies or the label cannot be determined. At most the configured character limit is returned, with truncated set when the text was cut. The text is untrusted tenant content. The tool never returns a download URL and never asks for approval.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "drive_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" },
                    "item_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" }
                  },
                  "required": ["drive_id", "item_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["driveId", "itemId", "name", "mimeType", "byteCount", "characterCount", "truncated", "labelCheck", "text"],
                  "properties": {
                    "driveId": { "type": "string" },
                    "itemId": { "type": "string" },
                    "name": { "type": "string" },
                    "mimeType": { "type": "string" },
                    "byteCount": { "type": "integer", "minimum": 0 },
                    "characterCount": { "type": "integer", "minimum": 0, "maximum": 65536 },
                    "truncated": { "type": "boolean" },
                    "labelCheck": { "type": "string", "enum": ["passed", "not_enforced"] },
                    "text": { "type": "string", "maxLength": 65536 }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Files.Read", "Files.Read.All"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.High,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Restricted,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            ResourceArgument = "drive_id",
            Constraints = [new ToolConstraintDescriptor("drive_id", ToolConstraintType.Identifier)],
            TimeoutSeconds = 30,
            RequiresFileTextEnabled = true,
            MaxOutputStringCharacters = FileTextSettings.MaxCharactersCeiling,
            ExampleArguments = """{"drive_id":"drv-contoso-finance","item_id":"file-notes-fy26"}""",
        },
        new ToolDefinition
        {
            Name = "m365_upload_text_file",
            Title = "Upload text file (approval required)",
            Description = "Creates one new plain-text file in an existing OneDrive or SharePoint folder, with the given name (.txt, .md, .csv or .json) and text. It never replaces or renames an existing file: a name that is already taken is refused. Every execution requires an unexpired, single-use human approval bound to the exact arguments. Off unless an administrator enables file upload; no default agent or policy assigns it. Delegated only; application-only mode is not supported.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "drive_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_!=+,-]+$" },
                    "parent_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_!=+,-]+$" },
                    "file_name": { "type": "string", "maxLength": 120, "pattern": "^[A-Za-z0-9][A-Za-z0-9 _-]{0,111}\\.(txt|md|csv|json)$" },
                    "content_text": { "type": "string", "minLength": 1, "maxLength": 262144 }
                  },
                  "required": ["drive_id", "parent_id", "file_name", "content_text"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["accepted", "itemId", "byteCount", "submittedAt"],
                  "properties": {
                    "accepted": { "type": "boolean" },
                    "itemId": { "type": "string" },
                    "byteCount": { "type": "integer", "minimum": 1 },
                    "submittedAt": { "type": "string" }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Files.ReadWrite"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Write,
            Risk = ToolRisk.High,
            RequiresApproval = true,
            RateLimitCategory = "write",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.StructuredServiceMetadata,
            TimeoutSeconds = 30,
            ResourceArgument = "drive_id",
            Constraints = [new ToolConstraintDescriptor("drive_id", ToolConstraintType.Identifier)],
            RequiresFileWriteEnabled = true,
            ExampleArguments = """{"drive_id":"drv-synthetic-1","parent_id":"fld-synthetic-1","file_name":"synthetic-notes.txt","content_text":"Synthetic text. Replace with approved content before any live use."}""",
        },
        new ToolDefinition
        {
            Name = "m365_read_mail_body",
            Title = "Read mail body (plain text)",
            Description = "Returns the plain-text body of one mailbox message by ID for the signed-in user. Off unless an administrator enables mail body retrieval. The body is untrusted tenant content and is capped in characters. Does not return HTML, attachments, or headers.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "message_id": { "type": "string", "minLength": 1, "maxLength": 512, "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$" }
                  },
                  "required": ["message_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["messageId", "contentType", "text", "characterCount", "truncated"],
                  "properties": {
                    "messageId": { "type": "string" },
                    "contentType": { "type": "string", "const": "text" },
                    "text": { "type": "string" },
                    "characterCount": { "type": "integer", "minimum": 0 },
                    "truncated": { "type": "boolean" }
                  },
                  "additionalProperties": false
                }
                """,
            RequiredDelegatedPermissions = ["Mail.ReadBasic"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            RequiresApproval = false,
            Risk = ToolRisk.High,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Restricted,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 30,
            ResourceArgument = "message_id",
            Provider = GraphProviderFamily,
            RequiresMailBodyEnabled = true,
            MaxOutputStringCharacters = MailBodySettings.MaxCharactersCeiling,
            ExampleArguments = """{"message_id":"msg-welcome-001"}""",
        },
        new ToolDefinition
        {
            Name = "m365_workiq_ask",
            Title = "Ask Work IQ",
            Description = "Asks Work IQ a question grounded in the signed-in user's Microsoft 365 data. The answer is untrusted tenant content. Delegated only, preview, off by default. Every call needs human approval because Work IQ's ask permission covers read and write access.",
            InputSchema = """
                {
                  "type": "object",
                  "required": ["question"],
                  "properties": {
                    "question": { "type": "string", "minLength": 1, "maxLength": 4000 }
                  },
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["response"],
                  "properties": {
                    "response": { "type": "string" },
                    "conversationId": { "type": ["string", "null"] }
                  },
                  "additionalProperties": false
                }
                """,
            RequiredDelegatedPermissions = ["WorkIQAgent.Ask"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [AuthenticationMode.WorkIqDelegated],
            Operation = ToolOperation.Write,
            Risk = ToolRisk.High,
            RequiresApproval = true,
            RateLimitCategory = "write",
            DataSensitivity = DataSensitivity.Restricted,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 60,
            Provider = WorkIqProviderFamily,
            RequiresWorkIqEnabled = true,
            ExampleArguments = """{"question":"What meetings do I have today?"}""",
        },
        new ToolDefinition
        {
            Name = "m365_workiq_retrieve",
            Title = "Retrieve Work IQ grounding",
            Description = "Returns Work IQ grounding results whose contentProtection is exactly allowed. Results are untrusted tenant content. Withheld items are counted, never returned. Delegated only, public preview, off by default.",
            InputSchema = """
                {
                  "type": "object",
                  "required": ["query"],
                  "properties": {
                    "query": { "type": "string", "minLength": 1, "maxLength": 4000 },
                    "strategy": { "type": "string", "enum": ["grounding", "copilot"] }
                  },
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["results", "withheldCount"],
                  "properties": {
                    "results": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "markdown"],
                        "properties": {
                          "id": { "type": "string" },
                          "markdown": { "type": "string" },
                          "webUrl": { "type": ["string", "null"] }
                        },
                        "additionalProperties": false
                      }
                    },
                    "withheldCount": { "type": "integer", "minimum": 0 }
                  },
                  "additionalProperties": false
                }
                """,
            RequiredDelegatedPermissions = ["WorkIQAgent.Ask"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [AuthenticationMode.WorkIqDelegated],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.High,
            RequiresApproval = false,
            RateLimitCategory = "search",
            DataSensitivity = DataSensitivity.Restricted,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 30,
            Provider = WorkIqProviderFamily,
            RequiresWorkIqEnabled = true,
            RequiresWorkIqRetrieveEnabled = true,
            ExampleArguments = """{"query":"Find the latest launch risks"}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_file_versions",
            Title = "List file version history",
            Description = "Lists version metadata for a OneDrive or SharePoint file without downloading version contents (AGW-SPO-008).",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "item_id": { "type": "string", "minLength": 1, "maxLength": 256, "pattern": "^[A-Za-z0-9_!.-]+$" },
                    "drive_id": { "type": "string", "minLength": 1, "maxLength": 256, "pattern": "^[A-Za-z0-9_!.-]+$" },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25 }
                  },
                  "required": ["item_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["itemId", "versions"],
                  "properties": {
                    "itemId": { "type": "string" },
                    "versions": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "lastModifiedDateTime"],
                        "properties": {
                          "id": { "type": "string" },
                          "lastModifiedDateTime": { "type": "string" },
                          "size": { "type": ["integer", "null"] },
                          "modifiedBy": { "type": ["string", "null"] }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Files.Read"],
            RequiredApplicationPermissions = ["Files.Read.All"],
            SupportedAuthenticationModes = [.. DelegatedAndApplicationModes],
            SupportsSitesSelected = true,
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Low,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Internal,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 15,
            ResourceArgument = "item_id",
            ExampleArguments = """{"item_id":"file-001","top":5}""",
        },
        new ToolDefinition
        {
            Name = "m365_create_mail_draft",
            Title = "Create mail draft",
            Description = "Creates a draft email message in the signed-in user's Drafts folder as a reversible alternative to sending email (AGW-TMO-003). Requires explicit human approval.",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "to": {
                      "type": "array",
                      "minItems": 1,
                      "maxItems": 20,
                      "items": { "type": "string", "format": "email", "maxLength": 254 }
                    },
                    "subject": { "type": "string", "minLength": 1, "maxLength": 255 },
                    "body": { "type": "string", "minLength": 1, "maxLength": 8000 }
                  },
                  "required": ["to", "subject", "body"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["id", "isDraft", "createdDateTime"],
                  "properties": {
                    "id": { "type": "string" },
                    "isDraft": { "type": "boolean" },
                    "webLink": { "type": ["string", "null"] },
                    "createdDateTime": { "type": "string" }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Mail.ReadWrite"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Write,
            Risk = ToolRisk.Medium,
            RequiresApproval = true,
            RateLimitCategory = "write",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.StructuredServiceMetadata,
            TimeoutSeconds = 15,
            ExampleArguments = """{"to":["alex@contoso.example"],"subject":"Draft update","body":"Please review before sending."}""",
        },
        new ToolDefinition
        {
            Name = "m365_list_chat_messages",
            Title = "List Teams chat messages",
            Description = "Lists recent messages in a Teams chat the signed-in user belongs to, returning bounded previews (AGW-TMO-008).",
            InputSchema = """
                {
                  "type": "object",
                  "properties": {
                    "chat_id": { "type": "string", "minLength": 1, "maxLength": 256, "pattern": "^[A-Za-z0-9_@.:-]+$" },
                    "top": { "type": "integer", "minimum": 1, "maximum": 25 }
                  },
                  "required": ["chat_id"],
                  "additionalProperties": false
                }
                """,
            OutputSchema = """
                {
                  "type": "object",
                  "required": ["chatId", "messages"],
                  "properties": {
                    "chatId": { "type": "string" },
                    "messages": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "required": ["id", "createdDateTime"],
                        "properties": {
                          "id": { "type": "string" },
                          "createdDateTime": { "type": "string" },
                          "from": { "type": ["string", "null"] },
                          "bodyPreview": { "type": "string" }
                        }
                      }
                    }
                  }
                }
                """,
            RequiredDelegatedPermissions = ["Chat.Read"],
            RequiredApplicationPermissions = [],
            SupportedAuthenticationModes = [.. DelegatedReadModes],
            Operation = ToolOperation.Read,
            Risk = ToolRisk.Medium,
            RequiresApproval = false,
            RateLimitCategory = "read",
            DataSensitivity = DataSensitivity.Confidential,
            Provider = GraphProviderFamily,
            ContentTrust = ToolContentTrust.UntrustedTenantContent,
            TimeoutSeconds = 15,
            ResourceArgument = "chat_id",
            ExampleArguments = """{"chat_id":"19:demo-chat@thread.v2","top":5}""",
        },
    ];

    private static readonly Dictionary<string, ToolDefinition> ByName =
        Definitions.ToDictionary(d => d.Name, StringComparer.Ordinal);

    public static IReadOnlyList<ToolDefinition> All => Definitions;

    public static bool TryGet(string name, out ToolDefinition definition) =>
        ByName.TryGetValue(name, out definition!);

    public static ToolDefinition Get(string name) =>
        ByName.TryGetValue(name, out var definition)
            ? definition
            : throw new KeyNotFoundException($"Unknown tool '{name}'.");

    public static IReadOnlyList<string> Names => Definitions.Select(d => d.Name).ToArray();

    public static IReadOnlySet<string> AllDelegatedPermissions =>
        Definitions.SelectMany(d => d.RequiredDelegatedPermissions).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlySet<string> AllApplicationPermissions =>
        Definitions.SelectMany(d => d.RequiredApplicationPermissions).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
