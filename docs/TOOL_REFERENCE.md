<!-- Generated from the tool catalogue by src/M365Gateway.Infrastructure/Tools/ToolReferenceRenderer.cs. Do not edit by hand. Regenerate with: M365_UPDATE_TOOL_REFERENCE=1 dotnet test M365AgentGateway.sln -c Release --filter ToolReferenceDocumentTests -->

# Tool reference

The gateway catalogue has 31 tools. Each entry states the access, approval, provider and schema settings the gateway enforces. This page describes them; it does not change them. Permission names are the delegated or application permissions a token must carry for the call.

## Summary

| Tool | Operation | Risk | Data sensitivity | Approval | Auth modes | Feature gate | Deprecated |
|---|---|---|---|---|---|---|---|
| `m365_user_profile` | Read | Low | Internal | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_search_files` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_search_sharepoint_files` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_get_file_metadata` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated, Application | none | No |
| `m365_list_sites` | Read | Low | Internal | No | MockDelegated, OnBehalfOf, Delegated, Application | none | No |
| `m365_get_site` | Read | Low | Internal | No | MockDelegated, OnBehalfOf, Delegated, Application | none | No |
| `m365_list_drives` | Read | Low | Internal | No | MockDelegated, OnBehalfOf, Delegated, Application | none | No |
| `m365_list_calendar_events` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_list_mail_metadata` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_get_message_metadata` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_send_email` | Write | High | Confidential | Always | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_post_teams_message` | Write | Medium | Confidential | Always | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_find_people` | Read | Low | Internal | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_list_joined_teams` | Read | Low | Internal | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_list_team_channels` | Read | Low | Internal | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_list_planner_tasks` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_list_sharepoint_lists` | Read | Low | Internal | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_list_sharepoint_list_items` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_get_free_busy` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_suggest_meeting_times` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_create_meeting` | Write | High | Confidential | Always | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_create_planner_task` | Write | Medium | Confidential | Always | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_list_my_groups` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_read_file_text` | Read | High | Restricted | No | MockDelegated, OnBehalfOf, Delegated | `Gateway:FileText:Enabled` | No |
| `m365_upload_text_file` | Write | High | Confidential | Always | MockDelegated, OnBehalfOf, Delegated | `Gateway:FileWrite:Enabled` | No |
| `m365_read_mail_body` | Read | High | Restricted | No | MockDelegated, OnBehalfOf, Delegated | `Gateway:MailBody:Enabled` | No |
| `m365_workiq_ask` | Write | High | Restricted | Always | WorkIqDelegated | none | No |
| `m365_workiq_retrieve` | Read | High | Restricted | No | WorkIqDelegated | none | No |
| `m365_list_file_versions` | Read | Low | Internal | No | MockDelegated, OnBehalfOf, Delegated, Application | none | No |
| `m365_create_mail_draft` | Write | Medium | Confidential | Always | MockDelegated, OnBehalfOf, Delegated | none | No |
| `m365_list_chat_messages` | Read | Medium | Confidential | No | MockDelegated, OnBehalfOf, Delegated | none | No |

## Tools

### `m365_user_profile`

**Get signed-in user profile**. Returns basic profile fields for the authenticated Microsoft 365 user. Delegated only; never substitutes an application identity.

- Operation: Read
- Risk: Low
- Data sensitivity: Internal
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 10 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `User.Read`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{}
```

Input schema:

```json
{
  "type": "object",
  "properties": {},
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "id",
    "displayName",
    "userPrincipalName"
  ],
  "properties": {
    "id": {
      "type": "string"
    },
    "displayName": {
      "type": "string"
    },
    "userPrincipalName": {
      "type": "string"
    },
    "mail": {
      "type": [
        "string",
        "null"
      ]
    },
    "jobTitle": {
      "type": [
        "string",
        "null"
      ]
    },
    "officeLocation": {
      "type": [
        "string",
        "null"
      ]
    },
    "tenantId": {
      "type": "string"
    }
  }
}
```

### `m365_search_files`

**Search OneDrive files**. Searches the signed-in user's OneDrive for files matching a short query and returns metadata only. Does not download file contents. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `search`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Files.Read`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "query": "quarterly",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "query": {
      "type": "string",
      "minLength": 1,
      "maxLength": 200
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "required": [
    "query"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "query",
    "count",
    "results"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "query": {
      "type": "string"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "results": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "name",
          "driveId",
          "isFolder"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "name": {
            "type": "string"
          },
          "driveId": {
            "type": "string"
          },
          "siteId": {
            "type": [
              "string",
              "null"
            ]
          },
          "webUrl": {
            "type": [
              "string",
              "null"
            ]
          },
          "size": {
            "type": [
              "integer",
              "null"
            ]
          },
          "lastModifiedDateTime": {
            "type": [
              "string",
              "null"
            ]
          },
          "isFolder": {
            "type": "boolean"
          },
          "mimeType": {
            "type": [
              "string",
              "null"
            ]
          }
        }
      }
    }
  }
}
```

### `m365_search_sharepoint_files`

**Search SharePoint and OneDrive files**. Searches the SharePoint document libraries and OneDrive items that the signed-in user can access, through Microsoft Search, and returns metadata only. Results are limited to what the user can already open. Does not download file contents. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `search`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Files.Read.All`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "query": "quarterly",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "query": {
      "type": "string",
      "minLength": 1,
      "maxLength": 200
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "required": [
    "query"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "query",
    "count",
    "results"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "query": {
      "type": "string"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "results": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "name",
          "driveId",
          "isFolder"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "name": {
            "type": "string"
          },
          "driveId": {
            "type": "string"
          },
          "siteId": {
            "type": [
              "string",
              "null"
            ]
          },
          "webUrl": {
            "type": [
              "string",
              "null"
            ]
          },
          "size": {
            "type": [
              "integer",
              "null"
            ]
          },
          "lastModifiedDateTime": {
            "type": [
              "string",
              "null"
            ]
          },
          "isFolder": {
            "type": "boolean"
          },
          "mimeType": {
            "type": [
              "string",
              "null"
            ]
          }
        }
      }
    }
  }
}
```

### `m365_get_file_metadata`

**Get file metadata**. Returns metadata for a single OneDrive or SharePoint drive item by drive and item ID. Never returns file content or download URLs.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 15 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Files.Read`
- Application permissions: `Files.Read.All`
- Auth modes: MockDelegated, OnBehalfOf, Delegated, Application
- Sites.Selected: supported
- Feature gate: none
- Resource argument: `drive_id`
- Constraints: `drive_id` (Identifier)

