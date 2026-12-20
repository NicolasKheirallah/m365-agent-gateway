import type { PolicyScenario } from './types';
import { validateJsonText } from './policyTemplates';

export type ScenarioListResult = { ok: true; value: PolicyScenario[] } | { ok: false; error: string };

const OUTCOMES = ['allow', 'deny', 'require_approval'];

/**
 * Reads the scenario editor text. The gateway checks the same rules again on save and is authoritative;
 * this pass gives the administrator an early message that names the scenario at fault.
 */
export function readScenarioList(text: string): ScenarioListResult {
  const parsed = validateJsonText(text);
  if (!parsed.ok) return { ok: false, error: parsed.error };
  if (!Array.isArray(parsed.value)) return { ok: false, error: 'The scenario list must be a JSON array.' };

  const scenarios: PolicyScenario[] = [];
  for (const [index, item] of (parsed.value as unknown[]).entries()) {
    const label = `Scenario ${index + 1}`;
    if (typeof item !== 'object' || item === null || Array.isArray(item)) {
      return { ok: false, error: `${label} must be a JSON object.` };
    }
    const scenario = item as Record<string, unknown>;
    if (typeof scenario.name !== 'string' || scenario.name.trim() === '') return { ok: false, error: `${label} needs a name.` };
    if (typeof scenario.agentId !== 'string' || scenario.agentId.trim() === '') return { ok: false, error: `${label} needs an agentId.` };
    if (typeof scenario.tool !== 'string' || scenario.tool.trim() === '') return { ok: false, error: `${label} needs a tool.` };
    if (typeof scenario.expectedOutcome !== 'string' || !OUTCOMES.includes(scenario.expectedOutcome)) {
      return { ok: false, error: `${label} expectedOutcome must be allow, deny or require_approval.` };
    }
    if (scenario.blocking !== undefined && typeof scenario.blocking !== 'boolean') {
      return { ok: false, error: `${label} blocking must be true or false.` };
    }
    scenarios.push({ ...(scenario as unknown as PolicyScenario), blocking: scenario.blocking === true });
  }
  return { ok: true, value: scenarios };
}
