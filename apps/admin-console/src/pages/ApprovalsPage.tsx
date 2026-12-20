import { useCallback, useEffect, useMemo, useState } from 'react';
import {
  Badge,
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  MessageBar,
  MessageBarBody,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Textarea,
} from '@fluentui/react-components';
import { Checkmark24Regular, Clock24Regular, Dismiss24Regular, Shield24Regular } from '@fluentui/react-icons';
import {
  EmptyPanel,
  ErrorPanel,
  PageHeader,
  StatusBadge,
} from '../components/Feedback';
import {
  ContextBar,
  CopyButton,
  InfoDisclosure,
  TableSkeleton,
} from '../components/Primitives';
import { apiGet, apiPost, ApiError, errorMessage } from '../lib/api';
import { useAccess } from '../lib/access';
import {
  authModeLabel,
  formatDateTime,
  formatTime,
  humanize,
  sentenceCase,
  shortHash,
  shortId,
} from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import type {
  ApprovalDecisionResponse,
  ApprovalDetailView,
  ApprovalView,
  ConnectionView,
  PolicyView,
  ToolsResponse,
} from '../lib/types';

const HISTORY_PAGE_SIZE = 50;
const HISTORY_MAX_LIMIT = 200;

export function ApprovalsPage() {
  const { can } = useAccess();
  // Approver and administrator read decrypted arguments and decide. An auditor reads the request list only.
  const canReadDetail = can('approvalDetail');
  const [pendingLimit, setPendingLimit] = useState(HISTORY_PAGE_SIZE);
  const pending = useAsync<ApprovalView[]>(
    (signal) => apiGet(`/api/admin/approvals?status=pending&limit=${pendingLimit}`, signal),
    [pendingLimit],
  );
  const [historyLimit, setHistoryLimit] = useState(HISTORY_PAGE_SIZE);
  const all = useAsync<ApprovalView[]>(
    (signal) => apiGet(`/api/admin/approvals?status=processed&limit=${historyLimit}`, signal),
    [historyLimit],
  );
  // Friendly names for tools, policies, and connections are administrator catalogs. Without them the list shows the
  // tool name and the stored policy and connection identifiers, which the approval record already carries.
  const tools = useAsync<ToolsResponse>((signal) => apiGet('/api/admin/tools', signal), [], { enabled: can('tools') });
  const policies = useAsync<PolicyView[]>((signal) => apiGet('/api/admin/policies', signal), [], { enabled: can('policies') });
  const connections = useAsync<ConnectionView[]>((signal) => apiGet('/api/admin/connections', signal), [], { enabled: can('connections') });
  const [selectedId, setSelectedId] = useState('');
  const [notice, setNotice] = useState<{ intent: 'success' | 'warning' | 'info'; text: string } | undefined>(undefined);

  const reload = useCallback(() => {
    pending.reload();
    all.reload();
  }, [pending.reload, all.reload]);
  useRefreshEvent(reload);

  const pendingList = pending.data ?? [];
  const historyList = useMemo(() => all.data ?? [], [all.data]);
  const toolTitle = useMemo(() => new Map((tools.data?.tools ?? []).map((tool) => [tool.name, tool.title])), [tools.data]);
  const policyNames = useMemo(() => new Map((policies.data ?? []).map((policy) => [policy.id, policy.name])), [policies.data]);
  const connectionNames = useMemo(() => new Map((connections.data ?? []).map((connection) => [connection.id, connection.name])), [connections.data]);

  useEffect(() => {
    if (pendingList.length === 0) {
      if (selectedId) setSelectedId('');
      return;
    }
    if (!selectedId || !pendingList.some((approval) => approval.id === selectedId)) {
      setSelectedId(pendingList[0]!.id);
    }
  }, [pendingList, selectedId]);

  const handleDecided = (message: string) => {
    setNotice({ intent: 'success', text: message });
    setSelectedId('');
    pending.reload();
    all.reload();
  };

  const loading = (pending.loading && !pending.data) || (all.loading && !all.data);
  const fatalError = pending.error && !pending.data ? pending.error : all.error && !all.data ? all.error : undefined;

  return (
    <section className="page" aria-labelledby="approvals-heading">
      <PageHeader
        id="approvals-heading"
        title="Approvals"
        description="Review sensitive writes before they run. Each request is bound to exact canonical arguments, the requesting user and tenant, agent, policy version, tool version, and connection."
        meta={
          pending.data ? (
            <>
              <span>
                {pendingList.length === 0
                  ? 'No requests awaiting a decision'
                  : `${pendingList.length} request${pendingList.length === 1 ? '' : 's'} awaiting a decision`}
              </span>
              <span aria-hidden="true">·</span>
              <span>Approvals allow one execution; the requesting agent must retry the identical request after a decision.</span>
            </>
          ) : undefined
        }
      />
      <InfoDisclosure label="How approvals work">
        <p>
          Approving allows one execution by the requesting agent with the exact arguments shown. Approval is consumed atomically immediately before the provider call. Replaying the request, changing arguments, rotating the policy version, switching user or tenant, or waiting past expiry requires a fresh human decision. The provider call is not automatically retried after a transient failure, and the agent must submit the identical request again.
        </p>
      </InfoDisclosure>
      {notice && (
        <MessageBar intent={notice.intent} layout="multiline" className="feedback-bar" role="status">
          <MessageBarBody>{notice.text}</MessageBarBody>
        </MessageBar>
      )}
      {pending.error && pending.data && (
        <ErrorPanel title="Pending approvals refresh failed — showing last loaded requests" message={pending.error} onRetry={reload} />
      )}
      {fatalError && <ErrorPanel message={fatalError} onRetry={reload} />}
      {loading && !fatalError && (
        <div className="panel">
          <TableSkeleton label="Loading approval requests…" rows={4} columns={3} />
        </div>
      )}

      {!loading && !fatalError && (
        <>
          <div className="approval-workspace">
            <section className="panel pending-panel" aria-labelledby="pending-heading">
              <div className="panel-header">
                <div>
                  <h2 id="pending-heading" className="panel-title">
                    Pending decisions
                  </h2>
                  <p className="panel-subtitle">Ordered by request time · expired requests are not actionable</p>
                </div>
                <Badge appearance="tint" color={pendingList.length > 0 ? 'warning' : 'success'}>
                  {pendingList.length} pending
                </Badge>
              </div>
              {pendingList.length === 0 ? (
                <EmptyPanel
                  compact
                  icon={<Checkmark24Regular />}
                  title="No approvals are waiting"
                  description="Sensitive writes appear here only when an authenticated agent pauses at the approval gate. Reads and denied calls never create approval requests."
                />
              ) : (
                <ul className="approval-list" aria-label="Pending approval requests">
                  {pendingList.map((approval) => {
                    const title = toolTitle.get(approval.toolName) ?? approval.toolName;
                    return (
                      <li key={approval.id}>
                        <button
                          type="button"
                          className={`selectable-item approval-list-item ${approval.id === selectedId ? 'selected' : ''}`}
                          aria-pressed={approval.id === selectedId}
                          onClick={() => setSelectedId(approval.id)}
                        >
                          <span className={`approval-icon ${approval.isExpired ? 'expired' : ''}`} aria-hidden="true">
                            <Clock24Regular />
                          </span>
                          <span className="approval-list-copy">
                            <span className="approval-list-top">
                              <strong>{title}</strong>
                              <StatusBadge value={approval.status} size="small" />
                            </span>
                            <span className="approval-agent">{approval.agentName ?? approval.agentId}</span>
                            <span className="approval-meta">
                              {approval.userPrincipalName ?? shortId(approval.userObjectId)} · {approval.toolName}
                            </span>
                            <span className={`approval-expiry ${approval.isExpired ? 'expired' : ''}`}>
                              {approval.isExpired ? 'Expired' : 'Expires'} {formatDateTime(approval.expiresAt)}
                              {!approval.isExpired ? ` · ${relativeExpiry(approval.expiresAt)}` : ''}
                            </span>
                          </span>
                        </button>
                      </li>
                    );
                  })}
                </ul>
              )}
              {pendingList.length >= pendingLimit && pendingLimit < HISTORY_MAX_LIMIT && (
                <div className="load-more-row">
                  <span className="panel-footnote">Showing {pendingList.length} pending requests; more may exist on the server.</span>
                  <Button
                    appearance="secondary"
                    size="small"
                    disabled={pending.loading}
                    onClick={() => setPendingLimit((current) => Math.min(HISTORY_MAX_LIMIT, current + HISTORY_PAGE_SIZE))}
                  >
                    Load more pending
                  </Button>
                </div>
              )}
              <p className="panel-footnote">
                Up to {pendingLimit} newest pending requests are listed. Expired records remain visible for audit but cannot be approved.
              </p>
            </section>

            <div className="approval-detail-wrap">
              {selectedId && !canReadDetail ? (
                <section className="panel approval-empty" aria-label="Approval detail">
                  <EmptyPanel
                    compact
                    title="Request details are limited to approvers"
                    description="Exact arguments and decision controls are available to approvers and administrators. The list shows each request's status."
                  />
                </section>
              ) : selectedId ? (
                <ApprovalDetailPanel
                  key={selectedId}
                  approvalId={selectedId}
                  toolTitles={toolTitle}
                  policyNames={policyNames}
                  connectionNames={connectionNames}
                  onDecided={handleDecided}
                  onRefresh={reload}
                />
              ) : (
                <section className="panel approval-empty" aria-label="Approval detail">
                  <EmptyPanel
                    title="Nothing selected"
                    description={
                      pendingList.length === 0
                        ? 'When a sensitive write is paused, select it to inspect the exact arguments before approving or rejecting.'
                        : 'Select a pending request on the left to review its exact arguments and identity binding.'
                    }
                  />
                </section>
              )}
            </div>
          </div>

          <section className="panel table-panel history-panel" aria-labelledby="approval-history-heading">
            <div className="panel-header panel-pad-top">
              <div>
                <h2 id="approval-history-heading" className="panel-title">
                  Decision history
                </h2>
                <p className="panel-subtitle">
                  Latest {historyList.length} decided request{historyList.length === 1 ? '' : 's'} (pending requests excluded). “Approved” means the human decision was recorded and the agent has not yet completed the execution.
                </p>
              </div>
            </div>
            {historyList.length === 0 ? (
              <EmptyPanel compact title="No approval decisions yet" description="Approved, rejected, completed, expired, cancelled, and indeterminate requests remain here as a durable record." />
            ) : (
              <div className="table-scroll" tabIndex={0} role="region" aria-label="Approval decision history table">
                <Table className="data-table data-table-compact" size="small">
                  <TableHeader>
                    <TableRow>
                      <TableHeaderCell>Tool &amp; agent</TableHeaderCell>
                      <TableHeaderCell>Status</TableHeaderCell>
                      <TableHeaderCell>Requested</TableHeaderCell>
                      <TableHeaderCell>Decision</TableHeaderCell>
                      <TableHeaderCell>Expiry</TableHeaderCell>
                      <TableHeaderCell>Approval ID</TableHeaderCell>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {historyList.map((approval) => (
                      <TableRow key={approval.id}>
                        <TableCell>
                          <span className="cell-primary">{toolTitle.get(approval.toolName) ?? approval.toolName}</span>
                          <span className="cell-secondary">
                            {approval.agentName ?? approval.agentId} · {approval.toolName}
                          </span>
                        </TableCell>
                        <TableCell>
                          <StatusBadge value={approval.status} size="small" />
                          {approval.status === 'approved' && <span className="cell-secondary">Awaiting agent retry</span>}
                          {approval.failureCode && <span className="cell-secondary">Failure: {sentenceCase(approval.failureCode)}</span>}
                        </TableCell>
                        <TableCell>
                          <span className="cell-primary nowrap">{formatDateTime(approval.createdAt)}</span>
                          <span className="cell-secondary">By {approval.userPrincipalName ?? approval.userObjectId}</span>
                        </TableCell>
                        <TableCell>
                          <span className="cell-primary">{approval.decidedBy ?? '—'}</span>
                          <span className="cell-secondary">{approval.decidedAt ? formatDateTime(approval.decidedAt) : 'Not decided'}</span>
                          {approval.decisionComment && <span className="cell-secondary cell-description">“{approval.decisionComment}”</span>}
                        </TableCell>
                        <TableCell>
                          <span className="cell-primary nowrap" title={formatDateTime(approval.expiresAt)}>
                            {formatDateTime(approval.expiresAt)}
                          </span>
                          {approval.isExpired && <span className="cell-secondary">Past expiry</span>}
                        </TableCell>
                        <TableCell>
                          <code title={approval.id}>{shortId(approval.id)}</code>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </div>
            )}
            {historyList.length >= historyLimit && historyLimit < HISTORY_MAX_LIMIT && (
              <div className="load-more-row">
                <span className="panel-footnote">Showing {historyList.length} decided requests; more history may exist on the server.</span>
                <Button
                  appearance="secondary"
                  size="small"
                  disabled={all.loading}
                  onClick={() => setHistoryLimit((current) => Math.min(HISTORY_MAX_LIMIT, current + HISTORY_PAGE_SIZE))}
                >
                  Load more history
                </Button>
              </div>
            )}
          </section>
        </>
      )}
    </section>
  );
}

type DecisionKind = 'approve' | 'reject';

function ApprovalDetailPanel({
  approvalId,
  toolTitles,
  policyNames,
  connectionNames,
  onDecided,
  onRefresh,
}: {
  approvalId: string;
  toolTitles: Map<string, string>;
  policyNames: Map<string, string>;
  connectionNames: Map<string, string>;
  onDecided: (message: string) => void;
  onRefresh: () => void;
}) {
  const detail = useAsync<ApprovalDetailView>(
    (signal) => apiGet(`/api/admin/approvals/${encodeURIComponent(approvalId)}`, signal),
    [approvalId],
  );
  const [decision, setDecision] = useState<DecisionKind | null>(null);
  const [comment, setComment] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [decisionError, setDecisionError] = useState<string | undefined>(undefined);

  if (detail.loading && !detail.data) {
    return (
      <section className="panel">
        <TableSkeleton label="Decrypting exact approval arguments…" rows={5} columns={2} />
      </section>
    );
  }
  if (detail.error && !detail.data) {
    return (
      <section className="panel">
        <ErrorPanel title="Approval details could not be loaded" message={detail.error} onRetry={detail.reload} />
      </section>
    );
  }
  if (!detail.data) return null;

  const { approval, arguments: exactArguments, argumentsError } = detail.data;
  const actionable = approval.status === 'pending' && !approval.isExpired;
  const toolTitle = toolTitles.get(approval.toolName) ?? approval.toolName;
  const policyLabel = policyNames.get(approval.policyId) ?? approval.policyId;
  const connectionLabel = connectionNames.get(approval.connectionId) ?? approval.connectionId;

  const openDecision = (kind: DecisionKind) => {
    setComment('');
    setDecisionError(undefined);
    setDecision(kind);
  };

  const submitDecision = async () => {
    if (!decision) return;
    setSubmitting(true);
    setDecisionError(undefined);
    try {
      const result = await apiPost<ApprovalDecisionResponse>(
        `/api/admin/approvals/${encodeURIComponent(approval.id)}/${decision}`,
        { comment: comment.trim() || null },
      );
      setDecision(null);
      onDecided(`${decision === 'approve' ? 'Approved' : 'Rejected'} ${approval.id}: ${result.message}`);
    } catch (error) {
      const message = errorMessage(error);
      if (error instanceof ApiError && error.status === 409) {
        setDecisionError(`${message} Refresh the list to see the latest state before trying again.`);
        onRefresh();
      } else {
        setDecisionError(message);
      }
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <>
      <section className="panel approval-detail" aria-labelledby="approval-detail-heading">
        <div className="detail-head">
          <div>
            <p className="eyebrow">Approval request</p>
            <h2 id="approval-detail-heading" className="detail-title">
              {toolTitle}
            </h2>
            <div className="inline-code-row">
              <code>{approval.id}</code>
              <CopyButton value={approval.id} label="approval ID" />
              <span className="cell-secondary">{approval.toolName}</span>
            </div>
            <p className="detail-description">
              Requested by <strong>{approval.agentName ?? approval.agentId}</strong> · Policy <strong>{policyLabel}</strong> v{approval.policyVersion}
            </p>
          </div>
          <div className="approval-head-badges">
            <div className="badge-cluster">
              <StatusBadge value={approval.status} />
              {approval.isExpired && (
                <Badge appearance="tint" color="danger">
                  Expired
                </Badge>
              )}
            </div>
            <span className={`expiry-callout ${approval.isExpired ? 'expired' : ''}`}>
              <Clock24Regular aria-hidden="true" />
              {approval.isExpired ? 'Expired' : 'Expires'} {formatDateTime(approval.expiresAt)}
              {!approval.isExpired ? ` · ${relativeExpiry(approval.expiresAt)}` : ''}
            </span>
          </div>
        </div>

        {!actionable && (
          <ContextBar tone="warning" label="Not actionable">
            <strong>This request is no longer actionable.</strong>{' '}
            {approval.status === 'pending'
              ? 'The approval window has expired. The agent must request a new approval; this record remains for audit.'
              : `Current status is ${sentenceCase(approval.status)}. Returning to the agent with the exact same arguments would require a new human decision if the previous approval was consumed, rejected, or invalidated.`}
          </ContextBar>
        )}
        {approval.status === 'pending' && !approval.isExpired && (
          <ContextBar tone="neutral" icon={<Shield24Regular />} label="Review guidance">
            <strong>Verify the payload before deciding.</strong> Decrypted arguments are shown only in this review response and are never written to audit metadata or list endpoints. Confirm recipient, subject, content, and context before approving.
          </ContextBar>
        )}

        <section className="arguments-panel" aria-labelledby="arguments-heading">
          <div className="arguments-head">
            <div>
              <h3 id="arguments-heading" className="detail-section-title">
                Exact arguments submitted
              </h3>
              <span className="hash-line">
                hash <code>{shortHash(approval.argumentsHash, 20)}</code>
                <CopyButton value={approval.argumentsHash} label="arguments hash" />
              </span>
            </div>
            {!argumentsError && exactArguments && (
              <CopyButton
                value={JSON.stringify(exactArguments, null, 2)}
                label="exact arguments JSON"
                iconOnly={false}
                copyLabel="Copy JSON"
              />
            )}
          </div>
          {argumentsError ? (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                <strong>Arguments could not be decrypted.</strong> {argumentsError} Do not approve without understanding the intended action. The binding hash remains <code>{approval.argumentsHash}</code>.
              </MessageBarBody>
            </MessageBar>
          ) : exactArguments ? (
            <>
              <ExternalRecipientWarning approval={approval} args={exactArguments} />
              <ArgumentReview approval={approval} args={exactArguments} />
              <details className="raw-arguments">
                <summary>View exact arguments (JSON)</summary>
                <pre className="code-block arguments-code" tabIndex={0} aria-label="Exact approval arguments">
                  <code>{JSON.stringify(exactArguments, null, 2)}</code>
                </pre>
              </details>
            </>
          ) : (
            <ContextBar tone="warning">No decrypted arguments were returned for this request.</ContextBar>
          )}
        </section>

        <section className="detail-section">
          <h3 className="detail-section-title">Identity &amp; binding</h3>
          <dl className="fact-grid request-facts">
            <div>
              <dt>Agent</dt>
              <dd>
                {approval.agentName ?? approval.agentId}
                <span className="inline-code-row">
                  <code>{approval.agentId}</code>
                  <CopyButton value={approval.agentId} label="agent ID" />
                </span>
              </dd>
            </div>
            <div>
              <dt>Connection</dt>
              <dd>
                {connectionLabel}
                <span className="inline-code-row">
                  <code>{approval.connectionId}</code>
                  <CopyButton value={approval.connectionId} label="connection ID" />
                </span>
              </dd>
            </div>
            <div>
              <dt>Policy</dt>
              <dd>
                {policyLabel} · version {approval.policyVersion}
                <span className="inline-code-row">
                  <code>{approval.policyId}</code>
                  <CopyButton value={approval.policyId} label="policy ID" />
                </span>
              </dd>
            </div>
            <div>
              <dt>Tool version</dt>
              <dd>{approval.toolVersion}</dd>
            </div>
            <div>
              <dt>Tenant ID</dt>
              <dd>
                <span className="inline-code-row">
                  <code>{approval.tenantId}</code>
                  <CopyButton value={approval.tenantId} label="tenant ID" />
                </span>
              </dd>
            </div>
            <div>
              <dt>User</dt>
              <dd>
                {approval.userPrincipalName ?? 'No UPN recorded'}
                <span className="inline-code-row">
                  <code>{approval.userObjectId}</code>
                  <CopyButton value={approval.userObjectId} label="user object ID" />
                </span>
              </dd>
            </div>
            <div>
              <dt>Calling client application</dt>
              <dd>
                <span className="inline-code-row">
                  <code>{approval.clientAppId}</code>
                  <CopyButton value={approval.clientAppId} label="calling client ID" />
                </span>
              </dd>
            </div>
            <div>
              <dt>Authentication mode</dt>
              <dd>{authModeLabel(approval.authenticationMode)}</dd>
            </div>
            <div>
              <dt>Requested</dt>
              <dd>{formatDateTime(approval.createdAt)}</dd>
            </div>
            <div>
              <dt>Expires</dt>
              <dd>
                {formatDateTime(approval.expiresAt)} <span className="cell-secondary">({formatTime(approval.expiresAt)})</span>
              </dd>
            </div>
          </dl>
        </section>

        {actionable && (
          <div className="decision-bar">
            <p className="field-help">
              The decision is recorded with your administrator identity. Approving does not execute immediately; the agent must retry the identical request, at which point the approval is revalidated and consumed once.
            </p>
            <div className="button-row">
              <Button appearance="secondary" icon={<Dismiss24Regular />} onClick={() => openDecision('reject')}>
                Reject…
              </Button>
              <Button appearance="primary" icon={<Checkmark24Regular />} onClick={() => openDecision('approve')}>
                Approve…
              </Button>
            </div>
          </div>
        )}
      </section>

      <Dialog open={decision !== null} onOpenChange={(_, data) => !data.open && !submitting && setDecision(null)}>
        <DialogSurface className="form-dialog" aria-label={decision === 'approve' ? 'Confirm approval' : 'Confirm rejection'}>
          <DialogBody>
            <DialogTitle>{decision === 'approve' ? 'Approve this exact action?' : 'Reject this request?'}</DialogTitle>
            <DialogContent>
              <p className="dialog-lede">
                {decision === 'approve'
                  ? `Approving authorizes one execution of ${approval.toolName} by ${approval.agentName ?? approval.agentId} with the exact arguments shown. If the policy, tool version, identity, or arguments differ when the agent retries, approval will not apply.`
                  : `Rejecting records that this ${approval.toolName} request must not execute. The agent will receive a policy-denial error; it may submit a new request if the work changes, which will require a fresh decision.`}
              </p>
              <dl className="decision-recap">
                <div>
                  <dt>Agent</dt>
                  <dd>
                    <strong>{approval.agentName ?? approval.agentId}</strong>
                  </dd>
                </div>
                <div>
                  <dt>Request</dt>
                  <dd>
                    <code>{approval.toolName}</code>
                  </dd>
                </div>
                <div>
                  <dt>Arguments hash</dt>
                  <dd>
                    <code>{shortHash(approval.argumentsHash, 24)}</code>
                  </dd>
                </div>
                <div>
                  <dt>Expires</dt>
                  <dd>{formatDateTime(approval.expiresAt)}</dd>
                </div>
              </dl>
              {decisionError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{decisionError}</MessageBarBody>
                </MessageBar>
              )}
              <div className="form-row">
                <label className="field-label" htmlFor="decision-comment">
                  {decision === 'approve' ? 'Approval comment (optional)' : 'Reason for rejection (optional)'}
                </label>
                <Textarea
                  id="decision-comment"
                  value={comment}
                  onChange={(_, data) => setComment(data.value)}
                  rows={3}
                  resize="vertical"
                  placeholder={decision === 'approve' ? 'For example: Matches the approved customer follow-up.' : 'For example: Recipient is outside the approved audience.'}
                  autoFocus
                />
                <span className="field-help">Comment is stored on the approval record and in the decision audit event. Do not include secrets or sensitive payload content.</span>
              </div>
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setDecision(null)} disabled={submitting}>
                Cancel
              </Button>
              <Button
                appearance={decision === 'approve' ? 'primary' : 'secondary'}
                className={decision === 'reject' ? 'danger-button' : undefined}
                onClick={submitDecision}
                disabled={submitting}
              >
                {submitting ? 'Recording decision…' : decision === 'approve' ? 'Record approval' : 'Record rejection'}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </>
  );
}

function ExternalRecipientWarning({ approval, args }: { approval: ApprovalView; args: unknown }) {
  if (!args || typeof args !== 'object') return null;
  const record = args as Record<string, unknown>;
  const recipients: string[] = [];
  for (const field of ['to', 'cc', 'bcc']) {
    const val = record[field];
    if (Array.isArray(val)) {
      for (const item of val) {
        if (typeof item === 'string' && item.includes('@')) recipients.push(item.trim());
      }
    } else if (typeof val === 'string' && val.includes('@')) {
      recipients.push(val.trim());
    }
  }
  if (recipients.length === 0) return null;
  const senderDomain = approval.userPrincipalName?.split('@')[1]?.toLowerCase();
  const external = senderDomain
    ? recipients.filter((email) => email.split('@')[1]?.toLowerCase() !== senderDomain)
    : [];
  if (external.length === 0) return null;
  return (
    <MessageBar intent="warning" layout="multiline" className="feedback-bar">
      <MessageBarBody>
        <strong>External recipient warning:</strong> This action targets {external.length} external recipient{external.length === 1 ? '' : 's'} outside <code>{senderDomain}</code>: {external.join(', ')}.
      </MessageBarBody>
    </MessageBar>
  );
}

function ArgumentReview({ approval, args }: { approval: ApprovalView; args: Record<string, unknown> }) {
  const entries = Object.entries(args);
  if (entries.length === 0) {
    return <p className="field-help">No arguments were recorded for this request.</p>;
  }

  const emailKeys = new Set(['to', 'cc', 'bcc', 'subject', 'body_text', 'body', 'bodyText', 'replyTo', 'reply_to', 'attachments']);
  const isEmailLike =
    approval.toolName === 'm365_send_email' ||
    ['to', 'subject', 'body_text', 'body'].some((key) => key in args);
  const emailEntries = entries.filter(([key]) => emailKeys.has(key));
  const otherEntries = isEmailLike ? entries.filter(([key]) => !emailKeys.has(key)) : entries;

  if (isEmailLike && emailEntries.length > 0) {
    return (
      <div className="argument-review">
        <dl className="argument-list">
          {emailEntries.map(([key, value]) => {
            const label = argumentLabel(key);
            if (key === 'subject') {
              return (
                <div key={key} className="argument-row">
                  <dt>Subject</dt>
                  <dd className="argument-subject">{renderScalar(value)}</dd>
                </div>
              );
            }
            if (key === 'to' || key === 'cc' || key === 'bcc') {
              return (
                <div key={key} className="argument-row">
                  <dt>{label}</dt>
                  <dd>
                    <RecipientList value={value} />
                  </dd>
                </div>
              );
            }
            if (key === 'body_text' || key === 'body' || key === 'bodyText') {
              return (
                <div key={key} className="argument-row argument-row-body">
                  <dt>Message body</dt>
                  <dd>
                    <div className="argument-body" tabIndex={0} role="region" aria-label="Message body">
                      {renderScalar(value)}
                    </div>
                  </dd>
                </div>
              );
            }
            return (
              <div key={key} className="argument-row">
                <dt>{label}</dt>
                <dd>{renderScalar(value)}</dd>
              </div>
            );
          })}
        </dl>
        {otherEntries.length > 0 && (
          <dl className="argument-list argument-extra">
            {otherEntries.map(([key, value]) => (
              <div key={key} className="argument-row">
                <dt>{argumentLabel(key)}</dt>
                <dd>{renderScalar(value)}</dd>
              </div>
            ))}
          </dl>
        )}
      </div>
    );
  }

  return (
    <dl className="argument-list argument-review">
      {entries.map(([key, value]) => (
        <div key={key} className="argument-row">
          <dt>{argumentLabel(key)}</dt>
          <dd>{renderScalar(value)}</dd>
        </div>
      ))}
    </dl>
  );
}

function RecipientList({ value }: { value: unknown }) {
  const recipients = Array.isArray(value) ? value.map((entry) => String(entry)) : [String(value)];
  return (
    <span className="recipient-list">
      {recipients.map((recipient, index) => (
        <span className="recipient-chip" key={`${recipient}-${index}`}>
          {recipient}
        </span>
      ))}
    </span>
  );
}

function renderScalar(value: unknown): string {
  if (value == null) return '—';
  if (typeof value === 'string') return value;
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  return JSON.stringify(value, null, 2);
}

function argumentLabel(key: string): string {
  switch (key) {
    case 'to':
      return 'To';
    case 'cc':
      return 'Cc';
    case 'bcc':
      return 'Bcc';
    case 'body_text':
    case 'bodyText':
      return 'Message body';
    case 'teamId':
      return 'Team ID';
    case 'channelId':
      return 'Channel ID';
    case 'messageId':
      return 'Message ID';
    default:
      return humanize(key);
  }
}

function relativeExpiry(value: string): string {
  const diff = new Date(value).getTime() - Date.now();
  if (!Number.isFinite(diff) || diff <= 0) return 'expired';
  const minutes = Math.ceil(diff / 60_000);
  if (minutes < 60) return `in ${minutes} min`;
  const hours = Math.floor(minutes / 60);
  const remainingMinutes = minutes % 60;
  return remainingMinutes > 0 ? `in ${hours} h ${remainingMinutes} min` : `in ${hours} h`;
}