Example arguments:

```json
{
  "drive_id": "drv-contoso-finance",
  "item_id": "file-budget-fy26"
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "drive_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    },
    "item_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    }
  },
  "required": [
    "drive_id",
    "item_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "id",
    "name",
    "driveId",
    "isFolder"
  ],
  "properties": {
    "id": {
      "type": "string"
    },
    "name": {
      "type": "string"
    },
    "driveId": {
      "type": "string"
    },
    "siteId": {
      "type": [
        "string",
        "null"
      ]
    },
    "webUrl": {
      "type": [
        "string",
        "null"
      ]
    },
    "size": {
      "type": [
        "integer",
        "null"
      ]
    },
    "lastModifiedDateTime": {
      "type": [
        "string",
        "null"
      ]
    },
    "createdDateTime": {
      "type": [
        "string",
        "null"
      ]
    },
    "isFolder": {
      "type": "boolean"
    },
    "mimeType": {
      "type": [
        "string",
        "null"
      ]
    },
    "createdBy": {
      "type": [
        "string",
        "null"
      ]
    },
    "modifiedBy": {
      "type": [
        "string",
        "null"
      ]
    }
  }
}
```

### `m365_list_sites`

**List SharePoint sites**. Lists or searches SharePoint sites visible to the authenticated identity. Returns site metadata only. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Low
- Data sensitivity: Internal
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `search`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Sites.Read.All`
- Application permissions: `Sites.Read.All`
- Auth modes: MockDelegated, OnBehalfOf, Delegated, Application
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "query": "finance",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "query": {
      "type": "string",
      "minLength": 1,
      "maxLength": 200
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "sites"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "query": {
      "type": [
        "string",
        "null"
      ]
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "sites": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "name",
          "displayName"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "name": {
            "type": "string"
          },
          "displayName": {
            "type": "string"
          },
          "webUrl": {
            "type": [
              "string",
              "null"
            ]
          },
          "description": {
            "type": [
              "string",
              "null"
            ]
          }
        }
      }
    }
  }
}
```

### `m365_get_site`

**Get SharePoint site**. Returns metadata for one SharePoint site by site ID.

- Operation: Read
- Risk: Low
- Data sensitivity: Internal
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 15 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Sites.Read.All`
- Application permissions: `Sites.Read.All`
- Auth modes: MockDelegated, OnBehalfOf, Delegated, Application
- Sites.Selected: supported
- Feature gate: none
- Resource argument: `site_id`
- Constraints: `site_id` (Identifier)

Example arguments:

```json
{
  "site_id": "site-contoso-finance"
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "site_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    }
  },
  "required": [
    "site_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "id",
    "name",
    "displayName"
  ],
  "properties": {
    "id": {
      "type": "string"
    },
    "name": {
      "type": "string"
    },
    "displayName": {
      "type": "string"
    },
    "webUrl": {
      "type": [
        "string",
        "null"
      ]
    },
    "description": {
      "type": [
        "string",
        "null"
      ]
    }
  }
}
```

### `m365_list_drives`

**List site document libraries**. Lists the document libraries (drives) for a SharePoint site. Returns drive metadata only. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Low
- Data sensitivity: Internal
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 15 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Files.Read`
- Application permissions: `Files.Read.All`
- Auth modes: MockDelegated, OnBehalfOf, Delegated, Application
- Sites.Selected: supported
- Feature gate: none
- Resource argument: `site_id`
- Constraints: `site_id` (Identifier)

Example arguments:

```json
{
  "site_id": "site-contoso-finance",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "site_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "required": [
    "site_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "siteId",
    "count",
    "drives"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "siteId": {
      "type": "string"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "drives": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "name",
          "driveType"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "name": {
            "type": "string"
          },
          "driveType": {
            "type": "string"
          },
          "webUrl": {
            "type": [
              "string",
              "null"
            ]
          },
          "owner": {
            "type": [
              "string",
              "null"
            ]
          }
        }
      }
    }
  }
}
```

### `m365_list_calendar_events`

