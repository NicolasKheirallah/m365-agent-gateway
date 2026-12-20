import { useCallback, useEffect, useMemo, useState } from 'react';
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
  DrawerBody,
  DrawerHeader,
  DrawerHeaderTitle,
  Dropdown,
  Input,
  Menu,
  MenuDivider,
  MenuItem,
  MenuList,
  MenuPopover,
  MenuTrigger,
  MessageBar,
  MessageBarBody,
  Option,
  OverlayDrawer,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Textarea,
  Tooltip,
} from '@fluentui/react-components';
import {
  Add24Regular,
  ArrowClockwise24Regular,
  Bot24Regular,
  CheckmarkCircle24Regular,
  Copy24Regular,
  Dismiss24Regular,
  Key24Regular,
  MoreHorizontal24Regular,
  Search24Regular,
  Shield24Regular,
} from '@fluentui/react-icons';
import { Link } from 'react-router-dom';
import {
  EmptyPanel,
  ErrorPanel,
  PageHeader,
  PermissionChips,
  StatusBadge,
} from '../components/Feedback';
import { CopyButton, InlineLoader, TableSkeleton } from '../components/Primitives';
import {
  MAX_ALLOWED_USERS,
  emptyUserListLabel,
  parseUserObjectIds,
  sameUserObjectIds,
  userListEnforced,
  userListHelp,
} from '../lib/agentUsers';
import { apiGet, apiPost, apiPut, errorMessage } from '../lib/api';
import { useAccess } from '../lib/access';
import {
  authModeLabel,
  formatDateTime,
  formatTime,
  initials,
  sentenceCase,
} from '../lib/format';
import { type AsyncState, useAsync, useRefreshEvent } from '../lib/hooks';
import { policyAllowsTool } from '../lib/policyTools';
import {
  permissionStatusLabel,
  permissionStatusTone,
  policyDecisionLabel,
  policyDecisionTone,
  summarizeEffectiveAccess,
} from '../lib/effectiveAccess';
import {
  FALLBACK_KEY_LIFETIME,
  KEY_EXPIRY_WARNING_DAYS,
  keyExpiryState,
  keyLifetimeHelp,
  parseKeyLifetimeDays,
} from '../lib/agentKeys';
import type {
  AgentEffectiveAccessView,
  AgentKeyLifetimeView,
  AgentSecretResponse,
  AgentView,
  DelegatedSessionView,
  PolicyChangeAcceptedResponse,
  AuditPageResponse,
  ConnectionView,
  PolicyView,
  ToolView,
  ToolsResponse,
} from '../lib/types';

interface AgentFormState {
  name: string;
  description: string;
  owner: string;
  clientType: string;
  connectionId: string;
  policyId: string;
  allowedTools: string[];
  allowedUserObjectIds: string[];
  entraClientId: string;
  keyLifetimeDays: string;
}

type AgentAction = { kind: 'disable' | 'enable' | 'revoke' | 'rotate'; agent: AgentView };
type SortDirection = 'ascending' | 'descending';
type AgentSortKey = 'name' | 'status' | 'connection' | 'policy' | 'tools' | 'activity';

const WIZARD_STEPS = [
  { title: 'Agent profile', hint: 'Name, owner, and purpose' },
  { title: 'Client configuration', hint: 'Client type used by the agent' },
  { title: 'Authentication', hint: 'Connection, mode, and client binding' },
  { title: 'Tenant access & tools', hint: 'Tenant scope and least-privilege tools' },
  { title: 'Policy & audit', hint: 'Policy assignment' },
  { title: 'Review & create', hint: 'Confirm effective access' },
] as const;

