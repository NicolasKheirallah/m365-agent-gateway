import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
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
import {
  Add24Regular,
  ArrowClockwise24Regular,
  Braces24Regular,
  Play24Regular,
  Save24Regular,
  Search24Regular,
} from '@fluentui/react-icons';
import { EmptyPanel, ErrorPanel, LoadingPanel, NoticeBar, PageIntro } from '../components/Feedback';
import { apiGet, apiPost, apiPut, ApiError, errorMessage } from '../lib/api';
import { formatDateTime, pretty, sentenceCase } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import {
  denyAllPolicyTemplate,
  readOnlyPolicyTemplate,
  standardPolicyTemplate,
  validateJsonText,
} from '../lib/policyTemplates';
import type {
  AgentView,
  PolicyHistoryView,
  PolicyMutationResponse,
  PolicySimulationResult,
  PolicyView,
  ToolView,
  ToolsResponse,
} from '../lib/types';

type PolicyTab = 'document' | 'simulate' | 'history';

export function PoliciesPage() {
  const policies = useAsync<PolicyView[]>((signal) => apiGet('/api/admin/policies', signal), []);
  const agents = useAsync<AgentView[]>((signal) => apiGet('/api/admin/agents', signal), []);
  const tools = useAsync<ToolsResponse>((signal) => apiGet('/api/admin/tools', signal), []);
  const [selectedId, setSelectedId] = useState('');
  const [editorText, setEditorText] = useState('');
  const [description, setDescription] = useState('');
  const [changeNote, setChangeNote] = useState('');
  const [tab, setTab] = useState<PolicyTab>('document');
  const [search, setSearch] = useState('');
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | undefined>(undefined);
  const [saveWarnings, setSaveWarnings] = useState<string[]>([]);
  const [notice, setNotice] = useState<string | undefined>(undefined);
  const [newOpen, setNewOpen] = useState(false);
  const [newName, setNewName] = useState('');
  const [newDescription, setNewDescription] = useState('');
  const [newTemplate, setNewTemplate] = useState<'denyAll' | 'readOnly' | 'standard'>('readOnly');
  const [creating, setCreating] = useState(false);
  const [newError, setNewError] = useState<string | undefined>(undefined);

  const policyList = policies.data ?? [];
  const toolList = tools.data?.tools ?? [];
  const agentList = agents.data ?? [];
  const selected = useMemo(() => policyList.find((policy) => policy.id === selectedId), [policyList, selectedId]);

  useEffect(() => {
    if (!selectedId && policyList.length > 0) setSelectedId(policyList[0]!.id);
  }, [policyList, selectedId]);

  useEffect(() => {
    if (!selected) return;
    setEditorText(pretty(selected.document));
    setDescription(selected.description);
    setChangeNote('');
    setSaveError(undefined);
    setSaveWarnings([]);
    setTab('document');
  }, [selected?.id]); // eslint-disable-line react-hooks/exhaustive-deps

  const reloadAll = useCallback(() => {
    policies.reload();
    agents.reload();
    tools.reload();
  }, [policies, agents, tools]);
  useRefreshEvent(reloadAll);

  const dirty = Boolean(selected) && (editorText !== pretty(selected?.document) || changeNote.trim().length > 0 || description !== selected?.description);
  const assignedAgents = useMemo(() => agentList.filter((agent) => agent.policyId === selectedId), [agentList, selectedId]);
  const filteredPolicies = useMemo(() => {
    const query = search.trim().toLowerCase();
    if (!query) return policyList;
    return policyList.filter((policy) => `${policy.name} ${policy.description} ${policy.id} ${policy.assignedAgentCount}`.toLowerCase().includes(query));
  }, [policyList, search]);

  const selectPolicy = (policy: PolicyView) => {
    if (policy.id === selectedId) return;
    if (dirty && !window.confirm('Discard unsaved edits to the current policy?')) return;
    setSelectedId(policy.id);
    setNotice(undefined);
  };

  const formatEditor = () => {
    const result = validateJsonText(editorText);
    if (result.ok) {
      setEditorText(pretty(result.value));
      setSaveError(undefined);
    } else {
      setSaveError(`JSON syntax error: ${result.error}`);
    }
  };

  const resetEditor = () => {
    if (!selected) return;
    setEditorText(pretty(selected.document));
    setDescription(selected.description);
    setChangeNote('');
    setSaveError(undefined);
    setSaveWarnings([]);
  };

  const save = async () => {
    if (!selected) return;
    setSaveError(undefined);
    setSaveWarnings([]);
    setNotice(undefined);
    const parsed = validateJsonText(editorText);
    if (!parsed.ok) {
      setSaveError(`The policy document is not valid JSON: ${parsed.error}`);
      return;
    }
    if (typeof parsed.value !== 'object' || parsed.value === null || Array.isArray(parsed.value)) {
      setSaveError('The policy document must be a JSON object. The schema is not an array or scalar.');
      return;
    }
    setSaving(true);
    try {
      const result = await apiPut<PolicyMutationResponse>(`/api/admin/policies/${selected.id}`, {
        expectedVersion: selected.version,
        description: description.trim(),
        document: parsed.value,
        changeNote: changeNote.trim() || undefined,
      });
      setNotice(`Saved ${result.policy.name} as version ${result.policy.version}. Previous approvals bound to the old policy version cannot be reused.`);
      setSaveWarnings(result.warnings);
      setChangeNote('');
      policies.reload();
    } catch (error) {
      if (error instanceof ApiError && error.status === 409) {
        setSaveError(
          'Version conflict: another administrator changed this policy after you loaded it. The policy list has been refreshed so you can compare and reapply your changes deliberately.',
        );
        policies.reload();
      } else {
        setSaveError(errorMessage(error));
      }
    } finally {
      setSaving(false);
    }
  };

  const openNew = () => {
    if (dirty && !window.confirm('Discard unsaved edits and start a new policy?')) return;
    setNewName('');
    setNewDescription('');
    setNewTemplate('readOnly');
    setNewError(undefined);
    setNewOpen(true);
  };

  const createPolicy = async () => {
    setNewError(undefined);
    if (!newName.trim()) {
      setNewError('A unique policy name is required.');
      return;
    }
    const readTools = toolList.filter((tool) => tool.operation === 'read').map((tool) => tool.name);
    const allTools = toolList.map((tool) => tool.name);
    const document =
      newTemplate === 'denyAll'
        ? denyAllPolicyTemplate()
        : newTemplate === 'standard'
          ? standardPolicyTemplate(allTools)
          : readOnlyPolicyTemplate(readTools);
    setCreating(true);
    try {
      const result = await apiPost<PolicyMutationResponse>('/api/admin/policies', {
        name: newName.trim(),
        description: newDescription.trim(),
        document,
        changeNote: 'Initial version created from a policy template.',
      });
      setNewOpen(false);
      setSelectedId(result.policy.id);
      setNotice(`Created ${result.policy.name} (version 1) from a template. Review the prefilled tenant and rules, then save a new version for any changes.`);
      setSaveWarnings(result.warnings);
      policies.reload();
      agents.reload();
    } catch (error) {
      setNewError(errorMessage(error));
    } finally {
      setCreating(false);
    }
  };

  if (policies.loading && !policies.data) {
    return (
      <section className="page">
        <PageIntro id="policies-heading" title="Versioned access policy" description="Loading policy documents assigned to agents." />
        <LoadingPanel label="Loading policies…" />
      </section>
    );
  }
  if (policies.error && !policies.data) {
    return (
      <section className="page">
        <PageIntro id="policies-heading" title="Versioned access policy" description="Policy documents define deny-by-default access for each agent." />
        <ErrorPanel message={policies.error} onRetry={reloadAll} />
      </section>
    );
  }

  return (
    <section className="page" aria-labelledby="policies-heading">
      <PageIntro
        id="policies-heading"
        title="Versioned access policy"
        description="Every evaluation starts from deny. Edit the structured policy document, save a new immutable version, and simulate an agent call to see the exact decision without executing a tool."
        actions={
          <Button appearance="primary" icon={<Add24Regular />} onClick={openNew}>
            New policy
          </Button>
        }
      />
      {policies.error && policies.data && <ErrorPanel title="Policy refresh failed — showing last loaded data" message={policies.error} onRetry={reloadAll} />}
      <div className="master-detail policy-layout">
        <section className="panel master-panel" aria-labelledby="policy-list-heading">
          <div className="master-head">
            <div>
              <h3 id="policy-list-heading" className="panel-title">
                Policies
              </h3>
              <p className="panel-subtitle">
                {policyList.length} polic{policyList.length === 1 ? 'y' : 'ies'} · {policyList.reduce((sum, policy) => sum + policy.assignedAgentCount, 0)} agent assignments
              </p>
            </div>
            <Button size="small" appearance="subtle" icon={<ArrowClockwise24Regular />} onClick={reloadAll} aria-label="Reload policies and agents" />
          </div>
          <div className="master-filters">
            <Input
              value={search}
              onChange={(_, data) => setSearch(data.value)}
              placeholder="Search policies…"
              aria-label="Search policies"
              contentBefore={<Search24Regular aria-hidden="true" />}
            />
          </div>
          {filteredPolicies.length === 0 ? (
            <EmptyPanel title={policyList.length === 0 ? 'No policies yet' : 'No policies match'} description={policyList.length === 0 ? 'Create a deny-all policy or start from a minimal template.' : 'Try another name or identifier.'} />
          ) : (
            <ul className="policy-list" aria-label="Policies">
              {filteredPolicies.map((policy) => (
                <li key={policy.id}>
                  <button
                    type="button"
                    className={`policy-list-item ${policy.id === selectedId ? 'selected' : ''}`}
                    aria-pressed={policy.id === selectedId}
                    onClick={() => selectPolicy(policy)}
                  >
                    <span className="policy-list-top">
                      <strong>{policy.name}</strong>
                      <Badge appearance="outline" color="brand">
                        v{policy.version}
                      </Badge>
                    </span>
                    <code>{policy.id}</code>
                    {policy.description && <span className="policy-list-desc">{policy.description}</span>}
                    <span className="policy-list-meta">
                      {policy.assignedAgentCount} agent{policy.assignedAgentCount === 1 ? '' : 's'} · {policy.document.allowedTools.length} tool pattern{policy.document.allowedTools.length === 1 ? '' : 's'}
                    </span>
                    {policy.warnings.length > 0 && <span className="policy-list-warning">{policy.warnings.length} validation warning{policy.warnings.length === 1 ? '' : 's'}</span>}
                  </button>
                </li>
              ))}
            </ul>
          )}
        </section>

        <div className="policy-workspace">
          {!selected ? (
            <section className="panel">
              <EmptyPanel
                title="Select or create a policy"
                description="A policy defines allowed tools, tenants, authentication modes, rules, rate limits, and approval lifetime."
                action={
                  <Button appearance="primary" onClick={openNew}>
                    New policy
                  </Button>
                }
              />
            </section>
          ) : (
            <>
              <section className="panel policy-header-panel" aria-labelledby="policy-editor-heading">
                <div className="detail-head">
                  <div>
                    <p className="eyebrow">Policy document · {selected.id}</p>
                    <h3 id="policy-editor-heading" className="detail-title">
                      {selected.name}
                    </h3>
                  </div>
                  <div className="badge-cluster">
                    <Badge appearance="tint" color="brand">
                      Version {selected.version}
                    </Badge>
                    <Badge appearance="tint" color={selected.isActive ? 'success' : 'warning'}>
                      {selected.isActive ? 'Active' : 'Inactive'}
                    </Badge>
                    {dirty && (
                      <Badge appearance="tint" color="warning">
                        Unsaved changes
                      </Badge>
                    )}
                  </div>
                </div>
                <div className="policy-meta-row">
                  <span>
                    Assigned agents: <strong>{selected.assignedAgentCount}</strong>
                  </span>
                  <span>
                    Updated {formatDateTime(selected.updatedAt)} by <strong>{selected.updatedBy}</strong>
                  </span>
                  <span>
                    Created {formatDateTime(selected.createdAt)} by <strong>{selected.createdBy}</strong>
                  </span>
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="policy-description">
                    Change summary / policy description
                  </label>
                  <Input id="policy-description" value={description} onChange={(_, data) => setDescription(data.value)} placeholder="What this policy is for and why it has its current scope." />
                </div>
                {notice && (
                  <MessageBar intent="success" layout="multiline">
                    <MessageBarBody>{notice}</MessageBarBody>
                  </MessageBar>
                )}
                {saveError && (
                  <MessageBar intent="error" layout="multiline">
                    <MessageBarBody role="alert">
                      <strong>Could not save policy.</strong> {saveError}
                    </MessageBarBody>
                  </MessageBar>
                )}
                {selected.warnings.length > 0 && (
                  <MessageBar intent="warning" layout="multiline">
                    <MessageBarBody>
                      <strong>Saved policy warnings</strong>
                      <ul className="warning-list">
                        {selected.warnings.map((warning) => (
                          <li key={warning}>{warning}</li>
                        ))}
                      </ul>
                    </MessageBarBody>
                  </MessageBar>
                )}
                {saveWarnings.length > 0 && saveWarnings.join('|') !== selected.warnings.join('|') && (
                  <MessageBar intent="warning" layout="multiline">
                    <MessageBarBody>
                      <strong>Warnings for the version you just saved</strong>
                      <ul className="warning-list">
                        {saveWarnings.map((warning) => (
                          <li key={warning}>{warning}</li>
                        ))}
                      </ul>
                    </MessageBarBody>
                  </MessageBar>
                )}
                {/*
                  Plain button-based tabs: Fluent v9 TabList injects Tabster dummy inputs
                  (tabindex=0, aria-hidden=true) that violate axe's aria-hidden-focus rule.
                  Roving tabIndex + Arrow/Home/End handling keeps the same keyboard model.
                */}
                <div className="policy-tabs" role="tablist" aria-label="Policy workspace">
                  {(
                    [
                      ['document', 'Document'],
                      ['simulate', 'Simulate'],
                      ['history', 'History'],
                    ] as const
                  ).map(([value, label], index) => (
                    <button
                      key={value}
                      type="button"
                      role="tab"
                      id={`policy-tab-${value}`}
                      className="policy-tab"
                      aria-selected={tab === value}
                      aria-controls={`policy-panel-${value}`}
                      tabIndex={tab === value ? 0 : -1}
                      onClick={() => setTab(value)}
                      onKeyDown={(event) => {
                        if (!['ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(event.key)) return;
                        event.preventDefault();
                        const keys: PolicyTab[] = ['document', 'simulate', 'history'];
                        const nextIndex =
                          event.key === 'Home'
                            ? 0
                            : event.key === 'End'
                              ? keys.length - 1
                              : (index + (event.key === 'ArrowRight' ? 1 : -1) + keys.length) % keys.length;
                        const next = keys[nextIndex];
                        setTab(next);
                        document.getElementById(`policy-tab-${next}`)?.focus();
                      }}
                    >
                      {label}
                    </button>
                  ))}
                </div>
              </section>

              {tab === 'document' && (
                <section className="panel" id="policy-panel-document" role="tabpanel" aria-labelledby="policy-tab-document">
                  <div className="editor-head">
                    <div>
                      <h3 className="panel-title">Policy JSON</h3>
                      <p className="panel-subtitle">
                        Strict document schema v{selected.document.schemaVersion}. Unknown fields, invalid enum values, wildcards in tenant/client fields, missing rate limits, and unsafe rule definitions are rejected by the gateway. Saving always creates the next immutable version.
                      </p>
                    </div>
                    <div className="button-row">
                      <Button size="small" icon={<Braces24Regular />} onClick={formatEditor}>
                        Format JSON
                      </Button>
                      <Button size="small" onClick={resetEditor} disabled={!dirty || saving}>
                        Reset
                      </Button>
                    </div>
                  </div>
                  <label className="field-label" htmlFor="policy-json">
                    Document (JSON)
                  </label>
                  <Textarea
                    id="policy-json"
                    value={editorText}
                    onChange={(_, data) => setEditorText(data.value)}
                    rows={24}
                    resize="vertical"
                    className="mono-input policy-editor"
                    spellCheck={false}
                    aria-describedby="policy-json-help"
                  />
                  <p id="policy-json-help" className="field-help">
                    Evaluation is deny-by-default and ordered: explicit deny rules win before allow rules. Allowed tools and auth modes are an outer bound. Destructive approval-gated tools remain human-reviewed even when a rule allows them. Time windows are evaluated in UTC.
                  </p>
                  <div className="form-row save-row">
                    <label className="field-label" htmlFor="policy-change-note">
                      Change note for version {selected.version + 1}
                    </label>
                    <Input
                      id="policy-change-note"
                      value={changeNote}
                      onChange={(_, data) => setChangeNote(data.value)}
                      placeholder="Why is this version changing? Recorded immutably in policy history."
                    />
                  </div>
                  <div className="save-actions">
                    <Button appearance="primary" icon={<Save24Regular />} onClick={save} disabled={saving || !dirty}>
                      {saving ? 'Saving new version…' : `Save as version ${selected.version + 1}`}
                    </Button>
                    {!dirty && <span className="field-help">No changes to save. Edit the document, description, or change note to create a version.</span>}
                  </div>
                </section>
              )}

              {tab === 'simulate' && (
                <section className="panel" id="policy-panel-simulate" role="tabpanel" aria-labelledby="policy-tab-simulate">
                  <PolicySimulator key={selected.id} policy={selected} agents={assignedAgents} tools={toolList} />
                </section>
              )}

              {tab === 'history' && (
                <section className="panel" id="policy-panel-history" role="tabpanel" aria-labelledby="policy-tab-history">
                  <PolicyHistory policyId={selected.id} version={selected.version} />
                </section>
              )}
            </>
          )}
        </div>
      </div>

      <Dialog open={newOpen} onOpenChange={(_, data) => !data.open && !creating && setNewOpen(false)}>
        <DialogSurface className="form-dialog" aria-label="Create policy from template">
          <DialogBody>
            <DialogTitle>Create a policy from a template</DialogTitle>
            <DialogContent>
              <p className="dialog-lede">
                Templates are starting points, not one-click consent. Version 1 is saved immediately with a deny-by-default shape; you can then review the document and edit it as a new version.
              </p>
              {newError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{newError}</MessageBarBody>
                </MessageBar>
              )}
              <div className="form-grid">
                <div className="form-row">
                  <label className="field-label" htmlFor="new-policy-name">
                    Policy name <span aria-hidden="true">*</span>
                  </label>
                  <Input id="new-policy-name" value={newName} onChange={(_, data) => setNewName(data.value)} placeholder="finance-readonly" autoComplete="off" spellCheck={false} />
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="new-policy-description">
                    Description
                  </label>
                  <Input id="new-policy-description" value={newDescription} onChange={(_, data) => setNewDescription(data.value)} placeholder="Purpose, scope, and owner." autoComplete="off" />
                </div>
                <div className="form-row form-row-wide">
                  <label className="field-label" htmlFor="new-policy-template">
                    Starting template
                  </label>
                  <Dropdown
                    id="new-policy-template"
                    value={templateLabel(newTemplate)}
                    selectedOptions={[newTemplate]}
                    onOptionSelect={(_, data) => {
                      const value = data.optionValue;
                      if (value === 'denyAll' || value === 'readOnly' || value === 'standard') setNewTemplate(value);
                    }}
                  >
                    <Option value="readOnly" text="Read-only (recommended starter)">Read-only · all reviewed read tools, read rules only</Option>
                    <Option value="standard" text="Read + approval-gated writes">Read + approval-gated writes · includes email and Teams post tools</Option>
                    <Option value="denyAll" text="Deny-all baseline">Deny-all baseline · no tools or rules; compose explicitly</Option>
                  </Dropdown>
                  <span className="field-help">
                    All templates use the synthetic demo tenant <code>11111111-1111-1111-1111-111111111111</code> and <code>mockDelegated</code> authentication mode so validation succeeds. For a Graph connection, edit the document to your real tenant and explicit On-Behalf-Of or Application mode before assigning the policy or enabling traffic.
                  </span>
                </div>
                <div className="form-row form-row-wide">
                  <NoticeBar intent="warning" title="Template defaults are not tenant consent">
                    The gateway will deny mismatched tenants and modes. Always review the full document after creation. Template creation does not activate a connection or call Microsoft 365.
                  </NoticeBar>
                </div>
              </div>
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setNewOpen(false)} disabled={creating}>
                Cancel
              </Button>
              <Button appearance="primary" onClick={createPolicy} disabled={creating}>
                {creating ? 'Creating…' : 'Create version 1'}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </section>
  );
}

