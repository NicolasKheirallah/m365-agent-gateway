import { createContext, useContext } from 'react';

// Role names as the gateway issues them in GET /api/admin/session. Each principal carries only its highest role.
export const ADMINISTRATOR_ROLE = 'Gateway.Administrator';
export const APPROVER_ROLE = 'Gateway.Approver';
export const AUDITOR_ROLE = 'Gateway.Auditor';
export const OPERATOR_ROLE = 'Gateway.Operator';

export const ADMIN_ROLES: readonly string[] = [ADMINISTRATOR_ROLE, APPROVER_ROLE, AUDITOR_ROLE, OPERATOR_ROLE];

/** A group of /api/admin endpoints that share one authorization policy. */
export type EndpointGroup =
  | 'session'
  | 'overview'
  | 'agentsRead'
  | 'agentsStatus'
  | 'agentsWrite'
  | 'connections'
  | 'tools'
  | 'policies'
  | 'approvalsRead'
  | 'approvalDetail'
  | 'approvalDecision'
  | 'audit'
  | 'controlsRead'
  | 'controlsWrite'
  | 'security'
  | 'diagnostics'
  | 'settings';

/**
 * The roles the gateway admits on each endpoint group. This mirrors the policies on /api/admin in
 * src/M365Gateway.Server/Program.cs and AdminEndpoints.cs, and the table in docs/API.md. The console uses it only to
 * hide views and actions. The server enforces every one of these rules, so a stale entry here can hide a view but
 * can never grant access.
 */
export const ENDPOINT_ROLES: Record<EndpointGroup, readonly string[]> = {
  session: ADMIN_ROLES,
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
};

export function canUseEndpoint(role: string | null | undefined, group: EndpointGroup): boolean {
  return typeof role === 'string' && ENDPOINT_ROLES[group].includes(role);
}

/** A console view and the endpoint group it reads. */
export type ConsolePage =
  | 'overview'
  | 'agents'
  | 'connections'
  | 'tools'
  | 'policies'
  | 'approvals'
  | 'activity'
  | 'security'
  | 'controls'
  | 'diagnostics'
  | 'settings';

const PAGE_ENDPOINT: Record<ConsolePage, EndpointGroup> = {
  overview: 'overview',
  agents: 'agentsRead',
  connections: 'connections',
  tools: 'tools',
  policies: 'policies',
  approvals: 'approvalsRead',
  activity: 'audit',
  security: 'security',
  controls: 'controlsRead',
  diagnostics: 'diagnostics',
  settings: 'settings',
};

export const CONSOLE_PATHS: Record<ConsolePage, string> = {
  overview: '/',
  agents: '/agents',
  connections: '/connections',
  tools: '/tools',
  policies: '/policies',
  approvals: '/approvals',
  activity: '/activity',
  security: '/security',
  controls: '/controls',
  diagnostics: '/diagnostics',
  settings: '/settings',
};

/** A view is shown only when its role can read the endpoint group it depends on. */
export function canViewPage(role: string | null | undefined, page: ConsolePage): boolean {
  return canUseEndpoint(role, PAGE_ENDPOINT[page]);
}

/** Where each role lands after sign-in and when it opens the console root. Each landing page is one the role can read. */
const LANDING_PAGE: Record<string, ConsolePage> = {
  [ADMINISTRATOR_ROLE]: 'overview',
  [APPROVER_ROLE]: 'approvals',
  [AUDITOR_ROLE]: 'activity',
  [OPERATOR_ROLE]: 'agents',
};

export function landingPathFor(role: string | null | undefined): string {
  const page = typeof role === 'string' ? LANDING_PAGE[role] : undefined;
  return page ? CONSOLE_PATHS[page] : '/';
}

/** The role's name for the identity menu, for example "Approver". Empty for a role the console does not know. */
export function roleTitle(role: string | null | undefined): string {
  switch (role) {
    case ADMINISTRATOR_ROLE:
      return 'Administrator';
    case APPROVER_ROLE:
      return 'Approver';
    case AUDITOR_ROLE:
      return 'Auditor';
    case OPERATOR_ROLE:
      return 'Operator';
    default:
      return '';
  }
}

/**
 * The role of the signed-in session, provided by the shell. Pages rendered outside the shell read the
 * administrator default, so an isolated render behaves as it did before role scoping. The shell renders no
 * page until the session role is known, so this default is never used for a real session.
 */
export const AccessContext = createContext<string>(ADMINISTRATOR_ROLE);

export function useAccess(): { role: string; can: (group: EndpointGroup) => boolean } {
  const role = useContext(AccessContext);
  return { role, can: (group) => canUseEndpoint(role, group) };
}
