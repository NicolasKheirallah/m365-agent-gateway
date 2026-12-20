import { useMemo, useState } from 'react';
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
  Input,
  MessageBar,
  MessageBarBody,
  Option,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Textarea,
} from '@fluentui/react-components';
import {
  Add24Regular,
  ArrowSync24Regular,
  CheckmarkCircle24Regular,
  Edit24Regular,
  LockClosed24Regular,
  Play24Regular,
  PlugConnected24Regular,
  Warning24Regular,
} from '@fluentui/react-icons';
import {
  EmptyPanel,
  ErrorPanel,
  PageHeader,
  PermissionChips,
  StatusBadge,
} from '../components/Feedback';
import { ContextBar, CopyButton, InfoDisclosure, TableSkeleton } from '../components/Primitives';
import { apiGet, apiPost, apiPut, errorMessage } from '../lib/api';
import { authModeLabel, formatDateTime, sentenceCase } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import { toolReadinessCounts, toolReadinessLabel, toolReadinessTone } from '../lib/toolReadiness';
import type { AuthMode, ConnectionTestResponse, ConnectionView, ToolReadinessEntry } from '../lib/types';

interface ConnectionForm {
  name: string;
  description: string;
  tenantId: string;
  tenantName: string;
  clientId: string;
  authenticationMode: 'onBehalfOf' | 'application' | 'delegated';
}

type FieldErrors = Partial<Record<'name' | 'tenantId' | 'clientId', string>>;

const EMPTY_FORM: ConnectionForm = {
  name: '',
  description: '',
  tenantId: '',
  tenantName: '',
  clientId: '',
  authenticationMode: 'onBehalfOf',
};

function isGuid(value: string): boolean {
  return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value.trim());
}

function authModeDescription(mode?: AuthMode | null): string {
  switch (mode) {
    case 'onBehalfOf':
      return 'Delegated access · server-side On-Behalf-Of token exchange';
    case 'application':
      return 'Application identity · app-only Graph access with agent API keys';
    case 'delegated':
      return 'Delegated access · opt-in interactive sign-in with opaque gateway sessions';
    case 'mockDelegated':
      return 'Synthetic delegated · mock provider returns labelled sample data only';
    case 'workIqDelegated':
      return 'Work IQ delegated identity';
    default:
      return 'Authentication mode not resolved';
  }
}

