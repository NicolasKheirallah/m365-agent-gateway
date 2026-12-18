import { useState } from 'react';
import { Badge, Button } from '@fluentui/react-components';
import { WeatherMoon24Regular, WeatherSunny24Regular } from '@fluentui/react-icons';
import type { ThemeMode } from '../App';
import { ErrorPanel, LoadingPanel, NoticeBar, PageIntro, StatusBadge } from '../components/Feedback';
import { apiGet } from '../lib/api';
import { dataModeLabel } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import type { SettingsView } from '../lib/types';

export function SettingsPage({ theme, onToggleTheme }: { theme: ThemeMode; onToggleTheme: () => void }) {
  const settings = useAsync<SettingsView>((signal) => apiGet('/api/admin/settings', signal), []);
  const [copied, setCopied] = useState<string | undefined>(undefined);
  useRefreshEvent(settings.reload);

  if (settings.loading && !settings.data) {
    return (
      <section className="page">
        <PageIntro id="settings-heading" title="Read-only runtime settings" description="Loading effective configuration and metering disclosure." />
        <LoadingPanel label="Loading settings…" />
      </section>
    );
  }
  if (settings.error && !settings.data) {
    return (
      <section className="page">
        <PageIntro id="settings-heading" title="Read-only runtime settings" description="Loading effective configuration and metering disclosure." />
        <ErrorPanel message={settings.error} onRetry={settings.reload} />
      </section>
    );
  }
  if (!settings.data) return null;
  const data = settings.data;

  const copy = async (label: string, value: string) => {
    try {
      await navigator.clipboard.writeText(value);
      setCopied(label);
      window.setTimeout(() => setCopied((current) => (current === label ? undefined : current)), 2500);
    } catch {
      setCopied(undefined);
    }
  };

  return (
    <section className="page" aria-labelledby="settings-heading">
      <PageIntro
        id="settings-heading"
        title="Read-only runtime settings"
        description="Effective deployment settings reported by the gateway. Runtime settings are controlled by environment variables and server configuration files, not edited in this console. Secret values are never shown."
      />
      <NoticeBar intent="info" title="Configuration is not a credential editor">
        Graph client credentials are configured out of band under <code>Gateway:ConnectionCredentials:&lt;connectionId&gt;</code>. The gateway API only reports whether a credential is configured. Restart or configuration reload semantics depend on how the host supplies settings.
      </NoticeBar>
      <div className="settings-grid">
        <section className="panel settings-card" aria-labelledby="appearance-heading">
          <div className="panel-header">
            <div>
              <h3 id="appearance-heading" className="panel-title">
                Appearance
              </h3>
              <p className="panel-subtitle">Fluent 2 light and dark themes. Preference is stored only in this browser.</p>
            </div>
            <Badge appearance="tint" color="informative">
              {theme === 'light' ? 'Light theme' : 'Dark theme'}
            </Badge>
          </div>
          <div className="appearance-row">
            <Button appearance="primary" icon={theme === 'light' ? <WeatherMoon24Regular /> : <WeatherSunny24Regular />} onClick={onToggleTheme}>
              {theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'}
            </Button>
            <span className="field-help">Theme choice affects only this console and respects reduced-motion settings; it does not alter gateway behaviour.</span>
          </div>
        </section>

        <section className="panel settings-card" aria-labelledby="runtime-settings-heading">
          <h3 id="runtime-settings-heading" className="panel-title">
            Runtime &amp; deployment
          </h3>
          <dl className="detail-list">
            <div>
              <dt>Environment</dt>
              <dd>{data.environmentName}</dd>
            </div>
            <div>
              <dt>Deployment mode</dt>
              <dd>
                <code>{data.deploymentMode}</code>
              </dd>
            </div>
            <div>
              <dt>Data mode</dt>
              <dd>{dataModeLabel(data.dataMode)}</dd>
            </div>
            <div>
              <dt>MCP endpoint</dt>
              <dd>
                <code>{data.mcpEndpoint}</code>
              </dd>
            </div>
            <div>
              <dt>Admin console path</dt>
              <dd>
                <code>{data.adminConsole}</code>
              </dd>
            </div>
          </dl>
        </section>

        <section className="panel settings-card" aria-labelledby="policy-settings-heading">
          <h3 id="policy-settings-heading" className="panel-title">
            Policy engine
          </h3>
          <dl className="detail-list">
            <div>
              <dt>Engine</dt>
              <dd>
                <Badge appearance="tint" color="brand">
                  {data.policy.engine}
                </Badge>
              </dd>
            </div>
            <div>
              <dt>OPA base URL</dt>
              <dd>
                <code>{data.policy.opaBaseUrl}</code>
              </dd>
            </div>
            <div>
              <dt>Decision path</dt>
              <dd>
                <code>{data.policy.decisionPath}</code>
              </dd>
            </div>
            <div>
              <dt>OPA timeout</dt>
              <dd>{data.policy.timeoutMs} ms (fail closed on timeout or error)</dd>
            </div>
          </dl>
          <p className="panel-footnote">
            Built-in and OPA decision points implement the same structural guards and rule ordering. OPA is optional local policy evaluation; if configured, any transport error, timeout, malformed response, or non-allow outcome denies.
          </p>
        </section>

        <section className="panel settings-card" aria-labelledby="identity-settings-heading">
          <h3 id="identity-settings-heading" className="panel-title">
            Identity &amp; token validation
          </h3>
          <dl className="detail-list">
            <div>
              <dt>Gateway audience</dt>
              <dd>
                <StatusBadge value={data.tokenValidation.audienceConfigured ? 'configured' : 'unconfigured'} tone={data.tokenValidation.audienceConfigured ? 'success' : 'warning'} />
              </dd>
            </div>
            <div>
              <dt>Required API scope</dt>
              <dd>
                <code>{data.tokenValidation.apiScope}</code>
              </dd>
            </div>
            <div>
              <dt>Allowed calling clients</dt>
              <dd>{data.tokenValidation.allowedClientCount} configured client ID{data.tokenValidation.allowedClientCount === 1 ? '' : 's'}</dd>
            </div>
            <div>
              <dt>Authority host</dt>
              <dd>
                <code>{data.tokenValidation.authorityHost}</code>
              </dd>
            </div>
            <div>
              <dt>Bootstrap administrator</dt>
              <dd>
                <StatusBadge value={data.bootstrapAdministrator.enabled ? 'enabled' : 'disabled'} tone={data.bootstrapAdministrator.enabled ? 'warning' : 'subtle'} /> · source {data.bootstrapAdministrator.source}
              </dd>
            </div>
          </dl>
          <p className="panel-footnote">
            Entra user tokens are validated locally for issuer, audience, tenant registration, allowed calling client, scope, lifetime, signature, and optional administrator role. Key material and metadata are fetched from the configured authority at runtime. No live validation is recorded by this console.
          </p>
        </section>

        <section className="panel settings-card" aria-labelledby="graph-settings-heading">
          <h3 id="graph-settings-heading" className="panel-title">
            Graph connections &amp; credentials
          </h3>
          <dl className="detail-list">
            <div>
              <dt>Graph connections</dt>
              <dd>{data.graphConnections.total}</dd>
            </div>
            <div>
              <dt>Credentials configured</dt>
              <dd>
                {data.graphConnections.credentialsConfigured} of {data.graphConnections.total} (presence only)
              </dd>
            </div>
            <div>
              <dt>Configuration path</dt>
              <dd>
                <code>Gateway:ConnectionCredentials:&lt;connectionId&gt;</code>
                <span className="cell-secondary">Environment form: <code>Gateway__ConnectionCredentials__&lt;connectionId&gt;__ClientSecret</code></span>
              </dd>
            </div>
          </dl>
          <p className="panel-footnote">
            Connections support explicit On-Behalf-Of, Application, and opt-in interactive delegated Mode A (disabled unless configured). Client secrets, certificates, assertions, and managed identity settings live in server configuration or environment variables and are never returned by the Admin API.
          </p>
        </section>

        <section className="panel settings-card" aria-labelledby="telemetry-settings-heading">
          <h3 id="telemetry-settings-heading" className="panel-title">
            Observability
          </h3>
          <dl className="detail-list">
            <div>
              <dt>OTLP export</dt>
              <dd>
                <StatusBadge value={data.telemetry.otlpConfigured ? 'configured' : 'not configured'} tone={data.telemetry.otlpConfigured ? 'success' : 'subtle'} />
              </dd>
            </div>
            <div>
              <dt>Service name</dt>
              <dd>
                <code>{data.telemetry.serviceName}</code>
              </dd>
            </div>
          </dl>
          <p className="panel-footnote">
            OpenTelemetry traces and metrics cover gateway spans and counters. Audit events are stored separately in the gateway database. OTLP export is enabled only when an endpoint is configured; no collector is required for local use.
          </p>
        </section>

        <section className="panel settings-card" aria-labelledby="metering-settings-heading">
          <h3 id="metering-settings-heading" className="panel-title">
            Cost metering &amp; disclosure
          </h3>
          <dl className="detail-list">
            <div>
              <dt>Metering mode</dt>
              <dd>
                <Badge appearance="tint" color="warning">
                  {data.costMetering.mode}
                </Badge>
              </dd>
            </div>
            <div>
              <dt>Microsoft-billed usage</dt>
              <dd>Not queried. No currency cost is estimated or displayed.</dd>
            </div>
          </dl>
          <p className="panel-note">{data.costMetering.note}</p>
          <p className="panel-footnote">Gateway request counters are operational observations, not a billing statement or usage-based estimate. Microsoft licensing and consumption remain your responsibility.</p>
        </section>

        <section className="panel settings-card" aria-labelledby="notes-heading">
          <h3 id="notes-heading" className="panel-title">
            Operator notes
          </h3>
          <ul className="plain-list">
            {data.notes.map((note) => (
              <li key={note}>{note}</li>
            ))}
          </ul>
          <p className="panel-footnote">Settings reported at load time. Refresh with the top-bar control after changing server configuration.</p>
        </section>
      </div>

      <section className="panel config-snippets" aria-labelledby="env-heading">
        <div className="panel-header">
          <div>
            <h3 id="env-heading" className="panel-title">
              Environment variable names (no values)
            </h3>
            <p className="panel-subtitle">Convenience reference for operators. These keys are read from process environment or ASP.NET configuration; no secret is displayed here.</p>
          </div>
        </div>
        <div className="snippet-list">
          {[
            ['Data directory', 'Gateway__DataDirectory'],
            ['SQLite connection', 'ConnectionStrings__Gateway'],
            ['Admin bootstrap key (local only)', 'Gateway__Admin__BootstrapKey'],
            ['Graph credential per connection', 'Gateway__ConnectionCredentials__<connectionId>__Kind'],
            ['Policy engine', 'Gateway__Policy__Engine'],
            ['OPA base URL', 'Gateway__Policy__OpaBaseUrl'],
            ['OTLP endpoint', 'Gateway__Telemetry__OtlpEndpoint'],
          ].map(([label, key]) => (
            <div className="snippet-row" key={key}>
              <span>{label}</span>
              <code>{key}</code>
              <Button size="small" appearance="subtle" onClick={() => void copy(label, key!)}>
                {copied === label ? 'Copied' : 'Copy name'}
              </Button>
            </div>
          ))}
        </div>
      </section>
    </section>
  );
}
