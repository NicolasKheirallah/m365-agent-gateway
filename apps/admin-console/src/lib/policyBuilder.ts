import type { AuthMode, DataSensitivity, PolicyDocument, RiskLevel, ToolView } from './types';
import { isValidPolicyToolPattern } from './policyTools';

export const AUTH_MODE_VALUES: readonly AuthMode[] = [
  'mockDelegated',
  'onBehalfOf',
  'delegated',
  'application',
  'workIqDelegated',
];

export const OPERATION_VALUES = ['read', 'write'] as const;
export const RISK_VALUES: readonly RiskLevel[] = ['low', 'medium', 'high', 'critical'];
export const SENSITIVITY_VALUES: readonly DataSensitivity[] = ['public', 'internal', 'confidential', 'restricted'];

export interface TimeWindowDraft {
  start: string;
  end: string;
}

export interface RuleDraft {
  id: string;
  effect: 'allow' | 'deny' | 'requireApproval';
  tools: string[];
  operations: string[];
  authModes: string[];
  riskLevels: string[];
  dataSensitivities: string[];
  tenants: string[];
  users: string[];
  resourcePrefixes: string[];
  timeWindowsUtc: TimeWindowDraft[];
  /** Fields the builder does not edit (for example constraints and groups), kept unchanged on save. */
  extra?: Record<string, unknown>;
}

export type PolicyDraftResult =
  | { ok: true; document: PolicyDocument }
  | { ok: false; error: string };

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function stringArray(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((entry): entry is string => typeof entry === 'string') : [];
}

/** Parses a JSON document and verifies the shape the visual builder needs. Server validation remains authoritative. */
export function readPolicyDraft(text: string): PolicyDraftResult {
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch (error) {
    return { ok: false, error: error instanceof Error ? error.message : 'Invalid JSON.' };
  }
  if (!isRecord(parsed)) {
    return { ok: false, error: 'The policy document must be a JSON object.' };
  }
  if (
    !Array.isArray(parsed.allowedTools) ||
    !Array.isArray(parsed.deniedTools) ||
    !Array.isArray(parsed.allowedTenants) ||
    !Array.isArray(parsed.allowedAuthModes) ||
    !Array.isArray(parsed.rules) ||
    !isRecord(parsed.rateLimits) ||
    typeof parsed.approvalTtlMinutes !== 'number'
  ) {
    return {
      ok: false,
      error: 'The JSON does not contain a structured policy document. Use the JSON tab to fix allowedTools, deniedTools, allowedTenants, allowedAuthModes, rules, rateLimits, and approvalTtlMinutes.',
    };
  }
  return { ok: true, document: parsed as unknown as PolicyDocument };
}

const EDITED_RULE_FIELDS = new Set([
  'id', 'effect', 'tools', 'operations', 'authModes', 'riskLevels', 'dataSensitivities',
  'tenants', 'users', 'resourcePrefixes', 'timeWindowsUtc',
]);

export function ruleFromRecord(value: Record<string, unknown>): RuleDraft {
  return {
    extra: Object.fromEntries(Object.entries(value).filter(([key]) => !EDITED_RULE_FIELDS.has(key))),
    id: typeof value.id === 'string' ? value.id : '',
    effect: value.effect === 'allow' || value.effect === 'requireApproval' ? value.effect : 'deny',
    tools: stringArray(value.tools),
    operations: stringArray(value.operations),
    authModes: stringArray(value.authModes),
    riskLevels: stringArray(value.riskLevels),
    dataSensitivities: stringArray(value.dataSensitivities),
    tenants: stringArray(value.tenants),
    users: stringArray(value.users),
    resourcePrefixes: stringArray(value.resourcePrefixes),
    timeWindowsUtc: Array.isArray(value.timeWindowsUtc)
      ? value.timeWindowsUtc.filter(isRecord).map((window) => ({
          start: typeof window.start === 'string' ? window.start : '',
          end: typeof window.end === 'string' ? window.end : '',
        }))
      : [],
  };
}

export function ruleToRecord(rule: RuleDraft): Record<string, unknown> {
  return {
    ...rule.extra,
    id: rule.id.trim(),
    effect: rule.effect,
    tools: rule.tools,
    operations: rule.operations,
    authModes: rule.authModes,
    riskLevels: rule.riskLevels,
    dataSensitivities: rule.dataSensitivities,
    tenants: rule.tenants,
    users: rule.users,
    resourcePrefixes: rule.resourcePrefixes,
    timeWindowsUtc: rule.timeWindowsUtc.filter((window) => window.start || window.end),
  };
}

export function createRuleDraft(existing: readonly RuleDraft[]): RuleDraft {
  const ids = new Set(existing.map((rule) => rule.id));
  let index = existing.length + 1;
  let id = `allow-rule-${index}`;
  while (ids.has(id)) {
    index += 1;
    id = `allow-rule-${index}`;
  }
  return {
    id,
    effect: 'allow',
    tools: ['*'],
    operations: ['read'],
    authModes: [],
    riskLevels: ['low', 'medium'],
    dataSensitivities: ['public', 'internal', 'confidential'],
    tenants: [],
    users: [],
    resourcePrefixes: [],
    timeWindowsUtc: [],
  };
}

