using Microsoft.AspNetCore.DataProtection;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Tests.TestSupport;

/// <summary>Builds a pagination cursor service over an ephemeral Data Protection key ring, for tests only.</summary>
public static class TestPaginationCursors
{
    public static PaginationCursorService Create(TimeProvider? clock) =>
        new(new DataProtectionPayloadProtector(new EphemeralDataProtectionProvider()), clock ?? TimeProvider.System);
}
