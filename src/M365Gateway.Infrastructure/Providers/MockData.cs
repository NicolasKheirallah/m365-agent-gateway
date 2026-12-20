using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Providers;

internal static class MockData
{
    internal sealed record MockSite(string Id, string Name, string DisplayName, string WebUrl, string Description);
    internal sealed record MockDrive(string Id, string Name, string DriveType, string WebUrl, string Owner, string SiteId);

    internal sealed record MockFile(
        string Id, string Name, string DriveId, string SiteId, string WebUrl, long Size,
        DateTimeOffset CreatedDateTime, DateTimeOffset LastModifiedDateTime, bool IsFolder,
        string? MimeType, string CreatedBy, string ModifiedBy, string[] Keywords);

    internal sealed record MockMessage(
        string Id, string Subject, string SenderName, string SenderAddress, DateTimeOffset ReceivedDateTime,
        bool IsRead, string Importance, bool HasAttachments, string ConversationId);

    internal sealed record Dataset(
        string TenantId, string Prefix, MockUser User, List<MockSite> Sites, List<MockDrive> Drives,
        List<MockFile> Files, List<MockMessage> Messages);

    internal sealed record MockPerson(string Id, string DisplayName, string Mail, string UserPrincipalName);
    internal sealed record MockChannel(string Id, string DisplayName, string MembershipType, bool IsArchived);
    internal sealed record MockTeam(string Id, string DisplayName, bool IsArchived, MockChannel[] Channels);
    internal sealed record MockPlannerTask(
        string Id, string Title, string PlanId, string BucketId, int PercentComplete, int Priority,
        DateTimeOffset? StartDateTime, DateTimeOffset? DueDateTime, DateTimeOffset CreatedDateTime,
        DateTimeOffset? CompletedDateTime, bool HasDescription);

    internal sealed record MockSharePointList(string Id, string Name, string DisplayName, string WebUrl);
    internal sealed record MockListItem(string Id, string WebUrl, DateTimeOffset CreatedDateTime, DateTimeOffset LastModifiedDateTime, IReadOnlyDictionary<string, object?> Fields);

    /// <summary>Synthetic SharePoint lists per site. Contoso's finance site has two lists and engineering has one; other tenants get one list.</summary>
    public static MockSharePointList[] SharePointLists(Dataset data, string siteId)
    {
        if (!string.Equals(data.TenantId, ToolCatalog.MockTenantId, StringComparison.OrdinalIgnoreCase))
        {
            return [new MockSharePointList($"list-{data.Prefix}-actions", "actions", "Action items", $"https://{data.Prefix}.sharepoint.example/sites/ops/Lists/actions")];
        }

        return siteId switch
        {
            "site-contoso-finance" =>
            [
                new MockSharePointList("9d1a0c3e-1111-4a4b-9a10-000000000001", "Vendors", "Vendors", "https://contoso.sharepoint.example/sites/finance/Lists/Vendors"),
                new MockSharePointList("9d1a0c3e-1111-4a4b-9a10-000000000002", "Budget requests", "Budget requests", "https://contoso.sharepoint.example/sites/finance/Lists/Budget%20requests"),
            ],
            "site-contoso-engineering" =>
            [
                new MockSharePointList("9d1a0c3e-2222-4a4b-9a10-000000000001", "Risks", "Risks", "https://contoso.sharepoint.example/sites/engineering/Lists/Risks"),
            ],
            _ => [],
        };
    }

    /// <summary>
    /// Synthetic items per list. The field names mirror SharePoint built-in and internal columns, including people-valued
    /// and <c>_</c>-prefixed fields, so the synthetic path exercises the same projection as the Graph path.
    /// </summary>
    public static MockListItem[] SharePointListItems(Dataset data, string siteId, string listId)
    {
        var created = new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);
        var modified = created.AddDays(1);
        if (!string.Equals(data.TenantId, ToolCatalog.MockTenantId, StringComparison.OrdinalIgnoreCase))
        {
            return listId == $"list-{data.Prefix}-actions"
                ? [new MockListItem($"action-{data.Prefix}-1", $"https://{data.Prefix}.sharepoint.example/sites/ops/Lists/actions/DispForm.aspx?ID=1", created, modified, new Dictionary<string, object?> { ["Title"] = $"Onboard the {data.Prefix} tenant", ["_UIVersionString"] = "1.0" })]
                : [];
        }