export function ConnectionsPage() {
  const connections = useAsync<ConnectionView[]>((signal) => apiGet('/api/admin/connections', signal), []);
  const [selectedId, setSelectedId] = useState('');
  const [createOpen, setCreateOpen] = useState(false);
  const [editTarget, setEditTarget] = useState<ConnectionView | null>(null);
  const [form, setForm] = useState<ConnectionForm>(EMPTY_FORM);
  const [editForm, setEditForm] = useState({ name: '', description: '', tenantName: '' });
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({});
  const [formError, setFormError] = useState<string | undefined>(undefined);
  const [saving, setSaving] = useState(false);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [notice, setNotice] = useState<{ intent: 'success' | 'warning' | 'error' | 'info'; text: string } | undefined>(undefined);
  const [testResults, setTestResults] = useState<Record<string, ConnectionTestResponse>>({});

  const reload = connections.reload;
  useRefreshEvent(reload);

  const list = connections.data ?? [];
  const effectiveSelectedId = list.some((connection) => connection.id === selectedId) ? selectedId : (list[0]?.id ?? '');
  const selected = useMemo(
    () => list.find((connection) => connection.id === effectiveSelectedId),
    [list, effectiveSelectedId],
  );

  const openCreate = () => {
    setForm(EMPTY_FORM);
    setFormError(undefined);
    setFieldErrors({});
    setCreateOpen(true);
  };

  const openEdit = (connection: ConnectionView) => {
    setEditTarget(connection);
    setEditForm({ name: connection.name, description: connection.description, tenantName: connection.tenantName });
    setFormError(undefined);
    setFieldErrors({});
  };

  const create = async () => {
    setFormError(undefined);
    const errors: FieldErrors = {};
    if (!form.name.trim()) errors.name = 'Enter a connection name.';
    if (!isGuid(form.tenantId)) errors.tenantId = 'Enter a valid tenant GUID in 8-4-4-4-12 format.';
    if (!isGuid(form.clientId)) errors.clientId = 'Enter a valid application (client) GUID in 8-4-4-4-12 format.';
    setFieldErrors(errors);
    if (Object.keys(errors).length > 0) return;
    setSaving(true);
    try {
      const created = await apiPost<ConnectionView>('/api/admin/connections', {
        name: form.name.trim(),
        description: form.description.trim(),
        tenantName: form.tenantName.trim(),
        provider: 'graph',
        tenantId: form.tenantId.trim(),
        clientId: form.clientId.trim(),
        authenticationMode: form.authenticationMode,
      });
      setCreateOpen(false);
      setSelectedId(created.id);
      setNotice({
        intent: 'success',
        text: `Created ${created.name} (${created.id}). Credentials were not configured by this form. Set Gateway:ConnectionCredentials:${created.id} in server configuration before testing. No live connection has been verified.`,
      });
      reload();
    } catch (error) {
      setFormError(errorMessage(error));
    } finally {
      setSaving(false);
    }
  };

  const update = async () => {
    if (!editTarget) return;
    setFormError(undefined);
    const errors: FieldErrors = {};
    if (!editForm.name.trim()) errors.name = 'Enter a connection name.';
    setFieldErrors(errors);
    if (Object.keys(errors).length > 0) return;
    setSaving(true);
    try {
      await apiPut<ConnectionView>(`/api/admin/connections/${editTarget.id}`, {
        name: editForm.name.trim(),
        description: editForm.description.trim(),
        tenantName: editForm.tenantName.trim(),
      });
      setEditTarget(null);
      setNotice({ intent: 'success', text: 'Connection display details updated. Tenant, client, and authentication mode are immutable.' });
      reload();
    } catch (error) {
      setFormError(errorMessage(error));
    } finally {
      setSaving(false);
    }
  };

  const changeStatus = async (connection: ConnectionView, action: 'enable' | 'disable' | 'test') => {
    setBusyId(connection.id);
    setNotice(undefined);
    try {
      if (action === 'test') {
        const result = await apiPost<ConnectionTestResponse>(`/api/admin/connections/${connection.id}/test`, {});
        setTestResults((current) => ({ ...current, [connection.id]: result }));
        setNotice({
          intent: result.status === 'failed' || result.status === 'unconfigured' ? 'warning' : 'info',
          text: `${connection.name}: ${result.summary}`,
        });
      } else {
        await apiPost<ConnectionView>(`/api/admin/connections/${connection.id}/${action}`, {});
        setNotice({
          intent: 'success',
          text: `${action === 'enable' ? 'Enabled' : 'Disabled'} ${connection.name}. ${action === 'enable' ? 'No live verification was performed.' : 'Requests through this connection are now rejected.'}`,
        });
        reload();
      }
    } catch (error) {
      setNotice({ intent: 'error', text: errorMessage(error) });
    } finally {
      setBusyId(null);
    }
  };

  return (
    <section className="page" aria-labelledby="connections-heading">
      <PageHeader
        id="connections-heading"
        title="Connections"
        description="Connect Microsoft 365 tenants with explicit authentication modes. Tenant scope and identity mode are bound once; display details can be updated later."
        actions={
          <Button appearance="primary" icon={<Add24Regular />} onClick={openCreate}>
            New Graph connection
          </Button>
        }
      />
      <ContextBar icon={<LockClosed24Regular />} label="Credential handling">
        <strong>Credentials never pass through this console.</strong> Store Graph client secrets, certificates, or assertions server-side under{' '}
        <code>Gateway:ConnectionCredentials:&lt;connectionId&gt;</code>. The API reports only whether a credential exists, never its value.
      </ContextBar>
      {notice && (
        <MessageBar intent={notice.intent} layout="multiline" className="feedback-bar" role="status">
          <MessageBarBody>{notice.text}</MessageBarBody>
        </MessageBar>
      )}
      {connections.error && connections.data && <ErrorPanel title="Refresh failed — showing the last loaded connections" message={connections.error} onRetry={reload} />}

      {connections.loading && !connections.data && (
        <div className="panel">
          <TableSkeleton label="Loading connections…" rows={4} columns={4} />
        </div>
      )}
      {connections.error && !connections.data && <ErrorPanel message={connections.error} onRetry={reload} />}
      {!connections.loading && !connections.error && list.length === 0 && (
        <div className="panel">
          <EmptyPanel
            icon={<PlugConnected24Regular />}
            title="No connections configured"
            description="Add a Graph connection for On-Behalf-Of user tokens or explicit application permissions. Synthetic mock connections exist only in the local demo seed."
            action={
              <Button appearance="primary" icon={<Add24Regular />} onClick={openCreate}>
                New Graph connection
              </Button>
            }
          />
        </div>
      )}

      {list.length > 0 && (
        <div className="workspace connections-workspace">
          <section className="panel master-panel connection-list-panel" aria-labelledby="connection-list-heading">
            <div className="master-head">
              <div>
                <h2 id="connection-list-heading" className="panel-title">
                  Configured connections
                </h2>
                <p className="panel-subtitle">
                  {list.length} connection{list.length === 1 ? '' : 's'} · {list.filter((connection) => connection.status === 'active').length} active
                </p>
              </div>
            </div>
            <ul className="connection-list" aria-label="Connections">
              {list.map((connection) => (
                <li key={connection.id}>
                  <button
                    type="button"
                    className={`connection-card selectable-item ${effectiveSelectedId === connection.id ? 'selected' : ''}`}
                    aria-pressed={effectiveSelectedId === connection.id}
                    onClick={() => setSelectedId(connection.id)}
                  >
                    <span className={`connection-glyph ${connection.isSynthetic ? 'synthetic' : 'graph'}`} aria-hidden="true">
                      <PlugConnected24Regular />
                    </span>
                    <span className="connection-card-copy">
                      <span className="connection-card-top">
                        <strong>{connection.name}</strong>
                        <StatusBadge value={connection.status} size="small" />
                      </span>
                      <span className="connection-card-meta">
                        {connection.tenantName || 'Unnamed tenant'} · {authModeLabel(connection.authenticationMode)}
                      </span>
                      <span className="connection-card-tags">
                        <Badge appearance="tint" size="small" color={connection.isSynthetic ? 'informative' : 'warning'}>
                          {connection.isSynthetic ? 'Synthetic' : 'Live unverified'}
                        </Badge>
                        {!connection.credentialConfigured && !connection.isSynthetic && (
                          <Badge appearance="tint" size="small" color="warning">
                            Not configured
                          </Badge>
                        )}
                        <span className="cell-secondary">{connection.activeAgentCount} active agent{connection.activeAgentCount === 1 ? '' : 's'}</span>
                      </span>
                    </span>
                  </button>
                </li>
              ))}
            </ul>
            <p className="panel-footnote">
              Connections bind a tenant and client application to one immutable authentication mode.
            </p>
          </section>

          <div className="connection-detail-wrap">
            {selected ? (
              <ConnectionDetail
                key={selected.id}
                connection={selected}
                testResult={testResults[selected.id]}
                busy={busyId === selected.id}
                onTest={() => void changeStatus(selected, 'test')}
                onToggleStatus={() => void changeStatus(selected, selected.status === 'active' ? 'disable' : 'enable')}
                onEdit={() => openEdit(selected)}
              />
            ) : (
              <section className="panel">
                <EmptyPanel
                  title="Select a connection"
                  description="Choose a connection on the left to inspect its tenant binding, credential readiness, and permissions."
                />
              </section>
            )}
          </div>
        </div>
      )}

      <Dialog open={createOpen} onOpenChange={(_, data) => !data.open && !saving && setCreateOpen(false)}>
        <DialogSurface className="form-dialog" aria-label="Create Graph connection">
          <DialogBody>
            <DialogTitle>New Microsoft Graph connection</DialogTitle>
            <DialogContent>
              <p className="dialog-lede">
                Create the connection identity first. Its ID appears after saving, and you then configure the server-side credential out of band. Secret values must not be entered here.
              </p>
              {formError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{formError}</MessageBarBody>
                </MessageBar>
              )}
              <div className="form-section">
                <h3 className="form-section-title">Connection details</h3>
                <div className="form-grid">
                  <div className="form-row">
                    <label className="field-label" htmlFor="connection-name">
                      Display name <span className="required-mark">*</span>
                    </label>
                    <Input
                      id="connection-name"
                      value={form.name}
                      onChange={(_, data) => {
                        setForm({ ...form, name: data.value });
                        if (fieldErrors.name) setFieldErrors({ ...fieldErrors, name: undefined });
                      }}
                      placeholder="Contoso production tenant"
                      autoComplete="off"
                      aria-invalid={Boolean(fieldErrors.name)}
                      aria-describedby={fieldErrors.name ? 'connection-name-error' : undefined}
                    />
                    {fieldErrors.name && (
                      <span className="field-error" id="connection-name-error" role="alert">
                        {fieldErrors.name}
                      </span>
                    )}
                  </div>
                  <div className="form-row">
                    <label className="field-label" htmlFor="connection-tenant-name">
                      Tenant display name
                    </label>
                    <Input
                      id="connection-tenant-name"
                      value={form.tenantName}
                      onChange={(_, data) => setForm({ ...form, tenantName: data.value })}
                      placeholder="Contoso Ltd"
                      autoComplete="off"
                    />
                  </div>
                  <div className="form-row">
                    <label className="field-label" htmlFor="connection-tenant-id">
                      Tenant ID (GUID) <span className="required-mark">*</span>
                    </label>
                    <Input
                      id="connection-tenant-id"
                      value={form.tenantId}
                      onChange={(_, data) => {
                        setForm({ ...form, tenantId: data.value });
                        if (fieldErrors.tenantId) setFieldErrors({ ...fieldErrors, tenantId: undefined });
                      }}
                      placeholder="00000000-0000-0000-0000-000000000000"
                      autoComplete="off"
                      spellCheck={false}
                      aria-invalid={Boolean(fieldErrors.tenantId)}
                      aria-describedby={fieldErrors.tenantId ? 'connection-tenant-id-error' : undefined}
                    />
                    {fieldErrors.tenantId && (
                      <span className="field-error" id="connection-tenant-id-error" role="alert">
                        {fieldErrors.tenantId}
                      </span>
                    )}
                  </div>
                  <div className="form-row">
                    <label className="field-label" htmlFor="connection-client-id">
                      Gateway app client ID (GUID) <span className="required-mark">*</span>
                    </label>
                    <Input
                      id="connection-client-id"
                      value={form.clientId}
                      onChange={(_, data) => {
                        setForm({ ...form, clientId: data.value });
                        if (fieldErrors.clientId) setFieldErrors({ ...fieldErrors, clientId: undefined });
                      }}
                      placeholder="00000000-0000-0000-0000-000000000000"
                      autoComplete="off"
                      spellCheck={false}
                      aria-invalid={Boolean(fieldErrors.clientId)}
                      aria-describedby={fieldErrors.clientId ? 'connection-client-id-error' : undefined}
                    />
                    {fieldErrors.clientId && (
                      <span className="field-error" id="connection-client-id-error" role="alert">
                        {fieldErrors.clientId}
                      </span>
                    )}
                  </div>
                  <div className="form-row form-row-wide">
                    <label className="field-label" htmlFor="connection-auth-mode">
                      Authentication mode <span className="required-mark">*</span>
                    </label>
                    <Dropdown
                      id="connection-auth-mode"
                      value={authModeLabel(form.authenticationMode)}
                      selectedOptions={[form.authenticationMode]}
                      onOptionSelect={(_, data) => {
                        const mode = data.optionValue as AuthMode | undefined;
                        if (mode === 'onBehalfOf' || mode === 'application' || mode === 'delegated') {
                          setForm({ ...form, authenticationMode: mode });
                        }
                      }}
                    >
                      <Option value="onBehalfOf" text="On-Behalf-Of (delegated)">
                        On-Behalf-Of · exchange a signed-in user's token server-side
                      </Option>
                      <Option value="application" text="Application permissions">
                        Application permissions · explicit app-only identity with agent API keys
                      </Option>
                      <Option value="delegated" text="Delegated (interactive Mode A)">
                        Delegated · opt-in authorization-code + PKCE user sessions
                      </Option>
                    </Dropdown>
                    <span className="field-help">
                      {form.authenticationMode === 'onBehalfOf'
                        ? 'Requires an agent bound to a calling client ID (azp). User tokens are validated then exchanged with MSAL OBO. No fallback to application identity.'
                        : form.authenticationMode === 'delegated'
                          ? 'Requires Gateway:DelegatedOAuth enabled with a registered callback URI and a server-side client credential. Users complete Entra sign-in once and receive a short-lived gateway session credential; no agent API key is used. Disabled or unconfigured OAuth rejects creation.'
                          : 'Uses a server-side client credential for app roles. User tokens are rejected for Application-mode connections; agents authenticate with gateway-issued API keys.'}{' '}
                      Authentication mode is immutable after creation.
                    </span>
                  </div>
                  <div className="form-row form-row-wide">
                    <label className="field-label" htmlFor="connection-description">
                      Description
                    </label>
                    <Textarea
                      id="connection-description"
                      value={form.description}
                      onChange={(_, data) => setForm({ ...form, description: data.value })}
                      rows={2}
                      resize="vertical"
                      placeholder="Purpose, owning team, and change reference."
                    />
                  </div>
                </div>
              </div>
              <ContextBar tone="neutral" icon={<LockClosed24Regular />}>
                After saving, configure <code>Gateway:ConnectionCredentials:&lt;new-id&gt;</code> with an explicit <code>Kind</code> and secret, certificate, assertion, or managed identity. The connection stays unverified and reports “Not configured” until then.
              </ContextBar>
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setCreateOpen(false)} disabled={saving}>
                Cancel
              </Button>
              <Button appearance="primary" onClick={create} disabled={saving}>
                {saving ? 'Creating…' : 'Create connection'}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      <Dialog open={Boolean(editTarget)} onOpenChange={(_, data) => !data.open && !saving && setEditTarget(null)}>
        <DialogSurface className="form-dialog" aria-label="Edit connection details">
          <DialogBody>
            <DialogTitle>Edit connection details</DialogTitle>
            <DialogContent>
              <p className="dialog-lede">Only display details can change. Tenant, client ID, provider, and authentication mode are immutable; create a new connection to change identity scope.</p>
              {formError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{formError}</MessageBarBody>
                </MessageBar>
              )}
              <div className="form-grid">
                <div className="form-row">
                  <label className="field-label" htmlFor="edit-connection-name">
                    Display name <span className="required-mark">*</span>
                  </label>
                  <Input
                    id="edit-connection-name"
                    value={editForm.name}
                    onChange={(_, data) => {
                      setEditForm({ ...editForm, name: data.value });
                      if (fieldErrors.name) setFieldErrors({ ...fieldErrors, name: undefined });
                    }}
                    aria-invalid={Boolean(fieldErrors.name)}
                  />
                  {fieldErrors.name && (
                    <span className="field-error" role="alert">
                      {fieldErrors.name}
                    </span>
                  )}
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="edit-connection-tenant-name">
                    Tenant display name
                  </label>
                  <Input
                    id="edit-connection-tenant-name"
                    value={editForm.tenantName}
                    onChange={(_, data) => setEditForm({ ...editForm, tenantName: data.value })}
                  />
                </div>
                <div className="form-row form-row-wide">
                  <label className="field-label" htmlFor="edit-connection-description">
                    Description
                  </label>
                  <Textarea
                    id="edit-connection-description"
                    value={editForm.description}
                    onChange={(_, data) => setEditForm({ ...editForm, description: data.value })}
                    rows={2}
                    resize="vertical"
                  />
                </div>
              </div>
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setEditTarget(null)} disabled={saving}>
                Cancel
              </Button>
              <Button appearance="primary" onClick={update} disabled={saving}>
                {saving ? 'Saving…' : 'Save changes'}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </section>
  );
}

