import { describe, expect, it } from 'vitest';
import { readScenarioList } from './policyScenarios';

const valid = {
  name: 'profile readable',
  agentId: 'agt_demo_standard',
  tool: 'm365_user_profile',
  arguments: {},
  expectedOutcome: 'allow',
  blocking: true,
};

describe('readScenarioList', () => {
  it('accepts a list and treats a missing blocking flag as false', () => {
    const { blocking: _ignored, ...withoutBlocking } = valid;
    const result = readScenarioList(JSON.stringify([withoutBlocking]));
    expect(result).toEqual({ ok: true, value: [{ ...withoutBlocking, blocking: false }] });
  });

  it('accepts an empty list', () => {
    expect(readScenarioList('[]')).toEqual({ ok: true, value: [] });
  });

  it('rejects text that is not JSON', () => {
    expect(readScenarioList('[').ok).toBe(false);
  });

  it('rejects a value that is not an array', () => {
    expect(readScenarioList('{}')).toEqual({ ok: false, error: 'The scenario list must be a JSON array.' });
  });

  it('names the scenario that is missing a name', () => {
    expect(readScenarioList(JSON.stringify([{ ...valid, name: '' }]))).toEqual({ ok: false, error: 'Scenario 1 needs a name.' });
  });

  it('rejects an expected outcome the gateway does not produce', () => {
    expect(readScenarioList(JSON.stringify([valid, { ...valid, expectedOutcome: 'maybe' }]))).toEqual({
      ok: false,
      error: 'Scenario 2 expectedOutcome must be allow, deny or require_approval.',
    });
  });
});
