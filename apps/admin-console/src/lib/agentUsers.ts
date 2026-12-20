import type { AuthMode } from './types';

/** Matches RegistryService.NormalizeUserObjectIds: at most 100 Entra user object IDs per agent. */
export const MAX_ALLOWED_USERS = 100;

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const EMPTY_GUID = '00000000-0000-0000-0000-000000000000';

export interface UserIdParseResult {
  /** New valid IDs in lowercase, in the order pasted. Callers add nothing when `invalid` is not empty. */
  ids: string[];
  /** Entries already listed or repeated in the same input, compared case-insensitively. */
  duplicates: number;
  /** Entries that are not canonical GUIDs, including the all-zero GUID. */
  invalid: string[];
}

/** Returns the lowercase canonical GUID, or null when the value is not a usable user object ID. */
export function normalizeUserObjectId(value: string): string | null {
  const text = value.trim().toLowerCase();
  return GUID_PATTERN.test(text) && text !== EMPTY_GUID ? text : null;
}

/** Splits pasted text on newlines, commas and spaces, then classifies each entry. */
export function parseUserObjectIds(text: string, existing: readonly string[]): UserIdParseResult {
  const seen = new Set(existing.map((id) => id.trim().toLowerCase()));
  const result: UserIdParseResult = { ids: [], duplicates: 0, invalid: [] };
  for (const token of text.split(/[\s,]+/)) {
    if (!token) continue;
    const id = normalizeUserObjectId(token);
    if (id === null) {
      result.invalid.push(token);
    } else if (seen.has(id)) {
      result.duplicates += 1;
    } else {
      seen.add(id);
      result.ids.push(id);
    }
  }
  return result;
}

/** Order-insensitive, case-insensitive comparison used to decide whether an edit touched the list. */
export function sameUserObjectIds(left: readonly string[], right: readonly string[]): boolean {
  const leftSet = new Set(left.map((id) => id.trim().toLowerCase()));
  const rightSet = new Set(right.map((id) => id.trim().toLowerCase()));
  return leftSet.size === rightSet.size && [...leftSet].every((id) => rightSet.has(id));
}

/** The gateway checks the per-agent list only for Mode A sign-in and on-behalf-of user tokens. */
export function userListEnforced(mode: AuthMode | null | undefined): boolean {
  return mode === 'delegated' || mode === 'onBehalfOf';
}

/** Plain-language description of what the list does for this authentication mode. */
export function userListHelp(mode: AuthMode | null | undefined): string {
  switch (mode) {
    case 'delegated':
      return 'Checked at sign-in and on every use of a delegated session. An empty list keeps the tenant-wide behaviour: any user in the tenant can use this agent, and the gateway-wide delegated user list still applies.';
    case 'onBehalfOf':
      return 'Checked for every signed-in user token that reaches this agent. An empty list keeps the tenant-wide behaviour: any user in the tenant can use this agent.';
    case 'application':
    case 'mockDelegated':
      return 'Not applied to this connection. Application and mock agents authenticate with the API key and carry no user identity, so this list has no effect.';
    default:
      return 'Checked for delegated (Mode A) sign-in and on-behalf-of user tokens only. API-key agents carry no user identity, so the list has no effect for them. An empty list keeps the tenant-wide behaviour.';
  }
}

/** What an empty list means for this authentication mode. */
export function emptyUserListLabel(mode: AuthMode | null | undefined): string {
  return mode && !userListEnforced(mode) ? 'Not applied to this authentication mode' : 'Any user in the tenant (no per-agent list)';
}