function ConnectionDetail({
  connection,
  testResult,
  busy,
  onTest,
  onToggleStatus,
  onEdit,
}: {
  connection: ConnectionView;
  testResult?: ConnectionTestResponse;
  busy: boolean;
  onTest: () => void;
  onToggleStatus: () => void;
  onEdit: () => void;
}) {
  const credentialPath = `Gateway:ConnectionCredentials:${connection.id}`;
  const envKey = `Gateway__ConnectionCredentials__${connection.id}__ClientSecret`;
  const verification = connection.liveVerified ? 'Live verified' : connection.isSynthetic ? 'Synthetic data only' : 'Live unverified';

  return (
    <article className="panel detail-panel connection-detail" aria-labelledby="connection-detail-heading">
      <div className="detail-head connection-detail-head">
        <div className="detail-title-group">
          <span className={`connection-glyph connection-glyph-large ${connection.isSynthetic ? 'synthetic' : 'graph'}`} aria-hidden="true">
            <PlugConnected24Regular />
          </span>
          <div>
            <p className="eyebrow">{connection.provider === 'mock' ? 'Synthetic provider' : 'Microsoft Graph provider'}</p>
            <h2 id="connection-detail-heading" className="detail-title">
              {connection.name}
            </h2>
            <div className="inline-code-row">
              <code>{connection.id}</code>
              <CopyButton value={connection.id} label="connection ID" />
            </div>
          </div>
        </div>
        <div className="connection-detail-badges">
          <StatusBadge value={connection.status} />
          <Badge appearance="tint" color={connection.isSynthetic ? 'informative' : 'warning'}>
            {verification}
          </Badge>
        </div>
      </div>

      {connection.description && <p className="detail-description">{connection.description}</p>}

      <div className="connection-action-bar">
        <div className="button-row">
          <Button
            size="small"
            icon={<Play24Regular />}
            onClick={onTest}
            disabled={busy || connection.status !== 'active'}
            title="Test configuration only; does not execute a tool or write data."
          >
            {busy ? 'Running check…' : 'Test configuration'}
          </Button>
          <Button
            size="small"
            icon={connection.status === 'active' ? <ArrowSync24Regular /> : <CheckmarkCircle24Regular />}
            onClick={onToggleStatus}
            disabled={busy}
          >
            {connection.status === 'active' ? 'Disable' : 'Enable'}
          </Button>
          <Button size="small" icon={<Edit24Regular />} onClick={onEdit} disabled={busy}>
            Edit details
          </Button>
        </div>
        <span className="connection-updated">Updated {formatDateTime(connection.updatedAt)}</span>
      </div>

      {testResult && (
        <MessageBar intent={testResultIntent(testResult)} layout="multiline" role="status">
          <MessageBarBody>
            <strong>{sentenceCase(testResult.status)}</strong> — {testResult.summary}
            {testResult.errorCode ? ` (${testResult.errorCode})` : ''} {testResult.liveVerified ? 'Live verified.' : 'No live Microsoft 365 verification was performed.'}
          </MessageBarBody>
        </MessageBar>
      )}

      {testResult?.toolReadiness && testResult.toolReadiness.length > 0 && <ToolReadinessTable entries={testResult.toolReadiness} />}

      <section className="detail-section">
        <h3 className="detail-section-title">Tenant &amp; authentication</h3>
        <dl className="fact-grid">
          <div>
            <dt>Authentication mode</dt>
            <dd>
              {authModeLabel(connection.authenticationMode)}
              <span className="cell-secondary">{authModeDescription(connection.authenticationMode)}</span>
            </dd>
          </div>
          <div>
            <dt>Tenant</dt>
            <dd>
              {connection.tenantName || 'Unnamed tenant'}
              <span className="inline-code-row">
                <code>{connection.tenantId}</code>
                <CopyButton value={connection.tenantId} label="tenant ID" />
              </span>
            </dd>
          </div>
          <div>
            <dt>Gateway app client ID</dt>
            <dd>
              <span className="inline-code-row">
                <code>{connection.clientId}</code>
                <CopyButton value={connection.clientId} label="client ID" />
              </span>
            </dd>
          </div>
          <div>
            <dt>Active agents</dt>
            <dd>{connection.activeAgentCount}</dd>
          </div>
          <div>
            <dt>Provider</dt>
            <dd>{connection.isSynthetic ? 'Synthetic mock provider' : 'Microsoft Graph'}</dd>
          </div>
          <div>
            <dt>Graph base URL</dt>
            <dd>{connection.graphBaseUrl ? <code>{connection.graphBaseUrl}</code> : <span className="muted">Not applicable</span>}</dd>
          </div>
        </dl>
      </section>

      <section className="detail-section">
        <div className="section-heading-row">
          <h3 className="detail-section-title">Credential readiness</h3>
          <Badge appearance="tint" color={connection.credentialConfigured ? 'success' : 'warning'}>
            {connection.credentialConfigured ? `${sentenceCase(connection.credentialKind ?? 'configured')} configured` : 'Not configured'}
          </Badge>
        </div>
        {connection.isSynthetic ? (
          <p className="field-help">
            This synthetic connection uses the mock provider and does not require a server-side Microsoft Graph credential. No tenant consent is represented.
          </p>
        ) : connection.credentialConfigured ? (
          <p className="field-help">
            A server-side credential is present for this connection. Its secret value is never read into the admin API. Presence alone does not prove tenant consent or working access.
          </p>
        ) : (
          <>
            <ContextBar tone="warning" icon={<Warning24Regular />} label="Credential required">
              This connection cannot acquire a Graph token until a server-side credential is configured. Creating the connection does not configure credentials.
            </ContextBar>
            <dl className="detail-list credential-paths">
              <div>
                <dt>Configuration path</dt>
                <dd>
                  <span className="inline-code-row">
                    <code>{credentialPath}</code>
                    <CopyButton value={credentialPath} label="configuration path" />
                  </span>
                </dd>
              </div>
              <div>
                <dt>Client secret environment variable</dt>
                <dd>
                  <span className="inline-code-row">
                    <code>{envKey}</code>
                    <CopyButton value={envKey} label="environment variable name" />
                  </span>
                </dd>
              </div>
            </dl>
          </>
        )}
      </section>

      <section className="detail-section">
        <h3 className="detail-section-title">Permissions &amp; consent</h3>
        {connection.isSynthetic ? (
          <>
            <span className="field-label">Simulated delegated permissions</span>
            <PermissionChips permissions={connection.simulatedDelegatedPermissions} />
            <p className="field-help">
              Declared by the synthetic demo provider. These names show what the demo models; they are not granted by a real Microsoft tenant.
            </p>
          </>
        ) : (
          <p className="field-help">
            This console does not read or verify granted tenant permissions or admin consent. Review the app registration and consent state in Microsoft Entra before enabling agent traffic.
          </p>
        )}
        <InfoDisclosure label="What this authentication mode requires">
          <p>{authModeGuidance(connection.authenticationMode)}</p>
          <p className="field-help">Connection permissions are established in Microsoft Entra and Microsoft Graph; this console cannot grant, widen, or verify consent.</p>
        </InfoDisclosure>
      </section>

      <section className="detail-section">
        <h3 className="detail-section-title">Configuration test</h3>
        <p className="field-help">
          Testing configuration checks credential readiness and, for application connections, the app roles in the app-only token. It does not call Microsoft Graph, execute a tool, acquire a delegated session, or write data. Delegated and On-Behalf-Of consent is per user and is reported as unknown. A granted role is not proof that Conditional Access will allow a call.
        </p>
        <p className="panel-footnote">
          Created {formatDateTime(connection.createdAt)} · Updated {formatDateTime(connection.updatedAt)} · {connection.isSynthetic ? 'Synthetic connection' : 'Live connection configuration'}
        </p>
      </section>
    </article>
  );
}

