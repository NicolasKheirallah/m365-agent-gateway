export interface PolicyToolPatternsLike {
  allowedTools?: readonly string[] | null;
  deniedTools?: readonly string[] | null;
}

export function isValidPolicyToolPattern(pattern: string | null | undefined): pattern is string {
  if (typeof pattern !== 'string' || pattern.trim().length === 0) return false;
  const star = pattern.indexOf('*');
  return star < 0 || pattern === '*' || (star === pattern.length - 1 && star > 0);
}

function matchesPolicyToolPattern(pattern: string, toolName: string): boolean {
  return pattern.endsWith('*')
    ? toolName.startsWith(pattern.slice(0, -1))
    : pattern === toolName;
}

/** Mirrors server PolicyToolPatterns: valid allow patterns minus valid deny patterns. */
export function policyAllowsTool(document: PolicyToolPatternsLike | null | undefined, toolName: string): boolean {
  const allowed = (document?.allowedTools ?? []).some(
    (pattern) => isValidPolicyToolPattern(pattern) && matchesPolicyToolPattern(pattern, toolName),
  );
  if (!allowed) return false;
  return !(document?.deniedTools ?? []).some(
    (pattern) => isValidPolicyToolPattern(pattern) && matchesPolicyToolPattern(pattern, toolName),
  );
}
