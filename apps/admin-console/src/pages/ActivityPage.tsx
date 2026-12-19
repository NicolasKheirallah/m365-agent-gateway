import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Badge,
  Button,
  DrawerBody,
  DrawerHeader,
  DrawerHeaderTitle,
  Dropdown,
  MessageBar,
  MessageBarBody,
  Option,
  OverlayDrawer,
} from '@fluentui/react-components';
import { ArrowClockwise24Regular, ArrowDownload24Regular, Dismiss24Regular, ShieldCheckmark24Regular } from '@fluentui/react-icons';
import { EmptyPanel, ErrorPanel, LoadingPanel, NoticeBar, PageIntro, StatusBadge } from '../components/Feedback';
import { apiDownload, apiGet, errorMessage } from '../lib/api';
import { formatDateTime, formatDuration, formatTime, pretty, sentenceCase, shortId } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import type { AgentView, AuditEventView, AuditPageResponse, AuditVerification, ToolsResponse } from '../lib/types';

const PAGE_SIZE = 50;

interface Filters {
  agentId: string;
  tool: string;
  decision: string;
  outcome: string;
  sinceMinutes: string;
}

const EMPTY_FILTERS: Filters = { agentId: 'all', tool: 'all', decision: 'all', outcome: 'all', sinceMinutes: 'all' };

const OUTCOME_OPTIONS = [
  'completed',
  'approval_required',
  'denied',
  'rate_limited',
  'permission_denied',
  'validation_error',
  'not_found',
  'provider_error',
  'indeterminate',
  'failed',
  'rejected',
];

export function buildAuditQuery(filters: Filters, offset: number, nowMs: number): string {
  const params = new URLSearchParams();
  if (filters.agentId !== 'all') params.set('agentId', filters.agentId);
  if (filters.tool !== 'all') params.set('tool', filters.tool);
  if (filters.decision !== 'all') params.set('decision', filters.decision);
  if (filters.outcome !== 'all') params.set('outcome', filters.outcome);
  if (filters.sinceMinutes !== 'all') params.set('since', new Date(nowMs - Number(filters.sinceMinutes) * 60_000).toISOString());
  params.set('limit', String(PAGE_SIZE));
  params.set('offset', String(offset));
  return params.toString();
}