export function AgentsPage() {
  const { can } = useAccess();
  // Operators read the registry and may disable or enable agents. Everything else on this page is administrator-only.
  const canManage = can('agentsWrite');
  const canChangeStatus = can('agentsStatus');
  const canReadActivity = can('audit');
  const agents = useAsync<AgentView[]>((signal) => apiGet('/api/admin/agents', signal), []);
  const connections = useAsync<ConnectionView[]>((signal) => apiGet('/api/admin/connections', signal), [], { enabled: can('connections') });
  const policies = useAsync<PolicyView[]>((signal) => apiGet('/api/admin/policies', signal), [], { enabled: can('policies') });
  const tools = useAsync<ToolsResponse>((signal) => apiGet('/api/admin/tools', signal), [], { enabled: can('tools') });
  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState('all');
  const [sort, setSort] = useState<{ key: AgentSortKey; dir: SortDirection }>({ key: 'name', dir: 'ascending' });
  const [inspectedId, setInspectedId] = useState<string | null>(null);
  const [dialogOpen, setDialogOpen] = useState(false);
  // Key lifetime limits are administrator-only, so operators never read them and fall back to the defaults.
  const lifetimeSettings = useAsync<AgentKeyLifetimeView>(
    (signal) => apiGet<{ agentKeyLifetime: AgentKeyLifetimeView }>('/api/admin/settings', signal).then((body) => body.agentKeyLifetime),
    [],
    { enabled: canManage },
  );
  const keyLifetime = lifetimeSettings.data ?? FALLBACK_KEY_LIFETIME;
  const [rotateLifetime, setRotateLifetime] = useState('');
  const [editing, setEditing] = useState<AgentView | null>(null);
  const [step, setStep] = useState(0);
  const [form, setForm] = useState<AgentFormState>(emptyForm());
  const [userDraft, setUserDraft] = useState('');
  const [userError, setUserError] = useState<string | undefined>(undefined);
  const [userStatus, setUserStatus] = useState<string | undefined>(undefined);
  const [saving, setSaving] = useState(false);
  const [formError, setFormError] = useState<string | undefined>(undefined);
  const [secret, setSecret] = useState<{ value: AgentSecretResponse; context: string } | null>(null);
  const [copied, setCopied] = useState(false);
  const [confirmAction, setConfirmAction] = useState<AgentAction | null>(null);
  const [acting, setActing] = useState(false);
  const [actionError, setActionError] = useState<string | undefined>(undefined);
  const [pageNotice, setPageNotice] = useState<string | undefined>(undefined);

  const inspectorEvents = useAsync<AuditPageResponse>(
    (signal) => {
      if (!inspectedId) return Promise.resolve({ items: [], total: 0, limit: 5, offset: 0 });
      const params = new URLSearchParams({ agentId: inspectedId, limit: '5', offset: '0' });
      return apiGet<AuditPageResponse>(`/api/admin/audit?${params.toString()}`, signal);
    },
    [inspectedId],
    { clearOnDepsChange: true, enabled: canReadActivity },
  );

  const reloadAll = useCallback(() => {
    agents.reload();
    connections.reload();
    policies.reload();
    tools.reload();
    inspectorEvents.reload();
  }, [agents.reload, connections.reload, policies.reload, tools.reload, inspectorEvents.reload]);

  useEffect(() => {
    const onRefresh = () => reloadAll();
    window.addEventListener('m365-admin-refresh', onRefresh);
    return () => window.removeEventListener('m365-admin-refresh', onRefresh);
  }, [reloadAll]);

  const loading = agents.loading && !agents.data;
  const fatalError = agents.error && !agents.data ? agents.error : undefined;
  const connectionList = connections.data ?? [];
  const policyList = policies.data ?? [];
  const toolList = tools.data?.tools ?? [];
  const connectionById = useMemo(() => new Map(connectionList.map((connection) => [connection.id, connection])), [connectionList]);
  const policyById = useMemo(() => new Map(policyList.map((policy) => [policy.id, policy])), [policyList]);
  const toolByTitle = useMemo(() => new Map(toolList.map((tool) => [tool.name, tool.title])), [toolList]);

  const filtered = useMemo(() => {
    const query = search.trim().toLowerCase();
    const statusOrder: Record<string, number> = { active: 0, disabled: 1, revoked: 2 };
    const list = (agents.data ?? []).filter((agent) => {
      if (statusFilter !== 'all' && agent.status !== statusFilter) return false;
      if (!query) return true;
      return `${agent.name} ${agent.description} ${agent.owner} ${agent.id} ${agent.policyName ?? ''} ${agent.connectionName ?? ''} ${agent.allowedTools.join(' ')}`
        .toLowerCase()
        .includes(query);
    });
    const direction = sort.dir === 'ascending' ? 1 : -1;
    return [...list].sort((left, right) => {
      let comparison = 0;
      switch (sort.key) {
        case 'name':
          comparison = left.name.localeCompare(right.name);
          break;
        case 'status':
          comparison = (statusOrder[left.status] ?? 9) - (statusOrder[right.status] ?? 9);
          break;
        case 'connection':
          comparison = (left.connectionName ?? '').localeCompare(right.connectionName ?? '');
          break;
        case 'policy':
          comparison = (left.policyName ?? '').localeCompare(right.policyName ?? '');
          break;
        case 'tools':
          comparison = left.toolCount - right.toolCount;
          break;
        case 'activity':
          comparison = (left.lastUsedAt ?? left.keyRotatedAt ?? left.createdAt).localeCompare(right.lastUsedAt ?? right.keyRotatedAt ?? right.createdAt);
          break;
      }
      return (comparison || left.name.localeCompare(right.name)) * direction;
    });
  }, [agents.data, search, sort, statusFilter]);

  const selectedConnection = connectionById.get(form.connectionId);
  const selectedPolicy = policyById.get(form.policyId);
  const availableTools = toolList.filter(
    (tool) => !selectedConnection || tool.supportedAuthenticationModes.includes(selectedConnection.authenticationMode),
  );
  const isPolicyAllowed = (tool: ToolView) => !selectedPolicy || policyAllowsTool(selectedPolicy.document, tool.name);
  // Saving an empty list over a stored, enforced list widens access to every user in the tenant.
  const userListWidens =
    editing !== null &&
    editing.allowedUserObjectIds.length > 0 &&
    form.allowedUserObjectIds.length === 0 &&
    userListEnforced(selectedConnection?.authenticationMode);

  const toggleSort = (key: AgentSortKey) => {
    setSort((current) =>
      current.key === key
        ? { key, dir: current.dir === 'ascending' ? 'descending' : 'ascending' }
        : { key, dir: 'ascending' },
    );
  };

  const toggleTool = (name: string, checked: boolean) => {
    setForm((current) => ({
      ...current,
      allowedTools: checked
        ? [...new Set([...current.allowedTools, name])]
        : current.allowedTools.filter((value) => value !== name),
    }));
  };

  const addUserIds = () => {
    const parsed = parseUserObjectIds(userDraft, form.allowedUserObjectIds);
    setUserStatus(undefined);
    if (parsed.invalid.length > 0) {
      const shown = parsed.invalid.slice(0, 3).map((value) => `“${value}”`).join(', ');
      const more = parsed.invalid.length > 3 ? ` and ${parsed.invalid.length - 3} more` : '';
      setUserError(`Nothing was added. These entries are not Entra user object IDs (GUIDs): ${shown}${more}. Correct them and add again.`);
      return;
    }
    if (form.allowedUserObjectIds.length + parsed.ids.length > MAX_ALLOWED_USERS) {
      setUserError(`An agent can be assigned at most ${MAX_ALLOWED_USERS} user object IDs. Remove some before adding more.`);
      return;
    }
    setForm((current) => ({ ...current, allowedUserObjectIds: [...current.allowedUserObjectIds, ...parsed.ids] }));
    setUserDraft('');
    setUserError(undefined);
    const added = parsed.ids.length > 0 ? `Added ${parsed.ids.length} user object ID${parsed.ids.length === 1 ? '' : 's'}.` : 'No new user object IDs to add.';
    const ignored = parsed.duplicates > 0 ? ` ${parsed.duplicates} duplicate${parsed.duplicates === 1 ? '' : 's'} ignored.` : '';
    setUserStatus(`${added}${ignored}`);
  };

  const removeUserId = (id: string) => {
    setUserStatus(undefined);
    setForm((current) => ({ ...current, allowedUserObjectIds: current.allowedUserObjectIds.filter((value) => value !== id) }));
  };

  const removeAllUserIds = () => {
    setUserStatus(undefined);
    setUserError(undefined);
    setForm((current) => ({ ...current, allowedUserObjectIds: [] }));
  };

  const openCreate = () => {
    setEditing(null);
    setStep(0);
    setUserDraft('');
    setUserError(undefined);
    setUserStatus(undefined);
    const defaultConnection = connectionList.find((connection) => connection.status === 'active') ?? connectionList[0];
    const defaultPolicy = policyList[0];
    const compatibleTools = toolList
      .filter(
        (tool) =>
          (!defaultConnection || tool.supportedAuthenticationModes.includes(defaultConnection.authenticationMode)) &&
          (!defaultPolicy || policyAllowsTool(defaultPolicy.document, tool.name)),
      )
      .map((tool) => tool.name);
    setForm({
      ...emptyForm(),
      keyLifetimeDays: String(keyLifetime.defaultDays),
      connectionId: defaultConnection?.id ?? '',
      policyId: defaultPolicy?.id ?? '',
      allowedTools:
        compatibleTools.length > 0
          ? compatibleTools
          : toolList.filter((tool) => tool.operation === 'read').map((tool) => tool.name),
    });
    setFormError(undefined);
    setDialogOpen(true);
  };

  const openEdit = (agent: AgentView) => {
    setEditing(agent);
    setStep(0);
    setUserDraft('');
    setUserError(undefined);
    setUserStatus(undefined);
    setForm({
      name: agent.name,
      description: agent.description,
      owner: agent.owner,
      clientType: agent.clientType,
      connectionId: agent.connectionId,
      policyId: agent.policyId,
      allowedTools: [...agent.allowedTools],
      allowedUserObjectIds: [...agent.allowedUserObjectIds],
      entraClientId: agent.entraClientId ?? '',
      // The lifetime is chosen at create and rotate only, so an edit never sends it.
      keyLifetimeDays: String(keyLifetime.defaultDays),
    });
    setFormError(undefined);
    setDialogOpen(true);
  };

  const matchPolicyTools = () => {
    if (!selectedPolicy) return;
    setForm((current) => ({
      ...current,
      allowedTools: availableTools
        .filter((tool) => policyAllowsTool(selectedPolicy.document, tool.name))
        .map((tool) => tool.name),
    }));
  };

  const validateStep = (index: number): string | undefined => {
    if (index === 0 && !form.name.trim()) return 'A unique agent name is required.';
    if (index === 2) {
      if (!form.connectionId) return 'Choose a connection for this agent.';
      if (selectedConnection?.authenticationMode === 'onBehalfOf' && !form.entraClientId.trim()) {
        return 'An Entra client application ID is required for an On-Behalf-Of connection.';
      }
      if (userDraft.trim()) {
        return 'Click “Add users” to include the user object IDs you entered, or clear that field, before continuing.';
      }
    }
    if (index === 2 && !editing) {
      const lifetime = parseKeyLifetimeDays(form.keyLifetimeDays, keyLifetime);
      if ('error' in lifetime) return lifetime.error;
    }
    if (index === 3 && form.allowedTools.length === 0) {
      return 'Assign at least one reviewed tool. An agent with no tools cannot serve useful work.';
    }
    if (index === 4 && !form.policyId) return 'Choose a policy for this agent.';
    return undefined;
  };

  const nextStep = () => {
    const validation = validateStep(step);
    if (validation) {
      setFormError(validation);
      return;
    }
    setFormError(undefined);
    setStep((current) => Math.min(WIZARD_STEPS.length - 1, current + 1));
  };

  const previousStep = () => {
    setFormError(undefined);
    setStep((current) => Math.max(0, current - 1));
  };

  const save = async () => {
    setFormError(undefined);
    for (let index = 0; index < WIZARD_STEPS.length - 1; index += 1) {
      const validation = validateStep(index);
      if (validation) {
        setStep(index);
        setFormError(validation);
        return;
      }
    }
    setSaving(true);
    try {
      // An edit that leaves the user list alone omits the field, so the stored list is kept as is.
      const userListChanged = !editing || !sameUserObjectIds(form.allowedUserObjectIds, editing.allowedUserObjectIds);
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
        ...(userListChanged ? { allowedUserObjectIds: form.allowedUserObjectIds } : {}),
      };
      if (editing) {
        const updated = await apiPut<AgentView | PolicyChangeAcceptedResponse>(`/api/admin/agents/${editing.id}`, payload);
        setDialogOpen(false);
        if ('pendingChange' in updated) {
          // Moving an agent to another policy is held for a different administrator (two-person review). Nothing changed yet.
          setPageNotice(
            `The change to ${payload.name} is pending review because it moves the agent to another policy. It takes effect when a different administrator approves it in Policies.`,
          );
          agents.reload();
          return;
        }
        setPageNotice(
          `Updated ${payload.name}. Policy and tool changes take effect on the next request.${userListWidens ? ' The per-agent user restriction was removed.' : ''}`,
        );
        agents.reload();
        inspectorEvents.reload();
      } else {
        const lifetime = parseKeyLifetimeDays(form.keyLifetimeDays, keyLifetime);
        const created = await apiPost<AgentSecretResponse>('/api/admin/agents', {
          ...payload,
          keyLifetimeDays: 'days' in lifetime ? lifetime.days : null,
        });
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
        const lifetime = parseKeyLifetimeDays(rotateLifetime, keyLifetime);
        if ('error' in lifetime) {
          setActionError(lifetime.error);
          return;
        }
        const rotated = await apiPost<AgentSecretResponse>(`/api/admin/agents/${agent.id}/rotate-key`, { keyLifetimeDays: lifetime.days });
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
      inspectorEvents.reload();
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

  const requestAction = (kind: AgentAction['kind'], agent: AgentView) => {
    setActionError(undefined);
    if (kind === 'rotate') setRotateLifetime(String(keyLifetime.defaultDays));
    setConfirmAction({ kind, agent });
  };

  const inspected = agents.data?.find((agent) => agent.id === inspectedId);
  const pageActions = canManage ? (
    <Button appearance="primary" icon={<Add24Regular />} onClick={openCreate} disabled={connectionList.length === 0 || policyList.length === 0}>
      New agent
    </Button>
  ) : undefined;

  return (
    <section className="page" aria-labelledby="agents-heading">
      <PageHeader
        id="agents-heading"
        title="Agents"
        description="Register agents, bind each to one connection and policy, and manage least-privilege API credentials."
        actions={pageActions}
        meta={
          <>
            <span>{agents.data ? `${agents.data.length} registered` : 'Loading agents'}</span>
            {agents.data && <span aria-hidden="true">·</span>}
            {agents.data && <span>{agents.data.filter((agent) => agent.status === 'active').length} active</span>}
            {connectionList.length === 0 && (
              <>
                <span aria-hidden="true">·</span>
                <Link to="/connections" className="text-link">
                  Create a connection first
                </Link>
              </>
            )}
            {policyList.length === 0 && connectionList.length > 0 && (
              <>
                <span aria-hidden="true">·</span>
                <Link to="/policies" className="text-link">
                  Create a policy first
                </Link>
              </>
            )}
          </>
        }
      />
      {pageNotice && (
        <MessageBar intent="success" layout="multiline" className="feedback-bar" role="status">
          <MessageBarBody>{pageNotice}</MessageBarBody>
        </MessageBar>
      )}
      {connections.error && <ErrorPanel title="Connections could not be loaded" message={connections.error} onRetry={connections.reload} />}
      {policies.error && <ErrorPanel title="Policies could not be loaded" message={policies.error} onRetry={policies.reload} />}
      {tools.error && tools.data && <ErrorPanel title="Tool catalog refresh failed — permission previews may be incomplete" message={tools.error} onRetry={tools.reload} />}
      {agents.error && agents.data && <ErrorPanel title="Agent refresh failed — showing last loaded data" message={agents.error} onRetry={reloadAll} />}

      <section className="panel table-panel" aria-label="Registered agents">
        <div className="table-toolbar">
          <div className="toolbar-search">
            <Input
              value={search}
              onChange={(_, data) => setSearch(data.value)}
              placeholder="Search agents, owners, policies…"
              aria-label="Search agents"
              contentBefore={<Search24Regular aria-hidden="true" />}
              className="search-input"
            />
          </div>
          <div className="table-toolbar-actions">
            <label className="inline-field" htmlFor="agent-status-filter">
              <span>Status</span>
              <Dropdown
                id="agent-status-filter"
                value={statusLabel(statusFilter)}
                selectedOptions={[statusFilter]}
                onOptionSelect={(_, data) => setStatusFilter(data.optionValue ?? 'all')}
                className="compact-dropdown"
              >
                <Option value="all">All statuses</Option>
                <Option value="active">Active</Option>
                <Option value="disabled">Disabled</Option>
                <Option value="revoked">Revoked</Option>
              </Dropdown>
            </label>
            <Tooltip content="Reload agents, connections, policies, and tools" relationship="description">
              <Button
                appearance="subtle"
                icon={<ArrowClockwise24Regular />}
                onClick={reloadAll}
                aria-label="Reload agents, connections, policies, and tools"
              />
            </Tooltip>
          </div>
        </div>
        <div className="table-summary" role="status">
          <span>
            Showing {filtered.length} of {agents.data?.length ?? 0} agents
            {statusFilter !== 'all' ? ` · ${statusLabel(statusFilter)}` : ''}
            {search.trim() ? ` · matching “${search.trim()}”` : ''}
          </span>
          {connectionList.length > 0 && (
            <span>
              {connectionList.filter((connection) => connection.status === 'active').length} active connection{connectionList.filter((connection) => connection.status === 'active').length === 1 ? '' : 's'}
            </span>
          )}
        </div>

        {loading && <TableSkeleton label="Loading agents…" rows={4} columns={6} />}
        {fatalError && (
          <div className="panel-pad">
            <ErrorPanel message={fatalError} onRetry={reloadAll} />
          </div>
        )}
        {!loading && !fatalError && filtered.length === 0 && (
          <EmptyPanel
            icon={<Bot24Regular />}
            title={agents.data?.length === 0 ? 'No agents registered' : 'No agents match these filters'}
            description={
              agents.data?.length === 0
                ? connectionList.length === 0
                  ? 'Create a connection and a policy first, then register an agent and deliver its key to your MCP client.'
                  : 'Register an agent, choose its policy and tools, and deliver the one-time API key to your MCP client.'
                : 'Clear the search or choose a different status to see more agents.'
            }
            action={
              filtered.length === 0 && agents.data && agents.data.length > 0 ? (
                <Button
                  appearance="secondary"
                  onClick={() => {
                    setSearch('');
                    setStatusFilter('all');
                  }}
                >
                  Clear filters
                </Button>
              ) : canManage && connectionList.length > 0 && policyList.length > 0 ? (
                <Button appearance="primary" icon={<Add24Regular />} onClick={openCreate}>
                  New agent
                </Button>
              ) : undefined
            }
          />
        )}
        {!loading && !fatalError && filtered.length > 0 && (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Registered agents table">
            <Table className="data-table agents-table" size="small">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell
                    sortable
                    sortDirection={sort.key === 'name' ? sort.dir : undefined}
                    onClick={() => toggleSort('name')}
                  >
                    Agent
                  </TableHeaderCell>
                  <TableHeaderCell
                    sortable
                    sortDirection={sort.key === 'status' ? sort.dir : undefined}
                    onClick={() => toggleSort('status')}
                    className="col-status"
                  >
                    Status
                  </TableHeaderCell>
                  <TableHeaderCell
                    sortable
                    sortDirection={sort.key === 'connection' ? sort.dir : undefined}
                    onClick={() => toggleSort('connection')}
                  >
                    Connection &amp; tenant
                  </TableHeaderCell>
                  <TableHeaderCell
                    sortable
                    sortDirection={sort.key === 'policy' ? sort.dir : undefined}
                    onClick={() => toggleSort('policy')}
                  >
                    Policy &amp; access
                  </TableHeaderCell>
                  <TableHeaderCell
                    sortable
                    sortDirection={sort.key === 'activity' ? sort.dir : undefined}
                    onClick={() => toggleSort('activity')}
                  >
                    Credential &amp; activity
                  </TableHeaderCell>
                  <TableHeaderCell className="col-actions">
                    <span className="sr-only">Actions</span>
                  </TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {filtered.map((agent) => {
                  const access = permissionSummary(agent);
                  const connection = connectionById.get(agent.connectionId);
                  return (
                    <TableRow key={agent.id} className={inspectedId === agent.id ? 'row-selected' : undefined}>
                      <TableCell>
                        <div className="identity-cell">
                          <span className="agent-avatar" aria-hidden="true">
                            {initials(agent.name)}
                          </span>
                          <div className="identity-copy">
                            <button
                              type="button"
                              className="row-title-button"
                              onClick={() => setInspectedId(agent.id)}
                              aria-label={`View details for ${agent.name}`}
                            >
                              {agent.name}
                            </button>
                            <span className="cell-secondary">
                              {agent.owner || 'Unowned'} · {agent.clientType}
                            </span>
                            {agent.description && <span className="cell-secondary cell-description">{agent.description}</span>}
                          </div>
                        </div>
                      </TableCell>
                      <TableCell className="col-status">
                        <StatusBadge value={agent.status} />
                        <span className="cell-secondary">{agent.authenticationMode ? authModeLabel(agent.authenticationMode) : 'Mode unresolved'}</span>
                        <span className="cell-secondary">{verificationLine(agent)}</span>
                      </TableCell>
                      <TableCell>
                        <span className="cell-primary">{agent.connectionName ?? connection?.name ?? agent.connectionId}</span>
                        <span className="cell-secondary mono-meta" title={agent.allowedTenants.join(', ')}>
                          Tenant {agent.allowedTenants.length > 0 ? shortTenant(agent.allowedTenants) : 'not resolved'}
                        </span>
                        {connection && <span className="cell-secondary">{connection.tenantName}</span>}
                      </TableCell>
                      <TableCell>
                        <button type="button" className="row-title-button" onClick={() => setInspectedId(agent.id)}>
                          {agent.policyName ?? agent.policyId}
                        </button>
                        <span className="cell-secondary">
                          {agent.toolCount} assigned tool{agent.toolCount === 1 ? '' : 's'}
                        </span>
                        {access.permissions.length > 0 ? (
                          <PermissionChips permissions={access.permissions} limit={2} />
                        ) : (
                          <span className="cell-secondary">No {access.scope} permissions declared</span>
                        )}
                      </TableCell>
                      <TableCell>
                        <code className="key-prefix" title="Only a prefix is ever displayed after creation">
                          {agent.keyPrefix}…
                        </code>
                        <span className="cell-secondary">
                          {agent.keyRotatedAt ? `Rotated ${formatDateTime(agent.keyRotatedAt)}` : `Created ${formatDateTime(agent.createdAt)}`}
                        </span>
                        <KeyExpiryNotice keyExpiresAt={agent.keyExpiresAt} />
                        <span className="cell-secondary">
                          {agent.lastUsedAt ? `Last used ${formatDateTime(agent.lastUsedAt)}` : 'Not used yet'}
                        </span>
                      </TableCell>
                      <TableCell className="col-actions">
                        <Menu>
                          <MenuTrigger disableButtonEnhancement>
                            <Button
                              appearance="subtle"
                              icon={<MoreHorizontal24Regular />}
                              aria-label={`More actions for ${agent.name}`}
                              size="small"
                            />
                          </MenuTrigger>
                          <MenuPopover>
                            <MenuList>
                              <MenuItem onClick={() => setInspectedId(agent.id)}>View details</MenuItem>
                              {canManage && (
                                <MenuItem disabled={agent.status === 'revoked'} onClick={() => openEdit(agent)}>
                                  Edit
                                </MenuItem>
                              )}
                              {canManage && (
                                <MenuItem
                                  icon={<Key24Regular />}
                                  disabled={agent.status === 'revoked'}
                                  onClick={() => requestAction('rotate', agent)}
                                >
                                  Rotate key
                                </MenuItem>
                              )}
                              {canChangeStatus && agent.status === 'active' && (
                                <MenuItem onClick={() => requestAction('disable', agent)}>Disable</MenuItem>
                              )}
                              {canChangeStatus && agent.status === 'disabled' && (
                                <MenuItem onClick={() => requestAction('enable', agent)}>Enable</MenuItem>
                              )}
                              {canManage && agent.status !== 'revoked' && (
                                <>
                                  <MenuDivider />
                                  <MenuItem className="danger-menu-item" onClick={() => requestAction('revoke', agent)}>
                                    Revoke
                                  </MenuItem>
                                </>
                              )}
                            </MenuList>
                          </MenuPopover>
                        </Menu>
                      </TableCell>
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          </div>
        )}
        <p className="panel-footnote panel-pad-x">
          Agents never receive Microsoft Graph tokens. The gateway exchanges identity server-side, enforces the policy on every call, and records a hash-chained audit event.
        </p>
      </section>

      <OverlayDrawer
        open={Boolean(inspected)}
        position="end"
        size="medium"
        onOpenChange={(_, data) => {
          if (!data.open) setInspectedId(null);
        }}
      >
        <DrawerHeader>
          <DrawerHeaderTitle
            action={
              <Button
                appearance="subtle"
                icon={<Dismiss24Regular />}
                onClick={() => setInspectedId(null)}
                aria-label="Close agent details"
              />
            }
          >
            Agent details
          </DrawerHeaderTitle>
        </DrawerHeader>
        <DrawerBody>
          {inspected ? (
            <AgentDetails
              agent={inspected}
              toolTitles={toolByTitle}
              events={inspectorEvents}
              canManage={canManage}
              canChangeStatus={canChangeStatus}
              canReadActivity={canReadActivity}
              onEdit={() => openEdit(inspected)}
              onAction={(kind) => requestAction(kind, inspected)}
            />
          ) : (
            <EmptyPanel compact title="Agent unavailable" description="This agent is no longer in the loaded registry. Refresh the list and try again." />
          )}
        </DrawerBody>
      </OverlayDrawer>

      <Dialog
        open={dialogOpen}
        onOpenChange={(_, data) => {
          if (!data.open && !saving) setDialogOpen(false);
        }}
      >
        <DialogSurface className="form-dialog wizard-dialog" aria-label={editing ? `Edit ${editing.name}` : 'Register an agent'}>
          <DialogBody>
            <DialogTitle>{editing ? `Edit ${editing.name}` : 'Register an agent'}</DialogTitle>
            <DialogContent>
              <div className="wizard-layout">
                <ol className="wizard-steps" aria-label="Registration steps">
                  {WIZARD_STEPS.map((item, index) => (
                    <li
                      key={item.title}
                      className={`wizard-step ${index === step ? 'current' : ''} ${index < step ? 'complete' : ''}`}
                      aria-current={index === step ? 'step' : undefined}
                    >
                      <span className="wizard-step-number" aria-hidden="true">
                        {index < step ? <CheckmarkCircle24Regular /> : index + 1}
                      </span>
                      <span className="wizard-step-copy">
                        <strong>{item.title}</strong>
                        <small>{item.hint}</small>
                      </span>
                    </li>
                  ))}
                </ol>
                <div className="wizard-main">
                  <div className="wizard-mobile-progress">
                    Step {step + 1} of {WIZARD_STEPS.length} · {WIZARD_STEPS[step]!.title}
                  </div>
                  <div className="wizard-step-heading">
                    <p className="eyebrow">
                      Step {step + 1} of {WIZARD_STEPS.length}
                    </p>
                    <h3>{WIZARD_STEPS[step]!.title}</h3>
                    <p>{wizardStepDescription(step, editing !== null)}</p>
                  </div>
                  {formError && (
                    <MessageBar intent="error" layout="multiline">
                      <MessageBarBody role="alert">{formError}</MessageBarBody>
                    </MessageBar>
                  )}

                  {step === 0 && (
                    <div className="form-grid">
                      <div className="form-row form-row-wide">
                        <label className="field-label" htmlFor="agent-name">
                          Display name <span className="required-mark">*</span>
                        </label>
                        <Input
                          id="agent-name"
                          value={form.name}
                          onChange={(_, data) => setForm({ ...form, name: data.value })}
                          placeholder="Finance reporting assistant"
                          autoComplete="off"
                          autoFocus
                        />
                        <span className="field-help">A unique, recognizable name shown in the registry and audit context.</span>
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
                          rows={3}
                        />
                      </div>
                    </div>
                  )}

                  {step === 1 && (
                    <div className="form-grid">
                      <div className="form-row form-row-wide">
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
                        <span className="field-help">
                          Describes the MCP client or host that presents this agent credential. It is recorded for inventory and audit context; it does not change authentication by itself.
                        </span>
                      </div>
                    </div>
                  )}

                  {step === 2 && (
                    <div className="form-grid">
                      <div className="form-row form-row-wide">
                        <label className="field-label" htmlFor="agent-connection">
                          Connection <span className="required-mark">*</span>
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
                              allowedTools: current.allowedTools.filter((name) => {
                                const tool = toolList.find((value) => value.name === name);
                                return Boolean(
                                  tool &&
                                    nextConnection &&
                                    tool.supportedAuthenticationModes.includes(nextConnection.authenticationMode) &&
                                    (!selectedPolicy || policyAllowsTool(selectedPolicy.document, name)),
                                );
                              }),
                            }));
                          }}
                        >
                          {connectionList.map((connection) => (
                            <Option key={connection.id} value={connection.id} text={`${connection.name} — ${authModeLabel(connection.authenticationMode)}`}>
                              {connection.name} · {authModeLabel(connection.authenticationMode)}
                              {connection.status !== 'active' ? ` (${connection.status})` : ''}
                            </Option>
                          ))}
                        </Dropdown>
                        {selectedConnection && (
                          <div className="inline-facts">
                            <span>
                              <strong>Mode</strong> {authModeLabel(selectedConnection.authenticationMode)}
                            </span>
                            <span>
                              <strong>Tenant</strong> {selectedConnection.tenantName}
                            </span>
                            <span>
                              <strong>Provider</strong> {selectedConnection.isSynthetic ? 'Synthetic demo' : 'Microsoft Graph'}
                            </span>
                          </div>
                        )}
                        {selectedConnection?.status !== 'active' && selectedConnection && (
                          <MessageBar intent="warning" layout="multiline">
                            <MessageBarBody>This connection is not active. The agent cannot authenticate until the connection is enabled.</MessageBarBody>
                          </MessageBar>
                        )}
                        {editing && <span className="field-help">Connection binding is immutable after registration. Create a new agent to change connection or tenant scope.</span>}
                      </div>
                      <div className="form-row form-row-wide">
                        <label className="field-label" htmlFor="agent-entra-client">
                          Entra client application ID {selectedConnection?.authenticationMode === 'onBehalfOf' && <span className="required-mark">*</span>}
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
                              : selectedConnection?.authenticationMode === 'delegated'
                                ? 'Delegated Mode A uses opt-in interactive sign-in and opaque gateway sessions. An API key is not used for user calls.'
                                : 'Mock agents authenticate with the gateway API key and return synthetic data only.'}
                        </span>
                      </div>
                      {!editing && (
                        <div className="form-row form-row-wide">
                          <label className="field-label" htmlFor="agent-key-lifetime">
                            Key lifetime (days) <span className="required-mark">*</span>
                          </label>
                          <Input
                            id="agent-key-lifetime"
                            type="number"
                            min={keyLifetime.minDays}
                            max={keyLifetime.maxDays}
                            step={1}
                            value={form.keyLifetimeDays}
                            onChange={(_, data) => setForm({ ...form, keyLifetimeDays: data.value })}
                          />
                          <span className="field-help">{keyLifetimeHelp(keyLifetime)}</span>
                        </div>
                      )}
                      <div className="form-row form-row-wide">
                        <label className="field-label" htmlFor="agent-user-ids">
                          Allowed user object IDs
                        </label>
                        <Textarea
                          id="agent-user-ids"
                          value={userDraft}
                          onChange={(_, data) => {
                            setUserDraft(data.value);
                            setUserError(undefined);
                            setUserStatus(undefined);
                          }}
                          placeholder="Paste Entra user object IDs, separated by spaces, commas, or new lines"
                          resize="vertical"
                          rows={3}
                          spellCheck={false}
                          autoComplete="off"
                          aria-describedby="agent-user-ids-help"
                        />
                        <div className="detail-action-grid">
                          <Button size="small" appearance="secondary" onClick={addUserIds} disabled={!userDraft.trim()}>
                            Add users
                          </Button>
                          {form.allowedUserObjectIds.length > 0 && (
                            <Button size="small" appearance="subtle" onClick={removeAllUserIds}>
                              Remove all
                            </Button>
                          )}
                        </div>
                        {userError && (
                          <MessageBar intent="error" layout="multiline">
                            <MessageBarBody role="alert">{userError}</MessageBarBody>
                          </MessageBar>
                        )}
                        <p className="field-help" role="status">{userStatus}</p>
                        {form.allowedUserObjectIds.length > 0 && (
                          <ul className="token-list" aria-label="Listed user object IDs">
                            {form.allowedUserObjectIds.map((id) => (
                              <li key={id}>
                                <code>{id}</code>
                                <Button
                                  size="small"
                                  appearance="subtle"
                                  icon={<Dismiss24Regular />}
                                  aria-label={`Remove ${id}`}
                                  onClick={() => removeUserId(id)}
                                />
                              </li>
                            ))}
                          </ul>
                        )}
                        <span className="field-help" id="agent-user-ids-help">
                          {form.allowedUserObjectIds.length} of {MAX_ALLOWED_USERS} listed. {userListHelp(selectedConnection?.authenticationMode)} Group IDs are not supported.
                        </span>
                        {userListWidens && (
                          <MessageBar intent="warning" layout="multiline">
                            <MessageBarBody>
                              The stored list has {editing?.allowedUserObjectIds.length} user object ID{editing?.allowedUserObjectIds.length === 1 ? '' : 's'}. Saving with an empty list removes that restriction, so access is no longer limited to the listed users.
                            </MessageBarBody>
                          </MessageBar>
                        )}
                      </div>
                    </div>
                  )}

                  {step === 3 && (
                    <div className="stack-lg">
                      <div className="readonly-card">
                        <span className="field-label">Tenant access</span>
                        <strong>{selectedConnection?.tenantName ?? 'No connection selected'}</strong>
                        <code className="block-code">{selectedConnection?.tenantId ?? 'Connection required'}</code>
                        <span className="field-help">Tenant scope comes from the bound connection and is stored on the agent as an allowed tenant. It cannot be widened independently in this step.</span>
                      </div>
                      <div className="tools-picker">
                        <div className="tools-picker-head">
                          <div>
                            <span className="field-label" id="agent-tools-label">
                              Allowed tools <span className="count-pill">{form.allowedTools.length} selected</span>
                            </span>
                            <p className="field-help">
                              Select only the capabilities this agent needs. Tools outside the selected policy or the connection mode are disabled with the reason shown.
                            </p>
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
                              const allowedByPolicy = isPolicyAllowed(tool);
                              const checked = form.allowedTools.includes(tool.name) && allowedByPolicy;
                              return (
                                <Checkbox
                                  key={tool.name}
                                  className="tool-checkbox"
                                  checked={checked}
                                  disabled={!allowedByPolicy}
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
                    </div>
                  )}

                  {step === 4 && (
                    <div className="form-grid">
                      <div className="form-row form-row-wide">
                        <label className="field-label" htmlFor="agent-policy">
                          Policy <span className="required-mark">*</span>
                        </label>
                        <Dropdown
                          id="agent-policy"
                          value={selectedPolicy ? `${selectedPolicy.name} · v${selectedPolicy.version}` : 'Select a policy'}
                          selectedOptions={form.policyId ? [form.policyId] : []}
                          onOptionSelect={(_, data) => {
                            if (!data.optionValue) return;
                            const nextPolicy = policyById.get(data.optionValue);
                            setForm((current) => ({
                              ...current,
                              policyId: data.optionValue!,
                              allowedTools: nextPolicy
                                ? current.allowedTools.filter((name) => policyAllowsTool(nextPolicy.document, name))
                                : current.allowedTools,
                            }));
                          }}
                        >
                          {policyList.map((policy) => (
                            <Option key={policy.id} value={policy.id} text={`${policy.name} v${policy.version}`}>
                              {policy.name} · v{policy.version}
                            </Option>
                          ))}
                        </Dropdown>
                        {selectedPolicy && (
                          <span className="field-help">
                            {selectedPolicy.description || 'No policy description.'} Effective access is the intersection of assigned tools, policy rules, connection mode, tenant, and rate limits.
                          </span>
                        )}
                      </div>
                    </div>
                  )}

                  {step === 5 && (
                    <div className="wizard-review">
                      <SummaryBlock title="Agent profile">
                        <dl className="summary-list">
                          <div>
                            <dt>Display name</dt>
                            <dd>{form.name.trim() || '—'}</dd>
                          </div>
                          <div>
                            <dt>Owner team</dt>
                            <dd>{form.owner.trim() || 'Not specified'}</dd>
                          </div>
                          <div>
                            <dt>Client type</dt>
                            <dd>{form.clientType.trim() || 'mcp-client'}</dd>
                          </div>
                          <div className="summary-wide">
                            <dt>Purpose</dt>
                            <dd>{form.description.trim() || 'Not specified'}</dd>
                          </div>
                        </dl>
                      </SummaryBlock>
                      <SummaryBlock title="Identity & authentication">
                        <dl className="summary-list">
                          <div>
                            <dt>Connection</dt>
                            <dd>{selectedConnection?.name ?? '—'}</dd>
                          </div>
                          <div>
                            <dt>Authentication mode</dt>
                            <dd>{selectedConnection ? authModeLabel(selectedConnection.authenticationMode) : '—'}</dd>
                          </div>
                          <div>
                            <dt>Tenant</dt>
                            <dd>{selectedConnection ? `${selectedConnection.tenantName} · ${shortTenant([selectedConnection.tenantId])}` : '—'}</dd>
                          </div>
                          <div>
                            <dt>Entra client binding</dt>
                            <dd>{form.entraClientId.trim() || 'Not used'}</dd>
                          </div>
                          <div className="summary-wide">
                            <dt>Allowed users</dt>
                            <dd>
                              {form.allowedUserObjectIds.length > 0 ? (
                                <span className="inline-code-row">
                                  {form.allowedUserObjectIds.map((id) => (
                                    <code key={id}>{id}</code>
                                  ))}
                                </span>
                              ) : (
                                emptyUserListLabel(selectedConnection?.authenticationMode)
                              )}
                            </dd>
                          </div>
                        </dl>
                        {userListWidens && (
                          <MessageBar intent="warning" layout="multiline">
                            <MessageBarBody>
                              Saving with an empty list removes the per-agent user restriction, so access is no longer limited to the listed users.
                            </MessageBarBody>
                          </MessageBar>
                        )}
                      </SummaryBlock>
                      <SummaryBlock title="Policy & tools">
                        <dl className="summary-list">
                          <div>
                            <dt>Policy</dt>
                            <dd>{selectedPolicy ? `${selectedPolicy.name} · v${selectedPolicy.version}` : '—'}</dd>
                          </div>
                          <div>
                            <dt>Assigned tools</dt>
                            <dd>{form.allowedTools.length} selected</dd>
                          </div>
                          <div className="summary-wide">
                            <dt>Effective tool scope</dt>
                            <dd>
                              {form.allowedTools.length > 0
                                ? form.allowedTools.map((name) => toolByTitle.get(name) ?? name).join(', ')
                                : 'No tools assigned'}
                            </dd>
                          </div>
                        </dl>
                      </SummaryBlock>
                      {!editing && (
                        <div className="context-bar context-neutral">
                          <span className="context-bar-icon" aria-hidden="true">
                            <Key24Regular />
                          </span>
                          <div className="context-bar-copy">
                            A one-time API key is generated after you create the agent. It is shown once in the next dialog and stored only as a SHA-256 hash.
                          </div>
                        </div>
                      )}
                    </div>
                  )}
                </div>
              </div>
            </DialogContent>
            <DialogActions fluid>
              <Button appearance="secondary" onClick={() => setDialogOpen(false)} disabled={saving}>
                Cancel
              </Button>
              <div className="wizard-footer-actions">
                {step > 0 && (
                  <Button appearance="secondary" onClick={previousStep} disabled={saving}>
                    Back
                  </Button>
                )}
                {step < WIZARD_STEPS.length - 1 ? (
                  <Button appearance="primary" onClick={nextStep} disabled={saving}>
                    Next
                  </Button>
                ) : (
                  <Button appearance="primary" onClick={save} disabled={saving}>
                    {saving ? 'Saving…' : userListWidens ? 'Save and remove user restriction' : editing ? 'Save changes' : 'Create agent & issue key'}
                  </Button>
                )}
              </div>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      <Dialog open={Boolean(secret)} onOpenChange={(_, data) => !data.open && closeSecret()}>
        <DialogSurface className="form-dialog secret-dialog" aria-label="One-time agent API key">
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
              <dl className="detail-list detail-list-two secret-facts">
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
              {secret && <ClientConfigSnippet agentName={secret.value.agent.name} />}
            </DialogContent>
            <DialogActions>
              <Button appearance="primary" onClick={closeSecret}>
                I have stored this key
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      <Dialog
        open={Boolean(confirmAction)}
        onOpenChange={(_, data) => {
          if (!data.open && !acting) setConfirmAction(null);
        }}
      >
        <DialogSurface className="form-dialog confirm-dialog" aria-label="Confirm agent action">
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
              {confirmAction?.kind === 'rotate' && (
                <div className="form-row form-row-wide">
                  <label className="field-label" htmlFor="rotate-key-lifetime">
                    New key lifetime (days) <span className="required-mark">*</span>
                  </label>
                  <Input
                    id="rotate-key-lifetime"
                    type="number"
                    min={keyLifetime.minDays}
                    max={keyLifetime.maxDays}
                    step={1}
                    value={rotateLifetime}
                    disabled={acting}
                    onChange={(_, data) => setRotateLifetime(data.value)}
                  />
                  <span className="field-help">{keyLifetimeHelp(keyLifetime)}</span>
                </div>
              )}
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setConfirmAction(null)} disabled={acting}>
                Cancel
              </Button>
              <Button
                appearance={confirmAction?.kind === 'enable' ? 'primary' : 'secondary'}
                onClick={performAction}
                disabled={acting}
                className={confirmAction?.kind === 'revoke' ? 'danger-button' : undefined}
              >
                {acting ? 'Working…' : confirmButton(confirmAction)}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </section>
  );
}