**List calendar events**. Lists calendar event metadata in a bounded UTC time range for the signed-in user. Does not retrieve event bodies or attachments. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 15 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Calendars.ReadBasic`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: `start` to `end` (DateSpan)

Example arguments:

```json
{
  "start": "2026-12-18T00:00:00Z",
  "end": "2026-12-25T00:00:00Z",
  "top": 10
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "start": {
      "type": "string",
      "format": "date-time"
    },
    "end": {
      "type": "string",
      "format": "date-time"
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "required": [
    "start",
    "end"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "start",
    "end",
    "count",
    "events"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "start": {
      "type": "string"
    },
    "end": {
      "type": "string"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "events": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "subject",
          "start",
          "end",
          "isAllDay",
          "isCancelled"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "subject": {
            "type": [
              "string",
              "null"
            ]
          },
          "start": {
            "type": "string"
          },
          "end": {
            "type": "string"
          },
          "isAllDay": {
            "type": "boolean"
          },
          "isCancelled": {
            "type": "boolean"
          },
          "isOnlineMeeting": {
            "type": "boolean"
          },
          "location": {
            "type": [
              "string",
              "null"
            ]
          },
          "organizerName": {
            "type": [
              "string",
              "null"
            ]
          }
        }
      }
    }
  }
}
```

### `m365_list_mail_metadata`

**List mail metadata**. Lists recent mailbox message metadata (sender, subject, timestamps) for the signed-in user. Never returns message bodies, previews, or attachments. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Mail.ReadBasic`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "top": 5,
  "unread_only": false
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    },
    "unread_only": {
      "type": "boolean",
      "default": false
    }
  },
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "messages"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "messages": {
      "type": "array",
      "items": {
        "$ref": "#/$defs/mailMetadata"
      }
    }
  },
  "$defs": {
    "mailMetadata": {
      "type": "object",
      "required": [
        "id",
        "isRead",
        "hasAttachments"
      ],
      "properties": {
        "id": {
          "type": "string"
        },
        "subject": {
          "type": [
            "string",
            "null"
          ]
        },
        "senderName": {
          "type": [
            "string",
            "null"
          ]
        },
        "senderAddress": {
          "type": [
            "string",
            "null"
          ]
        },
        "receivedDateTime": {
          "type": [
            "string",
            "null"
          ]
        },
        "isRead": {
          "type": "boolean"
        },
        "importance": {
          "type": [
            "string",
            "null"
          ]
        },
        "hasAttachments": {
          "type": "boolean"
        },
        "conversationId": {
          "type": [
            "string",
            "null"
          ]
        }
      }
    }
  }
}
```

### `m365_get_message_metadata`

**Get mail metadata**. Returns metadata for one mailbox message by ID for the signed-in user. Does not return body content, previews, or attachments.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 15 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Mail.ReadBasic`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: `message_id`
- Constraints: none

Example arguments:

```json
{
  "message_id": "msg-welcome-001"
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "message_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    }
  },
  "required": [
    "message_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "id",
    "isRead",
    "hasAttachments"
  ],
  "properties": {
    "id": {
      "type": "string"
    },
    "subject": {
      "type": [
        "string",
        "null"
      ]
    },
    "senderName": {
      "type": [
        "string",
        "null"
      ]
    },
    "senderAddress": {
      "type": [
        "string",
        "null"
      ]
    },
    "receivedDateTime": {
      "type": [
        "string",
        "null"
      ]
    },
    "isRead": {
      "type": "boolean"
    },
    "importance": {
      "type": [
        "string",
        "null"
      ]
    },
    "hasAttachments": {
      "type": "boolean"
    },
    "conversationId": {
      "type": [
        "string",
        "null"
      ]
    }
  }
}
```

### `m365_send_email`

**Send email (approval required)**. Sends a plain-text email from the signed-in user's mailbox. This is an irreversible write: every execution requires an unexpired, single-use human approval bound to the exact arguments. Application-only mode is not supported.

- Operation: Write
- Risk: High
- Data sensitivity: Confidential
- Requires approval: Always
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `write`
- Content trust: structured (source: service-metadata)
- Delegated permissions: `Mail.Send`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: `to` (Recipients)

Example arguments:

```json
{
  "to": [
    "alex.wilber@contoso.example"
  ],
  "subject": "Quarterly review follow-up",
  "body_text": "Synthetic demo message. Replace with approved content before any live use."
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "to": {
      "type": "array",
      "minItems": 1,
      "maxItems": 5,
      "items": {
        "type": "string",
        "format": "email",
        "maxLength": 254
      }
    },
    "subject": {
      "type": "string",
      "minLength": 1,
      "maxLength": 200
    },
    "body_text": {
      "type": "string",
      "minLength": 1,
      "maxLength": 5000
    }
  },
  "required": [
    "to",
    "subject",
    "body_text"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "accepted",
    "submittedAt"
  ],
  "properties": {
    "accepted": {
      "type": "boolean"
    },
    "messageId": {
      "type": [
        "string",
        "null"
      ]
    },
    "submittedAt": {
      "type": "string"
    }
  }
}
```

### `m365_post_teams_message`

**Post Teams channel message (approval required)**. Posts a plain-text message to a Microsoft Teams channel. Every execution requires an unexpired, single-use human approval bound to the exact arguments.

- Operation: Write
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: Always
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `write`
- Content trust: structured (source: service-metadata)
- Delegated permissions: `ChannelMessage.Send`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: `team_id`
- Constraints: `team_id` (Identifier); `channel_id` (Identifier)

Example arguments:

