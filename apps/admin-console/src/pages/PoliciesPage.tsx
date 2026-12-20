import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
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
  Radio,
  RadioGroup,
  Textarea,
} from '@fluentui/react-components';
import {
  Add16Regular,
  Add24Regular,
  ArrowClockwise24Regular,
  Braces24Regular,
  CheckmarkCircle24Regular,
  Dismiss16Regular,
  Play24Regular,
  Save24Regular,
  Search24Regular,
  Warning24Regular,
} from '@fluentui/react-icons';
import {
  EmptyPanel,
  ErrorPanel,
  LoadingPanel,
  PageHeader,
} from '../components/Feedback';
import {
  AdminTabs,
  ContextBar,
  CopyButton,
  TableSkeleton,
  type AdminTabItem,
} from '../components/Primitives';
import { apiGet, apiPost, apiPut, ApiError, errorMessage } from '../lib/api';
import { formatDateTime, pretty, sentenceCase } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import {
  AUTH_MODE_VALUES,
  OPERATION_VALUES,
  RISK_VALUES,
  SENSITIVITY_VALUES,
  createRuleDraft,
  describeRule,
  parseListInput,
  readPolicyDraft,
  ruleFromRecord,
  ruleToRecord,
  validatePolicyDraft,
  type DraftValidation,
  type RuleDraft,
} from '../lib/policyBuilder';
import {
  denyAllPolicyTemplate,
  readOnlyPolicyTemplate,
  standardPolicyTemplate,
  validateJsonText,
} from '../lib/policyTemplates';
import { authModeLabel, riskLabel, sensitivityLabel } from '../lib/format';
import { readScenarioList } from '../lib/policyScenarios';
import type {
  AgentView,
  PolicyDiffLine,
  PolicyDiffResult,
  PolicyDocument,
  PolicyExplanation,
  PolicyHistoryView,
  PolicyImpactResult,
  PolicyChangeAcceptedResponse,
  PolicyChangeDecisionResponse,
  PolicyChangeDetailView,
  PolicyChangeListResponse,
  PolicyChangeView,
  PolicyMutationResponse,
  PolicySimulationResult,
  PolicyView,
  ToolView,
  ToolsResponse,
} from '../lib/types';

type PolicyTab = 'builder' | 'scenarios' | 'simulate' | 'history' | 'json';
type NewTemplate = 'denyAll' | 'readOnly' | 'standard';

const EMPTY_TOOL_LIST: ToolView[] = [];

