import { describe, expect, it } from 'vitest';
import { permissionStatusLabel, permissionStatusTone, policyDecisionLabel, policyDecisionTone, summarizeEffectiveAccess } from './effectiveAccess';
import type { AgentEffectiveAccessPolicy, AgentEffectiveAccessTool } from './types';

function policy(overrides: Partial<AgentEffectiveAccessPolicy> = {}): AgentEffectiveAccessPolicy {
  return { outcome: 'allow', allowed: true, reasonCode: 'allowed', reason: 'Allowed.', matchedRuleId: null, argumentDependent: false, ...overrides };
}

function tool(overrides: Partial<AgentEffectiveAccessTool> = {}): AgentEffectiveAccessTool {
  return {
    name: 'm365_mail_read',
    title: 'Read mail',
    operation: 'read',
    risk: 'low',
    assigned: true,
    policy: policy(),
    requiresApproval: false,
    permission: { status: 'unknown', reasonCode: 'user_consent_not_verifiable', reason: 'Per user.', requiredPermissions: [] },
    blockingReason: null,
    ...overrides,
  };
}

describe('effective access policy column (AGW-ADM-005)', () => {
  it('names the decision on example arguments in plain words', () => {
    expect(policyDecisionLabel(policy({ outcome: 'allow', allowed: true }))).toBe('Allowed');
    expect(policyDecisionLabel(policy({ outcome: 'require_approval', allowed: true }))).toBe('Allowed with approval');
    expect(policyDecisionLabel(policy({ outcome: 'deny', allowed: false, reasonCode: 'tool_not_allowed' }))).toBe('Denied');
    expect(policyDecisionLabel(policy({ outcome: 'not_evaluated', allowed: null }))).toBe('Not decided');
  });

  it('uses a distinct tone for each decision so colour is not the only cue', () => {
    expect(policyDecisionTone(policy({ outcome: 'allow' }))).toBe('success');
    expect(policyDecisionTone(policy({ outcome: 'require_approval' }))).toBe('informative');
    expect(policyDecisionTone(policy({ outcome: 'deny', allowed: false }))).toBe('danger');
    expect(policyDecisionTone(policy({ outcome: 'not_evaluated', allowed: null }))).toBe('subtle');
  });
});

describe('effective access permission column (AGW-AGT-010)', () => {
  it('never labels a permission Ready, whatever status arrives', () => {
    expect(permissionStatusLabel('ready')).toBe('Unknown');
    expect(permissionStatusLabel('unknown')).toBe('Unknown');
    expect(permissionStatusLabel('synthetic')).toBe('Synthetic');
    expect(permissionStatusLabel('not_supported')).toBe('Not supported for this mode');
  });

  it('gives unknown the informational tone and the simulated states the subtle tone', () => {
    expect(permissionStatusTone('unknown')).toBe('informative');
    expect(permissionStatusTone('ready')).toBe('informative');
    expect(permissionStatusTone('synthetic')).toBe('subtle');
    expect(permissionStatusTone('not_supported')).toBe('subtle');
  });
});

describe('effective access summary', () => {
  it('counts assigned tools, the ones the policy allows and no blocker stops, and the ones a blocker stops', () => {
    const summary = summarizeEffectiveAccess([
      tool({ name: 'a' }),
      tool({ name: 'b', assigned: true, policy: policy({ outcome: 'deny', allowed: false, reasonCode: 'tool_not_allowed' }), blockingReason: { code: 'tool_not_allowed', message: 'Denied.' } }),
      tool({ name: 'c', assigned: false, blockingReason: { code: 'tool_not_assigned_to_agent', message: 'Not assigned.' } }),
      tool({ name: 'd', assigned: true, requiresApproval: true, policy: policy({ outcome: 'require_approval' }) }),
    ]);
    expect(summary).toEqual({ total: 4, assigned: 3, allowedByPolicy: 2, blocked: 1 });
  });
});
