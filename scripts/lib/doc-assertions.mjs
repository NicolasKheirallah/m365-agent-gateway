// Structure-based assertions used by verify-docs.mjs and verify-scorecard.mjs (AGW-OSS-005).
// A check reads a value from a parsed document, or counts a labelled number, instead of looking for one exact
// spacing of a phrase. Each one replaced a phrase check only where it refuses everything the phrase check refused and
// also refuses the mismatches the phrase check accepted (see scripts/test/doc-assertions.test.mjs).

const SERVER = 'm365-agent-gateway';

export const exampleChecks = [
  {
    file: 'examples/clients/claude-code.mcp.json',
    description: `mcpServers.${SERVER} with type "http" and url "http://localhost:5080/mcp"`,
    holds: (doc) => {
      const server = doc?.mcpServers?.[SERVER];
      return server?.type === 'http' && server?.url === 'http://localhost:5080/mcp';
    },
  },
  {
    file: 'examples/clients/opencode.json',
    description: `mcp.servers.${SERVER} with type "remote" and oauth false`,
    holds: (doc) => {
      const server = doc?.mcp?.servers?.[SERVER];
      return server?.type === 'remote' && server?.oauth === false;
    },
  },
  {
    file: 'examples/appsettings.Production.example.json',
    description: 'Gateway.Admin.AllowBootstrapKey false and Gateway.Entra.GatewayAudience as a string',
    holds: (doc) => doc?.Gateway?.Admin?.AllowBootstrapKey === false && typeof doc?.Gateway?.Entra?.GatewayAudience === 'string',
  },
  ...['examples/policies/read-only-standard.json', 'examples/policies/standard-with-approvals.json', 'examples/policies/strict-internal.json'].map((file) => ({
    file,
    description: 'top-level schemaVersion 1 (a number) and an allowedTools array',
    holds: (doc) => doc?.schemaVersion === 1 && Array.isArray(doc?.allowedTools),
  })),
];

// Null when the parsed document satisfies the check, otherwise a short reason. Invalid JSON is a failure.
export function jsonCheckProblem(text, check) {
  let doc;
  try {
    doc = JSON.parse(text);
  } catch (error) {
    return `not valid JSON (${error.message})`;
  }
  return check.holds(doc) ? null : `expected ${check.description}`;
}

// True when the global pattern matches at least once and, in every match, each capture group listed in groups equals
// expected. A mismatched match fails even if another match is correct.
export function labelledCountsAgree(text, pattern, expected, groups) {
  if (!pattern.global) throw new Error('labelledCountsAgree needs a global pattern');
  const matches = [...text.matchAll(pattern)];
  return matches.length > 0 && matches.every((match) => groups.every((group) => Number(match[group]) === expected));
}