```json
{
  "team_id": "44444444-4444-4444-4444-444444444444",
  "channel_id": "19:general@thread.tacv2",
  "message_text": "Synthetic demo update for the finance team."
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "team_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 128,
      "pattern": "^[A-Za-z0-9_.:@+=/-]+$"
    },
    "channel_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 256,
      "pattern": "^[A-Za-z0-9_.:@+=/-]+$"
    },
    "message_text": {
      "type": "string",
      "minLength": 1,
      "maxLength": 4000
    }
  },
  "required": [
    "team_id",
    "channel_id",
    "message_text"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "accepted",
    "submittedAt"
  ],
  "properties": {
    "accepted": {
      "type": "boolean"
    },
    "messageId": {
      "type": [
        "string",
        "null"
      ]
    },
    "submittedAt": {
      "type": "string"
    }
  }
}
```

### `m365_find_people`

**Find people in the directory**. Finds people in the signed-in user's directory by display name and returns id, display name, mail and user principal name so an agent can resolve a recipient. Read-only. Matches the start of each word of a display name; email address lookup is not supported. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Low
- Data sensitivity: Internal
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `search`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `User.ReadBasic.All`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "query": "Alex",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "query": {
      "type": "string",
      "minLength": 1,
      "maxLength": 100,
      "pattern": "^[A-Za-z0-9 .'À-ɏ-]{1,100}$"
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "required": [
    "query"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "people"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "people": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "displayName"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "displayName": {
            "type": "string"
          },
          "mail": {
            "type": [
              "string",
              "null"
            ]
          },
          "userPrincipalName": {
            "type": [
              "string",
              "null"
            ]
          }
        }
      }
    }
  }
}
```

### `m365_list_joined_teams`

**List joined Teams**. Lists the Microsoft Teams the signed-in user is a direct member of, with id, display name and archived state. Returns at most 500 teams per list. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Low
- Data sensitivity: Internal
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Team.ReadBasic.All`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "teams"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "teams": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "displayName",
          "isArchived"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "displayName": {
            "type": "string"
          },
          "isArchived": {
            "type": "boolean"
          }
        }
      }
    }
  }
}
```

### `m365_list_team_channels`

**List channels of a Team**. Lists the channels of one Microsoft Teams team that the signed-in user can see, with id, display name, membership type and archived state. Use a returned channel id with m365_post_teams_message. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Low
- Data sensitivity: Internal
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Channel.ReadBasic.All`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: `team_id`
- Constraints: `team_id` (Identifier)

Example arguments:

```json
{
  "team_id": "44444444-4444-4444-4444-444444444444",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "team_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 64,
      "pattern": "^[A-Za-z0-9-]+$"
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "required": [
    "team_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "channels"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "channels": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "displayName",
          "isArchived"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "displayName": {
            "type": "string"
          },
          "membershipType": {
            "type": [
              "string",
              "null"
            ]
          },
          "isArchived": {
            "type": "boolean"
          }
        }
      }
    }
  }
}
```

### `m365_list_planner_tasks`

**List my Planner tasks**. Lists the Microsoft Planner tasks assigned to the signed-in user, with task ID, title, plan and bucket IDs, progress, priority and dates. Returns no task descriptions, checklists or assignees, and never changes a task. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Tasks.Read`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "tasks"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "tasks": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "hasDescription"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "title": {
            "type": [
              "string",
              "null"
            ]
          },
          "planId": {
            "type": [
              "string",
              "null"
            ]
          },
          "bucketId": {
            "type": [
              "string",
              "null"
            ]
          },
          "percentComplete": {
            "type": [
              "integer",
              "null"
            ]
          },
          "priority": {
            "type": [
              "integer",
              "null"
            ]
          },
          "startDateTime": {
            "type": [
              "string",
              "null"
            ]
          },
          "dueDateTime": {
            "type": [
              "string",
              "null"
            ]
          },
          "createdDateTime": {
            "type": [
              "string",
              "null"
            ]
          },
          "completedDateTime": {
            "type": [
              "string",
              "null"
            ]
          },
          "hasDescription": {
            "type": "boolean"
          }
        }
      }
    }
  }
}
```

### `m365_list_sharepoint_lists`

**List SharePoint lists**. Lists the document libraries and lists of one SharePoint site by site ID, with each list's ID, name, display name and web URL. Hidden and system lists are not returned. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Low
- Data sensitivity: Internal
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Sites.Read.All`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: `site_id`
- Constraints: `site_id` (Identifier)

Example arguments:

```json
{
  "site_id": "site-contoso-finance",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "site_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    },
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "required": [
    "site_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "lists"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "lists": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "name": {
            "type": [
              "string",
              "null"
            ]
          },
          "displayName": {
            "type": [
              "string",
              "null"
            ]
          },
          "webUrl": {
            "type": [
              "string",
              "null"
            ]
          }
        }
      }
    }
  }
}
```

### `m365_list_sharepoint_list_items`

**List SharePoint list items**. Lists the items of one SharePoint list by site ID and list ID. Each item returns its ID, web URL, dates and up to 25 scalar field values; each text value is cut at 256 characters. Hidden, system and internal fields, and fields whose value is an object or a list (people, lookups, attachments), are not returned. Field values are text written by people in the tenant and are untrusted. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Sites.Read.All`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: `site_id`
- Constraints: `site_id` (Identifier); `list_id` (Identifier)

Example arguments:

