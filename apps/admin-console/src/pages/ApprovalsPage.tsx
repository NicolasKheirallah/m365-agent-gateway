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
  Textarea,
} from '@fluentui/react-components';
import { Checkmark24Regular, Clock24Regular, Dismiss24Regular } from '@fluentui/react-icons';
import { EmptyPanel, ErrorPanel, LoadingPanel, NoticeBar, PageIntro, StatusBadge } from '../components/Feedback';
import { apiGet, apiPost, ApiError, errorMessage } from '../lib/api';
import { authModeLabel, formatDateTime, formatTime, sentenceCase, shortHash, shortId } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import type {
  ApprovalDecisionResponse,
  ApprovalDetailView,
  ApprovalView,
  ToolsResponse,
} from '../lib/types';

const HISTORY_PAGE_SIZE = 50;
const HISTORY_MAX_LIMIT = 200;

export function ApprovalsPage() {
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
  const tools = useAsync<ToolsResponse>((signal) => apiGet('/api/admin/tools', signal), []);
  const [selectedId, setSelectedId] = useState('');
  const [notice, setNotice] = useState<{ intent: 'success' | 'warning' | 'info'; text: string } | undefined>(undefined);

  const reload = useCallback(() => {
    pending.reload();
    all.reload();
  }, [pending, all]);
  useRefreshEvent(reload);

  const pendingList = pending.data ?? [];
  const historyList = useMemo(() => all.data ?? [], [all.data]);
  const toolTitle = useMemo(() => new Map((tools.data?.tools ?? []).map((tool) => [tool.name, tool.title])), [tools.data]);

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
      <PageIntro
        id="approvals-heading"
        title="Human review for sensitive writes"
        description="Writes such as sending email and posting Teams messages pause here. Each request is bound to exact canonical arguments, the requesting user and tenant, agent, policy version, tool version, and connection."
        actions={
          pending.data && pending.data.length > 0 ? (
            <Badge appearance="tint" color="warning" size="large">
              {pending.data.length} awaiting decision
            </Badge>
          ) : undefined
        }
      />
      <NoticeBar intent="info" title="What an approval means">
        Approving allows one execution by the requesting agent with the exact arguments shown. Approval is consumed atomically immediately before the provider call. Replaying the request, changing arguments, rotating policy version, switching user or tenant, or waiting past expiry requires a fresh human decision. The provider call is not automatically retried after a transient failure.
      </NoticeBar>
      {notice && (
        <MessageBar intent={notice.intent} layout="multiline" className="feedback-bar">
          <MessageBarBody>{notice.text}</MessageBarBody>
        </MessageBar>
      )}
      {pending.error && pending.data && (
        <ErrorPanel title="Pending approvals refresh failed — showing last loaded requests" message={pending.error} onRetry={reload} />
      )}
      {loading && <LoadingPanel label="Loading approval requests…" />}
      {fatalError && <ErrorPanel message={fatalError} onRetry={reload} />}

      {!loading && !fatalError && (
        <>
          <div className="approval-workspace">
            <section className="panel pending-panel" aria-labelledby="pending-heading">
              <div className="panel-header">
                <div>
                  <h3 id="pending-heading" className="panel-title">
                    Pending decisions
                  </h3>
                  <p className="panel-subtitle">Ordered by request time, up to {pendingLimit} newest pending requests. Expired requests are not actionable.</p>
                </div>
                <Badge appearance="tint" color={pendingList.length > 0 ? 'warning' : 'success'}>
                  {pendingList.length} pending
                </Badge>
              </div>
              {pendingList.length === 0 ? (
                <EmptyPanel
                  title="No approvals are waiting"
                  description="Sensitive writes appear here only when an authenticated agent pauses at the approval gate. Reads and denied calls never create approval requests."
                />
              ) : (
                <ul className="approval-list" aria-label="Pending approval requests">
                  {pendingList.map((approval) => (
                    <li key={approval.id}>
                      <button
                        type="button"
                        className={`approval-list-item ${approval.id === selectedId ? 'selected' : ''}`}
                        aria-pressed={approval.id === selectedId}
                        onClick={() => setSelectedId(approval.id)}
                      >
                        <span className="approval-icon" aria-hidden="true">
                          <Clock24Regular />
                        </span>
                        <span className="approval-list-copy">
                          <span className="approval-list-top">
                            <strong>{toolTitle.get(approval.toolName) ?? approval.toolName}</strong>
                            <StatusBadge value={approval.status} />
                          </span>
                          <span className="approval-agent">{approval.agentName ?? approval.agentId}</span>
                          <span className="approval-meta">
                            {approval.userPrincipalName ?? approval.userObjectId} · {toolName(approval.toolName)}
                          </span>
                          <span className="approval-expiry">
                            {approval.isExpired ? 'Expired' : 'Expires'} {formatDateTime(approval.expiresAt)}
                          </span>
                        </span>
                      </button>
                    </li>
                  ))}
                </ul>
              )}
              {pendingList.length >= pendingLimit && pendingLimit < HISTORY_MAX_LIMIT && (
                <div className="panel-actions" style={{ marginTop: '0.75rem', justifyContent: 'space-between' }}>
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
            </section>

            <div className="approval-detail-wrap">
              {selectedId ? (
                <ApprovalDetailPanel key={selectedId} approvalId={selectedId} onDecided={handleDecided} onRefresh={reload} />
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

          <section className="panel history-panel" aria-labelledby="approval-history-heading">
            <div className="panel-header">
              <div>
                <h3 id="approval-history-heading" className="panel-title">
                  Decision history
                </h3>
                <p className="panel-subtitle">
                  Latest {historyList.length} decided request{historyList.length === 1 ? '' : 's'} (pending requests excluded). “Approved” means the human decision was recorded and the agent has not yet completed the execution.
                </p>
              </div>
            </div>
            {historyList.length === 0 ? (
              <EmptyPanel title="No approval decisions yet" description="Approved, rejected, completed, expired, cancelled, and indeterminate requests remain here as a durable record." />
            ) : (
              <div className="table-scroll" tabIndex={0} role="region" aria-label="Approval decision history table">
                <table className="data-table data-table-compact">
                  <thead>
                    <tr>
                      <th scope="col">Tool &amp; agent</th>
                      <th scope="col">Status</th>
                      <th scope="col">Requested</th>
                      <th scope="col">Decision</th>
                      <th scope="col">Expiry</th>
                      <th scope="col">Approval ID</th>
                    </tr>
                  </thead>
                  <tbody>
                    {historyList.map((approval) => (
                      <tr key={approval.id}>
                        <td>
                          <span className="cell-primary">{toolTitle.get(approval.toolName) ?? approval.toolName}</span>
                          <span className="cell-secondary">
                            {approval.agentName ?? approval.agentId} · {approval.toolName}
                          </span>
                        </td>
                        <td>
                          <StatusBadge value={approval.status} />
                          {approval.status === 'approved' && <span className="cell-secondary">Awaiting agent retry</span>}
                          {approval.failureCode && <span className="cell-secondary">Failure: {sentenceCase(approval.failureCode)}</span>}
                        </td>
                        <td>
                          <span className="cell-primary nowrap">{formatDateTime(approval.createdAt)}</span>
                          <span className="cell-secondary">By {approval.userPrincipalName ?? approval.userObjectId}</span>
                        </td>
                        <td>
                          <span className="cell-primary">{approval.decidedBy ?? '—'}</span>
                          <span className="cell-secondary">{approval.decidedAt ? formatDateTime(approval.decidedAt) : 'Not decided'}</span>
                          {approval.decisionComment && <span className="cell-secondary cell-description">“{approval.decisionComment}”</span>}
                        </td>
                        <td>
                          <span className="cell-primary nowrap" title={formatDateTime(approval.expiresAt)}>
                            {formatDateTime(approval.expiresAt)}
                          </span>
                          {approval.isExpired && <span className="cell-secondary">Past expiry</span>}
                        </td>
                        <td>
                          <code title={approval.id}>{shortId(approval.id)}</code>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            {historyList.length >= historyLimit && historyLimit < HISTORY_MAX_LIMIT && (
              <div className="panel-actions" style={{ marginTop: '0.75rem', justifyContent: 'space-between' }}>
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

function toolName(name: string): string {
  return name;
}

type DecisionKind = 'approve' | 'reject';

function ApprovalDetailPanel({
  approvalId,
  onDecided,
  onRefresh,
}: {
  approvalId: string;
  onDecided: (message: string) => void;
  onRefresh: () => void;
}) {
  const detail = useAsync<ApprovalDetailView>((signal) => apiGet(`/api/admin/approvals/${encodeURIComponent(approvalId)}`, signal), [approvalId]);
  const [decision, setDecision] = useState<DecisionKind | null>(null);
  const [comment, setComment] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [decisionError, setDecisionError] = useState<string | undefined>(undefined);

  if (detail.loading && !detail.data) return <section className="panel"><LoadingPanel label="Decrypting exact approval arguments…" /></section>;
  if (detail.error && !detail.data) return <section className="panel"><ErrorPanel message={detail.error} onRetry={detail.reload} /></section>;
  if (!detail.data) return null;

  const { approval, arguments: exactArguments, argumentsError } = detail.data;
  const actionable = approval.status === 'pending' && !approval.isExpired;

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
            <p className="eyebrow">Approval request · {approval.id}</p>
            <h3 id="approval-detail-heading" className="detail-title">
              {approval.toolName}
            </h3>
            <p className="detail-description">
              Requested by <strong>{approval.agentName ?? approval.agentId}</strong> · policy <code>{approval.policyId}</code> v{approval.policyVersion}
            </p>
          </div>
          <div className="badge-cluster">
            <StatusBadge value={approval.status} />
            {approval.isExpired && (
              <Badge appearance="tint" color="danger">
                Expired
              </Badge>
            )}
          </div>
        </div>

        {!actionable && (
          <NoticeBar intent="warning" title="This request is no longer actionable">
            {approval.status === 'pending'
              ? 'The approval window has expired. The agent must request a new approval; this record remains for audit.'
              : `Current status is ${sentenceCase(approval.status)}. Returning to the agent with the exact same arguments would require a new human decision if the previous approval was consumed, rejected, or invalidated.`}
          </NoticeBar>
        )}
        {approval.status === 'pending' && !approval.isExpired && (
          <NoticeBar intent="info" title="Verify the payload before deciding">
            Decrypted arguments are shown only in this review response and are never written to audit metadata or list endpoints. Confirm the recipient, subject, content, and context match the work you expect.
          </NoticeBar>
        )}

        <div className="arguments-panel">
          <div className="arguments-head">
            <h4 className="detail-section-title">Exact arguments submitted</h4>
            <code title={approval.argumentsHash}>hash {shortHash(approval.argumentsHash, 20)}</code>
          </div>
          {argumentsError ? (
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                <strong>Arguments could not be decrypted.</strong> {argumentsError} Do not approve without understanding the intended action. The binding hash remains {approval.argumentsHash}.
              </MessageBarBody>
            </MessageBar>
          ) : (
            <pre className="code-block arguments-code" tabIndex={0} aria-label="Exact approval arguments">
              <code>{JSON.stringify(exactArguments, null, 2)}</code>
            </pre>
          )}
        </div>

        <div className="detail-section">
          <h4 className="detail-section-title">Identity &amp; binding</h4>
          <dl className="detail-list detail-list-two">
            <div>
              <dt>Agent</dt>
              <dd>
                {approval.agentName ?? approval.agentId}
                <code className="block-code">{approval.agentId}</code>
              </dd>
            </div>
            <div>
              <dt>Tenant</dt>
              <dd>
                <code className="block-code">{approval.tenantId}</code>
              </dd>
            </div>
            <div>
              <dt>User object ID</dt>
              <dd>
                <code className="block-code">{approval.userObjectId}</code>
                {approval.userPrincipalName && <span className="cell-secondary">{approval.userPrincipalName}</span>}
              </dd>
            </div>
            <div>
              <dt>Calling client application</dt>
              <dd>
                <code className="block-code">{approval.clientAppId}</code>
              </dd>
            </div>
            <div>
              <dt>Authentication mode</dt>
              <dd>{authModeLabel(approval.authenticationMode)}</dd>
            </div>
            <div>
              <dt>Connection</dt>
              <dd>
                <code className="block-code">{approval.connectionId}</code>
              </dd>
            </div>
            <div>
              <dt>Policy</dt>
              <dd>
                <code>{approval.policyId}</code> · version {approval.policyVersion}
              </dd>
            </div>
            <div>
              <dt>Tool version</dt>
              <dd>{approval.toolVersion}</dd>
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
        </div>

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
              <div className="decision-recap">
                <div>
                  <span className="fact-label">Agent</span>
                  <strong>{approval.agentName ?? approval.agentId}</strong>
                </div>
                <div>
                  <span className="fact-label">Request</span>
                  <code>{approval.toolName}</code>
                </div>
                <div>
                  <span className="fact-label">Arguments hash</span>
                  <code>{shortHash(approval.argumentsHash, 24)}</code>
                </div>
                <div>
                  <span className="fact-label">Expires</span>
                  <span>{formatDateTime(approval.expiresAt)}</span>
                </div>
              </div>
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
