import { useCallback, useMemo, useState } from 'react';
import {
  Badge,
  Button,
  Checkbox,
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
  Switch,
  Textarea,
} from '@fluentui/react-components';
import {
  Add24Regular,
  ArrowClockwise24Regular,
  Copy24Regular,
  Key24Regular,
  Search24Regular,
} from '@fluentui/react-icons';
import { EmptyPanel, ErrorPanel, LoadingPanel, PageIntro, PermissionChips, StatusBadge } from '../components/Feedback';
import { apiGet, apiPost, apiPut, errorMessage } from '../lib/api';
import { authModeLabel, formatDateTime, formatTime, initials, sentenceCase } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import type { AgentSecretResponse, AgentView, ConnectionView, PolicyView, ToolView, ToolsResponse } from '../lib/types';

interface AgentFormState {
  name: string;
  description: string;
  owner: string;
  clientType: string;
  connectionId: string;
  policyId: string;
  allowedTools: string[];
  entraClientId: string;
  enhancedAudit: boolean;
}

type AgentAction = { kind: 'disable' | 'enable' | 'revoke' | 'rotate'; agent: AgentView };

export function AgentsPage() {
  const agents = useAsync<AgentView[]>((signal) => apiGet('/api/admin/agents', signal), []);
  const connections = useAsync<ConnectionView[]>((signal) => apiGet('/api/admin/connections', signal), []);
  const policies = useAsync<PolicyView[]>((signal) => apiGet('/api/admin/policies', signal), []);
  const tools = useAsync<ToolsResponse>((signal) => apiGet('/api/admin/tools', signal), []);
  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState('all');
  const [dialogOpen, setDialogOpen] = useState(false);
  const [editing, setEditing] = useState<AgentView | null>(null);
  const [form, setForm] = useState<AgentFormState>(emptyForm());
  const [saving, setSaving] = useState(false);
  const [formError, setFormError] = useState<string | undefined>(undefined);
  const [secret, setSecret] = useState<{ value: AgentSecretResponse; context: string } | null>(null);
  const [copied, setCopied] = useState(false);
  const [confirmAction, setConfirmAction] = useState<AgentAction | null>(null);
  const [acting, setActing] = useState(false);
  const [actionError, setActionError] = useState<string | undefined>(undefined);
  const [pageNotice, setPageNotice] = useState<string | undefined>(undefined);

  const reloadAll = useCallback(() => {
    agents.reload();
    connections.reload();
    policies.reload();
    tools.reload();
  }, [agents, connections, policies, tools]);
  useRefreshEvent(reloadAll);

  const loading = agents.loading && !agents.data;
  const fatalError = agents.error && !agents.data ? agents.error : undefined;
  const connectionList = connections.data ?? [];
  const policyList = policies.data ?? [];
  const toolList = tools.data?.tools ?? [];
  const connectionById = useMemo(() => new Map(connectionList.map((c) => [c.id, c])), [connectionList]);
  const policyById = useMemo(() => new Map(policyList.map((p) => [p.id, p])), [policyList]);

  const filtered = useMemo(() => {
    const query = search.trim().toLowerCase();
    return (agents.data ?? []).filter((agent) => {
      if (statusFilter !== 'all' && agent.status !== statusFilter) return false;
      if (!query) return true;
      return `${agent.name} ${agent.description} ${agent.owner} ${agent.id} ${agent.policyName ?? ''} ${agent.connectionName ?? ''}`
        .toLowerCase()
        .includes(query);
    });
  }, [agents.data, search, statusFilter]);

  const openCreate = () => {
    setEditing(null);
    const defaultConnection = connectionList.find((c) => c.status === 'active') ?? connectionList[0];
    const defaultPolicy = policyList[0];
    const compatibleTools = toolList
      .filter(
        (tool) =>
          (!defaultConnection || tool.supportedAuthenticationModes.includes(defaultConnection.authenticationMode)) &&
          (!defaultPolicy || defaultPolicy.document.allowedTools.includes('*') || defaultPolicy.document.allowedTools.includes(tool.name)),
      )
      .map((tool) => tool.name);
    setForm({
      ...emptyForm(),
      connectionId: defaultConnection?.id ?? '',
      policyId: defaultPolicy?.id ?? '',
      allowedTools: compatibleTools.length > 0 ? compatibleTools : toolList.filter((t) => t.operation === 'read').map((t) => t.name),
    });
    setFormError(undefined);
    setDialogOpen(true);
  };

  const openEdit = (agent: AgentView) => {
    setEditing(agent);
    setForm({
      name: agent.name,
      description: agent.description,
      owner: agent.owner,
      clientType: agent.clientType,
      connectionId: agent.connectionId,
      policyId: agent.policyId,
      allowedTools: [...agent.allowedTools],
      entraClientId: agent.entraClientId ?? '',
      enhancedAudit: agent.enhancedAudit,
    });
    setFormError(undefined);
    setDialogOpen(true);
  };

  const selectedConnection = connectionById.get(form.connectionId);
  const selectedPolicy = policyById.get(form.policyId);
  const availableTools = toolList.filter((tool) => !selectedConnection || tool.supportedAuthenticationModes.includes(selectedConnection.authenticationMode));
  const isEditable = (tool: ToolView) => !selectedPolicy || selectedPolicy.document.allowedTools.includes('*') || selectedPolicy.document.allowedTools.includes(tool.name);

  const toggleTool = (name: string, checked: boolean) => {
    setForm((current) => ({
      ...current,
      allowedTools: checked ? [...new Set([...current.allowedTools, name])] : current.allowedTools.filter((value) => value !== name),
    }));
  };

  const matchPolicyTools = () => {
    if (!selectedPolicy) return;
    setForm((current) => ({
      ...current,
      allowedTools: availableTools
        .filter((tool) => selectedPolicy.document.allowedTools.includes('*') || selectedPolicy.document.allowedTools.includes(tool.name))
        .map((tool) => tool.name),
    }));
  };

  const save = async () => {
    setFormError(undefined);
    if (!form.name.trim()) {
      setFormError('A unique agent name is required.');
      return;
    }
    if (!form.connectionId || !form.policyId) {
      setFormError('Choose both a connection and a policy. Active connections and policies are required.');
      return;
    }
    if (form.allowedTools.length === 0) {
      setFormError('Assign at least one reviewed tool. An agent with no tools cannot serve useful work.');
      return;
    }
    if (selectedConnection?.authenticationMode === 'onBehalfOf' && !form.entraClientId.trim()) {
      setFormError('An Entra client application ID is required for an On-Behalf-Of connection.');
      return;
    }
    setSaving(true);
    try {
      const payload = {
        name: form.name.trim(),
        description: form.description.trim(),
        owner: form.owner.trim(),
        clientType: form.clientType.trim() || 'mcp-client',
        connectionId: form.connectionId,
        policyId: form.policyId,
        allowedTools: form.allowedTools,
        allowedTenants: selectedConnection ? [selectedConnection.tenantId] : [],
        entraClientId: form.entraClientId.trim() || null,
        enhancedAudit: form.enhancedAudit,
      };
      if (editing) {
        await apiPut<AgentView>(`/api/admin/agents/${editing.id}`, payload);
        setDialogOpen(false);
        setPageNotice(`Updated ${payload.name}. Policy and tool changes take effect on the next request.`);
        agents.reload();
      } else {
        const created = await apiPost<AgentSecretResponse>('/api/admin/agents', payload);
        setDialogOpen(false);
        setCopied(false);
        setSecret({ value: created, context: 'new agent' });
        setPageNotice(undefined);
        agents.reload();
      }
    } catch (error) {
      setFormError(errorMessage(error));
    } finally {
      setSaving(false);
    }
  };

  const performAction = async () => {
    if (!confirmAction) return;
    setActing(true);
    setActionError(undefined);
    const { kind, agent } = confirmAction;
    try {
      if (kind === 'rotate') {
        const rotated = await apiPost<AgentSecretResponse>(`/api/admin/agents/${agent.id}/rotate-key`, {});
        setConfirmAction(null);
        setCopied(false);
        setSecret({ value: rotated, context: `key rotation for ${agent.name}` });
        setPageNotice(undefined);
      } else {
        await apiPost<AgentView>(`/api/admin/agents/${agent.id}/${kind}`, {});
        setConfirmAction(null);
        setPageNotice(
          kind === 'revoke'
            ? `Revoked ${agent.name}. Its key can no longer authenticate and the agent cannot be re-enabled.`
            : `${kind === 'enable' ? 'Enabled' : 'Disabled'} ${agent.name}.`,
        );
      }
      agents.reload();
    } catch (error) {
      setActionError(errorMessage(error));
    } finally {
      setActing(false);
    }
  };

  const copySecret = async () => {
    if (!secret) return;
    try {
      await navigator.clipboard.writeText(secret.value.apiKey);
      setCopied(true);
    } catch {
      setCopied(false);
    }
  };

  const closeSecret = () => {
    setSecret(null);
    setCopied(false);
  };

  return (
    <section className="page" aria-labelledby="agents-heading">
      <PageIntro
        id="agents-heading"
        title="Agent identities and tool access"
        description="Each agent is bound to one connection tenant and one policy. Assign only the tools it needs; keys are shown once and stored as hashes."
        actions={
          <Button appearance="primary" icon={<Add24Regular />} onClick={openCreate} disabled={connectionList.length === 0 || policyList.length === 0}>
            New agent
          </Button>
        }
      />
      {pageNotice && (
        <MessageBar intent="success" layout="multiline" className="feedback-bar">
          <MessageBarBody>{pageNotice}</MessageBarBody>
        </MessageBar>
      )}
      {connections.error && <ErrorPanel title="Connections could not be loaded" message={connections.error} onRetry={connections.reload} />}
      {policies.error && <ErrorPanel title="Policies could not be loaded" message={policies.error} onRetry={policies.reload} />}
      {agents.error && agents.data && <ErrorPanel title="Agent list refresh failed — showing last loaded data" message={agents.error} onRetry={agents.reload} />}

      <div className="panel">
        <div className="toolbar">
          <div className="toolbar-search">
            <Input
              value={search}
              onChange={(_, data) => setSearch(data.value)}
              placeholder="Search agents, owners, policies…"
              aria-label="Search agents"
              contentBefore={<Search24Regular aria-hidden="true" />}
            />
          </div>
          <div className="toolbar-filters">
            <label className="inline-field" htmlFor="agent-status-filter">
              <span>Status</span>
              <Dropdown
                id="agent-status-filter"
                value={statusLabel(statusFilter)}
                selectedOptions={[statusFilter]}
                onOptionSelect={(_, data) => setStatusFilter(data.optionValue ?? 'all')}
                style={{ minWidth: 140 }}
              >
                <Option value="all">All statuses</Option>
                <Option value="active">Active</Option>
                <Option value="disabled">Disabled</Option>
                <Option value="revoked">Revoked</Option>
              </Dropdown>
            </label>
            <Button appearance="subtle" icon={<ArrowClockwise24Regular />} onClick={reloadAll} aria-label="Reload agents, connections, policies, and tools">
              Reload
            </Button>
          </div>
        </div>
        <div className="toolbar-summary" role="status">
          Showing {filtered.length} of {agents.data?.length ?? 0} agents
          {connections.data ? ` · ${connectionList.filter((c) => c.status === 'active').length} active connections` : ''}
          {policies.data ? ` · ${policyList.length} policies` : ''}
        </div>

        {loading && <LoadingPanel label="Loading agents…" />}
        {fatalError && <ErrorPanel message={fatalError} onRetry={reloadAll} />}
        {!loading && !fatalError && filtered.length === 0 && (
          <EmptyPanel
            title={agents.data?.length === 0 ? 'No agents registered' : 'No agents match these filters'}
            description={
              agents.data?.length === 0
                ? connectionList.length === 0
                  ? 'Create a connection and a policy first, then register an agent and deliver its key to your MCP client.'
                  : 'Register an agent, choose its policy and tools, and deliver the one-time API key to your MCP client.'
                : 'Clear the search or choose a different status to see more agents.'
            }
            action={
              connectionList.length > 0 && policyList.length > 0 ? (
                <Button appearance="primary" icon={<Add24Regular />} onClick={openCreate}>
                  New agent
                </Button>
              ) : undefined
            }
          />
        )}
        {!loading && !fatalError && filtered.length > 0 && (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Registered agents table">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Agent</th>
                  <th scope="col">Status &amp; connection</th>
                  <th scope="col">Policy</th>
                  <th scope="col">Tools &amp; permissions</th>
                  <th scope="col">Credential</th>
                  <th scope="col">Actions</th>
                </tr>
              </thead>
              <tbody>
                {filtered.map((agent) => (
                  <tr key={agent.id}>
                    <td>
                      <div className="identity-cell">
                        <span className="agent-avatar" aria-hidden="true">
                          {initials(agent.name)}
                        </span>
                        <div>
                          <span className="cell-primary">{agent.name}</span>
                          <span className="cell-secondary">
                            {agent.id} · {agent.owner || 'Unowned'} · {agent.clientType}
                          </span>
                          {agent.description && <span className="cell-secondary cell-description">{agent.description}</span>}
                        </div>
                      </div>
                    </td>
                    <td>
                      <StatusBadge value={agent.status} />
                      <div className="stack-sm">
                        <span className="cell-secondary">{agent.connectionName ?? agent.connectionId}</span>
                        <Badge appearance="outline" color={agent.authenticationMode === 'mockDelegated' ? 'informative' : 'warning'}>
                          {authModeLabel(agent.authenticationMode)}
                        </Badge>
                        <span className="cell-secondary">
                          {agent.liveVerified ? 'Live verified' : agent.authenticationMode === 'mockDelegated' ? 'Synthetic only' : 'Live unverified'}
                        </span>
                      </div>
                    </td>
                    <td>
                      <span className="cell-primary">{agent.policyName ?? agent.policyId}</span>
                      <span className="cell-secondary">{agent.entraClientId ? `Entra client ${agent.entraClientId}` : 'No Entra client binding'}</span>
                    </td>
                    <td>
                      <span className="cell-primary">{agent.toolCount} assigned tools</span>
                      <PermissionChips permissions={agent.delegatedPermissions} />
                      {agent.applicationPermissions.length > 0 && (
                        <span className="cell-secondary">Application: {agent.applicationPermissions.join(', ')}</span>
                      )}
                    </td>
                    <td>
                      <code className="key-prefix" title="Only a prefix is ever displayed after creation">
                        {agent.keyPrefix}…
                      </code>
                      <span className="cell-secondary" title={formatDateTime(agent.keyRotatedAt ?? agent.updatedAt)}>
                        {agent.keyRotatedAt ? `Rotated ${formatTime(agent.keyRotatedAt)}` : `Created ${formatTime(agent.createdAt)}`}
                      </span>
                      {agent.lastUsedAt && <span className="cell-secondary">Last used {formatDateTime(agent.lastUsedAt)}</span>}
                    </td>
                    <td>
                      <div className="row-actions">
                        <Button size="small" appearance="subtle" onClick={() => openEdit(agent)} disabled={agent.status === 'revoked'}>
                          Edit
                        </Button>
                        <Button
                          size="small"
                          appearance="subtle"
                          icon={<Key24Regular />}
                          onClick={() => {
                            setActionError(undefined);
                            setConfirmAction({ kind: 'rotate', agent });
                          }}
                          disabled={agent.status === 'revoked'}
                        >
                          Rotate key
                        </Button>
                        {agent.status === 'active' && (
                          <Button
                            size="small"
                            appearance="subtle"
                            onClick={() => {
                              setActionError(undefined);
                              setConfirmAction({ kind: 'disable', agent });
                            }}
                          >
                            Disable
                          </Button>
                        )}
                        {agent.status === 'disabled' && (
                          <Button
                            size="small"
                            appearance="subtle"
                            onClick={() => {
                              setActionError(undefined);
                              setConfirmAction({ kind: 'enable', agent });
                            }}
                          >
                            Enable
                          </Button>
                        )}
                        {agent.status !== 'revoked' && (
                          <Button
                            size="small"
                            appearance="subtle"
                            className="danger-text"
                            onClick={() => {
                              setActionError(undefined);
                              setConfirmAction({ kind: 'revoke', agent });
                            }}
                          >
                            Revoke
                          </Button>
                        )}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <p className="panel-footnote">
          Agents never receive Microsoft Graph tokens. The gateway exchanges identity server-side, enforces the policy on every call, and records a hash-chained audit event.
        </p>
      </div>

      <Dialog open={dialogOpen} onOpenChange={(_, data) => !data.open && !saving && setDialogOpen(false)}>
        <DialogSurface className="form-dialog" aria-label={editing ? `Edit ${editing.name}` : 'Create a new agent'}>
          <DialogBody>
            <DialogTitle>{editing ? `Edit ${editing.name}` : 'Register an agent'}</DialogTitle>
            <DialogContent>
              <p className="dialog-lede">
                {editing
                  ? 'Connection binding and tenant scope are immutable. Changes to policy, tools, or Entra client take effect on the next tool call.'
                  : 'Bind the agent to one connection tenant and one policy. The API key is generated once on save and stored only as a SHA-256 hash.'}
              </p>
              {formError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{formError}</MessageBarBody>
                </MessageBar>
              )}
              <div className="form-grid">
                <div className="form-row">
                  <label className="field-label" htmlFor="agent-name">
                    Display name <span aria-hidden="true">*</span>
                  </label>
                  <Input
                    id="agent-name"
                    value={form.name}
                    onChange={(_, data) => setForm({ ...form, name: data.value })}
                    placeholder="Finance reporting assistant"
                    autoComplete="off"
                  />
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="agent-owner">
                    Owner team
                  </label>
                  <Input
                    id="agent-owner"
                    value={form.owner}
                    onChange={(_, data) => setForm({ ...form, owner: data.value })}
                    placeholder="Finance Operations"
                    autoComplete="off"
                  />
                </div>
                <div className="form-row form-row-wide">
                  <label className="field-label" htmlFor="agent-description">
                    Purpose
                  </label>
                  <Textarea
                    id="agent-description"
                    value={form.description}
                    onChange={(_, data) => setForm({ ...form, description: data.value })}
                    placeholder="What this agent is allowed to help with, and who owns it."
                    resize="vertical"
                    rows={2}
                  />
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="agent-connection">
                    Connection <span aria-hidden="true">*</span>
                  </label>
                  <Dropdown
                    id="agent-connection"
                    value={selectedConnection?.name ?? 'Select a connection'}
                    selectedOptions={form.connectionId ? [form.connectionId] : []}
                    disabled={Boolean(editing)}
                    onOptionSelect={(_, data) => {
                      if (!data.optionValue) return;
                      const nextConnection = connectionById.get(data.optionValue);
                      setForm((current) => ({
                        ...current,
                        connectionId: data.optionValue!,
                        entraClientId: nextConnection?.authenticationMode === 'onBehalfOf' ? current.entraClientId : '',
                        allowedTools: current.allowedTools.filter((name) =>
                          toolList.some((tool) => tool.name === name && nextConnection && tool.supportedAuthenticationModes.includes(nextConnection.authenticationMode)),
                        ),
                      }));
                    }}
                  >
                    {connectionList.map((connection) => (
                      <Option key={connection.id} value={connection.id} text={`${connection.name} — ${authModeLabel(connection.authenticationMode)}`}>
                        {connection.name} · {authModeLabel(connection.authenticationMode)} {connection.status !== 'active' ? `(${connection.status})` : ''}
                      </Option>
                    ))}
                  </Dropdown>
                  {selectedConnection && (
                    <span className="field-help">
                      Tenant <code>{selectedConnection.tenantName}</code> ({selectedConnection.tenantId}). {selectedConnection.status !== 'active' && 'This connection is inactive; the agent will not authenticate until it is enabled.'}
                    </span>
                  )}
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="agent-client-type">
                    Client type
                  </label>
                  <Input
                    id="agent-client-type"
                    value={form.clientType}
                    onChange={(_, data) => setForm({ ...form, clientType: data.value })}
                    placeholder="mcp-client"
                    autoComplete="off"
                  />
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="agent-policy">
                    Policy <span aria-hidden="true">*</span>
                  </label>
                  <Dropdown
                    id="agent-policy"
                    value={selectedPolicy ? `${selectedPolicy.name} · v${selectedPolicy.version}` : 'Select a policy'}
                    selectedOptions={form.policyId ? [form.policyId] : []}
                    onOptionSelect={(_, data) => data.optionValue && setForm({ ...form, policyId: data.optionValue })}
                  >
                    {policyList.map((policy) => (
                      <Option key={policy.id} value={policy.id} text={`${policy.name} v${policy.version}`}>
                        {policy.name} · v{policy.version}
                      </Option>
                    ))}
                  </Dropdown>
                  {selectedPolicy && (
                    <span className="field-help">
                      {selectedPolicy.description || 'No policy description.'} Effective access is the intersection of agent tools and policy rules.
                    </span>
                  )}
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="agent-entra-client">
                    Entra client application ID {selectedConnection?.authenticationMode === 'onBehalfOf' && <span aria-hidden="true">*</span>}
                  </label>
                  <Input
                    id="agent-entra-client"
                    value={form.entraClientId}
                    onChange={(_, data) => setForm({ ...form, entraClientId: data.value })}
                    placeholder={selectedConnection?.authenticationMode === 'onBehalfOf' ? 'Calling app (azp) GUID' : 'Not used for this connection mode'}
                    disabled={selectedConnection?.authenticationMode !== 'onBehalfOf'}
                    autoComplete="off"
                    spellCheck={false}
                  />
                  <span className="field-help">
                    {selectedConnection?.authenticationMode === 'onBehalfOf'
                      ? 'Only signed-in user tokens whose azp matches this client ID and tenant can reach the agent. Unique across the gateway.'
                      : selectedConnection?.authenticationMode === 'application'
                        ? 'Application-mode agents authenticate with the gateway API key. User tokens are not accepted for application identity.'
                        : 'Mock agents authenticate with the gateway API key and return synthetic data only.'}
                  </span>
                </div>
              </div>

              <div className="tools-picker">
                <div className="tools-picker-head">
                  <div>
                    <span className="field-label" id="agent-tools-label">
                      Allowed tools ({form.allowedTools.length} selected)
                    </span>
                    <p className="field-help">Select only the capabilities this agent needs. Writes always require human approval.</p>
                  </div>
                  <Button size="small" appearance="secondary" onClick={matchPolicyTools} disabled={!selectedPolicy}>
                    Match policy tools
                  </Button>
                </div>
                {availableTools.length === 0 ? (
                  <p className="field-help">No catalog tools support the selected connection mode.</p>
                ) : (
                  <div className="tools-check-grid" role="group" aria-labelledby="agent-tools-label">
                    {availableTools.map((tool) => {
                      const allowedByPolicy = isEditable(tool);
                      return (
                        <Checkbox
                          key={tool.name}
                          checked={form.allowedTools.includes(tool.name)}
                          onChange={(_, data) => toggleTool(tool.name, Boolean(data.checked))}
                          label={
                            <span className="tool-check-copy">
                              <strong>{tool.title}</strong>
                              <small>
                                {tool.name} · {sentenceCase(tool.operation)} · {sentenceCase(tool.risk)} risk
                                {!allowedByPolicy ? ' · not allowed by policy' : ''}
                              </small>
                            </span>
                          }
                        />
                      );
                    })}
                  </div>
                )}
              </div>

              <div className="form-row">
                <Switch
                  checked={form.enhancedAudit}
                  onChange={(_, data) => setForm({ ...form, enhancedAudit: data.checked })}
                  label="Enhanced audit metadata for this agent"
                />
                <span className="field-help">Reserved for extended metadata retention; the default audit chain is always recorded. Audit records never store credentials or raw resource content.</span>
              </div>
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setDialogOpen(false)} disabled={saving}>
                Cancel
              </Button>
              <Button appearance="primary" onClick={save} disabled={saving}>
                {saving ? 'Saving…' : editing ? 'Save changes' : 'Create agent & issue key'}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      <Dialog open={Boolean(secret)} onOpenChange={(_, data) => !data.open && closeSecret()}>
        <DialogSurface aria-label="One-time agent API key">
          <DialogBody>
            <DialogTitle>Store this agent API key now</DialogTitle>
            <DialogContent>
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>
                  {secret?.value.warning ?? 'This key is shown once and cannot be recovered.'} Only a hash is kept by the gateway.
                </MessageBarBody>
              </MessageBar>
              <p className="dialog-lede">
                Deliver this credential over a secure channel to the {secret?.context}. It is displayed only in this dialog and is not written to logs.
              </p>
              <div className="secret-row">
                <Input
                  aria-label="New agent API key"
                  value={secret?.value.apiKey ?? ''}
                  readOnly
                  onFocus={(event) => event.currentTarget.select()}
                  className="mono-input"
                />
                <Button icon={<Copy24Regular />} onClick={copySecret}>
                  {copied ? 'Copied' : 'Copy key'}
                </Button>
              </div>
              <dl className="detail-list">
                <div>
                  <dt>Agent</dt>
                  <dd>{secret?.value.agent.name}</dd>
                </div>
                <div>
                  <dt>Key prefix</dt>
                  <dd>
                    <code>{secret?.value.agent.keyPrefix}…</code>
                  </dd>
                </div>
                <div>
                  <dt>Connection</dt>
                  <dd>{secret?.value.agent.connectionName ?? secret?.value.agent.connectionId}</dd>
                </div>
                <div>
                  <dt>Policy</dt>
                  <dd>{secret?.value.agent.policyName ?? secret?.value.agent.policyId}</dd>
                </div>
              </dl>
            </DialogContent>
            <DialogActions>
              <Button appearance="primary" onClick={closeSecret}>
                I have stored this key
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      <Dialog open={Boolean(confirmAction)} onOpenChange={(_, data) => !data.open && !acting && setConfirmAction(null)}>
        <DialogSurface aria-label="Confirm agent action">
          <DialogBody>
            <DialogTitle>{confirmTitle(confirmAction)}</DialogTitle>
            <DialogContent>
              <p className="dialog-lede">{confirmDescription(confirmAction)}</p>
              {actionError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{actionError}</MessageBarBody>
                </MessageBar>
              )}
              {confirmAction?.kind === 'rotate' && (
                <MessageBar intent="warning" layout="multiline">
                  <MessageBarBody>The current key stops working immediately. The replacement is shown once after rotation.</MessageBarBody>
                </MessageBar>
              )}
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setConfirmAction(null)} disabled={acting}>
                Cancel
              </Button>
              <Button appearance={confirmAction?.kind === 'enable' ? 'primary' : 'secondary'} onClick={performAction} disabled={acting} className={confirmAction?.kind === 'revoke' ? 'danger-button' : undefined}>
                {acting ? 'Working…' : confirmButton(confirmAction)}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </section>
  );
}

function emptyForm(): AgentFormState {
  return {
    name: '',
    description: '',
    owner: '',
    clientType: 'mcp-client',
    connectionId: '',
    policyId: '',
    allowedTools: [],
    entraClientId: '',
    enhancedAudit: false,
  };
}

function statusLabel(value: string): string {
  if (value === 'all') return 'All statuses';
  return sentenceCase(value);
}

function confirmTitle(action: AgentAction | null): string {
  if (!action) return 'Confirm action';
  switch (action.kind) {
    case 'rotate':
      return `Rotate the API key for ${action.agent.name}?`;
    case 'disable':
      return `Disable ${action.agent.name}?`;
    case 'enable':
      return `Enable ${action.agent.name}?`;
    case 'revoke':
      return `Revoke ${action.agent.name}?`;
  }
}

function confirmDescription(action: AgentAction | null): string {
  if (!action) return '';
  switch (action.kind) {
    case 'rotate':
      return 'Issue a new API key for this agent. The previous key is invalidated immediately, and the new key is displayed once.';
    case 'disable':
      return 'Requests authenticated with this agent key will be rejected until the agent is enabled again. Audit history is preserved.';
    case 'enable':
      return 'The agent key can authenticate again and use its assigned policy and tools.';
    case 'revoke':
      return 'This is terminal. The agent key is invalidated permanently, the agent cannot be edited or re-enabled, and its historical audit records remain intact.';
  }
}

function confirmButton(action: AgentAction | null): string {
  if (!action) return 'Confirm';
  switch (action.kind) {
    case 'rotate':
      return 'Rotate key';
    case 'disable':
      return 'Disable agent';
    case 'enable':
      return 'Enable agent';
    case 'revoke':
      return 'Revoke permanently';
  }
}
