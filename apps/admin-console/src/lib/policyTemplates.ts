import type { PolicyDocument } from './types';

export const DEMO_TENANT = '11111111-1111-1111-1111-111111111111';

export function readOnlyPolicyTemplate(toolNames: string[]): PolicyDocument {
  return {
    schemaVersion: 1,
    description: 'Deny-by-default read-only policy.',
    allowedTools: toolNames,
    deniedTools: [],
    allowedTenants: [DEMO_TENANT],
    allowedAuthModes: ['mockDelegated'],
    rules: [
      {
        id: 'allow-assigned-reads',
        effect: 'allow',
        tools: ['*'],
        operations: ['read'],
        authModes: [],
        riskLevels: ['low', 'medium'],
        dataSensitivities: ['public', 'internal', 'confidential'],
        tenants: [],
        users: [],
        resourcePrefixes: [],
        timeWindowsUtc: [],
      },
    ],
    rateLimits: { read: 60, search: 30, write: 5 },
    approvalTtlMinutes: 15,
  };
}

export function standardPolicyTemplate(toolNames: string[]): PolicyDocument {
  const template = readOnlyPolicyTemplate(toolNames);
  return {
    ...template,
    description: 'Read access plus approval-gated email and Teams writes.',
    rules: [
      handlerReadRule(),
      {
        id: 'allow-approval-bound-writes',
        effect: 'allow',
        tools: ['m365_send_email', 'm365_post_teams_message'],
        operations: ['write'],
        authModes: [],
        riskLevels: ['low', 'medium', 'high'],
        dataSensitivities: ['public', 'internal', 'confidential'],
        tenants: [],
        users: [],
        resourcePrefixes: [],
        timeWindowsUtc: [],
      },
    ],
    rateLimits: { read: 60, search: 30, write: 10 },
  };
}

function handlerReadRule(): Record<string, unknown> {
  return {
    id: 'allow-assigned-reads',
    effect: 'allow',
    tools: ['*'],
    operations: ['read'],
    authModes: [],
    riskLevels: ['low', 'medium'],
    dataSensitivities: ['public', 'internal', 'confidential'],
    tenants: [],
    users: [],
    resourcePrefixes: [],
    timeWindowsUtc: [],
  };
}

export function denyAllPolicyTemplate(): PolicyDocument {
  return {
    schemaVersion: 1,
    description: 'Deny-all baseline. Add only tools, tenants, and rules that are explicitly approved.',
    allowedTools: [],
    deniedTools: [],
    allowedTenants: [DEMO_TENANT],
    allowedAuthModes: ['mockDelegated'],
    rules: [],
    rateLimits: { read: 30, search: 10, write: 1 },
    approvalTtlMinutes: 15,
  };
}

export function validateJsonText(text: string): { ok: true; value: unknown } | { ok: false; error: string } {
  try {
    return { ok: true, value: JSON.parse(text) };
  } catch (error) {
    return { ok: false, error: error instanceof Error ? error.message : 'Invalid JSON.' };
  }
}
