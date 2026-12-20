using Microsoft.EntityFrameworkCore;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Tools;

/// <summary>
/// The agent, connection and policy rows as of one registry version (AGW-PERF-003). The entities are shared between
/// requests: callers read them and never modify them.
/// </summary>
public sealed class RegistrySnapshot
{
    private readonly Dictionary<string, AgentEntity> _agentsById;
    private readonly Dictionary<string, AgentEntity> _agentsByKeyHash;
    private readonly Dictionary<string, ConnectionEntity> _connectionsById;
    private readonly Dictionary<string, PolicyEntity> _policiesById;

    public RegistrySnapshot(long version, IEnumerable<AgentEntity> agents, IEnumerable<ConnectionEntity> connections, IEnumerable<PolicyEntity> policies)
    {
        Version = version;
        _agentsById = agents.ToDictionary(a => a.Id, StringComparer.Ordinal);
        _agentsByKeyHash = _agentsById.Values.ToDictionary(a => a.KeyHash, StringComparer.Ordinal);
        _connectionsById = connections.ToDictionary(c => c.Id, StringComparer.Ordinal);
        _policiesById = policies.ToDictionary(p => p.Id, StringComparer.Ordinal);
    }

    public long Version { get; }

    public AgentEntity? AgentById(string? id) => id is not null && _agentsById.TryGetValue(id, out var agent) ? agent : null;

    public AgentEntity? AgentByKeyHash(string? hash) => hash is not null && _agentsByKeyHash.TryGetValue(hash, out var agent) ? agent : null;

    public ConnectionEntity? ConnectionById(string? id) => id is not null && _connectionsById.TryGetValue(id, out var connection) ? connection : null;

    public PolicyEntity? PolicyById(string? id) => id is not null && _policiesById.TryGetValue(id, out var policy) ? policy : null;

    /// <summary>The policy only when it is active, matching what a tool call may be evaluated against.</summary>
    public PolicyEntity? ActivePolicyById(string? id) => PolicyById(id) is { IsActive: true } policy ? policy : null;

    /// <summary>Active tenant IDs for a given provider ("graph" or "workiq") from the cached snapshot (AGW-PERF-003).</summary>
    public string[] ActiveTenantsForProvider(string provider) =>
        _connectionsById.Values
            .Where(c => c.Provider == provider && c.Status == ConnectionStatus.Active)
            .Select(c => c.TenantId)
            .ToArray();

    /// <summary>Finds an active Entra-bound agent for a client app ID, tenant, provider, and authentication mode (AGW-PERF-003).</summary>
    public AgentEntity? FindActiveEntraAgent(string entraClientId, string tenantId, string provider, Core.Auth.AuthenticationMode mode) =>
        _agentsById.Values.FirstOrDefault(a =>
            a.Status == AgentStatus.Active &&
            string.Equals(a.EntraClientId, entraClientId, StringComparison.Ordinal) &&
            _connectionsById.TryGetValue(a.ConnectionId, out var c) &&
            c.Status == ConnectionStatus.Active &&
            c.Provider == provider &&
            c.AuthenticationMode == mode &&
            string.Equals(c.TenantId, tenantId, StringComparison.Ordinal));
}

/// <summary>
/// Process-wide cache of the agent, connection and policy rows used to authorize calls (AGW-PERF-003).
///
/// Every <see cref="GetAsync"/> first reads the registry version, which database triggers bump in the same transaction
/// as any insert, update of a decision-relevant column, or delete. The cached snapshot is used only when its version
/// equals the version just read; otherwise the rows are reloaded. A change that committed before a call therefore
/// always shows in that call. The version is read before the rows, so a snapshot is never labelled with a version newer
/// than its rows. Time-based checks, such as key expiry, are not cached: they are evaluated per request on the cached rows.
/// </summary>
public sealed class RegistryCache
{
    // EF wraps a scalar raw query as a subquery that reads a column named Value, so the column is aliased.
    private const string VersionSql = "SELECT Version AS Value FROM RegistryVersion WHERE Id = 1";
    private readonly object _sync = new();
    private RegistrySnapshot? _current;
    private long _loads;

    /// <summary>How many times the rows were reloaded. Exposed for tests and diagnostics.</summary>
    public long Loads => Interlocked.Read(ref _loads);

    public async Task<RegistrySnapshot> GetAsync(GatewayDbContext db, CancellationToken cancellationToken)
    {
        var version = await db.Database.SqlQueryRaw<long>(VersionSql).SingleAsync(cancellationToken);

        RegistrySnapshot? current;
        lock (_sync) current = _current;
        if (current is not null && current.Version == version) return current;

        var agents = await db.Agents.AsNoTracking().ToListAsync(cancellationToken);
        var connections = await db.Connections.AsNoTracking().ToListAsync(cancellationToken);
        var policies = await db.Policies.AsNoTracking().ToListAsync(cancellationToken);
        var loaded = new RegistrySnapshot(version, agents, connections, policies);
        Interlocked.Increment(ref _loads);

        lock (_sync)
        {
            if (_current is null || _current.Version < loaded.Version) _current = loaded;
        }
        return loaded;
    }
}
