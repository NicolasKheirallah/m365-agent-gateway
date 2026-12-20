import { describe, expect, it } from 'vitest';
import { keyExpiryState, KEY_EXPIRY_WARNING_DAYS, parseKeyLifetimeDays } from './agentKeys';
import type { AgentKeyLifetimeView } from './types';

const DAY_MS = 86_400_000;
const NOW = new Date('2026-12-20T09:00:00Z');
const settings: AgentKeyLifetimeView = { defaultDays: 90, minDays: 1, maxDays: 3650, globalMaxAgeDays: 0 };

function inDays(days: number): string {
  return new Date(NOW.getTime() + days * DAY_MS).toISOString();
}

describe('agent key expiry state', () => {
  it('reports no per-key expiry for keys issued before per-key expiry existed', () => {
    expect(keyExpiryState(null, NOW)).toEqual({ kind: 'none' });
    expect(keyExpiryState(undefined, NOW)).toEqual({ kind: 'none' });
  });

  it('reports ok outside the 14-day warning window', () => {
    expect(keyExpiryState(inDays(60), NOW)).toEqual({ kind: 'ok', days: 60 });
    expect(keyExpiryState(inDays(KEY_EXPIRY_WARNING_DAYS + 1), NOW)).toEqual({ kind: 'ok', days: KEY_EXPIRY_WARNING_DAYS + 1 });
  });

  it('warns on and including the 14th day before expiry', () => {
    expect(KEY_EXPIRY_WARNING_DAYS).toBe(14);
    expect(keyExpiryState(inDays(14), NOW)).toEqual({ kind: 'expiring', days: 14 });
    expect(keyExpiryState(inDays(1), NOW)).toEqual({ kind: 'expiring', days: 1 });
  });

  it('reports expired once the expiry time has passed', () => {
    expect(keyExpiryState(inDays(-1), NOW)).toEqual({ kind: 'expired' });
    expect(keyExpiryState(NOW.toISOString(), NOW)).toEqual({ kind: 'expired' });
  });
});

describe('agent key lifetime input', () => {
  it('accepts whole days from the minimum up to the effective maximum', () => {
    expect(parseKeyLifetimeDays('90', settings)).toEqual({ days: 90 });
    expect(parseKeyLifetimeDays(' 1 ', settings)).toEqual({ days: 1 });
    expect(parseKeyLifetimeDays('3650', settings)).toEqual({ days: 3650 });
  });

  it('refuses empty, fractional, signed, non-numeric, and out-of-range values', () => {
    for (const value of ['', '0', '-1', '3651', '1.5', 'ninety', '1e3']) {
      expect(parseKeyLifetimeDays(value, settings), value).toHaveProperty('error');
    }
  });

  it('caps the maximum at the configured global key age', () => {
    const capped: AgentKeyLifetimeView = { ...settings, maxDays: 30, globalMaxAgeDays: 30 };
    expect(parseKeyLifetimeDays('30', capped)).toEqual({ days: 30 });
    expect(parseKeyLifetimeDays('31', capped)).toHaveProperty('error');
  });
});