```json
{
  "site_id": "site-contoso-finance",
  "list_id": "9d1a0c3e-1111-4a4b-9a10-000000000001",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "site_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    },
    "list_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 64,
      "pattern": "^[A-Za-z0-9-]+$"
    },
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "required": [
    "site_id",
    "list_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "items"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "items": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "fieldsTruncated"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "webUrl": {
            "type": [
              "string",
              "null"
            ]
          },
          "createdDateTime": {
            "type": [
              "string",
              "null"
            ]
          },
          "lastModifiedDateTime": {
            "type": [
              "string",
              "null"
            ]
          },
          "fieldsTruncated": {
            "type": "boolean"
          },
          "fields": {
            "type": "object",
            "maxProperties": 25,
            "additionalProperties": {
              "type": [
                "string",
                "number",
                "boolean",
                "null"
              ],
              "maxLength": 256
            }
          }
        }
      }
    }
  }
}
```

### `m365_get_free_busy`

**Get free/busy for people**. Returns the free, busy, tentative and out-of-office time blocks of up to 10 email addresses within one UTC window of up to 14 days. Returns only each block's status and times: no subject, location, body or attendee details of any event. A schedule that cannot be read is reported as unavailable, never as free. Read only; it never creates or changes an event.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `read`
- Content trust: structured (source: service-metadata)
- Delegated permissions: `Calendars.ReadBasic`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: `addresses` (Recipients); `start` to `end` (DateSpan)

Example arguments:

```json
{
  "addresses": [
    "alex@contoso.example"
  ],
  "start": "2026-12-21T00:00:00Z",
  "end": "2026-12-22T00:00:00Z"
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "addresses": {
      "type": "array",
      "minItems": 1,
      "maxItems": 10,
      "items": {
        "type": "string",
        "minLength": 3,
        "maxLength": 254,
        "pattern": "^[^\\s@]+@[^\\s@]+$"
      }
    },
    "start": {
      "type": "string",
      "format": "date-time"
    },
    "end": {
      "type": "string",
      "format": "date-time"
    }
  },
  "required": [
    "addresses",
    "start",
    "end"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "schedules"
  ],
  "properties": {
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "schedules": {
      "type": "array",
      "maxItems": 10,
      "items": {
        "type": "object",
        "required": [
          "address",
          "status",
          "items",
          "itemsTruncated"
        ],
        "properties": {
          "address": {
            "type": "string",
            "maxLength": 254
          },
          "status": {
            "type": "string",
            "enum": [
              "ok",
              "unavailable"
            ]
          },
          "availabilityView": {
            "type": [
              "string",
              "null"
            ],
            "maxLength": 1000
          },
          "items": {
            "type": "array",
            "maxItems": 100,
            "items": {
              "type": "object",
              "required": [
                "status",
                "start",
                "end"
              ],
              "properties": {
                "status": {
                  "type": "string",
                  "maxLength": 32
                },
                "start": {
                  "type": "string"
                },
                "end": {
                  "type": "string"
                }
              }
            }
          },
          "itemsTruncated": {
            "type": "boolean"
          }
        }
      }
    }
  }
}
```

### `m365_suggest_meeting_times`

**Suggest meeting times**. Suggests up to 10 meeting times, within one UTC window of up to 14 days, that suit the given attendees, with each attendee's availability for each time. Returns only times, order, confidence and availability: no locations, reasons, subjects or event details. It only suggests times. It never creates a meeting, sends an invitation or changes a calendar.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `read`
- Content trust: structured (source: service-metadata)
- Delegated permissions: `Calendars.Read.Shared`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: `attendees` (Recipients); `start` to `end` (DateSpan)

Example arguments:

```json
{
  "attendees": [
    "alex@contoso.example"
  ],
  "start": "2026-12-21T00:00:00Z",
  "end": "2026-12-22T00:00:00Z",
  "duration_minutes": 30,
  "max_suggestions": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "attendees": {
      "type": "array",
      "minItems": 1,
      "maxItems": 10,
      "items": {
        "type": "string",
        "minLength": 3,
        "maxLength": 254,
        "pattern": "^[^\\s@]+@[^\\s@]+$"
      }
    },
    "start": {
      "type": "string",
      "format": "date-time"
    },
    "end": {
      "type": "string",
      "format": "date-time"
    },
    "duration_minutes": {
      "type": "integer",
      "minimum": 15,
      "maximum": 480,
      "default": 30
    },
    "max_suggestions": {
      "type": "integer",
      "minimum": 1,
      "maximum": 10,
      "default": 5
    }
  },
  "required": [
    "attendees",
    "start",
    "end"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "hasSuggestions",
    "suggestions"
  ],
  "properties": {
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "hasSuggestions": {
      "type": "boolean"
    },
    "suggestions": {
      "type": "array",
      "maxItems": 10,
      "items": {
        "type": "object",
        "required": [
          "order",
          "start",
          "end"
        ],
        "properties": {
          "order": {
            "type": [
              "integer",
              "null"
            ]
          },
          "confidence": {
            "type": [
              "number",
              "null"
            ]
          },
          "start": {
            "type": "string"
          },
          "end": {
            "type": "string"
          },
          "organizerAvailability": {
            "type": [
              "string",
              "null"
            ],
            "maxLength": 32
          },
          "attendeeAvailability": {
            "type": "array",
            "maxItems": 10,
            "items": {
              "type": "object",
              "required": [
                "address",
                "availability"
              ],
              "properties": {
                "address": {
                  "type": "string",
                  "maxLength": 254
                },
                "availability": {
                  "type": [
                    "string",
                    "null"
                  ],
                  "maxLength": 32
                }
              }
            }
          }
        }
      }
    }
  }
}
```

