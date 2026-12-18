import { describe, expect, it } from 'vitest';
import {
  authModeLabel,
  dataModeLabel,
  formatDuration,
  formatPercent,
  initials,
  riskTone,
  sentenceCase,
  shortHash,
  shortId,
  statusTone,
} from './format';

describe('format helpers', () => {
  it('labels authentication modes without implying more access than the mode provides', () => {
    expect(authModeLabel('mockDelegated')).toContain('Synthetic');
    expect(authModeLabel('onBehalfOf')).toContain('On-Behalf-Of');
    expect(authModeLabel('application')).toBe('Application permissions');
    expect(authModeLabel(undefined)).toBe('Not resolved');
  });

  it('maps statuses to purposeful Fluent badge tones', () => {
    expect(statusTone('active')).toBe('success');
    expect(statusTone('completed')).toBe('success');
    expect(statusTone('pending')).toBe('warning');
    expect(statusTone('approval_required')).toBe('warning');
    expect(statusTone('denied')).toBe('danger');
    expect(statusTone('failed')).toBe('danger');
    expect(statusTone('indeterminate')).toBe('severe');
    expect(statusTone('something-new')).toBe('subtle');
    expect(riskTone('critical')).toBe('danger');
    expect(riskTone('low')).toBe('success');
  });

  it('turns machine codes into readable labels', () => {
    expect(sentenceCase('m365_user_profile')).toBe('M365 user profile');
    expect(sentenceCase('tool_not_assigned_to_agent')).toBe('Tool not assigned to agent');
    expect(sentenceCase('completed')).toBe('Completed');
    expect(dataModeLabel('synthetic-demo')).toBe('Synthetic demo data');
    expect(dataModeLabel('mixed-or-live-unverified')).toContain('unverified');
  });

  it('formats durations, ratios, initials, and identifiers defensively', () => {
    expect(formatDuration(12)).toBe('12 ms');
    expect(formatDuration(1250)).toBe('1.25 s');
    expect(formatDuration(12_340)).toBe('12.3 s');
    expect(formatDuration(null)).toBe('—');
    expect(formatPercent(0.125)).toBe('12.5%');
    expect(formatPercent(Number.NaN)).toBe('—');
    expect(initials('Finance reporting assistant')).toBe('FR');
    expect(initials('Adele')).toBe('AD');
    expect(initials('  ')).toBe('?');
    expect(shortHash('0123456789abcdef0123456789abcdef', 12)).toBe('0123456789ab…');
    expect(shortHash(undefined)).toBe('—');
    expect(shortId('apr_1234567890abcdef1234567890')).toBe('apr_123456…67890');
    expect(shortId('short')).toBe('short');
  });
});
