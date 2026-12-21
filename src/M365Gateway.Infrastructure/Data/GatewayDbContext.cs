using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace M365Gateway.Infrastructure.Data;

public sealed class GatewayDbContext(DbContextOptions<GatewayDbContext> options) : DbContext(options)
{
    public DbSet<ConnectionEntity> Connections => Set<ConnectionEntity>();
    public DbSet<AgentEntity> Agents => Set<AgentEntity>();
    public DbSet<AgentAssertionReplayEntity> AgentAssertionReplays => Set<AgentAssertionReplayEntity>();
    public DbSet<PolicyEntity> Policies => Set<PolicyEntity>();
    public DbSet<PolicyRevisionEntity> PolicyRevisions => Set<PolicyRevisionEntity>();
    public DbSet<PolicyChangeEntity> PolicyChanges => Set<PolicyChangeEntity>();
    public DbSet<ApprovalEntity> Approvals => Set<ApprovalEntity>();
    public DbSet<AgentQuotaCounterEntity> AgentQuotaCounters => Set<AgentQuotaCounterEntity>();
    public DbSet<AuditEventEntity> AuditEvents => Set<AuditEventEntity>();
    public DbSet<AuditCheckpointEntity> AuditCheckpoints => Set<AuditCheckpointEntity>();
    public DbSet<AuditSiemCursorEntity> AuditSiemCursors => Set<AuditSiemCursorEntity>();
    public DbSet<DelegatedSessionEntity> DelegatedSessions => Set<DelegatedSessionEntity>();
    public DbSet<DelegatedOAuthRequestEntity> DelegatedOAuthRequests => Set<DelegatedOAuthRequestEntity>();
    public DbSet<GatewayControlStateEntity> GatewayControlStates => Set<GatewayControlStateEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<GatewayControlStateEntity>(e =>
        {
            var singletonCheck = string.Equals(
                Database.ProviderName,
                "Npgsql.EntityFrameworkCore.PostgreSQL",
                StringComparison.Ordinal)
                ? "\"Id\" = 1"
                : "Id = 1";
            e.ToTable("GatewayControlState", t => t.HasCheckConstraint("CK_GatewayControlState_Singleton", singletonCheck));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.DisabledToolsJson).HasMaxLength(4000);
            e.Property(x => x.UpdatedBy).HasMaxLength(128);
        });

        modelBuilder.Entity<ConnectionEntity>(e =>
        {
            e.ToTable("Connections");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Provider).HasMaxLength(32);
            e.Property(x => x.TenantId).HasMaxLength(64);
            e.Property(x => x.ClientId).HasMaxLength(128);
            e.Property(x => x.CredentialReference).HasMaxLength(300);
            e.HasIndex(x => new { x.Provider, x.TenantId });
        });

        modelBuilder.Entity<AgentEntity>(e =>
        {
            e.ToTable("Agents");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.KeyHash).HasMaxLength(128);
            e.Property(x => x.OwnerObjectId).HasMaxLength(36);
            e.Property(x => x.BackupOwnerObjectId).HasMaxLength(36);
            e.Property(x => x.KeyPrefix).HasMaxLength(40);
            e.Property(x => x.EntraClientId).HasMaxLength(128);
            e.Property(x => x.AllowedUserObjectIdsJson).HasMaxLength(4000).HasDefaultValue("[]");
            e.Property(x => x.AuthMethod).HasMaxLength(32).HasDefaultValue("key");
            e.Property(x => x.AssertionKeysJson).HasMaxLength(8000).HasDefaultValue("[]");
            e.HasIndex(x => x.KeyHash).IsUnique();
            // SQLite permits multiple NULLs in a unique index, so optional bindings stay optional
            // while concurrent registrations cannot claim the same application identity twice.
            e.HasIndex(x => x.EntraClientId).IsUnique();
            e.HasIndex(x => x.ConnectionId);
            e.HasIndex(x => x.PolicyId);
            e.HasOne<ConnectionEntity>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PolicyEntity>().WithMany().HasForeignKey(x => x.PolicyId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AgentAssertionReplayEntity>(e =>
        {
            // The composite key is the replay guard: a second insert of the same (agent, jti hash) is a constraint violation.
            e.ToTable("AgentAssertionReplays");
            e.HasKey(x => new { x.AgentId, x.JwtIdHash });
            e.Property(x => x.AgentId).HasMaxLength(64);
            e.Property(x => x.JwtIdHash).HasMaxLength(64);
            e.HasIndex(x => x.ExpiresAt);
        });

        modelBuilder.Entity<AgentQuotaCounterEntity>(e =>
        {
            e.ToTable("AgentQuotaCounters");
            // The composite key is the unique (agent, period, period) row that atomic reservations update.
            e.HasKey(x => new { x.AgentId, x.Period, x.PeriodKey });
            e.Property(x => x.AgentId).HasMaxLength(64);
            e.Property(x => x.Period).HasMaxLength(8);
            e.Property(x => x.PeriodKey).HasMaxLength(10);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PolicyEntity>(e =>
        {
            e.ToTable("Policies");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<PolicyRevisionEntity>(e =>
        {
            e.ToTable("PolicyRevisions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.PolicyId, x.Version }).IsUnique();
            e.HasOne<PolicyEntity>().WithMany().HasForeignKey(x => x.PolicyId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PolicyChangeEntity>(e =>
        {
            e.ToTable("PolicyChanges");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.TargetName).HasMaxLength(200);
            e.Property(x => x.ProposedBy).HasMaxLength(128);
            e.Property(x => x.DecidedBy).HasMaxLength(128);
            e.HasIndex(x => new { x.Status, x.ProposedAt });
        });

        modelBuilder.Entity<ApprovalEntity>(e =>
        {
            e.ToTable("Approvals");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.AgentId).HasMaxLength(64);
            e.Property(x => x.PolicyId).HasMaxLength(64);
            e.Property(x => x.ConnectionId).HasMaxLength(64);
            e.Property(x => x.ToolName).HasMaxLength(100);
            e.Property(x => x.ArgumentsHash).HasMaxLength(64);
            e.Property(x => x.FirstApprovedBy).HasMaxLength(128);
            e.Property(x => x.FirstApprovalComment).HasMaxLength(500);
            e.Property(x => x.RequiredApprovals).HasDefaultValue(1);
            e.HasIndex(x => new { x.Status, x.ExpiresAt });
            e.HasIndex(x => new { x.AgentId, x.ToolName, x.CreatedAt });
            e.HasIndex(x => x.ArgumentsHash);
            e.HasIndex(x => new { x.ArgumentsHash, x.Status, x.ExpiresAt });
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PolicyEntity>().WithMany().HasForeignKey(x => x.PolicyId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuditEventEntity>(e =>
        {
            e.ToTable("AuditEvents");
            e.HasKey(x => x.Id);
            e.Property(x => x.EventType).HasMaxLength(80);
            e.Property(x => x.CorrelationId).HasMaxLength(80);
            e.Property(x => x.ActorType).HasMaxLength(32);
            e.Property(x => x.ToolName).HasMaxLength(100);
            e.Property(x => x.EventHash).HasMaxLength(64);
            e.Property(x => x.PreviousHash).HasMaxLength(64);
            e.Property(x => x.UserObjectDigest).HasMaxLength(80);
            // Each event links to exactly one predecessor. A concurrent append that forks the
            // chain fails the unique constraint instead of silently producing two valid branches.
            e.HasIndex(x => x.PreviousHash).IsUnique();
            e.HasIndex(x => x.Timestamp);
            e.HasIndex(x => x.AgentId);
            e.HasIndex(x => x.ToolName);
            e.HasIndex(x => x.PolicyDecision);
            e.HasIndex(x => x.Outcome);
        });

        modelBuilder.Entity<AuditSiemCursorEntity>(e =>
        {
            e.ToTable("AuditSiemCursors");
            e.HasKey(x => x.SinkId);
            e.Property(x => x.SinkId).HasMaxLength(32);
        });

        modelBuilder.Entity<AuditCheckpointEntity>(e =>
        {
            e.ToTable("AuditCheckpoints");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.LastEventHash).HasMaxLength(64);
            e.Property(x => x.ArchiveFileName).HasMaxLength(200);
            e.Property(x => x.ArchiveSha256).HasMaxLength(64);
            e.Property(x => x.Signature).HasMaxLength(128);
            e.Property(x => x.SignatureKeyId).HasMaxLength(64);
            e.HasIndex(x => x.LastEventId);
        });

        modelBuilder.Entity<DelegatedSessionEntity>(e =>
        {
            e.ToTable("DelegatedSessions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.TokenHash).HasMaxLength(128);
            e.Property(x => x.AgentId).HasMaxLength(64);
            e.Property(x => x.ConnectionId).HasMaxLength(64);
            e.Property(x => x.UserObjectId).HasMaxLength(64);
            e.Property(x => x.ClientAppId).HasMaxLength(128);
            e.Property(x => x.MsalAccountId).HasMaxLength(256);
            e.Property(x => x.ScopesJson).HasMaxLength(4000);
            e.Property(x => x.ProtectedTokenCache).HasMaxLength(100_000);
            e.Property(x => x.RevokedBy).HasMaxLength(128);
            e.Property(x => x.RevokeReason).HasMaxLength(500);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.ExpiresAt);
            e.HasIndex(x => new { x.AgentId, x.ExpiresAt });
        });

        modelBuilder.Entity<DelegatedOAuthRequestEntity>(e =>
        {
            e.ToTable("DelegatedOAuthRequests");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.AgentId).HasMaxLength(64);
            e.Property(x => x.ConnectionId).HasMaxLength(64);
            e.Property(x => x.TenantId).HasMaxLength(64);
            e.Property(x => x.RequestedPermissionsJson).HasMaxLength(4000);
            e.Property(x => x.ProtectedPkceVerifier).HasMaxLength(4000);
            e.HasIndex(x => x.ExpiresAt);
        });

        // SQLite cannot translate ordering/comparison on DateTimeOffset. Store UTC ticks so
        // expiry and range predicates run in SQL with deterministic ordering across processes.
        var utcTicks = new ValueConverter<DateTimeOffset, long>(
            value => value.UtcTicks,
            value => new DateTimeOffset(value, TimeSpan.Zero));
        var nullableUtcTicks = new ValueConverter<DateTimeOffset?, long?>(
            value => value.HasValue ? value.Value.UtcTicks : null,
            value => value.HasValue ? new DateTimeOffset(value.Value, TimeSpan.Zero) : null);
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties().Where(p => p.ClrType == typeof(DateTimeOffset)))
            {
                property.SetValueConverter(utcTicks);
            }
            foreach (var property in entityType.GetProperties().Where(p => p.ClrType == typeof(DateTimeOffset?)))
            {
                property.SetValueConverter(nullableUtcTicks);
            }
        }
    }
}