### `m365_create_meeting`

**Create calendar meeting (approval required)**. Creates a calendar event with 1 to 10 attendees in the signed-in user's default calendar, and Microsoft 365 sends an invitation to every attendee. No online meeting is created. The body is plain text only. Both times must carry an explicit UTC offset, and the meeting lasts 15 minutes to 24 hours. Every execution requires an unexpired, single-use human approval bound to the exact arguments. Delegated only; application-only mode is not supported.

- Operation: Write
- Risk: High
- Data sensitivity: Confidential
- Requires approval: Always
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `write`
- Content trust: structured (source: service-metadata)
- Delegated permissions: `Calendars.ReadWrite`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: `attendees` (Recipients)

Example arguments:

```json
{
  "subject": "Synthetic planning meeting",
  "attendees": [
    "alex.wilber@contoso.example"
  ],
  "start": "2027-01-10T09:00:00Z",
  "end": "2027-01-10T09:30:00Z",
  "body_text": "Synthetic agenda. Replace with approved content before any live use."
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "subject": {
      "type": "string",
      "minLength": 1,
      "maxLength": 200
    },
    "attendees": {
      "type": "array",
      "minItems": 1,
      "maxItems": 10,
      "items": {
        "type": "string",
        "format": "email",
        "maxLength": 254,
        "pattern": "^[^\\s@]+@[^\\s@]+$"
      }
    },
    "start": {
      "type": "string",
      "format": "date-time"
    },
    "end": {
      "type": "string",
      "format": "date-time"
    },
    "body_text": {
      "type": "string",
      "minLength": 1,
      "maxLength": 5000
    }
  },
  "required": [
    "subject",
    "attendees",
    "start",
    "end"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "accepted",
    "submittedAt"
  ],
  "properties": {
    "accepted": {
      "type": "boolean"
    },
    "eventId": {
      "type": [
        "string",
        "null"
      ]
    },
    "submittedAt": {
      "type": "string"
    }
  }
}
```

### `m365_create_planner_task`

**Create Planner task (approval required)**. Creates one task in an existing Planner plan; Microsoft Graph decides whether the signed-in user may add tasks to that plan. The task is created unassigned, so no assignment notifies anyone. An optional bucket and an optional due date in UTC may be given. Every execution requires an unexpired, single-use human approval bound to the exact arguments. Delegated only; application-only mode is not supported.

- Operation: Write
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: Always
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `write`
- Content trust: structured (source: service-metadata)
- Delegated permissions: `Tasks.ReadWrite`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: `plan_id`
- Constraints: `plan_id` (Identifier)

Example arguments:

```json
{
  "plan_id": "plan-synthetic-1",
  "bucket_id": "bucket-synthetic-1",
  "title": "Synthetic follow-up task",
  "due_date": "2027-01-30T17:00:00Z"
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "plan_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 64,
      "pattern": "^[A-Za-z0-9_-]{1,64}$"
    },
    "bucket_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 64,
      "pattern": "^[A-Za-z0-9_-]{1,64}$"
    },
    "title": {
      "type": "string",
      "minLength": 1,
      "maxLength": 200
    },
    "due_date": {
      "type": "string",
      "format": "date-time"
    }
  },
  "required": [
    "plan_id",
    "title"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "accepted",
    "submittedAt"
  ],
  "properties": {
    "accepted": {
      "type": "boolean"
    },
    "taskId": {
      "type": [
        "string",
        "null"
      ]
    },
    "submittedAt": {
      "type": "string"
    }
  }
}
```

### `m365_list_my_groups`

**List my groups**. Lists the groups the signed-in user is a direct member of, with id, display name and mail and security flags. Only group entries are returned. Names and flags may be null when Microsoft Graph does not return them. Returns at most 25 groups per page and at most 500 directory objects per list. Pass nextCursor back as cursor to read the next page; a cursor is bound to this exact call and expires after 15 minutes.

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 20 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `GroupMember.Read.All`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "cursor": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8192
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25,
      "default": 10
    }
  },
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "count",
    "groups"
  ],
  "properties": {
    "nextCursor": {
      "type": [
        "string",
        "null"
      ],
      "maxLength": 8192
    },
    "hasMore": {
      "type": "boolean"
    },
    "count": {
      "type": "integer",
      "minimum": 0
    },
    "groups": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "displayName": {
            "type": [
              "string",
              "null"
            ]
          },
          "mailEnabled": {
            "type": [
              "boolean",
              "null"
            ]
          },
          "securityEnabled": {
            "type": [
              "boolean",
              "null"
            ]
          }
        }
      }
    }
  }
}
```

### `m365_read_file_text`

**Read plain-text file content**. Returns the text of one plain-text OneDrive or SharePoint file (text/plain, text/csv, text/markdown or application/json). Delegated only. Off unless an administrator enables file text. The file's sensitivity label is checked first and the read is refused when a blocked label applies or the label cannot be determined. At most the configured character limit is returned, with truncated set when the text was cut. The text is untrusted tenant content. The tool never returns a download URL and never asks for approval.

- Operation: Read
- Risk: High
- Data sensitivity: Restricted
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 30 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Files.Read`, `Files.Read.All`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: `Gateway:FileText:Enabled`
- Resource argument: `drive_id`
- Constraints: `drive_id` (Identifier)
- Maximum output string characters: 65536

Example arguments:

