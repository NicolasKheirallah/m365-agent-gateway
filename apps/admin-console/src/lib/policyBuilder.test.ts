import { describe, expect, it } from 'vitest';
import { ruleFromRecord, ruleToRecord, validatePolicyDraft } from './policyBuilder';
import type { PolicyDocument } from './types';

const approvalRule = {
  id: 'approve-mail',
  effect: 'requireApproval',
  tools: ['m365_send_email'],
  constraints: [{ argument: 'to', type: 'recipients', allowedDomains: ['contoso.example'] }],
  groups: ['11111111-1111-1111-1111-111111111111'],
};

const document = (schemaVersion: number, rules: unknown[]) =>
  ({
    schemaVersion,
    allowedTools: ['*'],
    deniedTools: [],
    allowedTenants: ['tenant-a'],
    allowedAuthModes: ['mockDelegated'],
    rules,
    rateLimits: {},
    approvalTtlMinutes: 30,
  }) as unknown as PolicyDocument;

describe('visual policy builder rule round trip', () => {
  it('keeps the effect, constraints and groups of a rule it edits', () => {
    const saved = ruleToRecord({ ...ruleFromRecord(approvalRule), id: 'renamed' });
    expect(saved.effect).toBe('requireApproval');
    expect(saved.constraints).toEqual(approvalRule.constraints);
    expect(saved.groups).toEqual(approvalRule.groups);
  });

  it('never turns an unrecognised effect into allow', () => {
    expect(ruleFromRecord({ id: 'x', effect: 'somethingElse' }).effect).toBe('deny');
    const { errors } = validatePolicyDraft(document(1, [{ id: 'x', effect: 'somethingElse' }]), []);
    expect(errors.join(' ')).toContain('unknown effect');
  });

  it('accepts the schema version each feature needs and rejects older ones', () => {
    const errorsFor = (version: number) => validatePolicyDraft(document(version, [approvalRule]), []).errors.join(' ');
    expect(errorsFor(3)).not.toContain('schemaVersion');
    expect(errorsFor(2)).toContain('schemaVersion must be at least 3');
    expect(validatePolicyDraft(document(2, []), []).errors.join(' ')).not.toContain('schemaVersion');
    expect(errorsFor(4)).toContain('schemaVersion must be 1, 2 or 3');
  });
});