export function ActivityPage() {
  const agents = useAsync<AgentView[]>((signal) => apiGet('/api/admin/agents', signal), []);
  const tools = useAsync<ToolsResponse>((signal) => apiGet('/api/admin/tools', signal), []);
  const [filters, setFilters] = useState<Filters>(EMPTY_FILTERS);
  const [offset, setOffset] = useState(0);
  const [timeAnchor, setTimeAnchor] = useState(() => Date.now());
  const [selected, setSelected] = useState<AuditEventView | null>(null);
  const [verification, setVerification] = useState<AuditVerification | null>(null);
  const [verifying, setVerifying] = useState(false);
  const [verifyError, setVerifyError] = useState<string | undefined>(undefined);
  const [verifiedLocallyAt, setVerifiedLocallyAt] = useState<string | undefined>(undefined);
  const [exporting, setExporting] = useState(false);
  const [exportStatus, setExportStatus] = useState<string | undefined>(undefined);
  const verifyRequest = useRef(0);

  const query = useMemo(() => buildAuditQuery(filters, offset, timeAnchor), [filters, offset, timeAnchor]);

  const audit = useAsync<AuditPageResponse>((signal) => apiGet<AuditPageResponse>(`/api/admin/audit?${query}`, signal), [query, timeAnchor], { clearOnDepsChange: true });

  const verify = useCallback(async () => {
    const requestId = ++verifyRequest.current;
    setVerifying(true);
    setVerifyError(undefined);
    try {
      const result = await apiGet<AuditVerification>('/api/admin/audit/verify');
      if (requestId !== verifyRequest.current) return;
      setVerification(result);
      setVerifiedLocallyAt(new Date().toISOString());
    } catch (error) {
      if (requestId !== verifyRequest.current) return;
      setVerification(null);
      setVerifyError(errorMessage(error));
    } finally {
      if (requestId === verifyRequest.current) setVerifying(false);
    }
  }, []);

  useEffect(() => {
    void verify();
  }, [verify]);

  const refresh = useCallback(() => {
    setTimeAnchor(Date.now());
    agents.reload();
    tools.reload();
    void verify();
    setExportStatus(undefined);
  }, [agents, tools, verify]);
  useRefreshEvent(refresh);

  const exportAudit = useCallback(async () => {
    setExporting(true);
    setExportStatus('Exporting matching audit events…');
    try {
      // Exports always evaluate the relative time window against export time.
      const exportQuery = buildAuditQuery(filters, offset, Date.now());
      const fileName = await apiDownload(`/api/admin/audit/export?${exportQuery}`, 'm365-audit-export.json');
      setExportStatus(`Exported audit metadata as ${fileName}.`);
    } catch (error) {
      setExportStatus(`Export failed: ${errorMessage(error)}`);
    } finally {
      setExporting(false);
    }
  }, [filters, offset]);

  const updateFilter = (key: keyof Filters, value: string) => {
    setFilters((current) => ({ ...current, [key]: value }));
    setOffset(0);
    setTimeAnchor(Date.now());
    setExportStatus(undefined);
  };

  const activeFilterCount = Object.entries(filters).filter(([key, value]) => value !== 'all' && key !== 'sinceMinutes').length + (filters.sinceMinutes !== 'all' ? 1 : 0);
  const page = audit.data;
  const total = page?.total ?? 0;
  const from = total === 0 ? 0 : offset + 1;
  const to = page ? Math.min(offset + page.items.length, total) : 0;

  return (
    <section className="page" aria-labelledby="activity-heading">
      <PageIntro
        id="activity-heading"
        title="Audit trail and policy decisions"
        description="Inspect authentication, policy, approval, and tool events. Every record is append-only in normal operation and chained to the previous record's SHA-256 hash; metadata excludes credentials, tokens, and tool arguments."
        actions={
          <Button appearance="secondary" icon={<ShieldCheckmark24Regular />} onClick={() => void verify()} disabled={verifying}>
            {verifying ? 'Verifying chain…' : 'Verify hash chain'}
          </Button>
        }
      />
      {verification && (
        <MessageBar intent={verification.valid ? 'success' : 'error'} layout="multiline" className="feedback-bar" role="status">
          <MessageBarBody>
            <strong>{verification.valid ? 'Audit chain verified.' : 'Audit chain verification FAILED.'}</strong> {verification.summary}{' '}
            {verification.firstBrokenEventId != null ? `First broken event ID: ${verification.firstBrokenEventId}.` : ''}{' '}
            {verifiedLocallyAt ? `Checked at ${formatTime(verifiedLocallyAt)}.` : ''}
            {!verification.valid && ' Stop tool execution, preserve the database, and investigate immediately.'}
          </MessageBarBody>
        </MessageBar>
      )}
      {verifyError && <ErrorPanel title="Audit chain verification could not run" message={verifyError} onRetry={() => void verify()} />}
      <NoticeBar intent="info" title="How to read this log">
        Policy decisions use <code>allow</code>, <code>deny</code>, <code>require_approval</code>, or <code>not_evaluated</code>. Reasons are stable safe codes, never raw exception text. Search filters are exact-match; tool and approval arguments are intentionally absent from audit records.
      </NoticeBar>

      <div className="panel">
        <div className="filter-grid" role="group" aria-label="Audit filters">
          <div className="filter-field">
            <label className="field-label" htmlFor="filter-agent">
              Agent
            </label>
            <Dropdown
              id="filter-agent"
              value={filters.agentId === 'all' ? 'All agents' : agents.data?.find((agent) => agent.id === filters.agentId)?.name ?? filters.agentId}
              selectedOptions={[filters.agentId]}
              onOptionSelect={(_, data) => updateFilter('agentId', data.optionValue ?? 'all')}
            >
              <Option value="all">All agents</Option>
              {(agents.data ?? []).map((agent) => (
                <Option key={agent.id} value={agent.id} text={agent.name}>
                  {agent.name}
                </Option>
              ))}
            </Dropdown>
          </div>
          <div className="filter-field">
            <label className="field-label" htmlFor="filter-tool">
              Tool
            </label>
            <Dropdown
              id="filter-tool"
              value={filters.tool === 'all' ? 'All tools' : filters.tool}
              selectedOptions={[filters.tool]}
              onOptionSelect={(_, data) => updateFilter('tool', data.optionValue ?? 'all')}
            >
              <Option value="all">All tools</Option>
              {(tools.data?.tools ?? []).map((tool) => (
                <Option key={tool.name} value={tool.name} text={tool.name}>
                  {tool.title} · {tool.name}
                </Option>
              ))}
            </Dropdown>
          </div>
          <div className="filter-field">
            <label className="field-label" htmlFor="filter-decision">
              Policy decision
            </label>
            <Dropdown
              id="filter-decision"
              value={filters.decision === 'all' ? 'All decisions' : sentenceCase(filters.decision)}
              selectedOptions={[filters.decision]}
              onOptionSelect={(_, data) => updateFilter('decision', data.optionValue ?? 'all')}
            >
              <Option value="all">All decisions</Option>
              <Option value="allow">Allow</Option>
              <Option value="deny">Deny</Option>
              <Option value="require_approval">Require approval</Option>
              <Option value="not_evaluated">Not evaluated</Option>
            </Dropdown>
          </div>
          <div className="filter-field">
            <label className="field-label" htmlFor="filter-outcome">
              Outcome
            </label>
            <Dropdown
              id="filter-outcome"
              value={filters.outcome === 'all' ? 'All outcomes' : sentenceCase(filters.outcome)}
              selectedOptions={[filters.outcome]}
              onOptionSelect={(_, data) => updateFilter('outcome', data.optionValue ?? 'all')}
            >
              <Option value="all">All outcomes</Option>
              {OUTCOME_OPTIONS.map((outcome) => (
                <Option key={outcome} value={outcome} text={sentenceCase(outcome)}>
                  {sentenceCase(outcome)}
                </Option>
              ))}
            </Dropdown>
          </div>
          <div className="filter-field">
            <label className="field-label" htmlFor="filter-since">
              Time window
            </label>
            <Dropdown
              id="filter-since"
              value={sinceLabel(filters.sinceMinutes)}
              selectedOptions={[filters.sinceMinutes]}
              onOptionSelect={(_, data) => updateFilter('sinceMinutes', data.optionValue ?? 'all')}
            >
              <Option value="all">All recorded time</Option>
              <Option value="15">Last 15 minutes</Option>
              <Option value="60">Last hour</Option>
              <Option value="1440">Last 24 hours</Option>
              <Option value="10080">Last 7 days</Option>
            </Dropdown>
          </div>
          <div className="filter-actions">
            <Button
              appearance="secondary"
              onClick={() => {
                setFilters(EMPTY_FILTERS);
                setOffset(0);
                setExportStatus(undefined);
              }}
              disabled={activeFilterCount === 0}
            >
              Clear filters{activeFilterCount > 0 ? ` (${activeFilterCount})` : ''}
            </Button>
            <Button
              appearance="secondary"
              icon={<ArrowDownload24Regular />}
              onClick={() => void exportAudit()}
              disabled={exporting}
              aria-label="Export matching audit events as JSON"
              title="Download up to 5,000 newest matching events as audit metadata JSON (not a signed/WORM archive)"
            >
              {exporting ? 'Exporting…' : 'Export JSON'}
            </Button>
            <Button appearance="subtle" icon={<ArrowClockwise24Regular />} onClick={refresh} aria-label="Refresh audit events">
              Refresh
            </Button>
          </div>
        </div>

        <div className="toolbar-summary row-between" role="status">
          <span>
            {audit.loading ? 'Loading audit events…' : total === 0 ? 'No matching audit events' : `Showing ${from}–${to} of ${total} event${total === 1 ? '' : 's'}`}
            {activeFilterCount > 0 ? ` · ${activeFilterCount} active filter${activeFilterCount === 1 ? '' : 's'}` : ''}
            {exportStatus ? ` · ${exportStatus}` : ''}
          </span>
          {page && page.limit !== PAGE_SIZE && <span>Server page size {page.limit}</span>}
        </div>

        {audit.loading && !audit.data && <LoadingPanel label="Loading audit events…" />}
        {audit.error && !audit.data && <ErrorPanel message={audit.error} onRetry={refresh} />}
        {audit.error && audit.data && <ErrorPanel title="Refresh failed — showing last loaded events" message={audit.error} onRetry={refresh} />}
        {!audit.loading && !audit.error && page?.items.length === 0 && (
          <EmptyPanel
            title={activeFilterCount > 0 ? 'No events match these filters' : 'No audit events recorded yet'}
            description={activeFilterCount > 0 ? 'Try a wider time window, another agent or tool, or clear the filters.' : 'Calls, decisions, authentication attempts, and administrative changes will be recorded here in hash-chained order.'}
            action={
              activeFilterCount > 0 ? (
                <Button
                  appearance="secondary"
                  onClick={() => {
                    setFilters(EMPTY_FILTERS);
                    setOffset(0);
                  }}
                >
                  Clear filters
                </Button>
              ) : undefined
            }
          />
        )}
        {page && page.items.length > 0 && (
          <>
            <div className="table-scroll" tabIndex={0} role="region" aria-label="Audit events table">
              <table className="data-table data-table-compact audit-table">
                <thead>
                  <tr>
                    <th scope="col">Time</th>
                    <th scope="col">Event</th>
                    <th scope="col">Actor / tool</th>
                    <th scope="col">Policy decision</th>
                    <th scope="col">Outcome</th>
                    <th scope="col">Detail</th>
                  </tr>
                </thead>
                <tbody>
                  {page.items.map((event) => (
                    <tr key={event.id} className={selected?.id === event.id ? 'row-selected' : undefined}>
                      <td className="nowrap">
                        <time dateTime={event.timestamp} title={formatDateTime(event.timestamp)}>
                          {formatDateTime(event.timestamp)}
                        </time>
                        <span className="cell-secondary">#{event.id}</span>
                      </td>
                      <td>
                        <span className="cell-primary">{sentenceCase(event.eventType.replace('.', ' '))}</span>
                        <span className="cell-secondary">{event.eventType}</span>
                      </td>
                      <td>
                        <span className="cell-primary">{event.toolName ?? event.actorId}</span>
                        <span className="cell-secondary">
                          {event.agentId ? `Agent ${event.agentId}` : `${sentenceCase(event.actorType)} ${shortId(event.actorId)}`}
                        </span>
                      </td>
                      <td>
                        {event.policyDecision ? <StatusBadge value={event.policyDecision} /> : <span className="muted">—</span>}
                      </td>
                      <td>
                        <StatusBadge value={event.outcome} />
                      </td>
                      <td>
                        <span className="cell-secondary">{event.reasonCode ? sentenceCase(event.reasonCode) : '—'}</span>
                        {event.latencyMs != null && <span className="cell-secondary">{formatDuration(event.latencyMs)}</span>}
                        <Button size="small" appearance="subtle" onClick={() => setSelected(event)} aria-label={`Inspect audit event ${event.id}`}>
                          Inspect
                        </Button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="pagination-bar">
              <span>
                Page {Math.floor(offset / PAGE_SIZE) + 1} of {Math.max(1, Math.ceil(total / PAGE_SIZE))}
              </span>
              <div className="button-row">
                <Button size="small" appearance="secondary" disabled={offset === 0 || audit.loading} onClick={() => setOffset(Math.max(0, offset - PAGE_SIZE))}>
                  Previous
                </Button>
                <Button size="small" appearance="secondary" disabled={offset + PAGE_SIZE >= total || audit.loading} onClick={() => setOffset(offset + PAGE_SIZE)}>
                  Next
                </Button>
              </div>
            </div>
          </>
        )}
        <p className="panel-footnote">
          Audit timestamps come from the configured gateway clock. Filters apply before pagination. Newest events are first; exact chain order is verified by event ID and is independent of the display ordering.
        </p>
      </div>

      <OverlayDrawer open={Boolean(selected)} position="end" size="medium" onOpenChange={(_, data) => !data.open && setSelected(null)}>
        <DrawerHeader>
          <DrawerHeaderTitle
            action={
              <Button appearance="subtle" aria-label="Close event details" icon={<Dismiss24Regular />} onClick={() => setSelected(null)} />
            }
          >
            Audit event #{selected?.id}
          </DrawerHeaderTitle>
        </DrawerHeader>
        <DrawerBody>
          {selected && <AuditEventDetails event={selected} />}
        </DrawerBody>
      </OverlayDrawer>
    </section>
  );
}

function AuditEventDetails({ event }: { event: AuditEventView }) {
  const metadata = event.metadata ?? {};
  const hasMetadata = Object.keys(metadata).length > 0;
  return (
    <div className="event-details">
      <div className="event-badges">
        <Badge appearance="tint" color="informative">
          {event.eventType}
        </Badge>
        <StatusBadge value={event.outcome} />
        {event.policyDecision && <StatusBadge value={event.policyDecision} label={`Policy: ${sentenceCase(event.policyDecision)}`} />}
      </div>
      {event.reasonCode && (
        <MessageBar intent={event.outcome === 'completed' || event.outcome === 'allow' ? 'success' : event.outcome === 'denied' ? 'error' : 'warning'} layout="multiline">
          <MessageBarBody>
            <strong>Reason code:</strong> <code>{event.reasonCode}</code>
          </MessageBarBody>
        </MessageBar>
      )}
      <dl className="detail-list">
        <EventField label="Timestamp" value={formatDateTime(event.timestamp)} />
        <EventField label="Correlation ID" value={event.correlationId} mono />
        <EventField label="Request ID" value={event.requestId ?? '—'} mono />
        <EventField label="Event type" value={event.eventType} />
        <EventField label="Actor" value={`${event.actorType} · ${event.actorId}`} />
        <EventField label="Agent ID" value={event.agentId ?? '—'} mono />
        <EventField label="Tenant ID" value={event.tenantId ?? '—'} mono />
        <EventField label="User object ID" value={event.userObjectId ?? '—'} mono />
        <EventField label="Tool" value={event.toolName ?? '—'} />
        <EventField label="Operation" value={event.operation ?? '—'} />
        <EventField label="Authentication mode" value={event.authenticationMode ?? '—'} />
        <EventField label="Policy" value={event.policyId ? `${event.policyId}${event.policyVersion ? ` v${event.policyVersion}` : ''}` : '—'} />
        <EventField label="Policy decision" value={event.policyDecision ?? '—'} />
        <EventField label="Approval ID" value={event.approvalId ?? '—'} mono />
        <EventField label="Outcome" value={event.outcome ?? '—'} />
        <EventField label="Error category" value={event.errorCategory ?? '—'} />
        <EventField label="Latency" value={formatDuration(event.latencyMs)} />
      </dl>
      <section className="event-section">
        <h4 className="detail-section-title">Metadata</h4>
        {hasMetadata ? (
          <pre className="code-block" tabIndex={0}>
            <code>{pretty(metadata)}</code>
          </pre>
        ) : (
          <p className="field-help">No metadata recorded for this event. Arguments, message content, and credentials are never stored here.</p>
        )}
      </section>
      <section className="event-section">
        <h4 className="detail-section-title">Hash chain</h4>
        <span className="field-label">Previous hash</span>
        <code className="hash-block">{event.previousHash}</code>
        <span className="field-label">Event hash</span>
        <code className="hash-block">{event.eventHash}</code>
        <p className="field-help">Each hash commits the canonical event fields and the previous hash. Changing or removing a record breaks verification from that event onward.</p>
      </section>
    </div>
  );
}

function EventField({ label, value, mono = false }: { label: string; value: string; mono?: boolean }) {
  return (
    <div>
      <dt>{label}</dt>
      <dd>{mono ? <code className="break-code">{value}</code> : value}</dd>
    </div>
  );
}

function sinceLabel(value: string): string {
  switch (value) {
    case '15':
      return 'Last 15 minutes';
    case '60':
      return 'Last hour';
    case '1440':
      return 'Last 24 hours';
    case '10080':
      return 'Last 7 days';
    default:
      return 'All recorded time';
  }
}