export function parseListInput(value: string): string[] {
  return [...new Set(value.split(/[\n,]+/).map((entry) => entry.trim()).filter(Boolean))];
}

export interface DraftValidation {
  errors: string[];
  warnings: string[];
}

function hasDuplicates(values: readonly string[]): boolean {
  return new Set(values).size !== values.length;
}

/**
 * Fast local pre-check that mirrors the documented policy invariants so the visual editor can
 * explain obvious mistakes inline. The gateway's PolicyValidator remains authoritative on save.
 */
export function validatePolicyDraft(document: PolicyDocument, tools: readonly ToolView[]): DraftValidation {
  const errors: string[] = [];
  const warnings: string[] = [];
  const knownCategories = new Set(tools.map((tool) => tool.rateLimitCategory));
  const allowedTools = stringArray(document.allowedTools);
  const deniedTools = stringArray(document.deniedTools);
  const allowedTenants = stringArray(document.allowedTenants);
  const allowedModes = stringArray(document.allowedAuthModes);
  const rules = Array.isArray(document.rules) ? document.rules : [];
  const rateLimits = isRecord(document.rateLimits) ? document.rateLimits : {};

  const records = rules.filter(isRecord);
  const requiredVersion = records.some((rule) => stringArray(rule.groups).length > 0)
    ? 3
    : records.some((rule) => rule.effect === 'requireApproval' || (Array.isArray(rule.constraints) && rule.constraints.length > 0))
      ? 2
      : 1;
  if (![1, 2, 3].includes(document.schemaVersion)) errors.push('schemaVersion must be 1, 2 or 3.');
  else if (document.schemaVersion < requiredVersion) errors.push(`schemaVersion must be at least ${requiredVersion} for these rules.`);
  for (const rule of records) {
    if (!['allow', 'deny', 'requireApproval'].includes(rule.effect as string)) {
      errors.push(`Rule “${String(rule.id)}” has an unknown effect “${String(rule.effect)}”.`);
    }
  }
  if (hasDuplicates(allowedTools) || hasDuplicates(deniedTools)) {
    errors.push('allowedTools and deniedTools must not contain duplicate entries.');
  }
  for (const [field, patterns] of [
    ['allowedTools', allowedTools],
    ['deniedTools', deniedTools],
  ] as const) {
    for (const pattern of patterns) {
      if (!isValidPolicyToolPattern(pattern)) {
        errors.push(`${field}: “${pattern}” is not a valid pattern. Use an exact tool name, “*”, or a trailing “*”.`);
      } else if (tools.length > 0 && !tools.some((tool) => matchesPattern(pattern, tool.name))) {
        errors.push(`${field}: “${pattern}” does not match any tool in the catalog.`);
      }
    }
  }
  if (allowedTools.length === 0) warnings.push('No allowed tools are selected: this policy denies every tool.');
  if (allowedTenants.length === 0) warnings.push('No tenants are allowed: this policy cannot authorize any request.');
  if (hasDuplicates(allowedTenants)) errors.push('allowedTenants contains duplicate entries.');
  for (const tenant of allowedTenants) {
    if (!tenant.trim() || tenant.length > 128 || tenant.includes('*')) {
      errors.push('Allowed tenants must be explicit non-wildcard tenant IDs.');
    }
  }
  if (allowedModes.length === 0) errors.push('Select at least one allowed authentication mode.');
  if (hasDuplicates(allowedModes)) errors.push('allowedAuthModes contains duplicate entries.');
  for (const mode of allowedModes) {
    if (!AUTH_MODE_VALUES.includes(mode as AuthMode)) errors.push(`Unknown authentication mode “${mode}”.`);
  }
  if (!Number.isInteger(document.approvalTtlMinutes) || document.approvalTtlMinutes < 1 || document.approvalTtlMinutes > 240) {
    errors.push('Approval lifetime must be a whole number between 1 and 240 minutes.');
  }

  const ruleIds = new Set<string>();
  const ruleDrafts = rules.filter(isRecord).map(ruleFromRecord);
  for (const rule of ruleDrafts) {
    const label = rule.id || '(unnamed rule)';
    if (!/^[A-Za-z0-9_-]{1,80}$/.test(rule.id)) {
      errors.push(`Rule “${label}” needs an id of 1–80 letters, digits, “-”, or “_”.`);
    } else if (ruleIds.has(rule.id)) {
      errors.push(`Rule id “${rule.id}” is duplicated.`);
    } else {
      ruleIds.add(rule.id);
    }
    for (const pattern of rule.tools) {
      if (!isValidPolicyToolPattern(pattern)) errors.push(`Rule “${label}”: “${pattern}” is not a valid tool pattern.`);
      else if (tools.length > 0 && !tools.some((tool) => matchesPattern(pattern, tool.name))) {
        errors.push(`Rule “${label}”: pattern “${pattern}” does not match any catalog tool.`);
      }
    }
    if (rule.tools.length === 0) warnings.push(`Rule “${label}” has no tool filter and can match every tool.`);
    if (rule.effect === 'allow' && rule.operations.length === 0) {
      warnings.push(`Allow rule “${label}” does not restrict operation; confirm write access is intended.`);
    }
    for (const [field, values, known, format] of [
      ['operation', rule.operations, OPERATION_VALUES, 'read or write'],
      ['authentication mode', rule.authModes, AUTH_MODE_VALUES, 'a supported authentication mode'],
      ['risk level', rule.riskLevels, RISK_VALUES, 'a supported risk level'],
      ['data sensitivity', rule.dataSensitivities, SENSITIVITY_VALUES, 'a supported sensitivity'],
    ] as const) {
      if (hasDuplicates(values)) errors.push(`Rule “${label}” has duplicate ${field} entries.`);
      for (const value of values) {
        if (!(known as readonly string[]).includes(value)) errors.push(`Rule “${label}” has an unknown ${field} “${value}”; use ${format}.`);
      }
    }
    for (const tenant of rule.tenants) {
      if (!tenant.trim() || tenant.includes('*')) errors.push(`Rule “${label}” tenant entries must be explicit non-wildcard IDs.`);
    }
    for (const user of rule.users) {
      if (!user.trim() || user.length > 128) errors.push(`Rule “${label}” user entries must be non-empty identifiers up to 128 characters.`);
    }
    for (const prefix of rule.resourcePrefixes) {
      if (!prefix.trim() || prefix.length > 256 || prefix.includes('*')) {
        errors.push(`Rule “${label}” resource prefixes must be literal prefixes without wildcards.`);
      }
    }
    for (const window of rule.timeWindowsUtc) {
      if (!/^([01]\d|2[0-3]):[0-5]\d$/.test(window.start) || !/^([01]\d|2[0-3]):[0-5]\d$/.test(window.end) || window.start >= window.end) {
        errors.push(`Rule “${label}” has an invalid time window. Use HH:mm UTC with start earlier than end.`);
      }
    }
    if (
      rule.effect === 'deny' &&
      rule.tools.length === 0 &&
      rule.operations.length === 0 &&
      rule.authModes.length === 0 &&
      rule.riskLevels.length === 0 &&
      rule.dataSensitivities.length === 0 &&
      rule.tenants.length === 0 &&
      rule.users.length === 0 &&
      rule.resourcePrefixes.length === 0 &&
      rule.timeWindowsUtc.length === 0
    ) {
      warnings.push(`Deny rule “${label}” is unconditional and denies every permitted tool.`);
    }
  }

  const effectiveTools = tools.filter(
    (tool) => allowedTools.some((pattern) => isValidPolicyToolPattern(pattern) && matchesPattern(pattern, tool.name)) && !deniedTools.some((pattern) => isValidPolicyToolPattern(pattern) && matchesPattern(pattern, tool.name)),
  );
  if (effectiveTools.length > 0 && !ruleDrafts.some((rule) => rule.effect === 'allow')) {
    warnings.push('No allow rule is defined, so requests will be denied even though tools are allowed.');
  }
  for (const [category, value] of Object.entries(rateLimits)) {
    if (knownCategories.size > 0 && !knownCategories.has(category)) {
      errors.push(`Rate limit category “${category}” is not used by any catalog tool.`);
    }
    if (!Number.isInteger(value) || (value as number) < 1 || (value as number) > 600) {
      errors.push(`Rate limit for “${category}” must be a whole number between 1 and 600 requests per minute.`);
    }
  }
  for (const category of new Set(effectiveTools.map((tool) => tool.rateLimitCategory))) {
    if (!(category in rateLimits)) {
      errors.push(`Rate limit for “${category}” is required because an allowed tool uses that category.`);
    }
  }
  if (
    allowedModes.length > 0 &&
    effectiveTools.length > 0 &&
    !effectiveTools.some((tool) => tool.supportedAuthenticationModes.some((mode) => allowedModes.includes(mode)))
  ) {
    warnings.push('No allowed tool supports any selected authentication mode.');
  }

  return { errors: [...new Set(errors)], warnings: [...new Set(warnings)] };
}

export function matchesPattern(pattern: string, value: string): boolean {
  if (!isValidPolicyToolPattern(pattern)) return false;
  return pattern === '*' || (pattern.endsWith('*') ? value.startsWith(pattern.slice(0, -1)) : pattern === value);
}

export function describeRule(rule: RuleDraft): string {
  const subject =
    rule.tools.length === 0
      ? 'Any tool'
      : rule.tools.includes('*')
        ? 'All allowed tools'
        : rule.tools.slice(0, 2).map((tool) => tool.replace(/^m365_/, '')).join(', ') + (rule.tools.length > 2 ? ` +${rule.tools.length - 2}` : '');
  const operation = rule.operations.length === 0 ? 'any operation' : rule.operations.join(' or ');
  return `${subject} · ${operation}`;
}
