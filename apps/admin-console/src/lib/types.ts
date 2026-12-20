export type AuthMode = 'mockDelegated' | 'onBehalfOf' | 'delegated' | 'application' | 'workIqDelegated';
export type AgentStatus = 'active' | 'disabled' | 'revoked';
export type ConnectionStatus = 'active' | 'disabled';
export type ApprovalStatus = 'pending' | 'approved' | 'rejected' | 'expired' | 'consumed' | 'completed' | 'cancelled' | 'failed' | 'indeterminate';
export type RiskLevel = 'low' | 'medium' | 'high' | 'critical';
export type DataSensitivity = 'public' | 'internal' | 'confidential' | 'restricted';

export interface SessionInfo {
  adminId: string;
  authType: string;
  role: string;
  tenantId?: string | null;
  environmentName: string;
  isDevelopment: boolean;
  deploymentMode: string;
  version: string;
}

export interface AuditEventView {
  id: number;
  timestamp: string;
  correlationId: string;
  requestId?: string | null;
  eventType: string;
  actorType: string;
  actorId: string;
  agentId?: string | null;
  tenantId?: string | null;
  userObjectId?: string | null;
  toolName?: string | null;
  operation?: string | null;
  authenticationMode?: string | null;
  policyId?: string | null;
  policyVersion?: number | null;
  policyDecision?: string | null;
  reasonCode?: string | null;
  approvalId?: string | null;
  outcome?: string | null;
  errorCategory?: string | null;
  latencyMs?: number | null;
  metadata: Record<string, string>;
  previousHash: string;
  eventHash: string;
}

export interface ProviderStatus {
  connectionId: string;
  name: string;
  provider: string;
  authenticationMode: AuthMode;
  status: string;
  liveVerified: boolean;
  summary: string;
}

export interface Overview {
  generatedAt: string;
  dataMode: string;
  health: {
    status: string;
    database: string;
    policyEngine: { name: string; healthy: boolean; summary: string };
    liveMicrosoftValidation: string;
    syntheticConnectionsActive: number;
    liveConnectionsActive: number;
  };
  metrics: {
    agentsTotal: number;
    agentsActive: number;
    connectionsTotal: number;
    connectionsActive: number;
    requests24h: number;
    completed24h: number;
    denied24h: number;
    policyDenials24h: number;
    approvalRequired24h: number;
    failed24h: number;
    errorRate24h: number;
    pendingApprovals: number;
    expiredPendingApprovals: number;
  };
  providers: ProviderStatus[];
  recentEvents: AuditEventView[];
  recentDenials: AuditEventView[];
  cost: {
    gatewayRequestsObserved24h: number;
    microsoftBilledUsage: string;
    estimatedCurrencyCost: number | null;
    note: string;
  };
  deploymentMode: string;
}

export interface AgentView {
  id: string;
  name: string;
  description: string;
  owner: string;
  clientType: string;
  connectionId: string;
  connectionName?: string | null;
  policyId: string;
  policyName?: string | null;
  authenticationMode?: AuthMode | null;
  allowedTools: string[];
  allowedTenants: string[];
  allowedUserObjectIds: string[];
  entraClientId?: string | null;
  status: AgentStatus;
  keyPrefix: string;
  toolCount: number;
  delegatedPermissions: string[];
  applicationPermissions: string[];
  createdAt: string;
  updatedAt: string;
  lastUsedAt?: string | null;
  keyRotatedAt?: string | null;
  /** When the current key stops working. Null for keys issued before per-key expiry existed (only the global limit applies). */
  keyExpiresAt?: string | null;
  liveVerified: boolean;
}

/** Key lifetime limits from GET /api/admin/settings (agentKeyLifetime). maxDays is already capped by the global limit. */
export interface AgentKeyLifetimeView {
  defaultDays: number;
  minDays: number;
  maxDays: number;
  globalMaxAgeDays: number;
}

export interface AgentSecretResponse {
  agent: AgentView;
  apiKey: string;
  warning: string;
}

export interface ConnectionView {
  id: string;
  name: string;
  description: string;
  provider: string;
  tenantId: string;
  tenantName: string;
  clientId: string;
  authenticationMode: AuthMode;
  credentialReference: string;
  effectiveCredentialReference?: string | null;
  credentialConfigured: boolean;
  credentialKind?: string | null;
  graphBaseUrl: string;
  status: ConnectionStatus;
  isSynthetic: boolean;
  liveVerified: boolean;
  simulatedDelegatedPermissions: string[];
  activeAgentCount: number;
  createdAt: string;
  updatedAt: string;
}

