import { useState } from 'react';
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
  Textarea,
} from '@fluentui/react-components';
import { Add24Regular, ArrowSync24Regular, Edit24Regular, Play24Regular } from '@fluentui/react-icons';
import { EmptyPanel, ErrorPanel, LoadingPanel, NoticeBar, PageIntro, PermissionChips, StatusBadge } from '../components/Feedback';
import { apiGet, apiPost, apiPut, errorMessage } from '../lib/api';
import { authModeLabel, formatDateTime, sentenceCase } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import type { AuthMode, ConnectionTestResponse, ConnectionView } from '../lib/types';

interface ConnectionForm {
  name: string;
  description: string;
  tenantId: string;
  tenantName: string;
  clientId: string;
  authenticationMode: 'onBehalfOf' | 'application' | 'delegated';
}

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

export function ConnectionsPage() {
  const connections = useAsync<ConnectionView[]>((signal) => apiGet('/api/admin/connections', signal), []);
  const [createOpen, setCreateOpen] = useState(false);
  const [editTarget, setEditTarget] = useState<ConnectionView | null>(null);
  const [form, setForm] = useState<ConnectionForm>(EMPTY_FORM);
  const [editForm, setEditForm] = useState({ name: '', description: '', tenantName: '' });
  const [formError, setFormError] = useState<string | undefined>(undefined);
  const [saving, setSaving] = useState(false);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [notice, setNotice] = useState<{ intent: 'success' | 'warning' | 'error' | 'info'; text: string } | undefined>(undefined);
  const [testResults, setTestResults] = useState<Record<string, ConnectionTestResponse>>({});

  const reload = connections.reload;
  useRefreshEvent(reload);

  const openCreate = () => {
    setForm(EMPTY_FORM);
    setFormError(undefined);
    setCreateOpen(true);
  };

  const openEdit = (connection: ConnectionView) => {
    setEditTarget(connection);
    setEditForm({ name: connection.name, description: connection.description, tenantName: connection.tenantName });
    setFormError(undefined);
  };

  const create = async () => {
    setFormError(undefined);
    if (!form.name.trim()) return setFormError('A connection name is required.');
    if (!isGuid(form.tenantId)) return setFormError('Tenant ID must be a valid Entra tenant GUID.');
    if (!isGuid(form.clientId)) return setFormError('Client ID must be a valid Entra application (client) GUID.');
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
    if (!editForm.name.trim()) return setFormError('A connection name is required.');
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
      <PageIntro
        id="connections-heading"
        title="Tenant connections and explicit identity"
        description="Connections bind a tenant and client application to a specific authentication mode. The seeded synthetic connection returns sample data; Graph connections are live-unverified until you run them with a real tenant."
        actions={
          <Button appearance="primary" icon={<Add24Regular />} onClick={openCreate}>
            New Graph connection
          </Button>
        }
      />
      <NoticeBar intent="info" title="Credentials never pass through this console">
        Store Graph client secrets, certificates, or assertions out of band under <code>Gateway:ConnectionCredentials:&lt;connectionId&gt;</code>. The API reports only whether a credential is configured, never its value. Interactive delegated Mode A is opt-in and disabled by default; users receive a one-time gateway session credential after Entra sign-in.
      </NoticeBar>
      {notice && (
        <MessageBar intent={notice.intent} layout="multiline" className="feedback-bar">
          <MessageBarBody>{notice.text}</MessageBarBody>
        </MessageBar>
      )}
      {connections.error && connections.data && <ErrorPanel title="Refresh failed" message={connections.error} onRetry={reload} />}

      {connections.loading && !connections.data && <LoadingPanel label="Loading connections…" />}
      {connections.error && !connections.data && <ErrorPanel message={connections.error} onRetry={reload} />}
      {!connections.loading && !connections.error && connections.data?.length === 0 && (
        <EmptyPanel
          title="No connections configured"
          description="Add a Graph connection for On-Behalf-Of user tokens or explicit application permissions. Mock connections exist only in the local demo seed."
          action={
            <Button appearance="primary" onClick={openCreate}>
              New Graph connection
            </Button>
          }
        />
      )}
      <div className="connection-grid">
        {(connections.data ?? []).map((connection) => {
          const test = testResults[connection.id];
          const working = busyId === connection.id;
          return (
            <article className="panel connection-card" key={connection.id} aria-labelledby={`connection-${connection.id}`}>
              <div className="connection-card-head">
                <div className="identity-cell">
                  <span className={`connection-glyph ${connection.provider === 'mock' ? 'synthetic' : 'graph'}`} aria-hidden="true">
                    {connection.provider === 'mock' ? 'S' : 'G'}
                  </span>
                  <div>
                    <h3 id={`connection-${connection.id}`} className="panel-title">
                      {connection.name}
                    </h3>
                    <p className="connection-id">
                      <code>{connection.id}</code> · {connection.provider === 'mock' ? 'Synthetic mock provider' : 'Microsoft Graph provider'}
                    </p>
                  </div>
                </div>
                <div className="badge-cluster">
                  <StatusBadge value={connection.status} />
                  <Badge appearance="tint" color={connection.isSynthetic ? 'informative' : 'warning'}>
                    {connection.isSynthetic ? 'Synthetic only' : 'Live unverified'}
                  </Badge>
                </div>
              </div>
              {connection.description && <p className="connection-description">{connection.description}</p>}
              <dl className="connection-details">
                <div>
                  <dt>Authentication mode</dt>
                  <dd>
                    <Badge appearance="outline" color={connection.authenticationMode === 'mockDelegated' ? 'informative' : 'brand'}>
                      {authModeLabel(connection.authenticationMode)}
                    </Badge>
                  </dd>
                </div>
                <div>
                  <dt>Tenant</dt>
                  <dd>
                    {connection.tenantName || 'Unnamed tenant'}
                    <code className="block-code">{connection.tenantId}</code>
                  </dd>
                </div>
                <div>
                  <dt>Client application ID</dt>
                  <dd>
                    <code className="block-code">{connection.clientId}</code>
                  </dd>
                </div>
                <div>
                  <dt>Active agents</dt>
                  <dd>{connection.activeAgentCount}</dd>
                </div>
                <div>
                  <dt>Credential</dt>
                  <dd>
                    <Badge appearance="tint" color={connection.credentialConfigured ? 'success' : 'warning'}>
                      {connection.credentialConfigured ? `${sentenceCase(connection.credentialKind ?? 'configured')} configured` : 'Not configured'}
                    </Badge>
                    {!connection.isSynthetic && (
                      <>
                        <code className="block-code">Gateway:ConnectionCredentials:{connection.id}</code>
                        <span className="cell-secondary">
                          Env example: <code>Gateway__ConnectionCredentials__{connection.id}__ClientSecret</code>
                        </span>
                      </>
                    )}
                  </dd>
                </div>
                <div>
                  <dt>Graph base URL</dt>
                  <dd>
                    <code className="block-code">{connection.graphBaseUrl}</code>
                  </dd>
                </div>
              </dl>
              {connection.isSynthetic && (
                <div className="connection-permissions">
                  <span className="field-label">Synthetic delegated permissions</span>
                  <PermissionChips permissions={connection.simulatedDelegatedPermissions} />
                </div>
              )}
              {!connection.isSynthetic && !connection.credentialConfigured && (
                <NoticeBar intent="warning" title="Server-side credential required">
                  This connection cannot acquire a Graph token until a client credential is configured for it. Creating the connection does not configure credentials.
                </NoticeBar>
              )}
              {test && (
                <MessageBar
                  intent={test.status === 'failed' || test.status === 'unconfigured' ? 'warning' : test.status === 'token_acquired' ? 'success' : 'info'}
                  layout="multiline"
                >
                  <MessageBarBody>
                    <strong>{sentenceCase(test.status)}</strong> — {test.summary}
                    {test.errorCode ? ` (${test.errorCode})` : ''} {test.liveVerified ? 'Live verified.' : 'No live Microsoft 365 verification was performed.'}
                  </MessageBarBody>
                </MessageBar>
              )}
              <div className="connection-actions">
                <Button
                  size="small"
                  icon={<Play24Regular />}
                  onClick={() => changeStatus(connection, 'test')}
                  disabled={working || connection.status !== 'active'}
                  title="Test configuration only; does not execute a tool or write data."
                >
                  {working ? 'Working…' : 'Test configuration'}
                </Button>
                {connection.status === 'active' ? (
                  <Button size="small" icon={<ArrowSync24Regular />} onClick={() => changeStatus(connection, 'disable')} disabled={working}>
                    Disable
                  </Button>
                ) : (
                  <Button size="small" onClick={() => changeStatus(connection, 'enable')} disabled={working}>
                    Enable
                  </Button>
                )}
                <Button size="small" icon={<Edit24Regular />} onClick={() => openEdit(connection)} disabled={working}>
                  Edit details
                </Button>
                <span className="connection-updated">Updated {formatDateTime(connection.updatedAt)}</span>
              </div>
            </article>
          );
        })}
      </div>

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
              <div className="form-grid">
                <div className="form-row">
                  <label className="field-label" htmlFor="connection-name">
                    Display name <span aria-hidden="true">*</span>
                  </label>
                  <Input id="connection-name" value={form.name} onChange={(_, data) => setForm({ ...form, name: data.value })} placeholder="Contoso production tenant" autoComplete="off" />
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="connection-tenant-name">
                    Tenant display name
                  </label>
                  <Input id="connection-tenant-name" value={form.tenantName} onChange={(_, data) => setForm({ ...form, tenantName: data.value })} placeholder="Contoso Ltd" autoComplete="off" />
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="connection-tenant-id">
                    Tenant ID (GUID) <span aria-hidden="true">*</span>
                  </label>
                  <Input id="connection-tenant-id" value={form.tenantId} onChange={(_, data) => setForm({ ...form, tenantId: data.value })} placeholder="00000000-0000-0000-0000-000000000000" autoComplete="off" spellCheck={false} />
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="connection-client-id">
                    Gateway app client ID (GUID) <span aria-hidden="true">*</span>
                  </label>
                  <Input id="connection-client-id" value={form.clientId} onChange={(_, data) => setForm({ ...form, clientId: data.value })} placeholder="00000000-0000-0000-0000-000000000000" autoComplete="off" spellCheck={false} />
                </div>
                <div className="form-row form-row-wide">
                  <label className="field-label" htmlFor="connection-auth-mode">
                    Authentication mode <span aria-hidden="true">*</span>
                  </label>
                  <Dropdown
                    id="connection-auth-mode"
                    value={authModeLabel(form.authenticationMode)}
                    selectedOptions={[form.authenticationMode]}
                    onOptionSelect={(_, data) => {
                      const mode = data.optionValue as AuthMode | undefined;
                      if (mode === 'onBehalfOf' || mode === 'application' || mode === 'delegated') setForm({ ...form, authenticationMode: mode });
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
                  <Textarea id="connection-description" value={form.description} onChange={(_, data) => setForm({ ...form, description: data.value })} rows={2} resize="vertical" placeholder="Purpose, owning team, and change reference." />
                </div>
              </div>
              <NoticeBar intent="info" title="After saving">
                Configure <code>Gateway:ConnectionCredentials:&lt;new-id&gt;</code> with an explicit <code>Kind</code> and secret/certificate/assertion or managed identity. The connection remains unverified and reports “Not configured” until then.
              </NoticeBar>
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
                    Display name <span aria-hidden="true">*</span>
                  </label>
                  <Input id="edit-connection-name" value={editForm.name} onChange={(_, data) => setEditForm({ ...editForm, name: data.value })} />
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="edit-connection-tenant-name">
                    Tenant display name
                  </label>
                  <Input id="edit-connection-tenant-name" value={editForm.tenantName} onChange={(_, data) => setEditForm({ ...editForm, tenantName: data.value })} />
                </div>
                <div className="form-row form-row-wide">
                  <label className="field-label" htmlFor="edit-connection-description">
                    Description
                  </label>
                  <Textarea id="edit-connection-description" value={editForm.description} onChange={(_, data) => setEditForm({ ...editForm, description: data.value })} rows={2} resize="vertical" />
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
