import { Badge, Button } from '@fluentui/react-components';
import {
  Bot24Regular,
  Clock24Regular,
  PlugConnected24Regular,
  Pulse24Regular,
  Shield24Regular,
} from '@fluentui/react-icons';
import { Link, useNavigate } from 'react-router-dom';
import { EmptyPanel, ErrorPanel, LoadingPanel, NoticeBar, PageIntro, StatusBadge } from '../components/Feedback';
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

  if (loading && !data) return <PageSection><LoadingPanel label="Loading gateway overview…" /></PageSection>;
  if (error && !data) return <PageSection><ErrorPanel message={error} onRetry={reload} /></PageSection>;
  if (!data) return null;

  const { metrics, health, cost } = data;
  const synthetic = data.dataMode.startsWith('synthetic');
  const healthy = health.policyEngine.healthy && health.status === 'healthy';

  return (
    <section className="page" aria-labelledby="overview-heading">
      <PageIntro
        id="overview-heading"
        title="Gateway posture at a glance"
        description="Operational signals from this self-hosted gateway. Data provenance is labelled explicitly so synthetic demonstrations are never mistaken for live Microsoft 365 verification."
        actions={
          <>
            <Button appearance={metrics.pendingApprovals > 0 ? 'primary' : 'secondary'} onClick={() => navigate('/approvals')}>
              Review approvals{metrics.pendingApprovals > 0 ? ` (${metrics.pendingApprovals})` : ''}
            </Button>
            <Button appearance="secondary" onClick={() => navigate('/activity')}>
              Open activity log
            </Button>
          </>
        }
      />
      {error && <ErrorPanel title="Refresh failed — showing the last loaded overview" message={error} onRetry={reload} />}
      <NoticeBar intent={synthetic ? 'info' : 'warning'} title={`Data mode: ${dataModeLabel(data.dataMode)}`}>
        {synthetic
          ? 'Requests to mock connections return deterministic Contoso sample data and never contact Microsoft Graph. Microsoft-billed consumption is not metered.'
          : 'Live Graph configuration is present but has not been verified against a real tenant from this deployment. Microsoft-billed consumption is not metered.'}
      </NoticeBar>

      <div className={`health-strip ${healthy ? 'healthy' : 'degraded'}`} role="status">
        <span className={`health-indicator ${healthy ? 'ok' : 'warn'}`} aria-hidden="true">
          <Pulse24Regular />
        </span>
        <div className="health-copy">
          <strong>{healthy ? 'Gateway ready' : 'Gateway needs attention'}</strong>
          <span>
            Database: {health.database} · Policy engine: {health.policyEngine.name} ({health.policyEngine.summary})
            {health.syntheticConnectionsActive > 0 ? ` · ${health.syntheticConnectionsActive} synthetic connection${health.syntheticConnectionsActive === 1 ? '' : 's'} active` : ''}
          </span>
        </div>
        <span className="health-time">Generated {formatTime(data.generatedAt)}</span>
      </div>

      <div className="metric-grid" aria-label="Key gateway metrics">
        <MetricCard
          icon={<Bot24Regular />}
          label="Active agents"
          value={formatNumber(metrics.agentsActive)}
          detail={`${formatNumber(metrics.agentsTotal)} registered · ${metrics.agentsTotal - metrics.agentsActive} inactive`}
        />
        <MetricCard
          icon={<Pulse24Regular />}
          label="Requests"
          value={formatNumber(metrics.requests24h)}
          detail={`Last 24 h · ${formatNumber(metrics.completed24h)} completed`}
        />
        <MetricCard
          icon={<Clock24Regular />}
          label="Pending approvals"
          value={formatNumber(metrics.pendingApprovals)}
          detail={
            metrics.expiredPendingApprovals > 0
              ? `${metrics.expiredPendingApprovals} past expiry, awaiting cleanup`
              : metrics.pendingApprovals > 0
                ? 'Sensitive writes paused for human review'
                : 'No writes waiting'
          }
          tone={metrics.pendingApprovals > 0 ? 'attention' : undefined}
        />
        <MetricCard
          icon={<Shield24Regular />}
          label="Policy denials"
          value={formatNumber(metrics.policyDenials24h)}
          detail={`Last 24 h · ${formatNumber(metrics.denied24h)} total denied`}
        />
        <MetricCard
          icon={<PlugConnected24Regular />}
          label="Connections"
          value={formatNumber(metrics.connectionsActive)}
          detail={`${formatNumber(metrics.connectionsTotal)} configured · ${health.liveConnectionsActive} live-unverified`}
        />
        <MetricCard
          icon={<Pulse24Regular />}
          label="Error rate"
          value={formatPercent(metrics.errorRate24h)}
          detail={`${formatNumber(metrics.failed24h)} failed · ${formatNumber(metrics.approvalRequired24h)} approval pauses`}
        />
      </div>

      <div className="dashboard-grid">
        <section className="panel" aria-labelledby="providers-heading">
          <div className="panel-header">
            <div>
              <h3 id="providers-heading" className="panel-title">
                Provider health &amp; provenance
              </h3>
              <p className="panel-subtitle">Every connection reports whether it is synthetic or live-unverified.</p>
            </div>
            <Link to="/connections" className="text-link">
              Manage connections
            </Link>
          </div>
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Provider health table">
            <table className="data-table provider-table">
              <thead>
                <tr>
                  <th scope="col">Connection</th>
                  <th scope="col">Authentication</th>
                  <th scope="col">Status</th>
                  <th scope="col">Verification</th>
                </tr>
              </thead>
              <tbody>
                {data.providers.map((provider) => (
                  <tr key={provider.connectionId}>
                    <td>
                      <span className="cell-primary">{provider.name}</span>
                      <span className="cell-secondary">{provider.provider}</span>
                    </td>
                    <td>{authModeLabel(provider.authenticationMode)}</td>
                    <td>
                      <StatusBadge value={provider.status} />
                    </td>
                    <td>
                      <Badge appearance="tint" color={provider.liveVerified ? 'success' : provider.provider === 'mock' ? 'informative' : 'warning'}>
                        {provider.liveVerified ? 'Live verified' : provider.provider === 'mock' ? 'Synthetic data' : 'Live unverified'}
                      </Badge>
                      <span className="cell-secondary cell-wide">{provider.summary}</span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {data.providers.length === 0 && <EmptyPanel title="No providers" description="Create a connection to make Microsoft 365 tools available." />}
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
            <div>
              <span className="metric-label">Gateway-observed requests (24 h)</span>
              <strong className="cost-number">{formatNumber(cost.gatewayRequestsObserved24h)}</strong>
            </div>
            <div className="cost-meter">
              <Badge appearance="outline" color="warning">
                Microsoft-billed usage: not metered
              </Badge>
              <span>Estimated currency cost: not available</span>
            </div>
          </div>
          <p className="panel-note">{cost.note}</p>
          <NoticeBar intent="info" title="Cost metering is an explicit gap">
            Gateway request counters describe local throughput only. They are not a Microsoft invoice or usage estimate.
          </NoticeBar>
        </section>
      </div>

      <div className="dashboard-grid dashboard-grid-even">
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
            <EmptyPanel title="No activity yet" description="Tool calls, policy decisions, approvals, and authentication events will appear here." />
          ) : (
            <div className="table-scroll" tabIndex={0} role="region" aria-label="Recent activity table">
              <table className="data-table data-table-compact recent-table">
                <thead>
                  <tr>
                    <th scope="col">Time</th>
                    <th scope="col">Event</th>
                    <th scope="col">Outcome</th>
                    <th scope="col">Context</th>
                  </tr>
                </thead>
                <tbody>
                  {data.recentEvents.map((event) => (
                    <tr key={event.id}>
                      <td className="nowrap">
                        <time dateTime={event.timestamp} title={formatDateTime(event.timestamp)}>
                          {formatTime(event.timestamp)}
                        </time>
                      </td>
                      <td>
                        <span className="cell-primary">{sentenceCase(event.eventType.replace('.', ' '))}</span>
                        <span className="cell-secondary">{event.toolName ?? event.actorId}</span>
                      </td>
                      <td>
                        <StatusBadge value={event.outcome} />
                      </td>
                      <td>
                        <span className="cell-secondary">{event.reasonCode ? sentenceCase(event.reasonCode) : sentenceCase(event.eventType)}</span>
                        {event.latencyMs != null && <span className="cell-secondary">{formatDuration(event.latencyMs)}</span>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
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
            <EmptyPanel title="No denials recorded" description="Policy-denied reads and writes will be listed here with a safe reason code." />
          ) : (
            <ul className="activity-list">
              {data.recentDenials.map((event) => (
                <li key={event.id}>
                  <span className="activity-icon denied" aria-hidden="true">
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

function MetricCard({
  icon,
  label,
  value,
  detail,
  tone,
}: {
  icon: React.ReactNode;
  label: string;
  value: string;
  detail: string;
  tone?: 'attention';
}) {
  return (
    <div className={`metric-card ${tone === 'attention' ? 'metric-attention' : ''}`}>
      <div className="metric-top">
        <span className="metric-label">{label}</span>
        <span className="metric-icon" aria-hidden="true">
          {icon}
        </span>
      </div>
      <span className="metric-value">{value}</span>
      <span className="metric-detail">{detail}</span>
    </div>
  );
}

function PageSection({ children }: { children: React.ReactNode }) {
  return <section className="page">{children}</section>;
}