function templateLabel(value: 'denyAll' | 'readOnly' | 'standard'): string {
  switch (value) {
    case 'denyAll':
      return 'Deny-all baseline';
    case 'standard':
      return 'Read + approval-gated writes';
    default:
      return 'Read-only (recommended starter)';
  }
}

function PolicySimulator({ policy, agents, tools }: { policy: PolicyView; agents: AgentView[]; tools: ToolView[] }) {
  const firstAgent = agents[0];
  const initialTool = tools.find((tool) => tool.name === 'm365_user_profile') ?? tools[0];
  const [agentId, setAgentId] = useState(firstAgent?.id ?? '');
  const [toolName, setToolName] = useState(initialTool?.name ?? 'm365_user_profile');
  const [argsText, setArgsText] = useState(initialTool?.exampleArguments ? pretty(initialTool.exampleArguments) : '{}');
  const [running, setRunning] = useState(false);
  const [result, setResult] = useState<PolicySimulationResult | null>(null);
  const [error, setError] = useState<string | undefined>(undefined);
  const simulationSeq = useRef(0);
  const selectedAgent = agents.find((agent) => agent.id === agentId);
  const selectedTool = tools.find((tool) => tool.name === toolName);

  useEffect(() => {
    if (agentId && agents.some((agent) => agent.id === agentId)) return;
    simulationSeq.current += 1;
    setRunning(false);
    setResult(null);
    setError(undefined);
    setAgentId(firstAgent?.id ?? '');
  }, [agents, agentId, firstAgent]);

  const invalidateSimulation = () => {
    simulationSeq.current += 1;
    setRunning(false);
    setResult(null);
    setError(undefined);
  };

  const changeTool = (name: string) => {
    setToolName(name);
    const tool = tools.find((value) => value.name === name);
    setArgsText(tool?.exampleArguments ? pretty(tool.exampleArguments) : '{}');
    invalidateSimulation();
  };

  const run = async () => {
    const requestId = ++simulationSeq.current;
    setError(undefined);
    setResult(null);
    if (!selectedAgent) {
      setError('Select an agent assigned to this policy.');
      return;
    }
    const parsed = validateJsonText(argsText);
    if (!parsed.ok) {
      setError(`Arguments are not valid JSON: ${parsed.error}`);
      return;
    }
    if (typeof parsed.value !== 'object' || parsed.value === null || Array.isArray(parsed.value)) {
      setError('Simulation arguments must be a JSON object.');
      return;
    }
    setRunning(true);
    try {
      const decision = await apiPost<PolicySimulationResult>('/api/admin/policies/simulate', {
        agentId,
        tool: toolName,
        arguments: parsed.value,
      });
      if (requestId !== simulationSeq.current) return;
      setResult(decision);
    } catch (failure) {
      if (requestId !== simulationSeq.current) return;
      setError(errorMessage(failure));
    } finally {
      if (requestId === simulationSeq.current) setRunning(false);
    }
  };

  return (
    <>
      <div className="detail-head">
        <div>
          <h3 className="detail-title">Simulate a decision</h3>
          <p className="detail-description">
            Runs the real schema validation and policy evaluation for the agent&apos;s currently active policy, and reports whether a human approval would be required. No tool is executed, no token is acquired, and no approval or audit event is created.
          </p>
        </div>
      </div>
      <NoticeBar intent="info" title="Simulation evaluates the saved active policy">
        The agent must already be assigned to <strong>{policy.name}</strong> v{policy.version}. Unsaved edits in the Document tab are not evaluated; save a new version first. If another administrator updates the policy or agent assignment before you run, the result reflects the saved state at evaluation time.
      </NoticeBar>
      {agents.length === 0 ? (
        <EmptyPanel
          title="No agents are assigned to this policy"
          description="Simulation runs through a real agent registration so tenant, connection mode, and tool assignments are evaluated exactly as at runtime. Assign this policy to an agent first, then return here."
        />
      ) : (
        <div className="simulate-grid">
          <div className="simulate-controls">
            <div className="form-row">
              <label className="field-label" htmlFor="simulate-agent">
                Agent
              </label>
              <Dropdown
                id="simulate-agent"
                value={selectedAgent?.name ?? 'Select an agent'}
                selectedOptions={agentId ? [agentId] : []}
                onOptionSelect={(_, data) => {
                  if (data.optionValue) {
                    setAgentId(data.optionValue);
                    invalidateSimulation();
                  }
                }}
              >
                {agents.map((agent) => (
                  <Option key={agent.id} value={agent.id} text={agent.name}>
                    {agent.name} · {agent.connectionName ?? agent.connectionId}
                  </Option>
                ))}
              </Dropdown>
              {selectedAgent && (
                <span className="field-help">
                  Connection mode: {selectedAgent.authenticationMode ?? 'resolved at runtime'} · Tenant {selectedAgent.allowedTenants[0] ?? '—'} · {selectedAgent.allowedTools.length} assigned tools
                </span>
              )}
            </div>
            <div className="form-row">
              <label className="field-label" htmlFor="simulate-tool">
                Tool
              </label>
              <Dropdown
                id="simulate-tool"
                value={selectedTool ? `${selectedTool.title} (${selectedTool.name})` : toolName}
                selectedOptions={[toolName]}
                onOptionSelect={(_, data) => data.optionValue && changeTool(data.optionValue)}
              >
                {tools.map((tool) => (
                  <Option key={tool.name} value={tool.name} text={`${tool.title} — ${tool.name}`}>
                    {tool.title} · {tool.name}
                  </Option>
                ))}
              </Dropdown>
              <span className="field-help">You may simulate any catalog tool, including one not assigned to the agent, to observe where it is denied.</span>
            </div>
            <div className="form-row">
              <label className="field-label" htmlFor="simulate-args">
                Arguments (JSON)
              </label>
              <Textarea
                id="simulate-args"
                value={argsText}
                onChange={(_, data) => {
                  setArgsText(data.value);
                  invalidateSimulation();
                }}
                rows={12}
                resize="vertical"
                className="mono-input"
                spellCheck={false}
              />
              <span className="field-help">
                {selectedTool?.description ?? 'Arguments are validated against the selected tool input schema.'}
              </span>
            </div>
            <div className="button-row">
              <Button appearance="primary" icon={<Play24Regular />} onClick={run} disabled={running || !selectedAgent}>
                {running ? 'Evaluating…' : 'Run simulation'}
              </Button>
              <Button
                appearance="secondary"
                onClick={() => {
                  setArgsText(selectedTool?.exampleArguments ? pretty(selectedTool.exampleArguments) : '{}');
                  invalidateSimulation();
                }}
              >
                Load tool example
              </Button>
            </div>
            {error && (
              <MessageBar intent="error" layout="multiline">
                <MessageBarBody role="alert">{error}</MessageBarBody>
              </MessageBar>
            )}
          </div>
          <div className="simulate-result" aria-live="polite">
            {!result && !error && (
              <div className="result-placeholder">
                <strong>No simulation result yet</strong>
                <p>The decision, reason code, matched rule, and approval requirement will appear here. Running a simulation never executes the tool.</p>
              </div>
            )}
            {result && (
              <div className={`decision-card ${result.outcome === 'allow' ? 'allow' : result.outcome === 'deny' ? 'deny' : 'attention'}`}>
                <div className="decision-head">
                  <span className="eyebrow">Simulation result</span>
                  <Badge appearance="filled" color={result.outcome === 'allow' ? 'success' : result.outcome === 'deny' ? 'danger' : 'warning'} size="large">
                    {result.outcome === 'require_approval' ? 'Approval would be required' : result.allowed ? 'Allowed' : result.outcome === 'deny' ? 'Denied' : sentenceCase(result.outcome)}
                  </Badge>
                </div>
                <strong className="decision-reason">{result.reason}</strong>
                <div className="decision-codes">
                  <code>{result.reasonCode}</code>
                  {result.matchedRuleId && (
                    <code>
                      rule: {result.matchedRuleId}
                    </code>
                  )}
                  <code>engine: {result.engine}</code>
                </div>
                {result.requiresApproval && (
                  <MessageBar intent="warning" layout="multiline">
                    <MessageBarBody>If this were a live call, it would pause and create a pending approval bound to the exact arguments, identity, policy version, and tool version. Nothing was created by this simulation.</MessageBarBody>
                  </MessageBar>
                )}
                <dl className="detail-list result-details">
                  <div>
                    <dt>Outcome</dt>
                    <dd>{result.outcome}</dd>
                  </div>
                  <div>
                    <dt>Policy</dt>
                    <dd>
                      {result.policyId ?? '—'} {result.policyVersion ? `v${result.policyVersion}` : ''}
                    </dd>
                  </div>
                  <div>
                    <dt>Agent / tool</dt>
                    <dd>
                      {result.agentId ?? '—'} / {result.toolName ?? '—'}
                    </dd>
                  </div>
                  <div>
                    <dt>Auth mode / tenant</dt>
                    <dd>
                      {sentenceCase(result.authenticationMode ?? '—')} / {result.tenantId ?? '—'}
                    </dd>
                  </div>
                  <div>
                    <dt>User object ID</dt>
                    <dd>{result.userObjectId ?? '—'}</dd>
                  </div>
                  <div>
                    <dt>Resource value</dt>
                    <dd>{result.resourceValue ?? '—'}</dd>
                  </div>
                </dl>
                {result.errors.length > 0 && (
                  <ul className="warning-list">
                    {result.errors.map((item) => (
                      <li key={item}>{item}</li>
                    ))}
                  </ul>
                )}
              </div>
            )}
          </div>
        </div>
      )}
    </>
  );
}

