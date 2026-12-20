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
    /// <summary>An operator verified that the Indeterminate write did run (AGW-APR-009). Final.</summary>
    ConfirmedExecuted,
    /// <summary>An operator verified that the Indeterminate write did not run (AGW-APR-009). Final.</summary>
    ConfirmedNotExecuted,
}