        return (siteId, listId) switch
        {
            ("site-contoso-finance", "9d1a0c3e-1111-4a4b-9a10-000000000001") =>
            [
                new MockListItem("1", "https://contoso.sharepoint.example/sites/finance/Lists/Vendors/DispForm.aspx?ID=1", created, modified, new Dictionary<string, object?>
                {
                    ["id"] = "1",
                    ["Title"] = "Northwind Traders",
                    ["Country"] = "Netherlands",
                    ["Spend"] = 128500,
                    ["Approved"] = true,
                    ["Notes"] = "Renewal due in Q1",
                    ["Author"] = new Dictionary<string, object?> { ["email"] = "owner@contoso.example" },
                    ["Tags"] = new[] { "finance", "vendor" },
                    ["ContentType"] = "Item",
                    ["_UIVersionString"] = "3.0",
                }),
                new MockListItem("2", "https://contoso.sharepoint.example/sites/finance/Lists/Vendors/DispForm.aspx?ID=2", created, modified, new Dictionary<string, object?>
                {
                    ["id"] = "2",
                    ["Title"] = "Fabrikam Logistics",
                    ["Country"] = "Germany",
                    ["Spend"] = 64200,
                    ["Approved"] = false,
                    ["Notes"] = null,
                    ["Author"] = new Dictionary<string, object?> { ["email"] = "buyer@contoso.example" },
                    ["ContentType"] = "Item",
                    ["_UIVersionString"] = "1.0",
                }),
            ],
            ("site-contoso-finance", "9d1a0c3e-1111-4a4b-9a10-000000000002") =>
            [
                new MockListItem("3", "https://contoso.sharepoint.example/sites/finance/Lists/Budget%20requests/DispForm.aspx?ID=3", created, modified, new Dictionary<string, object?>
                {
                    ["id"] = "3",
                    ["Title"] = "Q1 contractor budget",
                    ["Amount"] = 42000,
                    ["Status"] = "Submitted",
                    ["Author"] = new Dictionary<string, object?> { ["email"] = "requester@contoso.example" },
                }),
            ],
            ("site-contoso-engineering", "9d1a0c3e-2222-4a4b-9a10-000000000001") =>
            [
                new MockListItem("4", "https://contoso.sharepoint.example/sites/engineering/Lists/Risks/DispForm.aspx?ID=4", created, modified, new Dictionary<string, object?>
                {
                    ["id"] = "4",
                    ["Title"] = "Vendor lock-in on a shared service",
                    ["Severity"] = "High",
                    ["Author"] = new Dictionary<string, object?> { ["email"] = "architect@contoso.example" },
                }),
            ],
            _ => [],
        };
    }

    /// <summary>Synthetic Planner tasks for the signed-in user. Contoso has a small planning board; other tenants get one task.</summary>
    public static MockPlannerTask[] PlannerTasks(Dataset data)
    {
        if (!string.Equals(data.TenantId, ToolCatalog.MockTenantId, StringComparison.OrdinalIgnoreCase))
        {
            return [new MockPlannerTask($"task-{data.Prefix}-onboarding", $"Onboard the {data.Prefix} tenant", $"plan-{data.Prefix}", $"bucket-{data.Prefix}-todo", 0, 5, null, new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), null, false)];
        }

        var created = new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);
        return
        [
            new MockPlannerTask("task-budget-review", "Prepare the FY26 budget review", "plan-finance-planning", "bucket-finance-todo", 50, 3, created.AddDays(2), new DateTimeOffset(2026, 12, 30, 17, 0, 0, TimeSpan.Zero), created, null, true),
            new MockPlannerTask("task-board-pack", "Assemble the board pack", "plan-finance-planning", "bucket-finance-doing", 20, 5, null, new DateTimeOffset(2027, 1, 8, 17, 0, 0, TimeSpan.Zero), created, null, false),
            new MockPlannerTask("task-audit-trail", "Confirm the audit trail retention", "plan-engineering-guild", "bucket-guild-done", 100, 7, created, created.AddDays(3), created, created.AddDays(4), false),
        ];
    }


    /// <summary>Synthetic directory for the people lookup. Contoso has named colleagues; other tenants get the signed-in user and one colleague.</summary>
    public static MockPerson[] People(Dataset data)
    {
        var self = new MockPerson(data.User.Id, data.User.DisplayName, data.User.Mail, data.User.UserPrincipalName);
        if (!string.Equals(data.TenantId, ToolCatalog.MockTenantId, StringComparison.OrdinalIgnoreCase))
        {
            return [self, new MockPerson($"person-{data.Prefix}-colleague", $"Synthetic Colleague {data.Prefix}", $"colleague@{data.Prefix}.example", $"colleague@{data.Prefix}.example")];
        }

        return
        [
            self,
            new MockPerson("55555555-5555-5555-5555-555555555501", "Alex Wilber", "alex.wilber@contoso.example", "alex.wilber@contoso.example"),
            new MockPerson("55555555-5555-5555-5555-555555555502", "Megan Bowen", "megan.bowen@contoso.example", "megan.bowen@contoso.example"),
            new MockPerson("55555555-5555-5555-5555-555555555503", "Miriam Graham", "miriam.graham@contoso.example", "miriam.graham@contoso.example"),
            new MockPerson("55555555-5555-5555-5555-555555555504", "Ivan Petrov", "ivan.petrov@contoso.example", "ivan.petrov@contoso.example"),
        ];
    }

    /// <summary>Synthetic teams the signed-in user belongs to, with their channels. Other tenants get one team.</summary>
    public static MockTeam[] Teams(Dataset data)
    {
        if (!string.Equals(data.TenantId, ToolCatalog.MockTenantId, StringComparison.OrdinalIgnoreCase))
        {
            return [new MockTeam($"team-{data.Prefix}-ops", $"Operations ({data.Prefix})", false, [new MockChannel($"19:general-{data.Prefix}@thread.tacv2", "General", "standard", false)])];
        }

        return
        [
            new MockTeam("44444444-4444-4444-4444-444444444444", "Finance Planning", false,
            [
                new MockChannel("19:general@thread.tacv2", "General", "standard", false),
                new MockChannel("19:boardpack@thread.tacv2", "Board Pack", "standard", false),
                new MockChannel("19:treasury@thread.tacv2", "Treasury", "private", false),
            ]),
            new MockTeam("66666666-6666-6666-6666-666666666666", "Engineering Guild", true,
            [
                new MockChannel("19:guild@thread.tacv2", "Guild Questions", "standard", false),
            ]),
        ];
    }

    public static Dataset Build(string tenantId, DateTimeOffset now)
    {
        var user = MockIdentity.ResolveUser(tenantId);
        if (string.Equals(tenantId, ToolCatalog.MockTenantId, StringComparison.OrdinalIgnoreCase))
        {
            return Contoso(tenantId, user);
        }

        var prefix = MockIdentity.TenantPrefix(tenantId);
        var financeSite = new MockSite($"site-{prefix}-finance", $"{prefix}-finance", $"Finance ({prefix})", $"https://{prefix}.sharepoint.example/sites/finance", "Synthetic finance workspace.");
        var opsSite = new MockSite($"site-{prefix}-ops", $"{prefix}-ops", $"Operations ({prefix})", $"https://{prefix}.sharepoint.example/sites/ops", "Synthetic operations workspace.");
        var financeDrive = new MockDrive($"drv-{prefix}-finance", "Finance Documents", "documentLibrary", $"{financeSite.WebUrl}/Shared%20Documents", "Finance Team", financeSite.Id);
        var opsDrive = new MockDrive($"drv-{prefix}-ops", "Operations Documents", "documentLibrary", $"{opsSite.WebUrl}/Shared%20Documents", "Operations Team", opsSite.Id);
        var modified = now.AddDays(-3);
        return new Dataset(
            tenantId,
            prefix,
            user,
            [financeSite, opsSite],
            [financeDrive, opsDrive],
            [
                new MockFile($"file-{prefix}-forecast", "Annual Forecast.xlsx", financeDrive.Id, financeSite.Id, $"{financeDrive.WebUrl}/Annual%20Forecast.xlsx", 28100, modified.AddDays(-10), modified, false, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", user.DisplayName, user.DisplayName, ["forecast", "budget", "finance"]),
                new MockFile($"file-{prefix}-runbook", "Operations Runbook.pdf", opsDrive.Id, opsSite.Id, $"{opsDrive.WebUrl}/Operations%20Runbook.pdf", 51200, modified.AddDays(-20), modified.AddDays(-1), false, "application/pdf", user.DisplayName, user.DisplayName, ["runbook", "operations"]),
            ],
            [
                new MockMessage($"msg-{prefix}-001", "Welcome to your synthetic workspace", "Synthetic Sender", $"sender@{prefix}.example", now.AddHours(-5), false, "normal", false, $"conv-{prefix}-001"),
                new MockMessage($"msg-{prefix}-002", "Monthly operations summary", "Synthetic Operations", $"ops@{prefix}.example", now.AddDays(-1), true, "normal", true, $"conv-{prefix}-002"),
            ]);
    }

    private static Dataset Contoso(string tenantId, MockUser user)
    {
        var t = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        var financeSite = new MockSite("site-contoso-finance", "finance", "Finance", "https://contoso.sharepoint.example/sites/finance", "Finance planning, reporting and treasury.");
        var engineeringSite = new MockSite("site-contoso-engineering", "engineering", "Engineering", "https://contoso.sharepoint.example/sites/engineering", "Platform engineering and architecture.");
        var hrSite = new MockSite("site-contoso-hr", "hr", "Human Resources", "https://contoso.sharepoint.example/sites/hr", "People programs and policies.");
        var financeDrive = new MockDrive("drv-contoso-finance", "Finance Documents", "documentLibrary", "https://contoso.sharepoint.example/sites/finance/Shared%20Documents", "Finance Team", financeSite.Id);
        var engineeringDrive = new MockDrive("drv-contoso-engineering", "Engineering Docs", "documentLibrary", "https://contoso.sharepoint.example/sites/engineering/Shared%20Documents", "Engineering Team", engineeringSite.Id);
        var hrDrive = new MockDrive("drv-contoso-hr", "HR Documents", "documentLibrary", "https://contoso.sharepoint.example/sites/hr/Shared%20Documents", "People Team", hrSite.Id);
        return new Dataset(
            tenantId,
            "contoso",
            user,
            [financeSite, engineeringSite, hrSite],
            [financeDrive, engineeringDrive, hrDrive],
            [
                new MockFile("file-budget-fy26", "FY26 Budget.xlsx", financeDrive.Id, financeSite.Id, "https://contoso.sharepoint.example/sites/finance/Shared%20Documents/FY26%20Budget.xlsx", 48213, t.AddDays(-40), t.AddDays(-2).AddHours(9).AddMinutes(30), false, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Adele Vance", "Adele Vance", ["budget", "finance", "fy26"]),
                new MockFile("file-quarterly-review", "Q4 Quarterly Review.pptx", financeDrive.Id, financeSite.Id, "https://contoso.sharepoint.example/sites/finance/Shared%20Documents/Q4%20Quarterly%20Review.pptx", 916420, t.AddDays(-20), t.AddDays(-1).AddHours(16), false, "application/vnd.openxmlformats-officedocument.presentationml.presentation", "Megan Bowen", "Adele Vance", ["quarterly", "review", "board"]),
                new MockFile("file-quarterly-forecast", "FY26 Quarterly Forecast.docx", financeDrive.Id, financeSite.Id, "https://contoso.sharepoint.example/sites/finance/Shared%20Documents/FY26%20Quarterly%20Forecast.docx", 38110, t.AddDays(-25), t.AddDays(-4).AddHours(11), false, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "Adele Vance", "Megan Bowen", ["quarterly", "forecast", "finance"]),
                new MockFile("folder-board-pack", "Board Pack", financeDrive.Id, financeSite.Id, "https://contoso.sharepoint.example/sites/finance/Shared%20Documents/Board%20Pack", 0, t.AddDays(-30), t.AddDays(-3), true, null, "Adele Vance", "Adele Vance", ["board", "pack"]),
                new MockFile("file-architecture-guide", "Gateway Architecture Guide.pdf", engineeringDrive.Id, engineeringSite.Id, "https://contoso.sharepoint.example/sites/engineering/Shared%20Documents/Gateway%20Architecture%20Guide.pdf", 228900, t.AddDays(-35), t.AddDays(-5).AddHours(14), false, "application/pdf", "Ivan Petrov", "Ivan Petrov", ["gateway", "architecture", "security"]),
                new MockFile("file-handbook", "Employee Handbook 2026.pdf", hrDrive.Id, hrSite.Id, "https://contoso.sharepoint.example/sites/hr/Shared%20Documents/Employee%20Handbook%202026.pdf", 645000, t.AddDays(-60), t.AddDays(-10), false, "application/pdf", "Miriam Graham", "Miriam Graham", ["handbook", "policy", "employees"]),
            ],
            [
                new MockMessage("msg-welcome-001", "Welcome to the FY26 planning workspace", "Alex Wilber", "alex.wilber@contoso.example", t.AddHours(-14), true, "normal", false, "conv-welcome-001"),
                new MockMessage("msg-board-pack-002", "Board pack ready for review", "Megan Bowen", "megan.bowen@contoso.example", t.AddHours(-8), false, "high", true, "conv-board-pack-002"),
                new MockMessage("msg-vendor-003", "Vendor onboarding question", "Lena Kovacs", "lena.kovacs@fabrikam.example", t.AddDays(-1).AddHours(-2), false, "normal", false, "conv-vendor-003"),
                new MockMessage("msg-benefits-004", "Benefits enrollment closes Friday", "Miriam Graham", "miriam.graham@contoso.example", t.AddDays(-2), true, "normal", false, "conv-benefits-004"),
            ]);
    }
}
