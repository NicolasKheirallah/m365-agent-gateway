import { describe, expect, it } from 'vitest';
import {
  DEMO_TENANT,
  denyAllPolicyTemplate,
  readOnlyPolicyTemplate,
  standardPolicyTemplate,
  validateJsonText,
} from './policyTemplates';
import { isValidPolicyToolPattern, policyAllowsTool } from './policyTools';

describe('policy templates', () => {
  it('uses explicit demo tenant, mock mode, and deny-by-default rules', () => {
    const template = readOnlyPolicyTemplate(['m365_user_profile', 'm365_search_files']);
    expect(template.schemaVersion).toBe(1);
    expect(template.allowedTenants).toEqual([DEMO_TENANT]);
    expect(template.allowedAuthModes).toEqual(['mockDelegated']);
    expect(template.deniedTools).toEqual([]);
    expect(template.rules).toHaveLength(1);
    expect(template.rules[0]).toMatchObject({ effect: 'allow', operations: ['read'], tools: ['*'] });
    expect(template.rateLimits).toEqual({ read: 60, search: 30, write: 5 });
    expect(template.approvalTtlMinutes).toBe(15);
  });

  it('does not add write tools to the read-only template', () => {
    const reads = ['m365_user_profile', 'm365_list_mail_metadata'];
    const template = readOnlyPolicyTemplate(reads);
    expect(template.allowedTools).toEqual(reads);
    expect((template.rules[0] as { operations: string[] }).operations).toEqual(['read']);
  });

  it('adds a dedicated write rule in the standard template and keeps explicit deny-all baseline empty', () => {
    const standard = standardPolicyTemplate(['m365_user_profile', 'm365_send_email']);
    expect(standard.rules).toHaveLength(2);
    expect(standard.rules[1]).toMatchObject({
      effect: 'allow',
      operations: ['write'],
      tools: ['m365_send_email', 'm365_post_teams_message'],
    });
    expect(standard.rateLimits.write).toBe(10);
    const denied = denyAllPolicyTemplate();
    expect(denied.allowedTools).toEqual([]);
    expect(denied.rules).toEqual([]);
  });

  it('parses JSON without throwing and reports a useful syntax error', () => {
    expect(validateJsonText('{"schemaVersion":1}')).toEqual({ ok: true, value: { schemaVersion: 1 } });
    const invalid = validateJsonText('{"schemaVersion": }');
    expect(invalid.ok).toBe(false);
    if (!invalid.ok) expect(invalid.error.length).toBeGreaterThan(0);
  });

  it('matches policy tool wildcards and denied tools like the server', () => {
    expect(policyAllowsTool({ allowedTools: ['*'], deniedTools: [] }, 'm365_user_profile')).toBe(true);
    expect(policyAllowsTool({ allowedTools: ['m365_list_*'], deniedTools: [] }, 'm365_list_sites')).toBe(true);
    expect(policyAllowsTool({ allowedTools: ['m365_list_*'], deniedTools: [] }, 'm365_get_site')).toBe(false);
    expect(policyAllowsTool({ allowedTools: ['m365_*'], deniedTools: ['m365_send_*'] }, 'm365_send_email')).toBe(false);
    expect(policyAllowsTool({ allowedTools: ['m365_*'], deniedTools: ['m365_send_*'] }, 'm365_user_profile')).toBe(true);
    expect(isValidPolicyToolPattern('m365_*_bad')).toBe(false);
    expect(isValidPolicyToolPattern('')).toBe(false);
  });
});