/** A token that lacks a tool's application permission is a warning, even though the token itself was acquired. */
function testResultIntent(result: ConnectionTestResponse): 'info' | 'success' | 'warning' {
  if (result.status === 'failed' || result.status === 'unconfigured') return 'warning';
  if (result.toolReadiness?.some((entry) => entry.status === 'missing_permission')) return 'warning';
  return result.status === 'token_acquired' ? 'success' : 'info';
}

function ToolReadinessTable({ entries }: { entries: ToolReadinessEntry[] }) {
  const counts = toolReadinessCounts(entries);
  return (
    <section className="detail-section" aria-labelledby="tool-readiness-heading">
      <h3 id="tool-readiness-heading" className="detail-section-title">
        Tool readiness
      </h3>
      <p className="field-help">
        {counts.ready} ready, {counts.missing_permission} missing permission, {counts.unknown} unknown, {counts.synthetic} synthetic, {counts.not_supported} not supported for this mode.
        Ready means the app-only token carries each application permission the tool declares. It is not a Graph call. Delegated and On-Behalf-Of consent is per signed-in user, so it stays unknown here.
      </p>
      <div className="table-scroll" tabIndex={0} role="region" aria-label="Tool readiness table">
        <Table className="data-table data-table-compact" size="small">
          <TableHeader>
            <TableRow>
              <TableHeaderCell>Tool</TableHeaderCell>
              <TableHeaderCell>Readiness</TableHeaderCell>
              <TableHeaderCell>Permissions</TableHeaderCell>
              <TableHeaderCell>Reason</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {entries.map((entry) => (
              <TableRow key={entry.name}>
                <TableCell>
                  <code>{entry.name}</code>
                </TableCell>
                <TableCell>
                  <Badge appearance="tint" color={toolReadinessTone(entry.status)}>
                    {toolReadinessLabel(entry.status)}
                  </Badge>
                </TableCell>
                <TableCell>
                  {entry.status === 'not_supported' ? (
                    <span className="muted">Not applicable</span>
                  ) : (
                    <PermissionChips permissions={entry.missingPermissions.length > 0 ? entry.missingPermissions : entry.requiredPermissions} />
                  )}
                </TableCell>
                <TableCell>
                  <span className="cell-secondary cell-wide">{entry.reason}</span>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>
    </section>
  );
}

function authModeGuidance(mode: AuthMode): string {
  switch (mode) {
    case 'onBehalfOf':
      return 'On-Behalf-Of (OBO) requires delegated Graph scopes on the calling application and a signed-in user token whose azp matches the bound agent client. The gateway exchanges the user token server-side; there is no fallback to application identity.';
    case 'application':
      return 'Application permissions use an explicit app-only identity and a server-side client credential. Agents authenticate with gateway API keys; user tokens are rejected for Application-mode connections.';
    case 'delegated':
      return 'Interactive delegated Mode A is opt-in. After Entra authorization-code + PKCE sign-in, the user receives an opaque gateway session credential. Upstream Microsoft tokens and encrypted session caches are never returned by the admin API.';
    case 'mockDelegated':
      return 'Synthetic delegated mode authenticates agents with gateway API keys and returns deterministic mock data. No Microsoft Graph request, token acquisition, or tenant consent is involved.';
    case 'workIqDelegated':
      return 'Work IQ delegated access is a separate Microsoft 365 identity path. Confirm the deployment configuration and permissions before treating it as live-verified.';
  }
}
