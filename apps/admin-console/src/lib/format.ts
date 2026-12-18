import type { AuthMode, DataSensitivity, RiskLevel } from './types';

const authModeLabels: Record<AuthMode, string> = {
  mockDelegated: 'Synthetic delegated (mock)',
  onBehalfOf: 'On-Behalf-Of (delegated)',
  delegated: 'Interactive delegated',
  application: 'Application permissions',
  workIqDelegated: 'Work IQ delegated',
};

const riskLabels: Record<RiskLevel, string> = {
  low: 'Low',
  medium: 'Medium',
  high: 'High',
  critical: 'Critical',
};

const sensitivityLabels: Record<DataSensitivity, string> = {
  public: 'Public',
  internal: 'Internal',
  confidential: 'Confidential',
  restricted: 'Restricted',
};

export function authModeLabel(mode?: string | null): string {
  if (!mode) return 'Not resolved';
  return authModeLabels[mode as AuthMode] ?? humanize(mode);
}

export function riskLabel(risk?: string | null): string {
  if (!risk) return '—';
  return riskLabels[risk as RiskLevel] ?? humanize(risk);
}

export function sensitivityLabel(value?: string | null): string {
  if (!value) return '—';
  return sensitivityLabels[value as DataSensitivity] ?? humanize(value);
}

export function humanize(value: string): string {
  return value
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .replace(/[_-]+/g, ' ')
    .replace(/^./, (char) => char.toUpperCase());
}

export function sentenceCase(value: string): string {
  const text = humanize(value);
  return text.charAt(0).toUpperCase() + text.slice(1);
}

export type BadgeTone = 'brand' | 'danger' | 'important' | 'informative' | 'severe' | 'subtle' | 'success' | 'warning';

export function statusTone(status?: string | null): BadgeTone {
  switch (status) {
    case 'active':
    case 'completed':
    case 'approved':
    case 'healthy':
    case 'ready':
    case 'live':
    case 'valid':
      return 'success';
    case 'pending':
    case 'approval_required':
    case 'approval-required':
    case 'unverified':
    case 'unconfigured':
    case 'degraded':
      return 'warning';
    case 'disabled':
    case 'revoked':
    case 'denied':
    case 'rejected':
    case 'failed':
    case 'rejected_by_policy':
    case 'invalid':
      return 'danger';
    case 'indeterminate':
    case 'expired':
    case 'cancelled':
      return 'severe';
    case 'consumed':
    case 'synthetic':
    case 'synthetic-mock':
      return 'informative';
    default:
      return 'subtle';
  }
}

export function severityTone(severity?: string | null): BadgeTone {
  switch (severity) {
    case 'critical':
      return 'danger';
    case 'high':
      return 'danger';
    case 'medium':
      return 'warning';
    case 'low':
      return 'informative';
    default:
      return 'subtle';
  }
}

export function riskTone(risk?: string | null): BadgeTone {
  switch (risk) {
    case 'critical':
    case 'high':
      return 'danger';
    case 'medium':
      return 'warning';
    case 'low':
      return 'success';
    default:
      return 'subtle';
  }
}

export function formatDateTime(value?: string | null): string {
  if (!value) return '—';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return 'Invalid date';
  return new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' }).format(date);
}

export function formatTime(value?: string | null): string {
  if (!value) return '—';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return 'Invalid date';
  return new Intl.DateTimeFormat(undefined, { timeStyle: 'medium' }).format(date);
}

export function formatNumber(value: number): string {
  return new Intl.NumberFormat().format(value);
}

export function formatPercent(rate: number): string {
  if (!Number.isFinite(rate)) return '—';
  return new Intl.NumberFormat(undefined, { style: 'percent', maximumFractionDigits: 1 }).format(rate);
}

export function formatDuration(ms?: number | null): string {
  if (ms == null || !Number.isFinite(ms)) return '—';
  if (ms < 1000) return `${Math.round(ms)} ms`;
  return `${(ms / 1000).toFixed(ms < 10_000 ? 2 : 1)} s`;
}

export function initials(name: string): string {
  const parts = name.trim().split(/\s+/).filter(Boolean);
  if (parts.length === 0) return '?';
  if (parts.length === 1) return parts[0]!.slice(0, 2).toUpperCase();
  return `${parts[0]![0] ?? ''}${parts[1]![0] ?? ''}`.toUpperCase();
}

export function shortHash(value?: string | null, length = 12): string {
  if (!value) return '—';
  return value.length <= length ? value : `${value.slice(0, length)}…`;
}

export function shortId(value?: string | null): string {
  if (!value) return '—';
  if (value.length <= 18) return value;
  return `${value.slice(0, 10)}…${value.slice(-5)}`;
}

export function pretty(value: unknown): string {
  return JSON.stringify(value ?? null, null, 2);
}

export function dataModeLabel(mode: string): string {
  switch (mode) {
    case 'synthetic-demo':
      return 'Synthetic demo data';
    case 'synthetic-demo-enabled':
      return 'Synthetic demo enabled';
    case 'mixed':
      return 'Mixed: synthetic + live-unverified';
    case 'mixed-or-live-unverified':
      return 'Mixed or live configured, unverified';
    case 'live-only-unverified':
      return 'Live-only configuration, unverified';
    case 'live-unverified':
      return 'Live configured, unverified';
    default:
      return humanize(mode);
  }
}

export function appDataMode(mode: string): 'synthetic' | 'mixed' | 'live' {
  if (mode.startsWith('synthetic')) return 'synthetic';
  if (mode.startsWith('mixed')) return 'mixed';
  return 'live';
}
