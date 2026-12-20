import { sentenceCase, type BadgeTone } from './format';
import type { ToolReadinessEntry } from './types';

/** Readiness states the connection test reports (AGW-TOOL-005). */
export const TOOL_READINESS_STATES = ['ready', 'missing_permission', 'unknown', 'synthetic', 'not_supported'] as const;
export type ToolReadinessState = (typeof TOOL_READINESS_STATES)[number];
export type ToolReadinessCounts = Record<ToolReadinessState, number>;

export function toolReadinessLabel(status: string): string {
  switch (status) {
    case 'ready':
      return 'Ready';
    case 'missing_permission':
      return 'Missing permission';
    case 'unknown':
      return 'Unknown';
    case 'synthetic':
      return 'Synthetic';
    case 'not_supported':
      return 'Not supported for this mode';
    default:
      return sentenceCase(status);
  }
}

/** Only a ready tool gets the success tone. A missing permission is a warning; unknown is informational. */
export function toolReadinessTone(status: string): BadgeTone {
  switch (status) {
    case 'ready':
      return 'success';
    case 'missing_permission':
      return 'warning';
    case 'synthetic':
    case 'not_supported':
      return 'subtle';
    default:
      return 'informative';
  }
}

export function toolReadinessCounts(entries: ToolReadinessEntry[]): ToolReadinessCounts {
  const counts: ToolReadinessCounts = { ready: 0, missing_permission: 0, unknown: 0, synthetic: 0, not_supported: 0 };
  for (const entry of entries) {
    const state = TOOL_READINESS_STATES.find((candidate) => candidate === entry.status);
    if (state) counts[state] += 1;
  }
  return counts;
}