export interface ConnectionTestResponse {
  connectionId: string;
  status: string;
  liveVerified: boolean;
  summary: string;
  errorCode?: string | null;
  /** One entry per catalog tool (AGW-TOOL-005). Absent from responses that predate readiness. */
  toolReadiness?: ToolReadinessEntry[];
}

export interface ToolReadinessEntry {
  name: string;
  status: string;
  requiredPermissions: string[];
  missingPermissions: string[];
  reasonCode: string;
  reason: string;
}

/** AGW-ADM-005. The policy decision for one tool on example arguments. `allowed` is null when no decision was made. */
export interface AgentEffectiveAccessPolicy {
  outcome: string;
  allowed: boolean | null;
  reasonCode: string;
  reason: string;
  matchedRuleId?: string | null;
  /** True when a policy rule that applies to the tool constrains its arguments, so other arguments can change the decision. */
  argumentDependent: boolean;
}

/** Permission readiness from stored configuration only. It is never "ready" unless consent was read. */
export interface AgentEffectiveAccessPermission {
  status: string;
  reasonCode: string;
  reason: string;
  requiredPermissions: string[];
}

export interface AgentEffectiveAccessTool {
  name: string;
  title: string;
  operation: string;
  risk: string;
  assigned: boolean;
  policy: AgentEffectiveAccessPolicy;
  requiresApproval: boolean;
  permission: AgentEffectiveAccessPermission;
  /** The single reason a call is blocked, or null when nothing blocks it. */
  blockingReason: { code: string; message: string } | null;
}

/** AGW-ADM-005 and AGW-AGT-010. GET /api/admin/agents/{id}/effective-access. Read-only; no provider call. */
export interface AgentEffectiveAccessView {
  basis: string;
  evaluatedAt: string;
  agent: {
    id: string;
    name: string;
    status: AgentStatus;
    authenticationMode?: string | null;
    connectionId: string;
    connectionName?: string | null;
    policyId: string;
    policyName?: string | null;
    policyVersion?: number | null;
  };
  tools: AgentEffectiveAccessTool[];
}

export interface ToolView {
  name: string;
  title: string;
  description: string;
  inputSchema: Record<string, unknown>;
  outputSchema: Record<string, unknown> | null;
  requiredDelegatedPermissions: string[];
  requiredApplicationPermissions: string[];
  supportedAuthenticationModes: AuthMode[];
  operation: 'read' | 'write';
  risk: RiskLevel;
  requiresApproval: boolean;
  rateLimitCategory: string;
  dataSensitivity: DataSensitivity;
  provider: string;
  version: string;
  timeoutSeconds: number;
  resourceArgument?: string | null;
  exampleArguments?: Record<string, unknown> | null;
  liveValidated: boolean;
}

export interface ToolsResponse {
  catalogVersion: string;
  liveValidation: string;
  tools: ToolView[];
}

export interface PolicyDocument {
  schemaVersion: number;
  description: string;
  allowedTools: string[];
  deniedTools: string[];
  allowedTenants: string[];
  allowedAuthModes: AuthMode[];
  rules: Array<Record<string, unknown>>;
  rateLimits: Record<string, number>;
  approvalTtlMinutes: number;
}

export interface PolicyView {
  id: string;
  name: string;
  description: string;
  version: number;
  isActive: boolean;
  createdAt: string;
  createdBy: string;
  updatedAt: string;
  updatedBy: string;
  assignedAgentCount: number;
  document: PolicyDocument;
  warnings: string[];
  scenarios: PolicyScenario[];
}

/** Saved test scenario (AGW-POL-005). Stored with the policy, never inside its document. */
export interface PolicyScenario {
  name: string;
  agentId: string;
  tool: string;
  arguments?: Record<string, unknown>;
  userObjectId?: string | null;
  tenantId?: string | null;
  nowUtc?: string | null;
  expectedOutcome: 'allow' | 'deny' | 'require_approval';
  expectedReasonCode?: string | null;
  blocking: boolean;
}

export interface PolicyScenarioResult {
  name: string;
  agentId: string;
  tool: string;
  expectedOutcome: string;
  expectedReasonCode?: string | null;
  actualOutcome: string;
  actualReasonCode: string;
  matchedRuleId?: string | null;
  passed: boolean;
  blocking: boolean;
  reason: string;
  previousOutcome?: string | null;
  previousReasonCode?: string | null;
}

export interface PolicyImpactOutcome {
  outcome: string;
  reasonCode: string;
  matchedRuleId?: string | null;
}

