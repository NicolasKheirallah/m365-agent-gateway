import { describe, expect, it } from 'vitest';
import { toolReadinessCounts, toolReadinessLabel, toolReadinessTone } from './toolReadiness';
import type { ToolReadinessEntry } from './types';

function entry(name: string, status: string): ToolReadinessEntry {
  return { name, status, requiredPermissions: [], missingPermissions: [], reasonCode: 'example', reason: 'Example reason.' };
}

describe('tool readiness labels (AGW-TOOL-005)', () => {
  it('states each readiness in plain words and sentence-cases an unknown state', () => {
    expect(toolReadinessLabel('ready')).toBe('Ready');
    expect(toolReadinessLabel('missing_permission')).toBe('Missing permission');
    expect(toolReadinessLabel('unknown')).toBe('Unknown');
    expect(toolReadinessLabel('synthetic')).toBe('Synthetic');
    expect(toolReadinessLabel('not_supported')).toBe('Not supported for this mode');
    expect(toolReadinessLabel('future_state')).toBe('Future state');
  });

  it('gives only a ready state the success tone and marks a missing permission as a warning', () => {
    expect(toolReadinessTone('ready')).toBe('success');
    expect(toolReadinessTone('missing_permission')).toBe('warning');
    expect(toolReadinessTone('unknown')).not.toBe('success');
    expect(toolReadinessTone('future_state')).not.toBe('success');
  });
});

describe('tool readiness counts', () => {
  it('counts each readiness state and reports zero for states that are absent', () => {
    const counts = toolReadinessCounts([
      entry('m365_list_sites', 'ready'),
      entry('m365_list_drives', 'missing_permission'),
      entry('m365_get_site', 'ready'),
      entry('m365_send_email', 'not_supported'),
      entry('m365_user_profile', 'unknown'),
    ]);
    expect(counts).toEqual({ ready: 2, missing_permission: 1, unknown: 1, synthetic: 0, not_supported: 1 });
  });
});
