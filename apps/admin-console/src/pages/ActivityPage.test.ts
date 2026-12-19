import { describe, expect, it } from 'vitest';
import { buildAuditQuery } from './ActivityPage';

describe('ActivityPage audit query time window', () => {
  it('recomputes the relative since boundary from the supplied anchor', () => {
    const filters = { agentId: 'agt_fixture', tool: 'all', decision: 'all', outcome: 'all', sinceMinutes: '15' };
    const firstAnchor = Date.parse('2026-12-19T02:00:00.000Z');
    const first = new URLSearchParams(buildAuditQuery(filters, 50, firstAnchor));
    expect(first.get('since')).toBe('2026-12-19T01:45:00.000Z');
    expect(first.get('agentId')).toBe('agt_fixture');
    expect(first.get('limit')).toBe('50');
    expect(first.get('offset')).toBe('50');

    const refreshed = new URLSearchParams(buildAuditQuery(filters, 50, firstAnchor + 30 * 60_000));
    expect(refreshed.get('since')).toBe('2026-12-19T02:15:00.000Z');
    expect(refreshed.get('since')).not.toBe(first.get('since'));

    const unbounded = new URLSearchParams(buildAuditQuery({ ...filters, sinceMinutes: 'all' }, 0, firstAnchor));
    expect(unbounded.has('since')).toBe(false);
  });
});
