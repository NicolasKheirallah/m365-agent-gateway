import type { AgentKeyLifetimeView } from './types';

/** A key that expires within this many days is flagged. Matches the server's agent_key_expiring_soon finding. */
export const KEY_EXPIRY_WARNING_DAYS = 14;

/** Used until the settings response arrives, and for operators who cannot read settings. Matches the server defaults. */
export const FALLBACK_KEY_LIFETIME: AgentKeyLifetimeView = { defaultDays: 90, minDays: 1, maxDays: 3650, globalMaxAgeDays: 0 };

const DAY_MS = 86_400_000;

export type KeyExpiryState = { kind: 'none' } | { kind: 'ok'; days: number } | { kind: 'expiring'; days: number } | { kind: 'expired' };

/** Classifies a key's expiry against the current time. A missing expiry means only the global limit applies. */
export function keyExpiryState(keyExpiresAt: string | null | undefined, now: Date): KeyExpiryState {
  if (!keyExpiresAt) return { kind: 'none' };
  const expiresAt = Date.parse(keyExpiresAt);
  if (Number.isNaN(expiresAt)) return { kind: 'none' };
  const remainingMs = expiresAt - now.getTime();
  if (remainingMs <= 0) return { kind: 'expired' };
  const days = Math.ceil(remainingMs / DAY_MS);
  return days <= KEY_EXPIRY_WARNING_DAYS ? { kind: 'expiring', days } : { kind: 'ok', days };
}

/** Parses the lifetime typed in the console. The server enforces the same limits and remains authoritative. */
export function parseKeyLifetimeDays(value: string, limits: AgentKeyLifetimeView): { days: number } | { error: string } {
  const text = value.trim();
  const days = Number(text);
  if (!/^\d+$/.test(text) || !Number.isSafeInteger(days) || days < limits.minDays || days > limits.maxDays) {
    const cap = limits.globalMaxAgeDays > 0 ? ` The gateway limit is ${limits.globalMaxAgeDays} days (Gateway:AgentKeys:MaxAgeDays).` : '';
    return { error: `Enter a whole number of days from ${limits.minDays} to ${limits.maxDays}.${cap}` };
  }
  return { days };
}

export function keyLifetimeHelp(limits: AgentKeyLifetimeView): string {
  const cap = limits.globalMaxAgeDays > 0 ? ` The gateway caps every key at ${limits.globalMaxAgeDays} days (Gateway:AgentKeys:MaxAgeDays).` : '';
  return `The key stops authenticating after this many days, from ${limits.minDays} to ${limits.maxDays}. Rotating the key starts a new lifetime.${cap}`;
}