function AgentDetails({
  agent,
  toolTitles,
  events,
  canManage,
  canChangeStatus,
  canReadActivity,
  onEdit,
  onAction,
}: {
  agent: AgentView;
  toolTitles: Map<string, string>;
  events: AsyncState<AuditPageResponse>;
  canManage: boolean;
  canChangeStatus: boolean;
  canReadActivity: boolean;
  onEdit: () => void;
  onAction: (kind: AgentAction['kind']) => void;
}) {
  const access = permissionSummary(agent);
  return (
    <div className="agent-details">
      <div className="detail-identity">
        <span className="agent-avatar agent-avatar-large" aria-hidden="true">
          {initials(agent.name)}
        </span>
        <div className="identity-copy">
          <div className="detail-title-row">
            <h2 className="drawer-title">{agent.name}</h2>
            <StatusBadge value={agent.status} />
          </div>
          <p className="detail-description">{agent.description || 'No purpose recorded for this agent.'}</p>
          <div className="inline-code-row">
            <code>{agent.id}</code>
            <CopyButton value={agent.id} label="agent ID" />
          </div>
        </div>
      </div>

      <dl className="fact-grid">
        <div>
          <dt>Owner team</dt>
          <dd>{agent.owner || 'Not specified'}</dd>
        </div>
        <div>
          <dt>Client type</dt>
          <dd>{agent.clientType}</dd>
        </div>
        <div>
          <dt>Policy</dt>
          <dd>{agent.policyName ?? agent.policyId}</dd>
        </div>
        <div>
          <dt>Connection</dt>
          <dd>{agent.connectionName ?? agent.connectionId}</dd>
        </div>
        <div>
          <dt>Assigned tools</dt>
          <dd>{agent.toolCount}</dd>
        </div>
        <div>
          <dt>Verification</dt>
          <dd>{verificationLine(agent)}</dd>
        </div>
      </dl>

      <section className="detail-section">
        <h3 className="detail-section-title">Tenant &amp; authentication</h3>
        <dl className="detail-list">
          <div>
            <dt>Tenant scope</dt>
            <dd>
              {agent.allowedTenants.length > 0 ? (
                agent.allowedTenants.map((tenant) => (
                  <span key={tenant} className="inline-code-row">
                    <code>{tenant}</code>
                    <CopyButton value={tenant} label="tenant ID" />
                  </span>
                ))
              ) : (
                <span className="muted">No tenant resolved</span>
              )}
            </dd>
          </div>
          <div>
            <dt>Authentication mode</dt>
            <dd>{agent.authenticationMode ? authModeLabel(agent.authenticationMode) : 'Unresolved'}</dd>
          </div>
          <div>
            <dt>Entra client application ID</dt>
            <dd>{agent.entraClientId ? <code>{agent.entraClientId}</code> : <span className="muted">Not bound</span>}</dd>
          </div>
          <div>
            <dt>Allowed users</dt>
            <dd>
              {agent.allowedUserObjectIds.length > 0 ? (
                agent.allowedUserObjectIds.map((id) => (
                  <span key={id} className="inline-code-row">
                    <code>{id}</code>
                    <CopyButton value={id} label="user object ID" />
                  </span>
                ))
              ) : (
                <span className="muted">{emptyUserListLabel(agent.authenticationMode)}</span>
              )}
              <span className="field-help">{userListHelp(agent.authenticationMode)}</span>
            </dd>
          </div>
          <div>
            <dt>Credential prefix</dt>
            <dd>
              <code>{agent.keyPrefix}…</code>
            </dd>
          </div>
          <div>
            <dt>Created</dt>
            <dd>{formatDateTime(agent.createdAt)}</dd>
          </div>
          <div>
            <dt>Key last rotated</dt>
            <dd>{agent.keyRotatedAt ? formatDateTime(agent.keyRotatedAt) : 'Never rotated'}</dd>
          </div>
          <div>
            <dt>Key expires</dt>
            <dd>
              <KeyExpiryNotice keyExpiresAt={agent.keyExpiresAt} />
            </dd>
          </div>
        </dl>
        <KeyExpiryWarning keyExpiresAt={agent.keyExpiresAt} />
      </section>

      <section className="detail-section">
        <div className="section-heading-row">
          <h3 className="detail-section-title">Assigned tools &amp; effective permissions</h3>
          <Badge appearance="tint" color={access.scope === 'application' ? 'warning' : 'informative'}>
            {access.scope === 'application' ? 'Application identity' : 'Delegated identity'}
          </Badge>
        </div>
        <p className="field-help">
          Permission candidates are aggregated from assigned tools for the agent’s {access.scope} identity. Effective access also depends on policy rules, tenant, and runtime consent.
        </p>
        <div className="permission-block">
          <span className="field-label">Permissions required by assigned tools</span>
          <PermissionChips permissions={access.permissions} />
        </div>
        {agent.allowedTools.length === 0 ? (
          <p className="field-help">No tools are assigned to this agent.</p>
        ) : (
          <ul className="token-list">
            {agent.allowedTools.map((name) => (
              <li key={name}>
                <span>{toolTitles.get(name) ?? name}</span>
                <code>{name}</code>
              </li>
            ))}
          </ul>
        )}
      </section>

      <EffectiveAccessSection agent={agent} />

      {canManage && <AgentDelegatedSessionsSection agentId={agent.id} />}
      {canManage && <AgentRecommendationsSection agentId={agent.id} />}

      {canReadActivity && (
      <section className="detail-section">
        <div className="section-heading-row">
          <h3 className="detail-section-title">Recent agent activity</h3>
          <Link to="/activity" className="text-link">
            Open activity
          </Link>
        </div>
        {events.loading && !events.data ? (
          <InlineLoader label="Loading recent activity…" />
        ) : events.error ? (
          <ErrorPanel title="Recent activity unavailable" message={events.error} onRetry={events.reload} />
        ) : events.data && events.data.items.length === 0 ? (
          <p className="field-help">No audit events recorded for this agent yet.</p>
        ) : events.data ? (
          <ul className="mini-activity-list">
            {events.data.items.map((event) => (
              <li key={event.id}>
                <StatusBadge value={event.outcome} size="small" />
                <div>
                  <strong>{sentenceCase(event.eventType.replace('.', ' '))}</strong>
                  <span>{event.toolName ?? event.reasonCode ?? `Event #${event.id}`}</span>
                </div>
                <time dateTime={event.timestamp}>{formatTime(event.timestamp)}</time>
              </li>
            ))}
          </ul>
        ) : null}
      </section>
      )}

      {(canManage || canChangeStatus) && (
      <section className="detail-section detail-actions-section">
        <h3 className="detail-section-title">Manage agent</h3>
        {agent.status === 'revoked' && (
          <div className="context-bar context-neutral">
            <span className="context-bar-icon" aria-hidden="true">
              <Shield24Regular />
            </span>
            <div className="context-bar-copy">This agent was revoked. Its credential is permanently invalid and the record is read-only.</div>
          </div>
        )}
        <div className="detail-action-grid">
          {canManage && (
            <Button appearance="secondary" size="small" onClick={onEdit} disabled={agent.status === 'revoked'}>
              Edit
            </Button>
          )}
          {canManage && (
            <Button
              appearance="secondary"
              size="small"
              icon={<Key24Regular />}
              onClick={() => onAction('rotate')}
              disabled={agent.status === 'revoked'}
            >
              Rotate key
            </Button>
          )}
          {canChangeStatus && agent.status === 'active' && (
            <Button appearance="secondary" size="small" onClick={() => onAction('disable')}>
              Disable
            </Button>
          )}
          {canChangeStatus && agent.status === 'disabled' && (
            <Button appearance="secondary" size="small" onClick={() => onAction('enable')}>
              Enable
            </Button>
          )}
          {canManage && agent.status !== 'revoked' && (
            <Button appearance="secondary" size="small" className="danger-button" onClick={() => onAction('revoke')}>
              Revoke
            </Button>
          )}
        </div>
      </section>
      )}
    </div>
  );
}

