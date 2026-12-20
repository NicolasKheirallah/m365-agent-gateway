import { describe, expect, it } from 'vitest';
import {
  ADMINISTRATOR_ROLE,
  APPROVER_ROLE,
  AUDITOR_ROLE,
  CONSOLE_PATHS,
  ENDPOINT_ROLES,
  OPERATOR_ROLE,
  canUseEndpoint,
  canViewPage,
  landingPathFor,
  roleTitle,
  type ConsolePage,
} from './access';

const ALL = [ADMINISTRATOR_ROLE, APPROVER_ROLE, AUDITOR_ROLE, OPERATOR_ROLE];

describe('endpoint role table', () => {
  // Mirrors the authorization policies on /api/admin (Program.cs, AdminEndpoints.cs) and docs/API.md.
  it('lists exactly the roles each endpoint group admits', () => {
    expect(ENDPOINT_ROLES).toEqual({
      session: ALL,
      overview: [ADMINISTRATOR_ROLE],
      agentsRead: [ADMINISTRATOR_ROLE, OPERATOR_ROLE],
      agentsStatus: [ADMINISTRATOR_ROLE, OPERATOR_ROLE],
      agentsWrite: [ADMINISTRATOR_ROLE],
      connections: [ADMINISTRATOR_ROLE],
      tools: [ADMINISTRATOR_ROLE],
      policies: [ADMINISTRATOR_ROLE],
      approvalsRead: [ADMINISTRATOR_ROLE, APPROVER_ROLE, AUDITOR_ROLE],
      approvalDetail: [ADMINISTRATOR_ROLE, APPROVER_ROLE],
      approvalDecision: [ADMINISTRATOR_ROLE, APPROVER_ROLE],
      audit: [ADMINISTRATOR_ROLE, AUDITOR_ROLE],
      controlsRead: [ADMINISTRATOR_ROLE, AUDITOR_ROLE],
      controlsWrite: [ADMINISTRATOR_ROLE],
      security: [ADMINISTRATOR_ROLE],
      diagnostics: [ADMINISTRATOR_ROLE],
      settings: [ADMINISTRATOR_ROLE],
    });
  });

  it('refuses a missing, unknown, or agent role on every endpoint group', () => {
    for (const group of Object.keys(ENDPOINT_ROLES) as Array<keyof typeof ENDPOINT_ROLES>) {
      expect(canUseEndpoint(undefined, group)).toBe(false);
      expect(canUseEndpoint(null, group)).toBe(false);
      expect(canUseEndpoint('Gateway.Agent', group)).toBe(false);
      expect(canUseEndpoint('Gateway.Reader', group)).toBe(false);
    }
  });
});

describe('console pages by role', () => {
  const pages: ConsolePage[] = [
    'overview', 'agents', 'connections', 'tools', 'policies', 'approvals',
    'activity', 'security', 'controls', 'diagnostics', 'settings',
  ];

  function readablePages(role: string): ConsolePage[] {
    return pages.filter((page) => canViewPage(role, page));
  }

  it('gives the administrator every page', () => {
    expect(readablePages(ADMINISTRATOR_ROLE)).toEqual(pages);
  });

  it('gives the approver approvals only', () => {
    expect(readablePages(APPROVER_ROLE)).toEqual(['approvals']);
  });

  it('gives the auditor approvals, activity, and emergency controls', () => {
    expect(readablePages(AUDITOR_ROLE)).toEqual(['approvals', 'activity', 'controls']);
  });

  it('gives the operator agents only', () => {
    expect(readablePages(OPERATOR_ROLE)).toEqual(['agents']);
  });

  it('lands every role on a page that role can read', () => {
    for (const role of ALL) {
      const landing = landingPathFor(role);
      const page = pages.find((candidate) => CONSOLE_PATHS[candidate] === landing);
      expect(page, `landing path ${landing} for ${role}`).toBeDefined();
      expect(canViewPage(role, page!)).toBe(true);
    }
  });

  it('keeps the administrator on the overview', () => {
    expect(landingPathFor(ADMINISTRATOR_ROLE)).toBe('/');
  });
});

describe('role titles', () => {
  it('names the real role for the shell identity', () => {
    expect(roleTitle(ADMINISTRATOR_ROLE)).toBe('Administrator');
    expect(roleTitle(APPROVER_ROLE)).toBe('Approver');
    expect(roleTitle(AUDITOR_ROLE)).toBe('Auditor');
    expect(roleTitle(OPERATOR_ROLE)).toBe('Operator');
    expect(roleTitle('Gateway.Agent')).toBe('');
  });
});