export function PoliciesPage() {
  const policies = useAsync<PolicyView[]>((signal) => apiGet('/api/admin/policies', signal), []);
  const agents = useAsync<AgentView[]>((signal) => apiGet('/api/admin/agents', signal), []);
  const tools = useAsync<ToolsResponse>((signal) => apiGet('/api/admin/tools', signal), []);
  const [selectedId, setSelectedId] = useState('');
  const [editorText, setEditorText] = useState('');
  const [description, setDescription] = useState('');
  const [changeNote, setChangeNote] = useState('');
  const [tab, setTab] = useState<PolicyTab>('builder');
  const [search, setSearch] = useState('');
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | undefined>(undefined);
  const [saveWarnings, setSaveWarnings] = useState<string[]>([]);
  const [notice, setNotice] = useState<string | undefined>(undefined);
  const [newOpen, setNewOpen] = useState(false);
  const [newName, setNewName] = useState('');
  const [newDescription, setNewDescription] = useState('');
  const [newTemplate, setNewTemplate] = useState<NewTemplate>('readOnly');
  const [creating, setCreating] = useState(false);
  const [newError, setNewError] = useState<string | undefined>(undefined);
  const [scenarioText, setScenarioText] = useState('');
  const [impact, setImpact] = useState<PolicyImpactResult | undefined>(undefined);
  const [impactError, setImpactError] = useState<string | undefined>(undefined);
  const [previewing, setPreviewing] = useState(false);
  const [reviewRevision, setReviewRevision] = useState(0);

  const policyList = policies.data ?? [];
  const toolList = tools.data?.tools ?? EMPTY_TOOL_LIST;
  const agentList = agents.data ?? [];
  const selected = useMemo(() => policyList.find((policy) => policy.id === selectedId), [policyList, selectedId]);

  useEffect(() => {
    if (!selectedId && policyList.length > 0) setSelectedId(policyList[0]!.id);
  }, [policyList, selectedId]);

  useEffect(() => {
    if (!selected) return;
    setEditorText(pretty(selected.document));
    setScenarioText(pretty(selected.scenarios));
    setDescription(selected.description);
    setChangeNote('');
    setSaveError(undefined);
    setSaveWarnings([]);
  }, [selected?.id]); // eslint-disable-line react-hooks/exhaustive-deps

  const reloadAll = useCallback(() => {
    policies.reload();
    agents.reload();
    tools.reload();
  }, [policies.reload, agents.reload, tools.reload]);
  useRefreshEvent(reloadAll);

  const dirty =
    Boolean(selected) &&
    (editorText !== pretty(selected?.document) ||
      changeNote.trim().length > 0 ||
      description !== selected?.description ||
      scenarioText !== pretty(selected?.scenarios));
  const scenarioDirty = scenarioText !== pretty(selected?.scenarios);
  const assignedAgents = useMemo(() => agentList.filter((agent) => agent.policyId === selectedId), [agentList, selectedId]);
  const filteredPolicies = useMemo(() => {
    const query = search.trim().toLowerCase();
    if (!query) return policyList;
    return policyList.filter((policy) =>
      `${policy.name} ${policy.description} ${policy.id} ${policy.assignedAgentCount}`.toLowerCase().includes(query),
    );
  }, [policyList, search]);

  const draft = useMemo(() => readPolicyDraft(editorText), [editorText]);
  const validation = useMemo(
    () => (draft.ok ? validatePolicyDraft(draft.document, toolList) : undefined),
    [draft, toolList],
  );
  const scenarioDraft = useMemo(() => readScenarioList(scenarioText), [scenarioText]);
  useEffect(() => {
    // A preview describes the draft it was run on; any edit makes it stale.
    setImpact(undefined);
    setImpactError(undefined);
  }, [editorText, scenarioText]);

  const selectPolicy = (policy: PolicyView) => {
    if (policy.id === selectedId) return;
    if (dirty && !window.confirm('Discard unsaved edits to the current policy?')) return;
    setSelectedId(policy.id);
    setNotice(undefined);
  };

  const applyDocument = (next: PolicyDocument) => {
    setEditorText(pretty(next));
    setSaveError(undefined);
    setSaveWarnings([]);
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
    setScenarioText(pretty(selected.scenarios));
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
    const scenarioCheck = readScenarioList(scenarioText);
    if (!scenarioCheck.ok) {
      setSaveError(`The scenario list is not valid: ${scenarioCheck.error}`);
      return;
    }
    setSaving(true);
    try {
      const result = await apiPut<PolicyMutationResponse | PolicyChangeAcceptedResponse>(`/api/admin/policies/${selected.id}`, {
        expectedVersion: selected.version,
        description: description.trim(),
        document: parsed.value,
        scenarios: scenarioCheck.value,
        changeNote: changeNote.trim() || undefined,
      });
      if (isPendingReview(result)) {
        // Two-person review is on: nothing is applied until a different administrator approves the change.
        setNotice(
          `Saved as pending change ${result.pendingChange.id}. Version ${selected.version} stays in effect until a different administrator approves it in Pending policy changes.`,
        );
        setSaveWarnings(result.warnings);
        setChangeNote('');
        setReviewRevision((value) => value + 1);
        return;
      }
      setNotice(`Saved ${result.policy.name} as version ${result.policy.version}. Previous approvals bound to the old policy version cannot be reused.`);
      setSaveWarnings(result.warnings);
      setChangeNote('');
      setEditorText(pretty(result.policy.document));
      setScenarioText(pretty(result.policy.scenarios));
      setDescription(result.policy.description);
      policies.reload();
      agents.reload();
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

  const formatScenarios = () => {
    const result = readScenarioList(scenarioText);
    if (result.ok) {
      setScenarioText(pretty(result.value));
      setSaveError(undefined);
    } else {
      setSaveError(`The scenario list is not valid: ${result.error}`);
    }
  };

  const resetScenarios = () => {
    if (!selected) return;
    setScenarioText(pretty(selected.scenarios));
    setSaveError(undefined);
  };

  /** What saving the draft would change. Read-only: it does not save, call a provider, or write an audit entry. */
  const previewImpact = async () => {
    if (!selected) return;
    const parsedDocument = validateJsonText(editorText);
    if (!parsedDocument.ok || typeof parsedDocument.value !== 'object' || parsedDocument.value === null || Array.isArray(parsedDocument.value)) {
      setImpactError('The policy document must be a valid JSON object before the impact can be checked.');
      return;
    }
    const scenarioCheck = readScenarioList(scenarioText);
    if (!scenarioCheck.ok) {
      setImpactError(`The scenario list is not valid: ${scenarioCheck.error}`);
      return;
    }
    setPreviewing(true);
    setImpactError(undefined);
    try {
      setImpact(await apiPost<PolicyImpactResult>(`/api/admin/policies/${encodeURIComponent(selected.id)}/impact`, {
        document: parsedDocument.value,
        scenarios: scenarioCheck.value,
      }));
    } catch (error) {
      setImpact(undefined);
      setImpactError(errorMessage(error));
    } finally {
      setPreviewing(false);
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
      const result = await apiPost<PolicyMutationResponse | PolicyChangeAcceptedResponse>('/api/admin/policies', {
        name: newName.trim(),
        description: newDescription.trim(),
        document,
        changeNote: 'Initial version created from a policy template.',
      });
      if (isPendingReview(result)) {
        setNewOpen(false);
        setNotice(
          `Proposed ${result.pendingChange.targetName} for review. It is not created until a different administrator approves it in Pending policy changes.`,
        );
        setReviewRevision((value) => value + 1);
        return;
      }
      setNewOpen(false);
      setTab('builder');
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

  const tabs: readonly AdminTabItem<PolicyTab>[] = [
    { value: 'builder', label: 'Builder' },
    { value: 'simulate', label: 'Simulation' },
    { value: 'history', label: 'History' },
    { value: 'scenarios', label: 'Scenarios' },
    { value: 'json', label: 'JSON' },
  ];

  const pageHeader = (
    <PageHeader
      id="policies-heading"
      title="Policies"
      description="Author deny-by-default access policies, test real evaluation decisions, and save every change as an immutable version."
      meta={
        policies.data ? (
          <>
            <span>{policyList.length} polic{policyList.length === 1 ? 'y' : 'ies'}</span>
            <span aria-hidden="true">·</span>
            <span>{policyList.reduce((sum, policy) => sum + policy.assignedAgentCount, 0)} agent assignment{policyList.reduce((sum, policy) => sum + policy.assignedAgentCount, 0) === 1 ? '' : 's'}</span>
            <span aria-hidden="true">·</span>
            <span>{toolList.length || 26} catalog tools in scope</span>
          </>
        ) : undefined
      }
      actions={
        <Button appearance="primary" icon={<Add24Regular />} onClick={openNew}>
          New policy
        </Button>
      }
    />
  );

  if (policies.loading && !policies.data) {
    return (
      <section className="page" aria-labelledby="policies-heading">
        {pageHeader}
        <div className="panel">
          <TableSkeleton label="Loading policies…" rows={5} columns={4} />
        </div>
      </section>
    );
  }
  if (policies.error && !policies.data) {
    return (
      <section className="page" aria-labelledby="policies-heading">
        {pageHeader}
        <ErrorPanel title="Could not load policies" message={policies.error} onRetry={reloadAll} />
      </section>
    );
  }

  return (
    <section className="page" aria-labelledby="policies-heading">
      {pageHeader}
      {policies.error && policies.data && <ErrorPanel title="Policy refresh failed — showing last loaded data" message={policies.error} onRetry={reloadAll} />}
      {tools.error && tools.data && <ErrorPanel title="Catalog refresh failed — validation and tool pickers may be incomplete" message={tools.error} onRetry={tools.reload} />}

      <PolicyReviewQueue
        revision={reviewRevision}
        onChanged={(message) => {
          setNotice(message);
          setReviewRevision((value) => value + 1);
          policies.reload();
          agents.reload();
        }}
      />

      <div className="workspace policy-layout">
        <section className="panel master-panel policy-list-panel" aria-labelledby="policy-list-heading">
          <div className="master-head">
            <div>
              <h2 id="policy-list-heading" className="panel-title">
                Policies
              </h2>
              <p className="panel-subtitle">Deny by default · versioned on save</p>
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
              className="search-input"
            />
          </div>
          {filteredPolicies.length === 0 ? (
            <EmptyPanel
              compact
              title={policyList.length === 0 ? 'No policies yet' : 'No policies match'}
              description={policyList.length === 0 ? 'Create a deny-all policy or start from a minimal template.' : 'Try another policy name, description, or identifier.'}
            />
          ) : (
            <ul className="policy-list" aria-label="Policies">
              {filteredPolicies.map((policy) => (
                <li key={policy.id}>
                  <button
                    type="button"
                    className={`selectable-item policy-list-item ${policy.id === selectedId ? 'selected' : ''}`}
                    aria-pressed={policy.id === selectedId}
                    onClick={() => selectPolicy(policy)}
                  >
                    <span className="policy-list-top">
                      <strong>{policy.name}</strong>
                      <Badge appearance="outline" color="brand" size="small">
                        v{policy.version}
                      </Badge>
                    </span>
                    <code>{policy.id}</code>
                    {policy.description && <span className="policy-list-desc">{policy.description}</span>}
                    <span className="policy-list-meta">
                      {policy.assignedAgentCount} agent{policy.assignedAgentCount === 1 ? '' : 's'} · {policy.document.allowedTools.length} tool pattern{policy.document.allowedTools.length === 1 ? '' : 's'}
                    </span>
                    {policy.warnings.length > 0 && (
                      <span className="policy-list-warning">
                        {policy.warnings.length} validation warning{policy.warnings.length === 1 ? '' : 's'}
                      </span>
                    )}
                  </button>
                </li>
              ))}
            </ul>
          )}
          <p className="panel-footnote">Policies are deny-by-default. Saving always creates a new immutable version bound to future decisions.</p>
        </section>

        <div className="policy-workspace">
          {!selected ? (
            <section className="panel">
              <EmptyPanel
                title="Select or create a policy"
                description="A policy defines allowed tools, tenants, authentication modes, rules, rate limits, and approval lifetime."
                action={
                  <Button appearance="primary" icon={<Add24Regular />} onClick={openNew}>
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
                    <p className="eyebrow">Policy document</p>
                    <div className="detail-title-row">
                      <h2 id="policy-editor-heading" className="detail-title">
                        {selected.name}
                      </h2>
                      <div className="inline-code-row">
                        <code>{selected.id}</code>
                        <CopyButton value={selected.id} label="policy ID" />
                      </div>
                    </div>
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
                <div className="form-row policy-description-row">
                  <label className="field-label" htmlFor="policy-description">
                    Policy description
                  </label>
                  <Input
                    id="policy-description"
                    value={description}
                    onChange={(_, data) => setDescription(data.value)}
                    placeholder="What this policy is for and why it has its current scope."
                  />
                </div>
                {notice && (
                  <MessageBar intent="success" layout="multiline" role="status">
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
                      <strong>Warnings on the saved version</strong>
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
                      <strong>Warnings returned for the version you just saved</strong>
                      <ul className="warning-list">
                        {saveWarnings.map((warning) => (
                          <li key={warning}>{warning}</li>
                        ))}
                      </ul>
                    </MessageBarBody>
                  </MessageBar>
                )}
                <AdminTabs items={tabs} value={tab} onChange={setTab} ariaLabel="Policy workspace" idPrefix="policy" />
              </section>

              {(tab === 'builder' || tab === 'json' || tab === 'scenarios') && (
                <section
                  className="panel policy-editor-panel"
                  id={`policy-panel-${tab}`}
                  role="tabpanel"
                  aria-labelledby={`policy-tab-${tab}`}
                >
                  {tab === 'scenarios' ? (
                    <div className="editor-layout">
                      <div className="editor-head">
                        <div>
                          <h3 className="detail-section-title">Saved test scenarios</h3>
                          <p className="field-help">
                            Each scenario fixes the decision one agent call must produce under this policy. Every save runs the scenarios against the new document. A failing blocking scenario refuses the save; a failing scenario that is not blocking is reported as a warning. Scenarios are stored with the policy and never change a decision.
                          </p>
                        </div>
                        <div className="button-row">
                          <Button size="small" icon={<Braces24Regular />} onClick={formatScenarios}>
                            Format list
                          </Button>
                          <Button size="small" icon={<ArrowClockwise24Regular />} onClick={resetScenarios} disabled={!scenarioDirty || saving}>
                            Reset
                          </Button>
                        </div>
                      </div>
                      <label className="field-label" htmlFor="policy-scenarios">
                        Scenarios (JSON array)
                      </label>
                      <Textarea
                        id="policy-scenarios"
                        value={scenarioText}
                        onChange={(_, data) => setScenarioText(data.value)}
                        rows={20}
                        resize="vertical"
                        className="mono-input policy-editor"
                        spellCheck={false}
                        aria-describedby="policy-scenarios-help"
                      />
                      <p id="policy-scenarios-help" className="field-help">
                        {scenarioDraft.ok
                          ? `${scenarioDraft.value.length} scenario${scenarioDraft.value.length === 1 ? '' : 's'}, ${scenarioDraft.value.filter((scenario) => scenario.blocking).length} blocking. Each entry needs name, agentId, tool and expectedOutcome (allow, deny or require_approval). Optional: arguments, expectedReasonCode, tenantId, userObjectId, nowUtc, blocking.`
                          : scenarioDraft.error}
                      </p>
                    </div>
                  ) : tab === 'builder' ? (
                    draft.ok ? (
                      <PolicyBuilder
                        document={draft.document}
                        tools={toolList}
                        onChange={applyDocument}
                        onOpenJson={() => setTab('json')}
                      />
                    ) : (
                      <div className="stack-md">
                        <ContextBar tone="danger" icon={<Warning24Regular />} label="JSON needs attention">
                          <strong>The visual builder cannot read this document yet.</strong> {draft.error}
                        </ContextBar>
                        <Button appearance="secondary" icon={<Braces24Regular />} onClick={() => setTab('json')}>
                          Open JSON editor
                        </Button>
                      </div>
                    )
                  ) : (
                    <div className="editor-layout">
                      <div className="editor-head">
                        <div>
                          <h3 className="detail-section-title">Advanced policy JSON</h3>
                          <p className="field-help">
                            Strict document schema v{selected.document.schemaVersion}. Unknown fields, invalid enum values, wildcards in tenant/client fields, missing rate limits, and unsafe rule definitions are rejected by the gateway. Saving always creates the next immutable version.
                          </p>
                        </div>
                        <div className="button-row">
                          <Button size="small" icon={<Braces24Regular />} onClick={formatEditor}>
                            Format JSON
                          </Button>
                          <Button size="small" icon={<ArrowClockwise24Regular />} onClick={resetEditor} disabled={!dirty || saving}>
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
                        Evaluation is deny-by-default and ordered: explicit deny rules are evaluated before allow rules. Allowed tools and auth modes form an outer bound. Destructive approval-gated tools remain human-reviewed even when a rule allows them. Time windows are evaluated in UTC.
                      </p>
                    </div>
                  )}
                  <DraftFooter
                    version={selected.version}
                    dirty={dirty}
                    saving={saving}
                    changeNote={changeNote}
                    onChangeNote={setChangeNote}
                    validation={validation}
                    parseError={draft.ok ? (scenarioDraft.ok ? undefined : `Scenario list: ${scenarioDraft.error}`) : draft.error}
                    onSave={save}
                    onReset={resetEditor}
                    impact={impact}
                    impactError={impactError}
                    previewing={previewing}
                    onPreviewImpact={previewImpact}
                  />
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
                Templates are starting points, not one-click consent. Version 1 is saved immediately with a deny-by-default shape; review it in the builder and save changes as a new version.
              </p>
              {newError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{newError}</MessageBarBody>
                </MessageBar>
              )}
              <div className="form-grid">
                <div className="form-row">
                  <label className="field-label" htmlFor="new-policy-name">
                    Policy name <span className="required-mark">*</span>
                  </label>
                  <Input
                    id="new-policy-name"
                    value={newName}
                    onChange={(_, data) => setNewName(data.value)}
                    placeholder="finance-readonly"
                    autoComplete="off"
                    spellCheck={false}
                  />
                </div>
                <div className="form-row">
                  <label className="field-label" htmlFor="new-policy-description">
                    Description
                  </label>
                  <Input
                    id="new-policy-description"
                    value={newDescription}
                    onChange={(_, data) => setNewDescription(data.value)}
                    placeholder="Purpose, scope, and owner."
                    autoComplete="off"
                  />
                </div>
                <div className="form-row form-row-wide">
                  <span className="field-label" id="new-policy-template-label">
                    Starting template
                  </span>
                  <RadioGroup
                    aria-labelledby="new-policy-template-label"
                    value={newTemplate}
                    onChange={(_, data) => {
                      const value = data.value;
                      if (value === 'denyAll' || value === 'readOnly' || value === 'standard') setNewTemplate(value);
                    }}
                    className="template-grid"
                  >
                    <Radio
                      value="readOnly"
                      label={
                        <span className="template-card">
                          <strong>Read-only</strong>
                          <small>All reviewed read tools with read rules. Recommended starter.</small>
                        </span>
                      }
                    />
                    <Radio
                      value="standard"
                      label={
                        <span className="template-card">
                          <strong>Read + approval-gated writes</strong>
                          <small>Reads plus email and Teams writes that pause for human approval.</small>
                        </span>
                      }
                    />
                    <Radio
                      value="denyAll"
                      label={
                        <span className="template-card">
                          <strong>Deny-all baseline</strong>
                          <small>No tools and no rules. Compose the policy explicitly.</small>
                        </span>
                      }
                    />
                  </RadioGroup>
                </div>
                <div className="form-row form-row-wide">
                  <ContextBar tone="warning" icon={<Warning24Regular />}>
                    <strong>Template defaults are not tenant consent.</strong> Templates use the synthetic demo tenant <code>11111111-1111-1111-1111-111111111111</code> and <code>mockDelegated</code> mode so validation succeeds. For a Graph connection, edit allowed tenants and authentication modes before assigning the policy or enabling traffic.
                  </ContextBar>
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

function DraftFooter({
  version,
  dirty,
  saving,
  changeNote,
  onChangeNote,
  validation,
  parseError,
  onSave,
  onReset,
  impact,
  impactError,
  previewing,
  onPreviewImpact,
}: {
  version: number;
  dirty: boolean;
  saving: boolean;
  changeNote: string;
  onChangeNote: (value: string) => void;
  validation?: DraftValidation;
  parseError?: string;
  onSave: () => void;
  onReset: () => void;
  impact?: PolicyImpactResult;
  impactError?: string;
  previewing: boolean;
  onPreviewImpact: () => void;
}) {
  return (
    <div className="draft-footer">
      <PolicyValidationSummary validation={validation} parseError={parseError} />
      {impactError && (
        <div className="validation-summary validation-error" role="status">
          <Warning24Regular aria-hidden="true" />
          <div>
            <strong>Impact preview unavailable</strong>
            <span>{impactError}</span>
          </div>
        </div>
      )}
      {impact && <ImpactSummary impact={impact} />}
      <div className="draft-footer-row">
        <div className="form-row change-note-row">
          <label className="field-label" htmlFor="policy-change-note">
            Change note for version {version + 1}
          </label>
          <Input
            id="policy-change-note"
            value={changeNote}
            onChange={(_, data) => onChangeNote(data.value)}
            placeholder="Why is this version changing? Recorded immutably in policy history."
          />
        </div>
        <div className="save-actions">
          <Button
            appearance="secondary"
            icon={<Search24Regular />}
            onClick={onPreviewImpact}
            disabled={previewing || saving || !dirty || Boolean(parseError)}
          >
            {previewing ? 'Checking impact…' : 'Preview impact'}
          </Button>
          <Button appearance="secondary" onClick={onReset} disabled={!dirty || saving}>
            Reset
          </Button>
          <Button appearance="primary" icon={<Save24Regular />} onClick={onSave} disabled={saving || !dirty}>
            {saving ? 'Saving new version…' : `Save as version ${version + 1}`}
          </Button>
        </div>
      </div>
      {!dirty && (
        <span className="field-help">No changes to save. Edit a scope, rule, limit, description, scenario, or change note to create a version.</span>
      )}
    </div>
  );
}

/** Result of a read-only impact preview (AGW-INNO-002). Nothing has been saved when this is shown. */
function ImpactSummary({ impact }: { impact: PolicyImpactResult }) {
  const changes = impact.changes.length;
  const tone = impact.wouldBlockSave ? 'validation-error' : changes > 0 || impact.scenarios.some((scenario) => !scenario.passed) ? 'validation-warning' : 'validation-ok';
  const headline = impact.wouldBlockSave
    ? 'Saving would be refused by a blocking scenario.'
    : changes > 0
      ? `Saving would change ${changes} decision${changes === 1 ? '' : 's'}.`
      : 'Saving would not change any checked decision.';
  return (
    <section className={`validation-summary ${tone}`} aria-label="Impact preview" role="status">
      {tone === 'validation-ok' ? <CheckmarkCircle24Regular aria-hidden="true" /> : <Warning24Regular aria-hidden="true" />}
      <div>
        <strong>{headline}</strong>
        <span>
          Checked {impact.evaluatedCount} agent and tool pair{impact.evaluatedCount === 1 ? '' : 's'} across {impact.agentsEvaluated} agent{impact.agentsEvaluated === 1 ? '' : 's'}: {impact.unchangedCount} unchanged, {impact.skippedCount} skipped. Nothing was saved and no provider was called.
          {impact.truncated ? ' The check reached its limit, so some pairs were not compared.' : ''}
        </span>
        {changes > 0 && (
          <ul className="warning-list">
            {impact.changes.map((change) => (
              <li key={`${change.agentId}-${change.tool}`}>
                {change.agentId} / {change.tool}: {change.before.outcome} ({change.before.reasonCode}) becomes {change.after.outcome} ({change.after.reasonCode})
              </li>
            ))}
          </ul>
        )}
        {impact.scenarios.length > 0 && (
          <ul className="warning-list">
            {impact.scenarios.map((scenario) => (
              <li key={scenario.name}>
                {scenario.passed ? 'Passes' : 'Fails'}: {scenario.name}, expected {scenario.expectedOutcome}, now {scenario.actualOutcome}
                {scenario.previousOutcome ? ` (was ${scenario.previousOutcome})` : ''}
                {scenario.blocking ? ' [blocking]' : ''}
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  );
}

export function PolicyValidationSummary({
  validation,
  parseError,
}: {
  validation?: DraftValidation;
  parseError?: string;
}) {
  if (parseError) {
    return (
      <div className="validation-summary validation-error" role="status">
        <Warning24Regular aria-hidden="true" />
        <div>
          <strong>Local pre-check unavailable</strong>
          <span>{parseError}</span>
        </div>
      </div>
    );
  }
  if (!validation) return null;
  const { errors, warnings } = validation;
  if (errors.length === 0 && warnings.length === 0) {
    return (
      <div className="validation-summary validation-ok" role="status">
        <CheckmarkCircle24Regular aria-hidden="true" />
        <div>
          <strong>Local pre-check passed</strong>
          <span>The gateway still validates every field and invariant when you save.</span>
        </div>
      </div>
    );
  }
  return (
    <div className={`validation-summary ${errors.length > 0 ? 'validation-error' : 'validation-warning'}`} role="status">
      <Warning24Regular aria-hidden="true" />
      <div>
        <strong>
          Local pre-check · {errors.length > 0 ? `${errors.length} blocking issue${errors.length === 1 ? '' : 's'}` : 'no blocking issues'}
          {warnings.length > 0 ? ` · ${warnings.length} warning${warnings.length === 1 ? '' : 's'}` : ''}
        </strong>
        <ul>
          {errors.map((error) => (
            <li key={`e-${error}`}>{error}</li>
          ))}
          {warnings.map((warning) => (
            <li key={`w-${warning}`}>{warning}</li>
          ))}
        </ul>
        <span className="field-help">The gateway is authoritative. Saving sends the draft to server validation.</span>
      </div>
    </div>
  );
}

function PolicyBuilder({
  document,
  tools,
  onChange,
  onOpenJson,
}: {
  document: PolicyDocument;
  tools: ToolView[];
  onChange: (document: PolicyDocument) => void;
  onOpenJson: () => void;
}) {
  const ruleDrafts = useMemo(
    () => document.rules.filter((rule): rule is Record<string, unknown> => typeof rule === 'object' && rule !== null).map(ruleFromRecord),
    [document.rules],
  );
  const rateCategories = useMemo(() => {
    const categories = new Set<string>(['read', 'search', 'write']);
    tools.forEach((tool) => categories.add(tool.rateLimitCategory));
    Object.keys(document.rateLimits).forEach((category) => categories.add(category));
    return [...categories];
  }, [document.rateLimits, tools]);

  const updateRule = (index: number, next: RuleDraft) => {
    onChange({
      ...document,
      rules: document.rules.map((rule, ruleIndex) => (ruleIndex === index ? ruleToRecord(next) : rule)),
    });
  };

  const duplicateRule = (index: number) => {
    const source = ruleDrafts[index];
    if (!source) return;
    const ids = new Set(ruleDrafts.map((rule) => rule.id));
    const base = `${source.id || 'rule'}-copy`.slice(0, 72);
    let id = base;
    let suffix = 2;
    while (ids.has(id)) {
      id = `${base}-${suffix}`;
      suffix += 1;
    }
    onChange({
      ...document,
      rules: [...document.rules, ruleToRecord({ ...source, id })],
    });
  };

  const removeRule = (index: number) => {
    onChange({ ...document, rules: document.rules.filter((_, ruleIndex) => ruleIndex !== index) });
  };

  return (
    <div className="policy-builder">
      <section className="builder-section" aria-labelledby="builder-scope-heading">
        <div className="builder-section-head">
          <div>
            <h3 id="builder-scope-heading" className="detail-section-title">
              Access scope
            </h3>
            <p className="field-help">The outer bound for every decision. Tools, tenants, and identity modes must all be allowed here before rules are considered.</p>
          </div>
        </div>
        <div className="form-grid">
          <div className="form-row">
            <span className="field-label" id="builder-allowed-tools-label">
              Allowed tools
            </span>
            <ToolMultiSelect
              ariaLabel="Allowed tools"
              label="allowed tools"
              tools={tools}
              value={document.allowedTools}
              onChange={(next) => onChange({ ...document, allowedTools: next })}
            />
            <span className="field-help">Select exact reviewed tools. Use the JSON editor to enter wildcard patterns.</span>
          </div>
          <div className="form-row">
            <span className="field-label" id="builder-denied-tools-label">
              Denied tools
            </span>
            <ToolMultiSelect
              ariaLabel="Denied tools"
              label="denied tools"
              tools={tools}
              value={document.deniedTools}
              onChange={(next) => onChange({ ...document, deniedTools: next })}
            />
            <span className="field-help">Deny entries override allow entries when both match a tool.</span>
          </div>
          <div className="form-row form-row-wide">
            <span className="field-label" id="builder-tenants-label">
              Allowed tenants
            </span>
            <TokenListEditor
              label="allowed tenants"
              items={document.allowedTenants}
              onChange={(next) => onChange({ ...document, allowedTenants: next })}
              placeholder="Tenant GUID"
              addLabel="Add tenant"
              itemNoun="tenant"
            />
            <span className="field-help">Explicit non-wildcard tenant IDs. An empty list blocks every request.</span>
          </div>
          <div className="form-row form-row-wide">
            <span className="field-label">Allowed authentication modes</span>
            <CheckboxGroup
              ariaLabel="Allowed authentication modes"
              options={AUTH_MODE_VALUES}
              values={document.allowedAuthModes}
              getLabel={(value) => authModeLabel(value)}
              onChange={(next) => onChange({ ...document, allowedAuthModes: next as PolicyDocument['allowedAuthModes'] })}
            />
            <span className="field-help">Only connections using one of these identity modes can pass evaluation.</span>
          </div>
        </div>
      </section>

      <section className="builder-section" aria-labelledby="builder-rules-heading">
        <div className="builder-section-head">
          <div>
            <h3 id="builder-rules-heading" className="detail-section-title">
              Rules
            </h3>
            <p className="field-help">Explicit deny rules are evaluated first, then the first matching allow rule grants the request. No match means deny.</p>
          </div>
          <Button
            size="small"
            appearance="secondary"
            icon={<Add16Regular />}
            onClick={() => onChange({ ...document, rules: [...document.rules, ruleToRecord(createRuleDraft(ruleDrafts))] })}
          >
            Add rule
          </Button>
        </div>
        {ruleDrafts.length === 0 ? (
          <ContextBar tone="warning" icon={<Warning24Regular />}>
            <strong>No allow rules are defined.</strong> Tools listed above remain unreachable until at least one allow rule matches a request. Add a rule to start granting access.
          </ContextBar>
        ) : (
          <div className="rule-stack">
            {ruleDrafts.map((rule, index) => (
              <RuleEditor
                key={`${index}-${rule.id}`}
                index={index}
                rule={rule}
                tools={tools}
                onChange={(next) => updateRule(index, next)}
                onDuplicate={() => duplicateRule(index)}
                onRemove={() => removeRule(index)}
              />
            ))}
          </div>
        )}
      </section>

      <section className="builder-section" aria-labelledby="builder-limits-heading">
        <div className="builder-section-head">
          <div>
            <h3 id="builder-limits-heading" className="detail-section-title">
              Rate limits &amp; approval lifetime
            </h3>
            <p className="field-help">Requests-per-minute ceiling per catalog category. Approval lifetime bounds how long a pending write stays actionable.</p>
          </div>
        </div>
        <div className="form-grid limit-grid">
          {rateCategories.map((category) => (
            <div className="form-row" key={category}>
              <label className="field-label" htmlFor={`rate-${category}`}>
                {sentenceCase(category)} rate limit
              </label>
              <div className="input-with-suffix">
                <Input
                  id={`rate-${category}`}
                  type="number"
                  min={1}
                  max={600}
                  value={String(document.rateLimits[category] ?? '')}
                  onChange={(_, data) =>
                    onChange({
                      ...document,
                      rateLimits: { ...document.rateLimits, [category]: data.value === '' ? 0 : Number(data.value) },
                    })
                  }
                />
                <span>/ min</span>
              </div>
            </div>
          ))}
          <div className="form-row">
            <label className="field-label" htmlFor="policy-approval-ttl">
              Approval lifetime
            </label>
            <div className="input-with-suffix">
              <Input
                id="policy-approval-ttl"
                type="number"
                min={1}
                max={240}
                value={String(document.approvalTtlMinutes)}
                onChange={(_, data) =>
                  onChange({
                    ...document,
                    approvalTtlMinutes: data.value === '' ? 0 : Number(data.value),
                  })
                }
              />
              <span>minutes</span>
            </div>
          </div>
        </div>
        <p className="panel-footnote">
          These controls cover the structured policy schema. Need wildcard patterns, time windows, or advanced targeting? <button type="button" className="text-link link-button" onClick={onOpenJson}>Open the JSON editor</button>.
        </p>
      </section>
    </div>
  );
}

function ToolMultiSelect({
  ariaLabel,
  label,
  tools,
  value,
  onChange,
}: {
  ariaLabel: string;
  label: string;
  tools: ToolView[];
  value: string[];
  onChange: (value: string[]) => void;
}) {
  const extras = value.filter((entry) => !tools.some((tool) => tool.name === entry));
  return (
    <Dropdown
      multiselect
      aria-label={ariaLabel}
      placeholder={`Select ${label}`}
      value={value.length === 0 ? `No ${label} selected` : `${value.length} selected`}
      selectedOptions={value}
      onOptionSelect={(_, data) => onChange(data.selectedOptions)}
      className="full-width"
    >
      {tools.map((tool) => (
        <Option key={tool.name} value={tool.name} text={`${tool.title} — ${tool.name}`}>
          {tool.title} · {tool.name} ({tool.operation}, {tool.risk} risk)
        </Option>
      ))}
      {extras.map((entry) => (
        <Option key={entry} value={entry} text={`${entry} (pattern)`}>
          {entry} (existing pattern)
        </Option>
      ))}
    </Dropdown>
  );
}

function CheckboxGroup({
  ariaLabel,
  options,
  values,
  getLabel,
  onChange,
}: {
  ariaLabel: string;
  options: readonly string[];
  values: readonly string[];
  getLabel: (value: string) => string;
  onChange: (value: string[]) => void;
}) {
  return (
    <div className="checkbox-grid" role="group" aria-label={ariaLabel}>
      {options.map((option) => {
        const checked = values.includes(option);
        return (
          <Checkbox
            key={option}
            checked={checked}
            onChange={(_, data) => {
              if (data.checked) onChange([...values, option]);
              else onChange(values.filter((entry) => entry !== option));
            }}
            label={getLabel(option)}
          />
        );
      })}
    </div>
  );
}

function TokenListEditor({
  label,
  items,
  onChange,
  placeholder,
  addLabel,
  itemNoun,
}: {
  label: string;
  items: string[];
  onChange: (items: string[]) => void;
  placeholder: string;
  addLabel: string;
  itemNoun: string;
}) {
  const [draft, setDraft] = useState('');
  const add = () => {
    const parsed = parseListInput(draft);
    if (parsed.length === 0) return;
    onChange([...new Set([...items, ...parsed])]);
    setDraft('');
  };
  return (
    <div className="token-editor" role="group" aria-label={label}>
      {items.length > 0 && (
        <ul className="token-editor-list">
          {items.map((item) => (
            <li key={item}>
              <code>{item}</code>
              <button
                type="button"
                className="token-remove"
                onClick={() => onChange(items.filter((entry) => entry !== item))}
                aria-label={`Remove ${item}`}
              >
                <Dismiss16Regular aria-hidden="true" />
              </button>
            </li>
          ))}
        </ul>
      )}
      <div className="token-editor-input">
        <Input
          value={draft}
          onChange={(_, data) => setDraft(data.value)}
          placeholder={placeholder}
          aria-label={`New ${itemNoun}`}
          onKeyDown={(event) => {
            if (event.key === 'Enter') {
              event.preventDefault();
              add();
            }
          }}
        />
        <Button size="small" appearance="secondary" icon={<Add16Regular />} onClick={add} disabled={!draft.trim()}>
          {addLabel}
        </Button>
      </div>
    </div>
  );
}

function RuleEditor({
  index,
  rule,
  tools,
  onChange,
  onDuplicate,
  onRemove,
}: {
  index: number;
  rule: RuleDraft;
  tools: ToolView[];
  onChange: (rule: RuleDraft) => void;
  onDuplicate: () => void;
  onRemove: () => void;
}) {
  const ruleLabel = rule.id || `rule ${index + 1}`;
  const update = <K extends keyof RuleDraft>(key: K, value: RuleDraft[K]) => onChange({ ...rule, [key]: value });

  return (
    <article className={`rule-card rule-${rule.effect}`} aria-label={`Rule ${ruleLabel}`}>
      <header className="rule-card-head">
        <div className="rule-card-title">
          <Badge appearance="tint" color={rule.effect === 'deny' ? 'danger' : rule.effect === 'allow' ? 'success' : 'warning'}>
            {rule.effect === 'deny' ? 'Deny' : rule.effect === 'allow' ? 'Allow' : 'Require approval'}
          </Badge>
          <div>
            <strong>{rule.id || 'Unnamed rule'}</strong>
            <span>{describeRule(rule)}</span>
          </div>
        </div>
        <div className="rule-card-actions">
          <Button size="small" appearance="subtle" onClick={onDuplicate}>
            Duplicate
          </Button>
          <Button
            size="small"
            appearance="subtle"
            icon={<Dismiss16Regular />}
            aria-label={`Remove rule ${ruleLabel}`}
            onClick={onRemove}
          />
        </div>
      </header>

      <div className="rule-grid">
        <div className="form-row">
          <label className="field-label" htmlFor={`rule-${index}-id`}>
            Rule ID
          </label>
          <Input id={`rule-${index}-id`} value={rule.id} onChange={(_, data) => update('id', data.value)} />
        </div>
        <div className="form-row">
          <span className="field-label">Effect</span>
          <RadioGroup
            layout="horizontal"
            value={rule.effect}
            onChange={(_, data) => {
              update('effect', data.value as RuleDraft['effect']);
            }}
            aria-label={`Effect for rule ${ruleLabel}`}
          >
            <Radio value="allow" label="Allow" />
            <Radio value="deny" label="Deny" />
            <Radio value="requireApproval" label="Require approval" />
          </RadioGroup>
        </div>
        <div className="form-row form-row-wide">
          <span className="field-label">Tool scope</span>
          <ToolMultiSelect
            ariaLabel={`Tools for rule ${ruleLabel}`}
            label="tools"
            tools={tools}
            value={rule.tools}
            onChange={(next) => update('tools', next)}
          />
          <span className="field-help">Leave empty to match any tool allowed by the policy scope.</span>
        </div>
        <div className="form-row">
          <span className="field-label">Operations</span>
          <CheckboxGroup
            ariaLabel={`Operations for rule ${ruleLabel}`}
            options={OPERATION_VALUES}
            values={rule.operations}
            getLabel={(value) => sentenceCase(value)}
            onChange={(next) => update('operations', next)}
          />
        </div>
        <div className="form-row">
          <span className="field-label">Risk levels</span>
          <CheckboxGroup
            ariaLabel={`Risk levels for rule ${ruleLabel}`}
            options={RISK_VALUES}
            values={rule.riskLevels}
            getLabel={(value) => riskLabel(value)}
            onChange={(next) => update('riskLevels', next)}
          />
        </div>
        <div className="form-row">
          <span className="field-label">Data sensitivities</span>
          <CheckboxGroup
            ariaLabel={`Data sensitivities for rule ${ruleLabel}`}
            options={SENSITIVITY_VALUES}
            values={rule.dataSensitivities}
            getLabel={(value) => sensitivityLabel(value)}
            onChange={(next) => update('dataSensitivities', next)}
          />
        </div>
      </div>

      <details className="advanced-conditions">
        <summary>Advanced conditions · auth modes, tenants, users, resources, UTC time windows</summary>
        <div className="form-grid advanced-grid">
          <div className="form-row form-row-wide">
            <span className="field-label">Authentication modes</span>
            <CheckboxGroup
              ariaLabel={`Authentication modes for rule ${ruleLabel}`}
              options={AUTH_MODE_VALUES}
              values={rule.authModes}
              getLabel={(value) => authModeLabel(value)}
              onChange={(next) => update('authModes', next)}
            />
            <span className="field-help">Leave empty to match any identity mode allowed by the policy.</span>
          </div>
          <div className="form-row form-row-wide">
            <span className="field-label">Tenant IDs</span>
            <TokenListEditor
              label={`Tenants for rule ${ruleLabel}`}
              items={rule.tenants}
              onChange={(next) => update('tenants', next)}
              placeholder="Explicit tenant GUID"
              addLabel="Add tenant"
              itemNoun="rule tenant"
            />
          </div>
          <div className="form-row form-row-wide">
            <span className="field-label">User object IDs</span>
            <TokenListEditor
              label={`Users for rule ${ruleLabel}`}
              items={rule.users}
              onChange={(next) => update('users', next)}
              placeholder="User object ID"
              addLabel="Add user"
              itemNoun="rule user"
            />
          </div>
          <div className="form-row form-row-wide">
            <span className="field-label">Resource prefixes</span>
            <TokenListEditor
              label={`Resource prefixes for rule ${ruleLabel}`}
              items={rule.resourcePrefixes}
              onChange={(next) => update('resourcePrefixes', next)}
              placeholder="Literal prefix without wildcards"
              addLabel="Add prefix"
              itemNoun="resource prefix"
            />
          </div>
          <div className="form-row form-row-wide">
            <span className="field-label">UTC time windows</span>
            {rule.timeWindowsUtc.length === 0 ? (
              <span className="field-help">No time restriction. Matching can occur at any time.</span>
            ) : (
              <ul className="time-window-list">
                {rule.timeWindowsUtc.map((window, windowIndex) => (
                  <li key={windowIndex}>
                    <Input
                      type="time"
                      aria-label={`Window ${windowIndex + 1} start (UTC)`}
                      value={window.start}
                      onChange={(_, data) =>
                        update(
                          'timeWindowsUtc',
                          rule.timeWindowsUtc.map((entry, entryIndex) =>
                            entryIndex === windowIndex ? { ...entry, start: data.value } : entry,
                          ),
                        )
                      }
                    />
                    <span>to</span>
                    <Input
                      type="time"
                      aria-label={`Window ${windowIndex + 1} end (UTC)`}
                      value={window.end}
                      onChange={(_, data) =>
                        update(
                          'timeWindowsUtc',
                          rule.timeWindowsUtc.map((entry, entryIndex) =>
                            entryIndex === windowIndex ? { ...entry, end: data.value } : entry,
                          ),
                        )
                      }
                    />
                    <Button
                      size="small"
                      appearance="subtle"
                      icon={<Dismiss16Regular />}
                      aria-label={`Remove time window ${windowIndex + 1}`}
                      onClick={() => update('timeWindowsUtc', rule.timeWindowsUtc.filter((_, entryIndex) => entryIndex !== windowIndex))}
                    />
                  </li>
                ))}
              </ul>
            )}
            <div>
              <Button
                size="small"
                appearance="secondary"
                icon={<Add16Regular />}
                onClick={() => update('timeWindowsUtc', [...rule.timeWindowsUtc, { start: '09:00', end: '17:00' }])}
              >
                Add time window
              </Button>
            </div>
          </div>
        </div>
      </details>
    </article>
  );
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

  const changeTool = (name: string) => {
    setToolName(name);
    const tool = tools.find((value) => value.name === name);
    setArgsText(tool?.exampleArguments ? pretty(tool.exampleArguments) : '{}');
    simulationSeq.current += 1;
    setRunning(false);
    setResult(null);
    setError(undefined);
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
          <p className="eyebrow">Safe evaluation</p>
          <h3 className="detail-title">Simulate a decision</h3>
          <p className="detail-description">
            Runs real schema validation and policy evaluation for the agent’s currently active policy and reports whether a human approval would be required. No tool is executed, no token is acquired, and no approval or audit event is created.
          </p>
        </div>
      </div>
      <ContextBar label="Simulation scope">
        <strong>Simulation evaluates the saved active policy.</strong> The agent must already be assigned to {policy.name} v{policy.version}. Unsaved edits in the Builder or JSON tabs are not evaluated; save a new version first. If another administrator updates the policy or assignment before you run, the result reflects the saved state at evaluation time.
      </ContextBar>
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
                    simulationSeq.current += 1;
                    setRunning(false);
                    setResult(null);
                    setError(undefined);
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
                  Mode {selectedAgent.authenticationMode ? authModeLabel(selectedAgent.authenticationMode) : 'unresolved'} · Tenant {selectedAgent.allowedTenants[0] ?? '—'} · {selectedAgent.allowedTools.length} assigned tool{selectedAgent.allowedTools.length === 1 ? '' : 's'}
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
              <span className="field-help">Simulate any catalog tool, including one not assigned to the agent, to observe where the decision is denied.</span>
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
                  simulationSeq.current += 1;
                  setRunning(false);
                  setResult(null);
                  setError(undefined);
                }}
                rows={10}
                resize="vertical"
                className="mono-input"
                spellCheck={false}
              />
              <span className="field-help">{selectedTool?.description ?? 'Arguments are validated against the selected tool input schema.'}</span>
            </div>
            <div className="button-row">
              <Button appearance="primary" icon={<Play24Regular />} onClick={run} disabled={running || !selectedAgent}>
                {running ? 'Evaluating…' : 'Run simulation'}
              </Button>
              <Button
                appearance="secondary"
                onClick={() => {
                  setArgsText(selectedTool?.exampleArguments ? pretty(selectedTool.exampleArguments) : '{}');
                  simulationSeq.current += 1;
                  setRunning(false);
                  setResult(null);
                  setError(undefined);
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
                <span className="result-placeholder-icon" aria-hidden="true">
                  <Play24Regular />
                </span>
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
                  {result.matchedRuleId && <code>rule: {result.matchedRuleId}</code>}
                  <code>engine: {result.engine}</code>
                </div>
                {result.requiresApproval && (
                  <ContextBar tone="warning" icon={<Warning24Regular />}>
                    If this were a live call, it would pause and create a pending approval bound to the exact arguments, identity, policy version, and tool version. <strong>Nothing was created by this simulation.</strong>
                  </ContextBar>
                )}
                <dl className="fact-grid decision-details">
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
                      {result.authenticationMode ? authModeLabel(result.authenticationMode) : '—'} / {result.tenantId ?? '—'}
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
                {result.explanation && <SimulationExplanation explanation={result.explanation} />}
              </div>
            )}
          </div>
        </div>
      )}
    </>
  );
}

const DECISIVE_STEP_LABELS: Record<string, string> = {
  guard: 'a guard check',
  deny_rule: 'a deny rule',
  constraint: 'an argument constraint',
  no_allow_rule: 'the absence of a matching allow rule',
  approval_rule: 'an approval rule',
  allow_rule: 'an allow rule',
};

/** Guard and rule trace of a simulated decision (AGW-POL-009). Administrator simulation only. */
function SimulationExplanation({ explanation }: { explanation: PolicyExplanation }) {
  if (!explanation.available) {
    return (
      <div className="stack-md">
        <h4 className="detail-section-title">How this decision was reached</h4>
        <p className="field-help">{explanation.unavailableReason ?? 'This engine does not explain its decisions.'}</p>
      </div>
    );
  }
  const step = (explanation.decisiveStep && DECISIVE_STEP_LABELS[explanation.decisiveStep]) || 'an unknown step';
  return (
    <div className="stack-md">
      <h4 className="detail-section-title">How this decision was reached</h4>
      <ol className="warning-list">
        {explanation.guards.map((guard) => (
          <li key={guard.name}>
            {guard.passed ? 'Passed' : 'Failed'}: {guard.detail}
          </li>
        ))}
      </ol>
      <p className="field-help">
        Decided by {step}
        {explanation.decisiveRuleId ? ` (rule ${explanation.decisiveRuleId})` : ''}.
      </p>
      {explanation.rules.length > 0 && (
        <ul className="history-list">
          {explanation.rules.map((rule) => (
            <li key={rule.ruleId} className="history-item">
              <div className="history-card">
                <div className="history-head">
                  <code>{rule.ruleId}</code>
                  <Badge appearance="tint" color={rule.applies ? 'success' : 'subtle'}>
                    {rule.applies ? 'Applies' : 'Does not apply'}
                  </Badge>
                </div>
                <p className="cell-secondary">Effect: {rule.effect}</p>
                {rule.unmetConditions.length > 0 && (
                  <ul className="warning-list">
                    {rule.unmetConditions.map((condition) => (
                      <li key={condition.condition}>
                        {condition.condition}: expected {condition.expected}, got {condition.actual}
                      </li>
                    ))}
                  </ul>
                )}
                {rule.constraints.length > 0 && (
                  <ul className="warning-list">
                    {rule.constraints.map((constraint) => (
                      <li key={constraint.argument}>
                        {constraint.argument} ({constraint.type}): {constraint.state}
                      </li>
                    ))}
                  </ul>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

const DIFF_PREFIX: Record<PolicyDiffLine['kind'], string> = { same: '  ', added: '+ ', removed: '- ' };

function PolicyHistory({ policyId, version }: { policyId: string; version: number }) {
  const history = useAsync<PolicyHistoryView[]>(
    (signal) => apiGet<PolicyHistoryView[]>(`/api/admin/policies/${encodeURIComponent(policyId)}/history`, signal),
    [policyId, version],
  );
  const [fromChoice, setFromChoice] = useState<number | undefined>(undefined);
  const [toChoice, setToChoice] = useState<number | undefined>(undefined);
  const [diff, setDiff] = useState<PolicyDiffResult | undefined>(undefined);
  const [diffError, setDiffError] = useState<string | undefined>(undefined);
  const [comparing, setComparing] = useState(false);

  useEffect(() => {
    setDiff(undefined);
    setDiffError(undefined);
  }, [policyId, version]);

  // History is newest first. By default compare the newest version with the one before it.
  const versions = history.data?.map((entry) => entry.version) ?? [];
  const fromVersion = fromChoice ?? versions[1];
  const toVersion = toChoice ?? versions[0];

  const compare = async () => {
    if (fromVersion === undefined || toVersion === undefined) return;
    setComparing(true);
    setDiffError(undefined);
    try {
      setDiff(
        await apiGet<PolicyDiffResult>(
          `/api/admin/policies/${encodeURIComponent(policyId)}/diff?from=${fromVersion}&to=${toVersion}`,
        ),
      );
    } catch (error) {
      setDiff(undefined);
      setDiffError(errorMessage(error));
    } finally {
      setComparing(false);
    }
  };

  return (
    <>
      <div className="detail-head">
        <div>
          <p className="eyebrow">Version history</p>
          <h3 className="detail-title">Immutable revision record</h3>
          <p className="detail-description">Each saved revision is retained with its author, timestamp, change note, and exact policy document. Approvals bind to the policy version active when they were requested.</p>
        </div>
      </div>
      {history.loading && !history.data && <LoadingPanel label="Loading policy history…" />}
      {history.error && <ErrorPanel message={history.error} onRetry={history.reload} />}
      {history.data && history.data.length === 0 && <EmptyPanel title="No history entries" description="No revisions are recorded for this policy." />}
      {history.data && history.data.length > 1 && (
        <div className="stack-md" aria-label="Compare policy versions">
          <div className="button-row">
            <Dropdown
              aria-label="From version"
              value={fromVersion !== undefined ? `Version ${fromVersion}` : ''}
              selectedOptions={fromVersion !== undefined ? [String(fromVersion)] : []}
              onOptionSelect={(_, data) => {
                if (data.optionValue) setFromChoice(Number(data.optionValue));
              }}
            >
              {versions.map((item) => (
                <Option key={item} value={String(item)} text={`Version ${item}`}>
                  {`Version ${item}`}
                </Option>
              ))}
            </Dropdown>
            <Dropdown
              aria-label="To version"
              value={toVersion !== undefined ? `Version ${toVersion}` : ''}
              selectedOptions={toVersion !== undefined ? [String(toVersion)] : []}
              onOptionSelect={(_, data) => {
                if (data.optionValue) setToChoice(Number(data.optionValue));
              }}
            >
              {versions.map((item) => (
                <Option key={item} value={String(item)} text={`Version ${item}`}>
                  {`Version ${item}`}
                </Option>
              ))}
            </Dropdown>
            <Button appearance="secondary" onClick={compare} disabled={comparing || fromVersion === undefined || toVersion === undefined}>
              {comparing ? 'Comparing…' : 'Compare versions'}
            </Button>
          </div>
          {diffError && <p className="field-help" role="alert">{diffError}</p>}
          {diff && (
            <>
              <p className="field-help">
                {diff.identical
                  ? `Versions ${diff.from} and ${diff.to} have identical documents.`
                  : `Version ${diff.to} adds ${diff.added} line${diff.added === 1 ? '' : 's'} and removes ${diff.removed} compared with version ${diff.from}.`}
              </p>
              {diff.truncated && (
                <p className="field-help">These documents are too large for a line comparison. Open the two snapshots below instead.</p>
              )}
              {!diff.identical && diff.lines.length > 0 && (
                <pre className="code-block" tabIndex={0} aria-label={`Changes from version ${diff.from} to version ${diff.to}`}>
                  <code>
                    {diff.lines.map((line, index) => (
                      <span key={index}>{`${DIFF_PREFIX[line.kind]}${line.text}\n`}</span>
                    ))}
                  </code>
                </pre>
              )}
            </>
          )}
        </div>
      )}
      {history.data && history.data.length > 0 && (
        <ol className="history-list">
          {history.data.map((entry) => (
            <li key={entry.id} className="history-item">
              <div className="history-card">
                <div className="history-head">
                  <div className="badge-cluster">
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
                  Authored by {entry.createdBy} · {entry.document.rules.length} rule{entry.document.rules.length === 1 ? '' : 's'} · {entry.document.allowedTools.length} allowed tool pattern{entry.document.allowedTools.length === 1 ? '' : 's'} · {entry.scenarios.length} saved scenario{entry.scenarios.length === 1 ? '' : 's'}
                </p>
                <details className="history-details">
                  <summary>View document snapshot</summary>
                  <pre className="code-block" tabIndex={0}>
                    <code>{pretty(entry.document)}</code>
                  </pre>
                </details>
              </div>
            </li>
          ))}
        </ol>
      )}
    </>
  );
}

function isPendingReview(value: PolicyMutationResponse | PolicyChangeAcceptedResponse): value is PolicyChangeAcceptedResponse {
  return 'pendingChange' in value;
}

const CHANGE_KIND_LABEL: Record<string, string> = {
  policy_create: 'New policy',
  policy_update: 'Policy update',
  agent_update: 'Agent moved to another policy',
};

function decisionNotice(action: 'approve' | 'reject' | 'withdraw', change: PolicyChangeView): string {
  if (action === 'approve') {
    return change.appliedVersion !== null
      ? `Approved policy change ${change.id} and applied it as version ${change.appliedVersion}.`
      : `Approved policy change ${change.id} and applied it.`;
  }
  return action === 'reject'
    ? `Rejected policy change ${change.id}. Nothing was applied.`
    : `Withdrew policy change ${change.id}. Nothing was applied.`;
}

/**
 * Pending policy changes held by two-person review (AGW-POL-004). The gateway enforces every rule: a proposer cannot
 * approve their own change, only the proposer can withdraw it, and a stale or blocked change is refused with a reason.
 */
export function PolicyReviewQueue({ revision, onChanged }: { revision: number; onChanged: (message: string) => void }) {
  const queue = useAsync<PolicyChangeListResponse>(
    (signal) => apiGet<PolicyChangeListResponse>('/api/admin/policy-changes?status=pending', signal),
    [revision],
  );
  const items = queue.data?.items ?? [];

  return (
    <section className="panel" aria-labelledby="policy-review-heading">
      <div className="detail-head">
        <h2 id="policy-review-heading">Pending policy changes</h2>
        {queue.data && <Badge appearance="filled">{items.length}</Badge>}
      </div>
      {queue.loading && !queue.data && <LoadingPanel label="Loading pending policy changes" />}
      {queue.error && !queue.data && (
        <ErrorPanel title="Could not load pending policy changes" message={queue.error} onRetry={queue.reload} />
      )}
      {queue.error && queue.data && <p className="field-help" role="alert">{queue.error}</p>}
      {queue.data && items.length === 0 && (
        <p className="field-help">
          {queue.data.reviewRequired
            ? 'Two-person review is on. Saves are held here until a different administrator approves them. Nothing is waiting.'
            : 'Two-person review is off, so policy saves take effect immediately. Set Gateway:Policy:TwoPersonReview to true to hold saves here for review.'}
        </p>
      )}
      {items.map((item) => (
        <PendingChangeCard key={item.id} item={item} onChanged={onChanged} />
      ))}
    </section>
  );
}

function PendingChangeCard({ item, onChanged }: { item: PolicyChangeView; onChanged: (message: string) => void }) {
  const [open, setOpen] = useState(false);
  const [comment, setComment] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | undefined>(undefined);

  const decide = async (action: 'approve' | 'reject' | 'withdraw') => {
    setBusy(true);
    setError(undefined);
    try {
      const result = await apiPost<PolicyChangeDecisionResponse>(
        `/api/admin/policy-changes/${encodeURIComponent(item.id)}/${action}`,
        { comment: comment.trim() || undefined },
      );
      onChanged(decisionNotice(action, result.change));
    } catch (failure) {
      setError(errorMessage(failure));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="history-card">
      <div className="detail-head">
        <strong>{item.targetName}</strong>
        <Badge appearance="outline">{CHANGE_KIND_LABEL[item.kind] ?? item.kind}</Badge>
      </div>
      <p className="field-help">
        Proposed by {item.proposedBy} at {formatDateTime(item.proposedAt)}
        {item.baseVersion !== null ? `. Based on version ${item.baseVersion}.` : '.'}
      </p>
      {item.changeNote && <p className="field-help">Note: {item.changeNote}</p>}
      <div className="button-row">
        <Button appearance="subtle" aria-expanded={open} onClick={() => setOpen((value) => !value)}>
          {open ? 'Hide diff' : 'Show diff'}
        </Button>
      </div>
      {open && <PendingChangeDiff id={item.id} />}
      <Input
        aria-label={`Decision comment for ${item.id}`}
        placeholder="Comment (optional)"
        value={comment}
        disabled={busy}
        onChange={(_, data) => setComment(data.value)}
      />
      {error && (
        <MessageBar intent="error" layout="multiline">
          <MessageBarBody>{error}</MessageBarBody>
        </MessageBar>
      )}
      <div className="button-row">
        <Button appearance="primary" disabled={busy} onClick={() => void decide('approve')}>Approve</Button>
        <Button disabled={busy} onClick={() => void decide('reject')}>Reject</Button>
        <Button appearance="subtle" disabled={busy} onClick={() => void decide('withdraw')}>Withdraw</Button>
      </div>
    </div>
  );
}

function PendingChangeDiff({ id }: { id: string }) {
  const detail = useAsync<PolicyChangeDetailView>(
    (signal) => apiGet<PolicyChangeDetailView>(`/api/admin/policy-changes/${encodeURIComponent(id)}`, signal),
    [id],
  );
  if (detail.loading && !detail.data) return <p className="field-help">Loading the proposed change…</p>;
  if (detail.error && !detail.data) return <p className="field-help" role="alert">{detail.error}</p>;
  const diff = detail.data?.diff;
  if (!diff) return null;
  return (
    <>
      <p className="field-help">
        {diff.identical
          ? 'The proposed document matches the current version.'
          : `The proposal adds ${diff.added} line${diff.added === 1 ? '' : 's'} and removes ${diff.removed} compared with the current version.`}
      </p>
      {diff.truncated && <p className="field-help">This document is too large for a line comparison.</p>}
      {!diff.identical && diff.lines.length > 0 && (
        <pre className="code-block" tabIndex={0} aria-label={`Proposed change ${id}`}>
          <code>
            {diff.lines.map((line, index) => (
              <span key={index}>{`${DIFF_PREFIX[line.kind]}${line.text}\n`}</span>
            ))}
          </code>
        </pre>
      )}
    </>
  );
}