function PolicyHistory({ policyId, version }: { policyId: string; version: number }) {
  const history = useAsync<PolicyHistoryView[]>((signal) => apiGet<PolicyHistoryView[]>(`/api/admin/policies/${encodeURIComponent(policyId)}/history`, signal), [policyId, version]);

  return (
    <>
      <div className="detail-head">
        <div>
          <h3 className="detail-title">Immutable version history</h3>
          <p className="detail-description">Each saved revision is retained with its author, timestamp, change note, and exact policy document. Approvals bind to the policy version active when they were requested.</p>
        </div>
      </div>
      {history.loading && !history.data && <LoadingPanel label="Loading policy history…" />}
      {history.error && <ErrorPanel message={history.error} onRetry={history.reload} />}
      {history.data && history.data.length === 0 && <EmptyPanel title="No history entries" description="No revisions are recorded for this policy." />}
      {history.data && history.data.length > 0 && (
        <ol className="history-list">
          {history.data.map((entry) => (
            <li key={entry.id} className="history-item">
              <div className="history-head">
                <div>
                  <Badge appearance="tint" color={entry.version === version ? 'brand' : 'subtle'}>
                    Version {entry.version}
                  </Badge>
                  {entry.version === version && (
                    <Badge appearance="tint" color="success">
                      Current
                    </Badge>
                  )}
                </div>
                <time dateTime={entry.createdAt}>{formatDateTime(entry.createdAt)}</time>
              </div>
              <p className="history-note">{entry.changeNote || 'No change note recorded.'}</p>
              <p className="cell-secondary">
                Authored by {entry.createdBy} · {entry.document.rules.length} rule{entry.document.rules.length === 1 ? '' : 's'} · {entry.document.allowedTools.length} allowed tool pattern{entry.document.allowedTools.length === 1 ? '' : 's'} · approval TTL {entry.document.approvalTtlMinutes} min
              </p>
              <details className="history-details">
                <summary>View document snapshot</summary>
                <pre className="code-block" tabIndex={0}>
                  <code>{pretty(entry.document)}</code>
                </pre>
              </details>
            </li>
          ))}
        </ol>
      )}
    </>
  );
}
