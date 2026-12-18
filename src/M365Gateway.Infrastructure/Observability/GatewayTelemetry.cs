using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace M365Gateway.Infrastructure.Observability;

/// <summary>
/// Low-cardinality operational metrics and spans. Tool arguments, identity values, and tokens
/// are never attached as telemetry attributes.
/// </summary>
public static class GatewayTelemetry
{
    public const string SourceName = "M365Gateway";

    public static readonly ActivitySource ActivitySource = new(SourceName, "0.1.0");
    public static readonly Meter Meter = new(SourceName, "0.1.0");
    public static readonly Counter<long> ToolInvocations = Meter.CreateCounter<long>("gateway.tool.invocations", description: "Terminal tool invocation outcomes.");
    public static readonly Histogram<double> ToolDuration = Meter.CreateHistogram<double>("gateway.tool.duration", unit: "ms", description: "End-to-end gateway tool handling latency, excluding Microsoft API latency only when labelled gateway-stage.");
    public static readonly Counter<long> PolicyEvaluations = Meter.CreateCounter<long>("gateway.policy.evaluations", description: "Policy decisions produced by the configured engine.");
    public static readonly Counter<long> ApprovalTransitions = Meter.CreateCounter<long>("gateway.approval.transitions", description: "Human approval state transitions.");
    public static readonly Counter<long> AuthenticationFailures = Meter.CreateCounter<long>("gateway.auth.failures", description: "Caller authentication failures by safe category.");
}
