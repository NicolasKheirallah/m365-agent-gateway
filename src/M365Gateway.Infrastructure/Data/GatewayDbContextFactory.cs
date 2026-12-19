using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace M365Gateway.Infrastructure.Data;

/// <summary>
/// Design-time factory for `dotnet ef migrations`. It only constructs a model against a
/// non-production temp SQLite connection and never reads secrets or runs the gateway host.
/// </summary>
public sealed class GatewayDbContextFactory : IDesignTimeDbContextFactory<GatewayDbContext>
{
    public GatewayDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseSqlite("Data Source=design-time.gateway.db")
            .Options;
        return new GatewayDbContext(options);
    }
}