/** One agent and tool whose decision differs between the saved policy and the draft (AGW-INNO-002). */
export interface PolicyImpactChange {
  agentId: string;
  tool: string;
  before: PolicyImpactOutcome;
  after: PolicyImpactOutcome;
}

export interface PolicyImpactResult {
  engine: string;
  scenarios: PolicyScenarioResult[];
  changes: PolicyImpactChange[];
  evaluatedCount: number;
  unchangedCount: number;
  skippedCount: number;
  agentsEvaluated: number;
  truncated: boolean;
  wouldBlockSave: boolean;
}

export interface PolicyDiffLine {
  kind: 'same' | 'added' | 'removed';
  text: string;
}

export interface PolicyDiffResult {
  policyId: string;
  from: number;
  to: number;
  identical: boolean;
  truncated: boolean;
  added: number;
  removed: number;
  lines: PolicyDiffLine[];
}

export interface PolicyGuardCheck {
  name: string;
  passed: boolean;
  detail: string;
}

export interface PolicyUnmetCondition {
  condition: string;
  expected: string;
  actual: string;
}

export interface PolicyConstraintCheck {
  argument: string;
  type: string;
  state: 'satisfied' | 'violated' | 'malformed' | 'not_applicable';
}

export interface PolicyRuleCheck {
  ruleId: string;
  effect: string;
  conditionsMet: boolean;
  applies: boolean;
  unmetConditions: PolicyUnmetCondition[];
  constraints: PolicyConstraintCheck[];
}

/** Administrator-only explanation of a simulated decision (AGW-POL-009). */
export interface PolicyExplanation {
  available: boolean;
  engine: string;
  unavailableReason?: string | null;
  guards: PolicyGuardCheck[];
  rules: PolicyRuleCheck[];
  decisiveRuleId?: string | null;
  decisiveStep?: string | null;
}

export interface PolicyHistoryView {
  id: number;
  policyId: string;
  version: number;
  createdAt: string;
  createdBy: string;
  changeNote: string;
  document: PolicyDocument;
  scenarios: PolicyScenario[];
}

export interface PolicyMutationResponse {
  policy: PolicyView;
  warnings: string[];
  scenarioResults: PolicyScenarioResult[];
}

/** A policy change held for two-person review (AGW-POL-004). Kinds: policy_create, policy_update, agent_update. */
export interface PolicyChangeView {
  id: string;
  kind: string;
  status: 'pending' | 'applied' | 'rejected' | 'withdrawn' | string;
  policyId: string | null;
  agentId: string | null;
  targetName: string;
  baseVersion: number | null;
  appliedVersion: number | null;
  proposedBy: string;
  proposedAt: string;
  decidedBy: string | null;
  decidedAt: string | null;
  decisionComment: string | null;
  changeNote: string | null;
}

export interface PolicyChangeListResponse {
  reviewRequired: boolean;
  items: PolicyChangeView[];
}

export interface PolicyChangeDetailView {
  change: PolicyChangeView;
  diff: {
    identical: boolean;
    truncated: boolean;
    added: number;
    removed: number;
    lines: PolicyDiffLine[];
  };
}

/** Returned with 202 when a save is stored for review instead of applied. */
export interface PolicyChangeAcceptedResponse {
  pendingChange: PolicyChangeView;
  warnings: string[];
  scenarioResults: PolicyScenarioResult[];
}

export interface PolicyChangeDecisionResponse {
  success: boolean;
  reasonCode: string;
  message: string;
  change: PolicyChangeView;
}

export interface PolicySimulationResult {
  allowed: boolean;
  outcome: string;
  reasonCode: string;
  reason: string;
  matchedRuleId?: string | null;
  requiresApproval: boolean;
  engine: string;
  policyId?: string | null;
  policyVersion?: number | null;
  agentId?: string | null;
  toolName?: string | null;
  authenticationMode?: string | null;
  tenantId?: string | null;
  userObjectId?: string | null;
  resourceValue?: string | null;
  errors: string[];
  explanation?: PolicyExplanation | null;
}

export interface ApprovalView {
  id: string;
  status: ApprovalStatus;
  agentId: string;
  agentName?: string | null;
  toolName: string;
  toolVersion: string;
  tenantId: string;
  userObjectId: string;
  userPrincipalName?: string | null;
  clientAppId: string;
  authenticationMode: AuthMode;
  policyId: string;
  policyVersion: number;
  connectionId: string;
  argumentsHash: string;
  createdAt: string;
  expiresAt: string;
  isExpired: boolean;
  decidedAt?: string | null;
  decidedBy?: string | null;
  decisionComment?: string | null;
  consumedAt?: string | null;
  completedAt?: string | null;
  failureCode?: string | null;
}