```json
{
  "drive_id": "drv-contoso-finance",
  "item_id": "file-notes-fy26"
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "drive_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    },
    "item_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    }
  },
  "required": [
    "drive_id",
    "item_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "driveId",
    "itemId",
    "name",
    "mimeType",
    "byteCount",
    "characterCount",
    "truncated",
    "labelCheck",
    "text"
  ],
  "properties": {
    "driveId": {
      "type": "string"
    },
    "itemId": {
      "type": "string"
    },
    "name": {
      "type": "string"
    },
    "mimeType": {
      "type": "string"
    },
    "byteCount": {
      "type": "integer",
      "minimum": 0
    },
    "characterCount": {
      "type": "integer",
      "minimum": 0,
      "maximum": 65536
    },
    "truncated": {
      "type": "boolean"
    },
    "labelCheck": {
      "type": "string",
      "enum": [
        "passed",
        "not_enforced"
      ]
    },
    "text": {
      "type": "string",
      "maxLength": 65536
    }
  }
}
```

### `m365_upload_text_file`

**Upload text file (approval required)**. Creates one new plain-text file in an existing OneDrive or SharePoint folder, with the given name (.txt, .md, .csv or .json) and text. It never replaces or renames an existing file: a name that is already taken is refused. Every execution requires an unexpired, single-use human approval bound to the exact arguments. Off unless an administrator enables file upload; no default agent or policy assigns it. Delegated only; application-only mode is not supported.

- Operation: Write
- Risk: High
- Data sensitivity: Confidential
- Requires approval: Always
- Provider: `microsoftGraph`, version 1.0.0, timeout 30 s
- Rate limit category: `write`
- Content trust: structured (source: service-metadata)
- Delegated permissions: `Files.ReadWrite`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: `Gateway:FileWrite:Enabled`
- Resource argument: `drive_id`
- Constraints: `drive_id` (Identifier)

Example arguments:

```json
{
  "drive_id": "drv-synthetic-1",
  "parent_id": "fld-synthetic-1",
  "file_name": "synthetic-notes.txt",
  "content_text": "Synthetic text. Replace with approved content before any live use."
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "drive_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_!=+,-]+$"
    },
    "parent_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_!=+,-]+$"
    },
    "file_name": {
      "type": "string",
      "maxLength": 120,
      "pattern": "^[A-Za-z0-9][A-Za-z0-9 _-]{0,111}\\.(txt|md|csv|json)$"
    },
    "content_text": {
      "type": "string",
      "minLength": 1,
      "maxLength": 262144
    }
  },
  "required": [
    "drive_id",
    "parent_id",
    "file_name",
    "content_text"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "accepted",
    "itemId",
    "byteCount",
    "submittedAt"
  ],
  "properties": {
    "accepted": {
      "type": "boolean"
    },
    "itemId": {
      "type": "string"
    },
    "byteCount": {
      "type": "integer",
      "minimum": 1
    },
    "submittedAt": {
      "type": "string"
    }
  }
}
```

### `m365_read_mail_body`

**Read mail body (plain text)**. Returns the plain-text body of one mailbox message by ID for the signed-in user. Off unless an administrator enables mail body retrieval. The body is untrusted tenant content and is capped in characters. Does not return HTML, attachments, or headers.

- Operation: Read
- Risk: High
- Data sensitivity: Restricted
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 30 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Mail.ReadBasic`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: `Gateway:MailBody:Enabled`
- Resource argument: `message_id`
- Constraints: none
- Maximum output string characters: 20000

Example arguments:

```json
{
  "message_id": "msg-welcome-001"
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "message_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 512,
      "pattern": "^[A-Za-z0-9_,.:!@+=/-]+$"
    }
  },
  "required": [
    "message_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "messageId",
    "contentType",
    "text",
    "characterCount",
    "truncated"
  ],
  "properties": {
    "messageId": {
      "type": "string"
    },
    "contentType": {
      "type": "string",
      "const": "text"
    },
    "text": {
      "type": "string"
    },
    "characterCount": {
      "type": "integer",
      "minimum": 0
    },
    "truncated": {
      "type": "boolean"
    }
  },
  "additionalProperties": false
}
```

### `m365_workiq_ask`

**Ask Work IQ**. Asks Work IQ a question grounded in the signed-in user's Microsoft 365 data. The answer is untrusted tenant content. Delegated only, preview, off by default. Every call needs human approval because Work IQ's ask permission covers read and write access.

- Operation: Write
- Risk: High
- Data sensitivity: Restricted
- Requires approval: Always
- Provider: `workIq`, version 1.0.0, timeout 60 s
- Rate limit category: `write`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `WorkIQAgent.Ask`
- Application permissions: none
- Auth modes: WorkIqDelegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "question": "What meetings do I have today?"
}
```

Input schema:

```json
{
  "type": "object",
  "required": [
    "question"
  ],
  "properties": {
    "question": {
      "type": "string",
      "minLength": 1,
      "maxLength": 4000
    }
  },
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "response"
  ],
  "properties": {
    "response": {
      "type": "string"
    },
    "conversationId": {
      "type": [
        "string",
        "null"
      ]
    }
  },
  "additionalProperties": false
}
```

### `m365_workiq_retrieve`

**Retrieve Work IQ grounding**. Returns Work IQ grounding results whose contentProtection is exactly allowed. Results are untrusted tenant content. Withheld items are counted, never returned. Delegated only, public preview, off by default.

