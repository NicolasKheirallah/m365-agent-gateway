namespace M365Gateway.Infrastructure.Data;

public enum AgentStatus
{
    Active,
    Disabled,
    Revoked,
}

public enum ConnectionStatus
{
    Active,
    Disabled,
}

public enum ApprovalStatus
{
    Pending,
    Approved,
    Rejected,
    Expired,
    Consumed,
    Completed,
    Cancelled,
    Failed,
    Indeterminate,
}
