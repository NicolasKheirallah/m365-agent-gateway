# Security alerts and dashboard (AGW-SEC-009, AGW-OBS-006)

Starting-point alert rules and one Grafana dashboard for the security signals the gateway already emits:
caller authentication failures, tool denials, policy denials, and approval anomalies.

| File | Purpose |
|---|---|
| [prometheus-alerts.yaml](prometheus-alerts.yaml) | Six alert rules in Prometheus rule-file format |
| [grafana-dashboard.json](grafana-dashboard.json) | Ten panels on a Prometheus data source (`${datasource}` variable) |

## What the signals are

Only instruments declared in
[GatewayTelemetry.cs](../../src/M365Gateway.Infrastructure/Observability/GatewayTelemetry.cs) are used. The label
values in the rules come from the code, not from guesses:

| Instrument | Exported name (assumed mapping) | Labels used | Recorded by |
|---|---|---|---|
| `gateway.auth.failures` | `gateway_auth_failures_total` | `category` (`bearer`, `admin-key`, `agent-key`, `delegated-session`, `entra-token`) | `GatewayAuthenticationHandler.RejectAsync` |
| `gateway.tool.invocations` | `gateway_tool_invocations_total` | `status` (`denied`, `approval_required`, `indeterminate`, ...), `tool` | `ToolExecutionPipeline` terminal outcome |
| `gateway.policy.evaluations` | `gateway_policy_evaluations_total` | `outcome` (`allow`, `deny`, `requireapproval`), `engine` | `ToolExecutionPipeline` policy step |
| `gateway.tool.duration` | `gateway_tool_duration_milliseconds` (histogram) | `tool`, `status` | `ToolExecutionPipeline` |
| `gateway.approval.transitions` | `gateway_approval_transitions_total` | `transition` (`approved`, `partially_approved`, `rejected`, `reconciled`) | `ApprovalService`, after each committed human decision. Refused decisions, expiry and execution outcomes are not counted. |

The approval anomaly rules read tool statuses (`approval_required`, `indeterminate`). No rule or panel reads the
transitions counter yet.

## Alert rules

| Alert | Signal | Severity |
|---|---|---|
| `GatewayAuthFailureSpike` | more than 25 failures in 10 minutes, per category | warning |
| `GatewayAuthFailureRatioHigh` | failures above half of all attempts for 10 minutes | warning |
| `GatewayDenialSpike` | more than 20 `denied` tool outcomes in 10 minutes | warning |
| `GatewayPolicyDenyBurst` | more than 20 policy `deny` decisions in 10 minutes | warning |
| `GatewayApprovalRequestSurge` | more than 30 `approval_required` outcomes in 15 minutes | warning |
| `GatewayIndeterminateWrite` | any `indeterminate` outcome in 30 minutes | critical |

**The thresholds are starting points.** They were not measured against production traffic, and this repository has no
traffic baseline to derive them from. A small deployment may need different numbers.

## Assumptions and limits

- **Name mapping.** The names above assume the OpenTelemetry Prometheus naming convention (counters get `_total`,
  `ms` becomes `_milliseconds`). This repository does not run a collector, so the mapping is unverified. Check it
  with a real collector and adjust the names if your pipeline differs.
- **Export.** Metrics leave the gateway only when `Gateway__Telemetry__OtlpEndpoint` is set (see
  [Program.cs](../../src/M365Gateway.Server/Program.cs)). Without an endpoint there is nothing to alert on.
- **No Azure Monitor workbook.** AGW-OBS-006 lists an Azure Monitor workbook as an option. Only Grafana JSON and
  Prometheus rules are provided.
- **Not executed.** No Prometheus, Grafana or Alertmanager instance was run, and no alert has fired in any environment.
  `scripts/verify-deploy.mjs` checks the rule YAML and dashboard JSON offline: each metric name must be an instrument
  declared in GatewayTelemetry.cs, each label value must be one the code can emit, and the dashboard must parse.