- Operation: Read
- Risk: High
- Data sensitivity: Restricted
- Requires approval: No
- Provider: `workIq`, version 1.0.0, timeout 30 s
- Rate limit category: `search`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `WorkIQAgent.Ask`
- Application permissions: none
- Auth modes: WorkIqDelegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "query": "Find the latest launch risks"
}
```

Input schema:

```json
{
  "type": "object",
  "required": [
    "query"
  ],
  "properties": {
    "query": {
      "type": "string",
      "minLength": 1,
      "maxLength": 4000
    },
    "strategy": {
      "type": "string",
      "enum": [
        "grounding",
        "copilot"
      ]
    }
  },
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "results",
    "withheldCount"
  ],
  "properties": {
    "results": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "markdown"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "markdown": {
            "type": "string"
          },
          "webUrl": {
            "type": [
              "string",
              "null"
            ]
          }
        },
        "additionalProperties": false
      }
    },
    "withheldCount": {
      "type": "integer",
      "minimum": 0
    }
  },
  "additionalProperties": false
}
```

### `m365_list_file_versions`

**List file version history**. Lists version metadata for a OneDrive or SharePoint file without downloading version contents (AGW-SPO-008).

- Operation: Read
- Risk: Low
- Data sensitivity: Internal
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 15 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Files.Read`
- Application permissions: `Files.Read.All`
- Auth modes: MockDelegated, OnBehalfOf, Delegated, Application
- Sites.Selected: supported
- Feature gate: none
- Resource argument: `item_id`
- Constraints: none

Example arguments:

```json
{
  "item_id": "file-001",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "item_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 256,
      "pattern": "^[A-Za-z0-9_!.-]+$"
    },
    "drive_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 256,
      "pattern": "^[A-Za-z0-9_!.-]+$"
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25
    }
  },
  "required": [
    "item_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "itemId",
    "versions"
  ],
  "properties": {
    "itemId": {
      "type": "string"
    },
    "versions": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "lastModifiedDateTime"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "lastModifiedDateTime": {
            "type": "string"
          },
          "size": {
            "type": [
              "integer",
              "null"
            ]
          },
          "modifiedBy": {
            "type": [
              "string",
              "null"
            ]
          }
        }
      }
    }
  }
}
```

### `m365_create_mail_draft`

**Create mail draft**. Creates a draft email message in the signed-in user's Drafts folder as a reversible alternative to sending email (AGW-TMO-003). Requires explicit human approval.

- Operation: Write
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: Always
- Provider: `microsoftGraph`, version 1.0.0, timeout 15 s
- Rate limit category: `write`
- Content trust: structured (source: service-metadata)
- Delegated permissions: `Mail.ReadWrite`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: none
- Constraints: none

Example arguments:

```json
{
  "to": [
    "alex@contoso.example"
  ],
  "subject": "Draft update",
  "body": "Please review before sending."
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "to": {
      "type": "array",
      "minItems": 1,
      "maxItems": 20,
      "items": {
        "type": "string",
        "format": "email",
        "maxLength": 254
      }
    },
    "subject": {
      "type": "string",
      "minLength": 1,
      "maxLength": 255
    },
    "body": {
      "type": "string",
      "minLength": 1,
      "maxLength": 8000
    }
  },
  "required": [
    "to",
    "subject",
    "body"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "id",
    "isDraft",
    "createdDateTime"
  ],
  "properties": {
    "id": {
      "type": "string"
    },
    "isDraft": {
      "type": "boolean"
    },
    "webLink": {
      "type": [
        "string",
        "null"
      ]
    },
    "createdDateTime": {
      "type": "string"
    }
  }
}
```

### `m365_list_chat_messages`

**List Teams chat messages**. Lists recent messages in a Teams chat the signed-in user belongs to, returning bounded previews (AGW-TMO-008).

- Operation: Read
- Risk: Medium
- Data sensitivity: Confidential
- Requires approval: No
- Provider: `microsoftGraph`, version 1.0.0, timeout 15 s
- Rate limit category: `read`
- Content trust: untrusted (source: tenant-content)
- Delegated permissions: `Chat.Read`
- Application permissions: none
- Auth modes: MockDelegated, OnBehalfOf, Delegated
- Sites.Selected: not supported
- Feature gate: none
- Resource argument: `chat_id`
- Constraints: none

Example arguments:

```json
{
  "chat_id": "19:demo-chat@thread.v2",
  "top": 5
}
```

Input schema:

```json
{
  "type": "object",
  "properties": {
    "chat_id": {
      "type": "string",
      "minLength": 1,
      "maxLength": 256,
      "pattern": "^[A-Za-z0-9_@.:-]+$"
    },
    "top": {
      "type": "integer",
      "minimum": 1,
      "maximum": 25
    }
  },
  "required": [
    "chat_id"
  ],
  "additionalProperties": false
}
```

Output schema:

```json
{
  "type": "object",
  "required": [
    "chatId",
    "messages"
  ],
  "properties": {
    "chatId": {
      "type": "string"
    },
    "messages": {
      "type": "array",
      "items": {
        "type": "object",
        "required": [
          "id",
          "createdDateTime"
        ],
        "properties": {
          "id": {
            "type": "string"
          },
          "createdDateTime": {
            "type": "string"
          },
          "from": {
            "type": [
              "string",
              "null"
            ]
          },
          "bodyPreview": {
            "type": "string"
          }
        }
      }
    }
  }
}
```

