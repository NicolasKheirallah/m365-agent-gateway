import type { BadgeTone } from './format';
import type { AgentEffectiveAccessPolicy, AgentEffectiveAccessTool } from './types';

/** The policy column: the decision on example arguments, in plain words. */
export function policyDecisionLabel(policy: AgentEffectiveAccessPolicy): string {
  switch (policy.outcome) {
    case 'allow':
      return 'Allowed';
    case 'require_approval':
      return 'Allowed with approval';
    case 'deny':
      return 'Denied';
    default:
      return 'Not decided';
  }
}

/** Each decision has its own words and its own tone, so colour is never the only cue. */
export function policyDecisionTone(policy: AgentEffectiveAccessPolicy): BadgeTone {
  switch (policy.outcome) {
    case 'allow':
      return 'success';
    case 'require_approval':
      return 'informative';
    case 'deny':
      return 'danger';
    default:
      return 'subtle';
  }
}

/**
 * The permission column. This view reads stored configuration only, so a permission is never shown as Ready. Any status other
 * than the simulated or unsupported ones falls back to Unknown.
 */
export function permissionStatusLabel(status: string): string {
  switch (status) {
    case 'synthetic':
      return 'Synthetic';
    case 'not_supported':
      return 'Not supported for this mode';
    default:
      return 'Unknown';
  }
}

export function permissionStatusTone(status: string): BadgeTone {
  return status === 'synthetic' || status === 'not_supported' ? 'subtle' : 'informative';
}

export interface EffectiveAccessSummary {
  total: number;
  /** Tools assigned to the agent. */
  assigned: number;
  /** Assigned tools the policy allows that no blocker stops. Permission is shown separately and is not part of this count. */
  allowedByPolicy: number;
  /** Assigned tools a single blocking reason stops. */
  blocked: number;
}

/** Counts for the summary line. Unassigned tools are never counted as allowed or blocked. */
export function summarizeEffectiveAccess(tools: readonly AgentEffectiveAccessTool[]): EffectiveAccessSummary {
  let assigned = 0;
  let allowedByPolicy = 0;
  let blocked = 0;
  for (const tool of tools) {
    if (!tool.assigned) continue;
    assigned += 1;
    if (tool.blockingReason) blocked += 1;
    else if (tool.policy.allowed === true) allowedByPolicy += 1;
  }
  return { total: tools.length, assigned, allowedByPolicy, blocked };
}