export interface ApprovalDetailView {
  approval: ApprovalView;
  arguments?: Record<string, unknown> | null;
  argumentsError?: string | null;
}

export interface ApprovalDecisionResponse {
  success: boolean;
  reasonCode: string;
  message: string;
  approval?: ApprovalView | null;
}

export interface AuditPageResponse {
  items: AuditEventView[];
  total: number;
  limit: number;
  offset: number;
}

export interface AuditVerification {
  valid: boolean;
  eventsVerified: number;
  firstBrokenEventId?: number | null;
  summary: string;
}

export interface FindingView {
  severity: 'critical' | 'high' | 'medium' | 'low' | 'info';
  code: string;
  title: string;
  description: string;
  remediation: string;
}

export interface PermissionExposureView {
  agentId: string;
  name: string;
  authenticationMode: AuthMode;
  connectionId: string;
  risk: 'low' | 'medium' | 'high';
  tools: string[];
  delegatedPermissions: string[];
  applicationPermissions: string[];
}

export interface CredentialHealthView {
  connectionId: string;
  name: string;
  provider: string;
  credentialConfigured: boolean;
  liveVerified: boolean;
  summary: string;
}

export interface SecurityOverview {
  generatedAt: string;
  auditChainValid: boolean;
  auditedEventsVerified: number;
  auditChainSummary: string;
  findingCounts: Record<string, number>;
  findings: FindingView[];
  permissionExposure: PermissionExposureView[];
  credentialHealth: CredentialHealthView[];
}

export interface Diagnostics {
  generatedAt: string;
  version: string;
  environmentName: string;
  deploymentMode: string;
  dataMode: string;
  database: { healthy: boolean; provider: string; schemaMode: string };
  policyEngine: { configured: string; active: string; healthy: boolean; summary: string };
  mcp: { endpoint: string; transport: string; mode: string; sdk: string; legacySseEnabled: boolean };
  authentication: {
    agentKeys: { enabled: boolean; mode: string };
    bootstrapAdmin: { enabled: boolean; source: string };
    entraTokenValidation: {
      configured: boolean;
      audienceConfigured: boolean;
      allowedClients: number;
      liveValidationPerformed: boolean;
      referenceLiveValidationRecorded: boolean;
    };
    delegatedInteractiveSessions: {
      implemented: boolean;
      enabled: boolean;
      redirectUriConfigured: boolean;
      sessionTtlMinutes: number;
      activeSessions: number;
      liveValidationPerformed: boolean;
      referenceLiveValidationRecorded: boolean;
    };
  };
  connections: Array<{ id: string; name: string; provider: string; authenticationMode: string; status: string; liveVerified: boolean }>;
  graphCredentialsConfigured: number;
  telemetry: { otlpConfigured: boolean; serviceName: string };
  validationMatrix: Array<{ capability: string; status: string; evidence: string }>;
}

export interface SettingsView {
  environmentName: string;
  deploymentMode: string;
  dataMode: string;
  mcpEndpoint: string;
  adminConsole: string;
  policy: { engine: string; opaBaseUrl: string; decisionPath: string; timeoutMs: number };
  tokenValidation: { audienceConfigured: boolean; apiScope: string; allowedClientCount: number; authorityHost: string };
  bootstrapAdministrator: { enabled: boolean; source: string };
  graphConnections: { total: number; credentialsConfigured: number };
  telemetry: { otlpConfigured: boolean; serviceName: string };
  costMetering: { mode: string; note: string };
  notes: string[];
}

export interface DelegatedSessionView {
  id: string;
  agentId: string;
  agentName?: string | null;
  connectionId: string;
  connectionName?: string | null;
  tenantId: string;
  userObjectId: string;
  userPrincipalName?: string | null;
  displayName?: string | null;
  clientAppId: string;
  scopes: string[];
  createdAt: string;
  expiresAt: string;
  lastRefreshedAt?: string | null;
  revokedAt?: string | null;
  revokedBy?: string | null;
  revokeReason?: string | null;
  status: 'active' | 'expired' | 'revoked';
}

export interface GatewayControlTool {
  name: string;
  title: string;
  operation: 'read' | 'write';
}

export interface GatewayControlsView {
  frozen: boolean;
  readOnly: boolean;
  disabledTools: string[];
  /** 0 means the controls have never been changed. */
  version: number;
  updatedAt?: string | null;
  updatedBy?: string | null;
  tools: GatewayControlTool[];
}

export interface ApiErrorPayload {
  error?: string;
  code?: string;
  message?: string;
  errors?: string[];
  warnings?: string[];
}
