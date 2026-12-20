import { describe, expect, it } from 'vitest';
import {
  emptyUserListLabel,
  normalizeUserObjectId,
  parseUserObjectIds,
  sameUserObjectIds,
  userListEnforced,
  userListHelp,
} from './agentUsers';

const USER_A = '3f2504e0-4f89-41d3-9a0c-0305e82c3301';
const USER_B = '6b1d4e0a-2c3f-4a5b-8c9d-0e1f2a3b4c5d';
const USER_C = '9d8c7b6a-5f4e-4d3c-8b2a-190817161514';

describe('agent user object ID parsing', () => {
  it('splits pasted newline, comma and space separated lists into lowercase GUIDs', () => {
    expect(parseUserObjectIds(`${USER_A.toUpperCase()}, ${USER_B}\n  ${USER_C}\t`, [])).toEqual({
      ids: [USER_A, USER_B, USER_C],
      duplicates: 0,
      invalid: [],
    });
  });

  it('ignores duplicates case-insensitively, against the current list and within the paste', () => {
    expect(parseUserObjectIds(`${USER_B.toUpperCase()} ${USER_C} ${USER_C.toUpperCase()}`, [USER_A, USER_B])).toEqual({
      ids: [USER_C],
      duplicates: 2,
      invalid: [],
    });
  });

  it('reports entries that are not canonical GUIDs and never accepts the all-zero GUID', () => {
    const result = parseUserObjectIds(
      `${USER_A}\nnot-a-guid, 3f2504e04f8941d39a0c0305e82c3301 00000000-0000-0000-0000-000000000000`,
      [],
    );
    expect(result.ids).toEqual([USER_A]);
    expect(result.invalid).toEqual(['not-a-guid', '3f2504e04f8941d39a0c0305e82c3301', '00000000-0000-0000-0000-000000000000']);
    expect(normalizeUserObjectId(' 6B1D4E0A-2C3F-4A5B-8C9D-0E1F2A3B4C5D ')).toBe(USER_B);
  });

  it('compares lists as case-insensitive sets so only a real change counts as an edit', () => {
    expect(sameUserObjectIds([USER_A, USER_B], [USER_B.toUpperCase(), USER_A])).toBe(true);
    expect(sameUserObjectIds([USER_A], [])).toBe(false);
    expect(sameUserObjectIds([USER_A], [USER_B])).toBe(false);
  });

  it('describes enforcement per authentication mode and what an empty list means', () => {
    expect(userListEnforced('delegated')).toBe(true);
    expect(userListEnforced('onBehalfOf')).toBe(true);
    expect(userListEnforced('application')).toBe(false);
    expect(userListEnforced('mockDelegated')).toBe(false);
    expect(emptyUserListLabel('delegated')).toBe('Any user in the tenant (no per-agent list)');
    expect(emptyUserListLabel('application')).toBe('Not applied to this authentication mode');
    expect(userListHelp('delegated')).toContain('tenant-wide behaviour');
    expect(userListHelp('mockDelegated')).toContain('has no effect');
  });
});
