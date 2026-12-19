import { useCallback, useState } from 'react';
import {
  Badge,
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Dropdown,
  MessageBar,
  MessageBarBody,
  Option,
  Textarea,
} from '@fluentui/react-components';
import { ShieldCheckmark24Regular } from '@fluentui/react-icons';
import { EmptyPanel, ErrorPanel, LoadingPanel, NoticeBar, PageIntro, PermissionChips, StatusBadge } from '../components/Feedback';
import { apiGet, apiPost, errorMessage } from '../lib/api';
import { authModeLabel, formatDateTime, formatTime, riskTone, sentenceCase, severityTone } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import type { AgentView, AuditVerification, DelegatedSessionView, SecurityOverview } from '../lib/types';

const SEVERITY_ORDER = ['critical', 'high', 'medium', 'low', 'info'];
const SESSION_PAGE_SIZE = 50;
const SESSION_MAX_LIMIT = 200;

export function SecurityPage() {
  const security = useAsync<SecurityOverview>((signal) => apiGet('/api/admin/security', signal), []);
  const [verification, setVerification] = useState<AuditVerification | null>(null);
  const [verifying, setVerifying] = useState(false);
  const [verifyError, setVerifyError] = useState<string | undefined>(undefined);
  const [verifiedAt, setVerifiedAt] = useState<string | undefined>(undefined);
  const [sessionStatus, setSessionStatus] = useState<'all' | 'active' | 'expired' | 'revoked'>('all');
  const [sessionAgentId, setSessionAgentId] = useState('');
  const [sessionLimit, setSessionLimit] = useState(SESSION_PAGE_SIZE);
  const sessionQuery = new URLSearchParams();
  sessionQuery.set('limit', String(sessionLimit));
  if (sessionStatus !== 'all') sessionQuery.set('status', sessionStatus);
  if (sessionAgentId) sessionQuery.set('agentId', sessionAgentId);
  const sessionFilter = sessionQuery.toString();
  const sessions = useAsync<DelegatedSessionView[]>(
    (signal) => apiGet(sessionFilter ? `/api/admin/delegated-sessions?${sessionFilter}` : '/api/admin/delegated-sessions', signal),
    [sessionFilter],
    { clearOnDepsChange: true },
  );
  const agents = useAsync<AgentView[]>((signal) => apiGet('/api/admin/agents', signal), []);
  const [revokeTarget, setRevokeTarget] = useState<DelegatedSessionView | null>(null);
  const [revokeReason, setRevokeReason] = useState('');
  const [revoking, setRevoking] = useState(false);
  const [revokeError, setRevokeError] = useState<string | undefined>(undefined);
  const [linkOpen, setLinkOpen] = useState(false);
  const [selectedAgentId, setSelectedAgentId] = useState('');
  const [linkCopied, setLinkCopied] = useState(false);
  const [linkCopyError, setLinkCopyError] = useState<string | undefined>(undefined);
  const delegatedAgents = (agents.data ?? []).filter((agent) => agent.status === 'active' && agent.authenticationMode === 'delegated');
  const selectedAgent = delegatedAgents.find((agent) => agent.id === selectedAgentId);
  const signInLink = selectedAgentId
    ? `${window.location.origin}/oauth/delegated/authorize?agentId=${encodeURIComponent(selectedAgentId)}`
    : '';

  const verify = useCallback(async () => {
    setVerifying(true);
    setVerifyError(undefined);
    try {
      const result = await apiGet<AuditVerification>('/api/admin/audit/verify');
      setVerification(result);
      setVerifiedAt(new Date().toISOString());
    } catch (error) {
      setVerifyError(errorMessage(error));
    } finally {
      setVerifying(false);
    }
  }, []);

  const refresh = useCallback(() => {
    security.reload();
    sessions.reload();
    agents.reload();
    setVerification(null);
    setVerifyError(undefined);
  }, [security, sessions, agents]);
  useRefreshEvent(refresh);

  const openRevoke = useCallback((session: DelegatedSessionView) => {
    setRevokeReason('');
    setRevokeError(undefined);
    setRevokeTarget(session);
  }, []);

  const confirmRevoke = useCallback(async () => {
    if (!revokeTarget) return;
    setRevoking(true);
    setRevokeError(undefined);
    try {
      await apiPost(`/api/admin/delegated-sessions/${encodeURIComponent(revokeTarget.id)}/revoke`, {
        reason: revokeReason.trim() || undefined,
      });
      setRevokeTarget(null);
      sessions.reload();
      security.reload();
    } catch (error) {
      setRevokeError(errorMessage(error));
    } finally {
      setRevoking(false);
    }
  }, [revokeReason, revokeTarget, security, sessions]);

  const openLinkDialog = useCallback(() => {
    setSelectedAgentId(delegatedAgents[0]?.id ?? '');
    setLinkCopied(false);
    setLinkCopyError(undefined);
    setLinkOpen(true);
  }, [delegatedAgents]);

  const copySignInLink = useCallback(async () => {
    setLinkCopyError(undefined);
    try {
      await navigator.clipboard.writeText(signInLink);
      setLinkCopied(true);
    } catch {
      setLinkCopied(false);
      setLinkCopyError('Clipboard access is unavailable in this browser context. Select the URL and copy it manually.');
    }
  }, [signInLink]);

  if (security.loading && !security.data) {
    return (
      <section className="page">
        <PageIntro id="security-heading" title="Security posture and exposure" description="Loading findings, permission exposure, credential health, and audit integrity." />
        <LoadingPanel label="Loading security overview…" />
      </section>
    );
  }
  if (security.error && !security.data) {
    return (
      <section className="page">
        <PageIntro id="security-heading" title="Security posture and exposure" description="Loading findings, permission exposure, credential health, and audit integrity." />
        <ErrorPanel message={security.error} onRetry={security.reload} />
      </section>
    );
  }
  if (!security.data) return null;
  const data = security.data;
  const chainValid = verification ? verification.valid : data.auditChainValid;
  const chainSummary = verification ? verification.summary : data.auditChainSummary;
  const verifiedEvents = verification ? verification.eventsVerified : data.auditedEventsVerified;
  const firstBroken = verification ? verification.firstBrokenEventId : null;
  const totalFindings = data.findings.length;

  return (
    <section className="page" aria-labelledby="security-heading">
      <PageIntro
        id="security-heading"
        title="Security posture and permission exposure"
        description="A local control-plane view of gateway findings, the permission surface of assigned tools, credential readiness, and audit chain integrity. It complements, and does not replace, Microsoft Entra and tenant security reviews."
        actions={
          <>
            <Button appearance="secondary" icon={<ShieldCheckmark24Regular />} onClick={() => void verify()} disabled={verifying}>
              {verifying ? 'Verifying chain…' : 'Verify audit chain'}
            </Button>
            <Button appearance="secondary" onClick={refresh}>
              Recompute findings
            </Button>
          </>
        }
      />
      {security.error && security.data && <ErrorPanel title="Refresh failed — showing last loaded security overview" message={security.error} onRetry={refresh} />}
      {verifyError && <ErrorPanel title="Audit chain verification could not run" message={verifyError} onRetry={() => void verify()} />}
      {verification && (
        <NoticeBar
          intent={verification.valid ? 'success' : 'error'}
          title={verification.valid ? 'Hash chain verified just now' : 'Hash chain verification FAILED'}
        >
          {verification.summary}
          {verification.firstBrokenEventId != null ? ` First broken event ID: ${verification.firstBrokenEventId}.` : ''}{' '}
          {verifiedAt ? `Verified at ${formatTime(verifiedAt)}.` : ''}
          {!verification.valid && ' Stop tool execution, preserve the database, and investigate tampering or corruption immediately. Findings above may be stale until recomputed.'}
        </NoticeBar>
      )}

      <div className="security-summary">
        <div className={`integrity-card ${chainValid ? 'ok' : 'broken'}`}>
          <span className="integrity-icon" aria-hidden="true">
            <ShieldCheckmark24Regular />
          </span>
          <div>
            <span className="metric-label">Audit chain integrity</span>
            <strong className="integrity-title">{chainValid ? 'Verified' : 'Verification failed'}</strong>
            <span className="integrity-detail">
              {verifiedEvents} event{verifiedEvents === 1 ? '' : 's'} checked{firstBroken != null ? ` · first broken event ID ${firstBroken}` : ''} · generated {formatDateTime(data.generatedAt)}
            </span>
            <span className="integrity-detail">{chainSummary}</span>
          </div>
        </div>
        <div className="severity-card">
          <span className="metric-label">Findings by severity</span>
          <div className="severity-row">
            {SEVERITY_ORDER.map((severity) => (
              <span className={`severity-count severity-${severity}`} key={severity}>
                <strong>{data.findingCounts[severity] ?? 0}</strong>
                <span>{sentenceCase(severity)}</span>
              </span>
            ))}
          </div>
          <span className="field-help">
            {totalFindings} finding{totalFindings === 1 ? '' : 's'} from local configuration checks. An <code>info</code> finding can confirm expected local demo behaviour.
          </span>
        </div>
      </div>

      <section className="panel" aria-labelledby="findings-heading">
        <div className="panel-header">
          <div>
            <h3 id="findings-heading" className="panel-title">
              Findings and recommended remediation
            </h3>
            <p className="panel-subtitle">Deterministic checks over persisted gateway configuration, policies, agents, and the audit chain.</p>
          </div>
          <Badge appearance="tint" color={data.findingCounts.critical || data.findingCounts.high ? 'danger' : 'success'}>
            {data.findingCounts.critical || data.findingCounts.high ? 'Action required' : 'No high-severity findings'}
          </Badge>
        </div>
        {data.findings.length === 0 ? (
          <EmptyPanel title="No findings" description="The configured local checks did not identify issues. This does not establish that tenant consent, conditional access, or Graph permissions are correctly configured." />
        ) : (
          <ul className="finding-list">
            {data.findings.map((finding) => (
              <li key={`${finding.code}-${finding.title}`} className={`finding-item finding-${finding.severity}`}>
                <div className="finding-head">
                  <Badge appearance="tint" color={severityTone(finding.severity)}>
                    {sentenceCase(finding.severity)}
                  </Badge>
                  <h4>{finding.title}</h4>
                  <code>{finding.code}</code>
                </div>
                <p>{finding.description}</p>
                <p className="finding-remediation">
                  <strong>Remediation:</strong> {finding.remediation}
                </p>
              </li>
            ))}
          </ul>
        )}
      </section>

      <section className="panel" aria-labelledby="exposure-heading">
        <div className="panel-header">
          <div>
            <h3 id="exposure-heading" className="panel-title">
              Permission exposure by agent
            </h3>
            <p className="panel-subtitle">Union of Microsoft Graph permissions required by each agent&apos;s assigned tools. Effective access is the intersection with policy rules, tenant, mode, and rate limits.</p>
          </div>
        </div>
        {data.permissionExposure.length === 0 ? (
          <EmptyPanel title="No agents to evaluate" description="Permission exposure appears here after agents are registered." />
        ) : (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Agent permission exposure table">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Agent</th>
                  <th scope="col">Authentication</th>
                  <th scope="col">Exposure</th>
                  <th scope="col">Assigned tools</th>
                  <th scope="col">Delegated permissions</th>
                  <th scope="col">Application permissions</th>
                </tr>
              </thead>
              <tbody>
                {data.permissionExposure.map((exposure) => (
                  <tr key={exposure.agentId}>
                    <td>
                      <span className="cell-primary">{exposure.name}</span>
                      <span className="cell-secondary">{exposure.agentId}</span>
                    </td>
                    <td>
                      <Badge appearance="outline" color={exposure.authenticationMode === 'mockDelegated' ? 'informative' : 'warning'}>
                        {authModeLabel(exposure.authenticationMode)}
                      </Badge>
                      <span className="cell-secondary">{exposure.connectionId}</span>
                    </td>
                    <td>
                      <Badge appearance="tint" color={riskTone(exposure.risk)}>
                        {sentenceCase(exposure.risk)}
                      </Badge>
                    </td>
                    <td>
                      <span className="cell-primary">{exposure.tools.length} tool{exposure.tools.length === 1 ? '' : 's'}</span>
                      <span className="cell-secondary">{exposure.tools.join(', ')}</span>
                    </td>
                    <td>
                      <PermissionChips permissions={exposure.delegatedPermissions} />
                    </td>
                    <td>
                      <PermissionChips permissions={exposure.applicationPermissions} />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <p className="panel-footnote">
          Least-privilege permission names are reviewed against Microsoft Graph documentation in the research notes. Live tenant consent and effective granted permissions are not checked here.
        </p>
      </section>

      <section className="panel" aria-labelledby="credential-health-heading">
        <div className="panel-header">
          <div>
            <h3 id="credential-health-heading" className="panel-title">
              Credential health
            </h3>
            <p className="panel-subtitle">Presence of server-side credential configuration. Values are never read into this response.</p>
          </div>
        </div>
        {data.credentialHealth.length === 0 ? (
          <EmptyPanel title="No connections" description="Credential readiness appears here for each configured connection." />
        ) : (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Credential health table">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Connection</th>
                  <th scope="col">Provider</th>
                  <th scope="col">Credential</th>
                  <th scope="col">Live verification</th>
                  <th scope="col">Summary</th>
                </tr>
              </thead>
              <tbody>
                {data.credentialHealth.map((health) => (
                  <tr key={health.connectionId}>
                    <td>
                      <span className="cell-primary">{health.name}</span>
                      <span className="cell-secondary">{health.connectionId}</span>
                    </td>
                    <td>{health.provider === 'mock' ? 'Synthetic mock' : 'Microsoft Graph'}</td>
                    <td>
                      <StatusBadge value={health.credentialConfigured ? 'configured' : 'unconfigured'} tone={health.credentialConfigured ? 'success' : 'warning'} />
                    </td>
                    <td>
                      <StatusBadge value={health.liveVerified ? 'live' : 'unverified'} label={health.liveVerified ? 'Live verified' : 'Not live verified'} tone={health.liveVerified ? 'success' : 'warning'} />
                    </td>
                    <td>
                      <span className="cell-secondary cell-wide">{health.summary}</span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <p className="panel-footnote">
          No live Microsoft 365 verification is recorded by this preview. Synthetic connections are labelled <code>mock</code>; a configured Graph credential is not proof of tenant consent or working access.
        </p>
      </section>

      <section className="panel" aria-labelledby="delegated-sessions-heading">
        <div className="panel-header">
          <div>
            <h3 id="delegated-sessions-heading" className="panel-title">
              Delegated sessions (Mode A)
            </h3>
            <p className="panel-subtitle">
              Opaque gateway sessions issued after opt-in Microsoft Entra authorization-code + PKCE sign-in. Upstream Microsoft tokens and encrypted caches are never returned to this console or included in this list. Shows up to {sessionLimit} of the 200 most recent sessions matching the selected status and agent.
            </p>
          </div>
          <div className="panel-actions">
            <Dropdown
              aria-label="Filter delegated sessions by status"
              value={sessionStatus === 'all' ? 'All statuses' : sentenceCase(sessionStatus)}
              selectedOptions={[sessionStatus]}
              onOptionSelect={(_, data) => {
                setSessionStatus((data.optionValue as 'all' | 'active' | 'expired' | 'revoked') ?? 'all');
                setSessionLimit(SESSION_PAGE_SIZE);
              }}
              style={{ minWidth: '150px' }}
            >
              <Option value="all">All statuses</Option>
              <Option value="active">Active</Option>
              <Option value="expired">Expired</Option>
              <Option value="revoked">Revoked</Option>
            </Dropdown>
            <Dropdown
              aria-label="Filter delegated sessions by agent"
              value={(agents.data ?? []).find((agent) => agent.id === sessionAgentId)?.name ?? 'All agents'}
              selectedOptions={[sessionAgentId]}
              onOptionSelect={(_, data) => {
                setSessionAgentId(data.optionValue ?? '');
                setSessionLimit(SESSION_PAGE_SIZE);
              }}
              style={{ minWidth: '170px' }}
            >
              <Option value="">All agents</Option>
              {(agents.data ?? []).map((agent) => (
                <Option key={agent.id} value={agent.id}>{agent.name}</Option>
              ))}
            </Dropdown>
            {sessions.data && (
              <Badge appearance="tint" color={sessions.data.some((session) => session.status === 'active') ? 'success' : 'subtle'}>
                {sessions.data.filter((session) => session.status === 'active').length} active in view
              </Badge>
            )}
            <Button
              appearance="secondary"
              size="small"
              onClick={openLinkDialog}
              disabled={delegatedAgents.length === 0}
              title={delegatedAgents.length === 0 ? 'Create an active agent on a Delegated Graph connection first.' : undefined}
            >
              Get sign-in link
            </Button>
          </div>
        </div>
        {sessions.loading && !sessions.data && <LoadingPanel label="Loading delegated sessions…" />}
        {sessions.error && !sessions.data && <ErrorPanel message={sessions.error} onRetry={sessions.reload} />}
        {sessions.data && sessions.error && (
          <ErrorPanel title="Refresh failed — showing last loaded delegated sessions" message={sessions.error} onRetry={sessions.reload} />
        )}
        {sessions.data && sessions.data.length === 0 ? (
          <EmptyPanel
            title={sessionStatus === 'all' && !sessionAgentId ? 'No delegated sessions' : 'No delegated sessions match these filters'}
            description={sessionStatus === 'all' && !sessionAgentId
              ? 'Interactive Mode A sign-in is opt-in. When enabled, a user who completes Entra consent receives a one-time gateway session credential; the session appears here until it expires or is revoked.'
              : 'No sessions match the selected status and agent. Choose “All statuses” and “All agents” to view other sessions.'}
          />
        ) : sessions.data ? (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Delegated sessions table">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">User</th>
                  <th scope="col">Agent and connection</th>
                  <th scope="col">Delegated permissions</th>
                  <th scope="col">Created</th>
                  <th scope="col">Expires</th>
                  <th scope="col">Status</th>
                  <th scope="col">Action</th>
                </tr>
              </thead>
              <tbody>
                {sessions.data.map((session) => {
                  const userLabel = session.userPrincipalName ?? session.userObjectId;
                  return (
                    <tr key={session.id}>
                      <td>
                        <span className="cell-primary">{session.displayName ?? 'Delegated user'}</span>
                        <span className="cell-secondary">{userLabel}</span>
                        <span className="cell-secondary">{session.userObjectId}</span>
                      </td>
                      <td>
                        <span className="cell-primary">{session.agentName ?? session.agentId}</span>
                        <span className="cell-secondary">{session.connectionName ?? session.connectionId}</span>
                        <span className="cell-secondary">Client app {session.clientAppId}</span>
                      </td>
                      <td>
                        <PermissionChips permissions={session.scopes} />
                      </td>
                      <td>{formatDateTime(session.createdAt)}</td>
                      <td>{formatDateTime(session.expiresAt)}</td>
                      <td>
                        <Badge appearance="tint" color={session.status === 'active' ? 'success' : session.status === 'revoked' ? 'danger' : 'warning'}>
                          {sentenceCase(session.status)}
                        </Badge>
                        {session.revokedAt && (
                          <span className="cell-secondary">
                            {formatDateTime(session.revokedAt)} · {session.revokedBy ?? 'administrator'}
                          </span>
                        )}
                        {session.revokeReason && <span className="cell-secondary">{session.revokeReason}</span>}
                      </td>
                      <td>
                        <Button
                          appearance="secondary"
                          size="small"
                          disabled={session.status !== 'active' || revoking}
                          aria-label={`Revoke delegated session for ${userLabel}`}
                          onClick={() => openRevoke(session)}
                        >
                          Revoke
                        </Button>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        ) : null}
        {sessions.data && sessions.data.length >= sessionLimit && sessionLimit < SESSION_MAX_LIMIT && (
          <div className="panel-actions" style={{ marginTop: '0.75rem', justifyContent: 'space-between' }}>
            <span className="panel-footnote">Showing {sessions.data.length} sessions; more may exist on the server.</span>
            <Button
              appearance="secondary"
              size="small"
              disabled={sessions.loading}
              onClick={() => setSessionLimit((current) => Math.min(SESSION_MAX_LIMIT, current + SESSION_PAGE_SIZE))}
            >
              Load more sessions
            </Button>
          </div>
        )}
        <p className="panel-footnote">
          Revoking a session blocks subsequent MCP requests using that session; the user must complete Entra sign-in again. Session activity and revocation are recorded in the audit chain. Microsoft-side refresh tokens cannot be revoked from this console.
        </p>
      </section>
      <Dialog open={revokeTarget !== null} onOpenChange={(_, data) => !data.open && !revoking && setRevokeTarget(null)}>
        <DialogSurface className="form-dialog" aria-label="Confirm delegated session revocation">
          <DialogBody>
            <DialogTitle>Revoke this delegated session?</DialogTitle>
            <DialogContent>
              <p className="dialog-lede">
                The MCP credential issued to <strong>{revokeTarget?.userPrincipalName ?? revokeTarget?.userObjectId}</strong> for agent{' '}
                <strong>{revokeTarget?.agentName ?? revokeTarget?.agentId}</strong> stops working immediately. This cannot be undone; the user must complete a new delegated sign-in.
              </p>
              {revokeError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{revokeError}</MessageBarBody>
                </MessageBar>
              )}
              <div className="form-row">
                <label className="field-label" htmlFor="delegated-revoke-reason">
                  Reason for revocation (optional)
                </label>
                <Textarea
                  id="delegated-revoke-reason"
                  value={revokeReason}
                  onChange={(_, data) => setRevokeReason(data.value)}
                  rows={2}
                  resize="vertical"
                  maxLength={300}
                  placeholder="For example: user offboarding or lost client device"
                />
              </div>
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setRevokeTarget(null)} disabled={revoking}>
                Cancel
              </Button>
              <Button appearance="secondary" className="danger-button" onClick={() => void confirmRevoke()} disabled={revoking}>
                {revoking ? 'Revoking session…' : 'Revoke session'}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
      <Dialog open={linkOpen} onOpenChange={(_, data) => !data.open && setLinkOpen(false)}>
        <DialogSurface className="form-dialog" aria-label="Delegated sign-in link">
          <DialogBody>
            <DialogTitle>Delegated sign-in link</DialogTitle>
            <DialogContent>
              <p className="dialog-lede">
                Send this link only to the intended user. They sign in to Microsoft Entra as themselves and receive a one-time gateway session credential after consent. The URL contains only the agent identifier, never an API key or secret.
              </p>
              {delegatedAgents.length > 1 ? (
                <div className="form-row">
                  <label className="field-label" htmlFor="delegated-signin-agent">
                    Delegated agent
                  </label>
                  <Dropdown
                    id="delegated-signin-agent"
                    value={selectedAgent?.name ?? 'Select an agent'}
                    selectedOptions={[selectedAgentId]}
                    onOptionSelect={(_, data) => {
                      setSelectedAgentId(data.optionValue ?? '');
                      setLinkCopied(false);
                      setLinkCopyError(undefined);
                    }}
                  >
                    {delegatedAgents.map((agent) => (
                      <Option key={agent.id} value={agent.id} text={agent.name}>
                        {agent.name} · {agent.id}
                      </Option>
                    ))}
                  </Dropdown>
                </div>
              ) : (
                <p className="field-help">
                  Agent: <strong>{selectedAgent?.name ?? selectedAgentId}</strong> <code>{selectedAgentId}</code>
                </p>
              )}
              <div className="form-row">
                <label className="field-label" htmlFor="delegated-signin-link">
                  Sign-in URL
                </label>
                <Textarea id="delegated-signin-link" readOnly value={signInLink} rows={2} resize="none" />
              </div>
              {linkCopyError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{linkCopyError}</MessageBarBody>
                </MessageBar>
              )}
              <p className="field-help">
                Requires <code>Gateway:DelegatedOAuth:Enabled=true</code> with a safe redirect URI on the server. If disabled, the link returns a safe error page and no session is issued.
              </p>
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setLinkOpen(false)}>
                Close
              </Button>
              <Button appearance="primary" onClick={() => void copySignInLink()}>
                {linkCopied ? 'Copied' : 'Copy link'}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
      {!chainValid && (
        <MessageBar intent="error" layout="multiline">
          <MessageBarBody>
            <strong>Do not rely on the audit trail until integrity is restored.</strong> Preserve the database and investigate any out-of-band writes. This dashboard cannot repair or delete audit events.
          </MessageBarBody>
        </MessageBar>
      )}
    </section>
  );
}