/**
 * AGW-ADM-005 and AGW-AGT-010: what this agent can do, one row per catalog tool. The server reads stored configuration and the
 * policy only, so this section never reports a permission as ready unless its consent was read (it never is here).
 */
function EffectiveAccessSection({ agent }: { agent: AgentView }) {
  const access = useAsync<AgentEffectiveAccessView>(
    (signal) => apiGet<AgentEffectiveAccessView>(`/api/admin/agents/${encodeURIComponent(agent.id)}/effective-access`, signal),
    [agent.id, agent.updatedAt, agent.status],
  );
  useRefreshEvent(access.reload);

  const summary = access.data ? summarizeEffectiveAccess(access.data.tools) : null;
  return (
    <section className="detail-section" aria-labelledby="effective-access-heading">
      <h3 id="effective-access-heading" className="detail-section-title">
        Effective access
      </h3>
      <p className="field-help">
        Each catalog tool for this agent, decided on example arguments. Permission readiness comes from stored configuration only, so a
        permission is shown as unknown until its consent is read. Read-only: no Microsoft 365 call is made.
      </p>
      {access.loading && !access.data ? (
        <InlineLoader label="Loading effective access…" />
      ) : access.error && !access.data ? (
        <ErrorPanel title="Effective access unavailable" message={access.error} onRetry={access.reload} />
      ) : access.data && summary ? (
        <>
          <p className="field-help">
            {summary.allowedByPolicy} of {summary.assigned} assigned tools are allowed by policy; {summary.blocked} blocked. Permission is shown per tool.
          </p>
          <div className="table-scroll">
            <Table className="data-table data-table-compact" aria-label="Effective access by tool">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell>Tool</TableHeaderCell>
                  <TableHeaderCell>Assignment</TableHeaderCell>
                  <TableHeaderCell>Policy</TableHeaderCell>
                  <TableHeaderCell>Approval</TableHeaderCell>
                  <TableHeaderCell>Permission</TableHeaderCell>
                  <TableHeaderCell>Blocked by</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {access.data.tools.map((tool) => (
                  <TableRow key={tool.name}>
                    <TableCell>
                      <strong>{tool.title}</strong>
                      <code className="block-code">{tool.name}</code>
                    </TableCell>
                    <TableCell>
                      {tool.assigned ? (
                        <Badge appearance="tint" color="success">Assigned</Badge>
                      ) : (
                        <Badge appearance="outline" color="subtle">Not assigned</Badge>
                      )}
                    </TableCell>
                    <TableCell>
                      <Badge appearance="tint" color={policyDecisionTone(tool.policy)}>{policyDecisionLabel(tool.policy)}</Badge>
                      {tool.policy.argumentDependent && <span className="cell-secondary">Depends on arguments</span>}
                    </TableCell>
                    <TableCell>{tool.requiresApproval ? 'Approval required' : 'No approval'}</TableCell>
                    <TableCell>
                      <Badge appearance="tint" color={permissionStatusTone(tool.permission.status)}>
                        {permissionStatusLabel(tool.permission.status)}
                      </Badge>
                      <span className="cell-secondary">{tool.permission.reason}</span>
                    </TableCell>
                    <TableCell>
                      {tool.blockingReason ? <span>{tool.blockingReason.message}</span> : <span className="muted">None</span>}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        </>
      ) : null}
    </section>
  );
}

type ClientSnippetKind = 'claude' | 'codex' | 'opencode' | 'stdio';

function ClientConfigSnippet({ agentName }: { agentName: string }) {
  const [kind, setKind] = useState<ClientSnippetKind>('claude');
  const mcpUrl = typeof window !== 'undefined' ? `${window.location.origin}/mcp` : 'https://gateway.example.com/mcp';
  const snippet = useMemo(() => {
    if (kind === 'claude') {
      return `claude mcp add --transport http m365-gateway "${mcpUrl}" \\\n  --header "Authorization: Bearer \${M365_GATEWAY_API_KEY}"`;
    }
    if (kind === 'codex') {
      return `[mcp_servers.m365_gateway]\nurl = "${mcpUrl}"\nbearer_token_env_var = "M365_GATEWAY_API_KEY"`;
    }
    if (kind === 'opencode') {
      return JSON.stringify(
        {
          mcp: {
            'm365-gateway': {
              type: 'remote',
              url: mcpUrl,
              headers: { Authorization: 'Bearer {env:M365_GATEWAY_API_KEY}' },
            },
          },
        },
        null,
        2,
      );
    }
    return JSON.stringify(
      {
        mcpServers: {
          'm365-gateway': {
            command: 'node',
            args: ['scripts/mcp-stdio-bridge.mjs'],
            env: {
              M365_GATEWAY_URL: mcpUrl,
              M365_GATEWAY_API_KEY: '${M365_GATEWAY_API_KEY}',
            },
          },
        },
      },
      null,
      2,
    );
  }, [kind, mcpUrl]);

  return (
    <section className="detail-section" aria-label="Client configuration snippet">
      <div className="section-heading-row">
        <h3 className="detail-section-title">Client configuration ({agentName})</h3>
        <CopyButton value={snippet} label="client config snippet" />
      </div>
      <p className="field-help">
        Store the API key in the <code>M365_GATEWAY_API_KEY</code> environment variable; never commit secrets to config files.
      </p>
      <div className="detail-action-grid" role="tablist" aria-label="Client type">
        {(['claude', 'codex', 'opencode', 'stdio'] as const).map((item) => (
          <Button
            key={item}
            size="small"
            appearance={kind === item ? 'primary' : 'secondary'}
            onClick={() => setKind(item)}
          >
            {item === 'claude' ? 'Claude Code' : item === 'codex' ? 'Codex' : item === 'opencode' ? 'OpenCode' : 'Stdio bridge'}
          </Button>
        ))}
      </div>
      <pre className="code-block"><code>{snippet}</code></pre>
    </section>
  );
}

function AgentDelegatedSessionsSection({ agentId }: { agentId: string }) {
  const sessions = useAsync<DelegatedSessionView[]>(
    (signal) => apiGet<DelegatedSessionView[]>(`/api/admin/delegated-sessions?agentId=${encodeURIComponent(agentId)}&status=active&limit=10`, signal),
    [agentId],
    { clearOnDepsChange: true },
  );
  useRefreshEvent(sessions.reload);

  return (
    <section className="detail-section" aria-labelledby="agent-sessions-heading">
      <div className="section-heading-row">
        <h3 id="agent-sessions-heading" className="detail-section-title">
          Active delegated sessions
        </h3>
        <Link to="/security" className="text-link">
          Manage in Security
        </Link>
      </div>
      {sessions.loading && !sessions.data ? (
        <InlineLoader label="Loading delegated sessions…" />
      ) : sessions.error && !sessions.data ? (
        <ErrorPanel title="Delegated sessions unavailable" message={sessions.error} onRetry={sessions.reload} />
      ) : !sessions.data || sessions.data.length === 0 ? (
        <p className="field-help">No active delegated user sessions for this agent.</p>
      ) : (
        <ul className="mini-activity-list">
          {sessions.data.map((session) => (
            <li key={session.id}>
              <StatusBadge value={session.status} size="small" />
              <div>
                <strong>{session.userPrincipalName ?? session.displayName ?? session.userObjectId}</strong>
                <span>{session.scopes.join(', ')}</span>
              </div>
              <time dateTime={session.expiresAt}>Expires {formatDateTime(session.expiresAt)}</time>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function AgentRecommendationsSection({ agentId }: { agentId: string }) {
  const report = useAsync<{
    lookbackDays: number;
    unusedToolCount: number;
    recommendations: Array<{ toolName: string; kind: string; rationale: string }>;
  }>(
    (signal) => apiGet(`/api/admin/agents/${encodeURIComponent(agentId)}/recommendations?days=30`, signal),
    [agentId],
    { clearOnDepsChange: true },
  );
  if (!report.data) return null;
  return (
    <section className="detail-section" aria-label="Least-privilege recommendations">
      <div className="section-heading-row">
        <h3 className="detail-section-title">Least-privilege recommendations ({report.data.lookbackDays}d)</h3>
        <Badge appearance="tint" color={report.data.recommendations.length > 0 ? 'warning' : 'success'}>
          {report.data.recommendations.length === 0 ? 'Tight' : `${report.data.recommendations.length} suggested`}
        </Badge>
      </div>
      {report.data.recommendations.length === 0 ? (
        <p className="field-help">Every assigned tool has been used successfully within the last {report.data.lookbackDays} days.</p>
      ) : (
        <ul className="token-list">
          {report.data.recommendations.map((rec) => (
            <li key={rec.toolName}>
              <code>{rec.toolName}</code>
              <span>{rec.rationale}</span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** Shows when a local API key stops working, with a badge inside the warning window (AGW-AUTH-005). */
function KeyExpiryNotice({ keyExpiresAt }: { keyExpiresAt?: string | null }) {
  const state = keyExpiryState(keyExpiresAt, new Date());
  if (state.kind === 'none') return <span className="cell-secondary">No per-key expiry</span>;
  const expiresText = formatDateTime(keyExpiresAt ?? '');
  if (state.kind === 'expired') {
    return (
      <>
        <Badge appearance="filled" color="danger">
          Expired
        </Badge>
        <span className="cell-secondary">Expired {expiresText}</span>
      </>
    );
  }
  if (state.kind === 'expiring') {
    return (
      <>
        <span className="cell-secondary">Expires {expiresText}</span>
        <Badge appearance="tint" color="warning">
          Expires in {state.days} {state.days === 1 ? 'day' : 'days'}
        </Badge>
      </>
    );
  }
  return <span className="cell-secondary">Expires {expiresText}</span>;
}

function KeyExpiryWarning({ keyExpiresAt }: { keyExpiresAt?: string | null }) {
  const state = keyExpiryState(keyExpiresAt, new Date());
  if (state.kind === 'expired') {
    return (
      <MessageBar intent="error" layout="multiline">
        <MessageBarBody>This key has expired, so the agent cannot authenticate. Rotate the key and give the replacement to the agent.</MessageBarBody>
      </MessageBar>
    );
  }
  if (state.kind === 'expiring') {
    return (
      <MessageBar intent="warning" layout="multiline">
        <MessageBarBody>
          This key expires within {KEY_EXPIRY_WARNING_DAYS} days. Rotate it and give the replacement to the agent before then.
        </MessageBarBody>
      </MessageBar>
    );
  }
  return null;
}

function SummaryBlock({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <section className="summary-block">
      <h4>{title}</h4>
      {children}
    </section>
  );
}

function permissionSummary(agent: AgentView): { scope: 'delegated' | 'application'; permissions: string[] } {
  if (agent.authenticationMode === 'application') {
    return { scope: 'application', permissions: agent.applicationPermissions };
  }
  if (agent.authenticationMode) {
    return { scope: 'delegated', permissions: agent.delegatedPermissions };
  }
  return agent.delegatedPermissions.length > 0 || agent.applicationPermissions.length === 0
    ? { scope: 'delegated', permissions: agent.delegatedPermissions }
    : { scope: 'application', permissions: agent.applicationPermissions };
}

function verificationLine(agent: AgentView): string {
  if (agent.liveVerified) return 'Live verified';
  if (agent.authenticationMode === 'mockDelegated') return 'Synthetic only';
  return 'Live unverified';
}

function shortTenant(tenants: string[]): string {
  const first = tenants[0] ?? '—';
  if (first.length <= 18) return first;
  return `${first.slice(0, 8)}…${first.slice(-4)}`;
}

function wizardStepDescription(step: number, editing: boolean): string {
  switch (step) {
    case 0:
      return 'Give the agent a recognizable identity and owner so people know who operates it.';
    case 1:
      return 'Describe the client host that presents this agent credential.';
    case 2:
      return editing
        ? 'Connection and tenant scope are immutable. You can still change tool assignments or policy in the next steps.'
        : 'Choose the connection that supplies tenant scope and authentication. Identity mode comes from that connection.';
    case 3:
      return 'Confirm tenant scope and assign only the tools this agent needs. Writes always remain human-approval gated.';
    case 4:
      return 'Assign the policy that bounds access.';
    default:
      return editing ? 'Review changes before saving.' : 'Review the effective configuration. The API key is issued only after creation.';
  }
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
    allowedUserObjectIds: [],
    entraClientId: '',
    keyLifetimeDays: String(FALLBACK_KEY_LIFETIME.defaultDays),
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
