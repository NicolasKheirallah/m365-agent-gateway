import {
  Badge,
  Button,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
} from '@fluentui/react-components';
import {
  ArrowRight16Regular,
  CheckmarkCircle24Regular,
  Clock24Regular,
  Info16Regular,
  Shield24Regular,
  Warning24Regular,
} from '@fluentui/react-icons';
import { Link, useNavigate } from 'react-router-dom';
import { PageHeader, ErrorPanel, EmptyPanel, StatusBadge } from '../components/Feedback';
import { TableSkeleton } from '../components/Primitives';
import { apiGet } from '../lib/api';
import {
  authModeLabel,
  dataModeLabel,
  formatDateTime,
  formatDuration,
  formatNumber,
  formatPercent,
  formatTime,
  sentenceCase,
} from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import type { Overview } from '../lib/types';

export function OverviewPage() {
  const navigate = useNavigate();
  const { data, loading, error, reload } = useAsync<Overview>((signal) => apiGet<Overview>('/api/admin/overview', signal), []);
  useRefreshEvent(reload);

  if (loading && !data) {
    return (
      <section className="page" aria-labelledby="overview-heading">
        <PageHeader
          id="overview-heading"
          title="Overview"
          description="Monitor gateway health, connection provenance, and the work that needs your attention."
        />
        <div className="panel">
          <TableSkeleton label="Loading gateway overview…" rows={6} columns={4} />
        </div>
      </section>
    );
  }
  if (error && !data) {
    return (
      <section className="page" aria-labelledby="overview-heading">
        <PageHeader id="overview-heading" title="Overview" description="Monitor gateway health, connection provenance, and the work that needs your attention." />
        <ErrorPanel title="Could not load the overview" message={error} onRetry={reload} />
      </section>
    );
  }
  if (!data) return null;

  const { metrics, health, cost } = data;
  const synthetic = data.dataMode.startsWith('synthetic');
  const healthy = health.policyEngine.healthy && health.status === 'healthy';
  const hasPending = metrics.pendingApprovals > 0;
  const hasExpired = metrics.expiredPendingApprovals > 0;
  const provenanceCopy = synthetic
    ? 'Requests to synthetic connections return deterministic Contoso sample data and never contact Microsoft Graph. Microsoft-billed consumption is not metered.'
    : 'Live Graph configuration is present but has not been verified against a real tenant from this deployment. Microsoft-billed consumption is not metered.';

  return (
    <section className="page overview-page" aria-labelledby="overview-heading">
      <PageHeader
        id="overview-heading"
        title="Overview"
        description="Monitor gateway health, connection provenance, and the work that needs your attention."
        actions={
          <>
            <Button appearance="secondary" onClick={() => navigate('/activity')}>
              Open activity
            </Button>
            <Button
              appearance={hasPending ? 'primary' : 'secondary'}
              onClick={() => navigate('/approvals')}
              icon={hasPending ? <Clock24Regular /> : undefined}
            >
              Review approvals{hasPending ? ` (${metrics.pendingApprovals})` : ''}
            </Button>
          </>
        }
      />
      {error && <ErrorPanel title="Refresh failed — showing the last loaded overview" message={error} onRetry={reload} />}

      <div className={`panel health-strip ${healthy ? 'healthy' : 'attention'}`} role="status" aria-label="Gateway health">
        <div className="health-summary">
          <span className={`health-symbol ${healthy ? 'ok' : 'warn'}`} aria-hidden="true">
            {healthy ? <CheckmarkCircle24Regular /> : <Warning24Regular />}
          </span>
          <div className="health-copy">
            <strong>{healthy ? 'Gateway ready' : 'Gateway needs attention'}</strong>
            <span>
              Database {health.database} · {health.policyEngine.name} policy engine {health.policyEngine.healthy ? 'active' : 'unavailable'} · {health.syntheticConnectionsActive} synthetic connection{health.syntheticConnectionsActive === 1 ? '' : 's'} active
            </span>
          </div>
        </div>
        <div className="health-meta">
          <span>Refreshed {formatTime(data.generatedAt)}</span>
        </div>
      </div>

      <div className="provenance-line" role="note" aria-label="Data provenance">
        <Info16Regular aria-hidden="true" />
        <strong>{dataModeLabel(data.dataMode)}</strong>
        <span>{provenanceCopy}</span>
      </div>

      {hasPending || hasExpired ? (
        <div className="panel attention-panel" role="status">
          <span className="attention-icon" aria-hidden="true">
            <Clock24Regular />
          </span>
          <div className="attention-copy">
            <strong>
              {hasPending
                ? `${metrics.pendingApprovals} sensit${metrics.pendingApprovals === 1 ? 'ive write is' : 'ive writes are'} waiting for human review`
                : 'Expired approval requests need cleanup'}
            </strong>
            <span>
              {hasExpired
                ? `${metrics.expiredPendingApprovals} request${metrics.expiredPendingApprovals === 1 ? ' is' : 's are'} past expiry and cannot be approved. ${hasPending ? 'Review active requests before they expire.' : ''}`
                : 'Execution is paused until an administrator reviews the exact arguments and records a decision.'}
            </span>
          </div>
          <Button appearance="primary" size="small" icon={<ArrowRight16Regular />} iconPosition="after" onClick={() => navigate('/approvals')}>
            Review approvals
          </Button>
        </div>
      ) : null}

      <div className="metric-strip panel" aria-label="Key gateway metrics">
        <Metric
          label="Active agents"
          value={formatNumber(metrics.agentsActive)}
          detail={`${formatNumber(metrics.agentsTotal)} registered · ${formatNumber(metrics.agentsTotal - metrics.agentsActive)} inactive`}
        />
        <Metric
          label="Requests (24 h)"
          value={formatNumber(metrics.requests24h)}
          detail={`${formatNumber(metrics.completed24h)} completed · ${formatNumber(metrics.approvalRequired24h)} approval pause${metrics.approvalRequired24h === 1 ? '' : 's'}`}
        />
        <Metric
          label="Pending approvals"
          value={formatNumber(metrics.pendingApprovals)}
          detail={hasPending ? 'Human review required' : 'Nothing waiting'}
          attention={hasPending}
        />
        <Metric
          label="Policy denials (24 h)"
          value={formatNumber(metrics.policyDenials24h)}
          detail={`${formatNumber(metrics.denied24h)} denied in total`}
        />
        <Metric
          label="Active connections"
          value={formatNumber(metrics.connectionsActive)}
          detail={`${formatNumber(metrics.connectionsTotal)} configured · ${formatNumber(health.liveConnectionsActive)} live-unverified`}
        />
        <Metric
          label="Error rate (24 h)"
          value={formatPercent(metrics.errorRate24h)}
          detail={`${formatNumber(metrics.failed24h)} failed · ${formatNumber(metrics.denied24h)} denied`}
        />
      </div>

      <div className="overview-grid overview-grid-primary">
        <section className="panel" aria-labelledby="providers-heading">
          <div className="panel-header">
            <div>
              <h3 id="providers-heading" className="panel-title">
                Provider health &amp; provenance
              </h3>
              <p className="panel-subtitle">Each connection states whether it is synthetic or live-unverified.</p>
            </div>
            <Link to="/connections" className="text-link">
              Manage connections
            </Link>
          </div>
          {data.providers.length === 0 ? (
            <EmptyPanel compact title="No connections" description="Create a connection to make Microsoft 365 tools available." />
          ) : (
            <div className="table-scroll" tabIndex={0} role="region" aria-label="Provider health table">
              <Table className="data-table" size="small">
                <TableHeader>
                  <TableRow>
                    <TableHeaderCell>Connection</TableHeaderCell>
                    <TableHeaderCell>Authentication</TableHeaderCell>
                    <TableHeaderCell>Status</TableHeaderCell>
                    <TableHeaderCell>Verification</TableHeaderCell>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {data.providers.map((provider) => (
                    <TableRow key={provider.connectionId}>
                      <TableCell>
                        <span className="cell-primary">{provider.name}</span>
                        <span className="cell-secondary">{provider.provider === 'mock' ? 'Synthetic mock provider' : 'Microsoft Graph provider'}</span>
                      </TableCell>
                      <TableCell>
                        <span className="cell-primary">{authModeLabel(provider.authenticationMode)}</span>
                      </TableCell>
                      <TableCell>
                        <StatusBadge value={provider.status} />
                      </TableCell>
                      <TableCell>
                        <Badge appearance="tint" color={provider.liveVerified ? 'success' : provider.provider === 'mock' ? 'informative' : 'warning'}>
                          {provider.liveVerified ? 'Live verified' : provider.provider === 'mock' ? 'Synthetic data' : 'Live unverified'}
                        </Badge>
                        <span className="cell-secondary cell-wide">{provider.summary}</span>
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </div>
          )}
        </section>

        <section className="panel cost-panel" aria-labelledby="cost-heading">
          <div className="panel-header">
            <div>
              <h3 id="cost-heading" className="panel-title">
                Usage &amp; cost
              </h3>
              <p className="panel-subtitle">Measured locally. Cloud billing is not inferred.</p>
            </div>
          </div>
          <div className="cost-figure">
            <span className="metric-label">Gateway-observed requests (24 h)</span>
            <strong className="cost-number">{formatNumber(cost.gatewayRequestsObserved24h)}</strong>
          </div>
          <dl className="cost-facts">
            <div>
              <dt>Microsoft-billed usage</dt>
              <dd>
                <Badge appearance="outline" color="warning">
                  Not metered
                </Badge>
              </dd>
            </div>
            <div>
              <dt>Estimated currency cost</dt>
              <dd>Not available</dd>
            </div>
          </dl>
          <div className="context-bar">
            <span className="context-bar-icon" aria-hidden="true">
              <Info16Regular />
            </span>
            <div className="context-bar-copy">
              <strong>Gateway counters are local throughput only.</strong> They are not a Microsoft invoice or usage estimate. {cost.note}
            </div>
          </div>
        </section>
      </div>

      <div className="overview-grid overview-grid-even">
        <section className="panel" aria-labelledby="recent-activity-heading">
          <div className="panel-header">
            <div>
              <h3 id="recent-activity-heading" className="panel-title">
                Recent activity
              </h3>
              <p className="panel-subtitle">Latest hash-chained audit events.</p>
            </div>
            <Link to="/activity" className="text-link">
              View all
            </Link>
          </div>
          {data.recentEvents.length === 0 ? (
            <EmptyPanel compact title="No activity yet" description="Tool calls, policy decisions, approvals, and authentication events will appear here." />
          ) : (
            <div className="table-scroll" tabIndex={0} role="region" aria-label="Recent activity table">
              <Table className="data-table" size="small">
                <TableHeader>
                  <TableRow>
                    <TableHeaderCell>Time</TableHeaderCell>
                    <TableHeaderCell>Event</TableHeaderCell>
                    <TableHeaderCell>Outcome</TableHeaderCell>
                    <TableHeaderCell>Context</TableHeaderCell>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {data.recentEvents.map((event) => (
                    <TableRow key={event.id}>
                      <TableCell className="nowrap">
                        <time dateTime={event.timestamp} title={formatDateTime(event.timestamp)}>
                          {formatTime(event.timestamp)}
                        </time>
                      </TableCell>
                      <TableCell>
                        <span className="cell-primary">{sentenceCase(event.eventType.replace('.', ' '))}</span>
                        <span className="cell-secondary">{event.toolName ?? event.actorId}</span>
                      </TableCell>
                      <TableCell>
                        <StatusBadge value={event.outcome} size="small" />
                      </TableCell>
                      <TableCell>
                        <span className="cell-secondary">{event.reasonCode ? sentenceCase(event.reasonCode) : sentenceCase(event.eventType)}</span>
                        {event.latencyMs != null && <span className="cell-secondary">{formatDuration(event.latencyMs)}</span>}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </div>
          )}
        </section>

        <section className="panel" aria-labelledby="denials-heading">
          <div className="panel-header">
            <div>
              <h3 id="denials-heading" className="panel-title">
                Recent policy denials
              </h3>
              <p className="panel-subtitle">Deny-by-default decisions from policy evaluation.</p>
            </div>
            <Link to="/activity" className="text-link">
              Investigate
            </Link>
          </div>
          {data.recentDenials.length === 0 ? (
            <EmptyPanel compact icon={<Shield24Regular />} title="No denials recorded" description="Policy-denied reads and writes will be listed here with a safe reason code." />
          ) : (
            <ul className="denial-list">
              {data.recentDenials.map((event) => (
                <li key={event.id}>
                  <span className="denial-icon" aria-hidden="true">
                    <Shield24Regular />
                  </span>
                  <div>
                    <strong>{event.toolName ?? sentenceCase(event.eventType)}</strong>
                    <span>
                      {sentenceCase(event.reasonCode ?? 'policy_denied')} · {event.agentId ?? event.actorId}
                    </span>
                  </div>
                  <time dateTime={event.timestamp} title={formatDateTime(event.timestamp)}>
                    {formatTime(event.timestamp)}
                  </time>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>
    </section>
  );
}

function Metric({
  label,
  value,
  detail,
  attention = false,
}: {
  label: string;
  value: string;
  detail: string;
  attention?: boolean;
}) {
  return (
    <div className={`metric-card ${attention ? 'metric-attention' : ''}`}>
      <span className="metric-label">{label}</span>
      <strong className="metric-value">{value}</strong>
      <span className="metric-detail">{detail}</span>
    </div>
  );
}
