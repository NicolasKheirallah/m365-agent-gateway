import { useEffect, useMemo, useState } from 'react';
import {
  Badge,
  Button,
  Dropdown,
  Input,
  MessageBar,
  MessageBarBody,
  Option,
  Textarea,
} from '@fluentui/react-components';
import {
  Braces24Regular,
  CheckmarkCircle24Regular,
  Play24Regular,
  Search24Regular,
  Wrench24Regular,
} from '@fluentui/react-icons';
import {
  EmptyPanel,
  ErrorPanel,
  PageHeader,
  PermissionChips,
  StatusBadge,
} from '../components/Feedback';
import {
  AdminTabs,
  ContextBar,
  CopyButton,
  TableSkeleton,
  type AdminTabItem,
} from '../components/Primitives';
import { apiGet, apiPost, errorMessage } from '../lib/api';
import { authModeLabel, pretty, riskTone, sentenceCase, sensitivityLabel } from '../lib/format';
import { useAsync, useRefreshEvent } from '../lib/hooks';
import type { ToolView, ToolsResponse } from '../lib/types';

interface ToolValidationResponse {
  valid: boolean;
  error?: string | null;
  tool: string;
  executed: boolean;
}

type DetailTab = 'contract' | 'schemas' | 'test';

const DETAIL_TABS: readonly AdminTabItem<DetailTab>[] = [
  { value: 'contract', label: 'Contract' },
  { value: 'schemas', label: 'Schemas' },
  { value: 'test', label: 'Test arguments' },
];

function matchesToolQuery(tool: ToolView, query: string): boolean {
  if (!query) return true;
  return `${tool.name} ${tool.title} ${tool.description} ${tool.requiredDelegatedPermissions.join(' ')} ${tool.requiredApplicationPermissions.join(' ')}`
    .toLowerCase()
    .includes(query);
}

export function ToolsPage() {
  const tools = useAsync<ToolsResponse>((signal) => apiGet('/api/admin/tools', signal), []);
  useRefreshEvent(tools.reload);
  const [search, setSearch] = useState('');
  const [riskFilter, setRiskFilter] = useState('all');
  const [operationFilter, setOperationFilter] = useState('all');
  const [selectedName, setSelectedName] = useState('');
  const [detailTab, setDetailTab] = useState<DetailTab>('contract');
  const [argsText, setArgsText] = useState('{}');
  const [argsError, setArgsError] = useState<string | undefined>(undefined);
  const [validating, setValidating] = useState(false);
  const [validation, setValidation] = useState<ToolValidationResponse | null>(null);
  const [validationError, setValidationError] = useState<string | undefined>(undefined);

  const allTools = tools.data?.tools ?? [];
  const selected = useMemo(() => allTools.find((tool) => tool.name === selectedName), [allTools, selectedName]);

  const applyToolSelection = (tool: ToolView) => {
    setSelectedName(tool.name);
    setArgsText(tool.exampleArguments ? pretty(tool.exampleArguments) : '{}');
    setArgsError(undefined);
    setValidation(null);
    setValidationError(undefined);
  };

  useEffect(() => {
    if (allTools.length === 0) return;
    if (!selectedName || !allTools.some((tool) => tool.name === selectedName)) {
      const initial = allTools.find((tool) => tool.name === 'm365_user_profile') ?? allTools[0]!;
      setSelectedName(initial.name);
      setArgsText(initial.exampleArguments ? pretty(initial.exampleArguments) : '{}');
      setValidation(null);
      setValidationError(undefined);
    }
  }, [allTools, selectedName]);

  const filtered = useMemo(() => {
    const query = search.trim().toLowerCase();
    return allTools.filter((tool) => {
      if (riskFilter !== 'all' && tool.risk !== riskFilter) return false;
      if (operationFilter !== 'all' && tool.operation !== operationFilter) return false;
      return matchesToolQuery(tool, query);
    });
  }, [allTools, operationFilter, riskFilter, search]);

  const filtersActive = search.trim().length > 0 || riskFilter !== 'all' || operationFilter !== 'all';

  const clearFilters = () => {
    setSearch('');
    setRiskFilter('all');
    setOperationFilter('all');
  };

  const chooseTool = (tool: ToolView) => {
    if (tool.name === selectedName) return;
    applyToolSelection(tool);
    setDetailTab('contract');
  };

  const formatJson = () => {
    try {
      const parsed: unknown = JSON.parse(argsText);
      setArgsText(pretty(parsed));
      setArgsError(undefined);
    } catch (error) {
      setArgsError(error instanceof Error ? error.message : 'Invalid JSON.');
    }
  };

  const resetExample = () => {
    setArgsText(selected?.exampleArguments ? pretty(selected.exampleArguments) : '{}');
    setArgsError(undefined);
    setValidation(null);
    setValidationError(undefined);
  };

  const validate = async () => {
    if (!selected) return;
    setValidation(null);
    setValidationError(undefined);
    let parsed: unknown;
    try {
      parsed = JSON.parse(argsText);
    } catch (error) {
      setArgsError(error instanceof Error ? error.message : 'Arguments must be valid JSON.');
      return;
    }
    setArgsError(undefined);
    setValidating(true);
    try {
      const result = await apiPost<ToolValidationResponse>(`/api/admin/tools/${encodeURIComponent(selected.name)}/validate`, {
        arguments: parsed,
      });
      setValidation(result);
    } catch (error) {
      setValidationError(errorMessage(error));
    } finally {
      setValidating(false);
    }
  };

  return (
    <section className="page" aria-labelledby="tools-heading">
      <PageHeader
        id="tools-heading"
        title="Tools"
        description="Explore the reviewed Microsoft 365 capabilities exposed over MCP and validate arguments against their input schemas without executing a tool."
        meta={
          tools.data ? (
            <>
              <span>Catalog v{tools.data.catalogVersion}</span>
              <span aria-hidden="true">·</span>
              <span>{allTools.length} reviewed tools</span>
              <span aria-hidden="true">·</span>
              <span>{allTools.filter((tool) => tool.requiresApproval).length} write tool{allTools.filter((tool) => tool.requiresApproval).length === 1 ? '' : 's'} require approval</span>
            </>
          ) : undefined
        }
      />
      <ContextBar label="Validation boundary">
        <strong>Static catalog · no live validation claim.</strong> Tool schemas are enforced by the gateway and arbitrary Graph requests are not exposed. Argument validation below uses the real input schema only; it does not execute a tool, evaluate policy, acquire a token, or verify a live Microsoft 365 response.
      </ContextBar>
      {tools.error && tools.data && <ErrorPanel title="Refresh failed — showing the last loaded catalog" message={tools.error} onRetry={tools.reload} />}
      {tools.loading && !tools.data && (
        <div className="panel">
          <TableSkeleton label="Loading tool catalog…" rows={6} columns={3} />
        </div>
      )}
      {tools.error && !tools.data && <ErrorPanel message={tools.error} onRetry={tools.reload} />}

      {tools.data && (
        <div className="tool-explorer">
          <section className="panel tool-catalog" aria-labelledby="tool-list-heading">
            <div className="master-head">
              <div>
                <h2 id="tool-list-heading" className="panel-title">
                  Tool catalog
                </h2>
                <p className="panel-subtitle">
                  {filtered.length} of {allTools.length} shown
                </p>
              </div>
              {filtersActive && (
                <Button size="small" appearance="subtle" onClick={clearFilters}>
                  Clear
                </Button>
              )}
            </div>
            <div className="tool-catalog-filters">
              <Input
                value={search}
                onChange={(_, data) => setSearch(data.value)}
                placeholder="Search tools or permissions…"
                aria-label="Search tools"
                contentBefore={<Search24Regular aria-hidden="true" />}
                className="search-input"
              />
              <div className="filter-pair">
                <label className="inline-field" htmlFor="tool-operation-filter">
                  <span>Operation</span>
                  <Dropdown
                    id="tool-operation-filter"
                    value={operationFilter === 'all' ? 'All' : sentenceCase(operationFilter)}
                    selectedOptions={[operationFilter]}
                    onOptionSelect={(_, data) => setOperationFilter(data.optionValue ?? 'all')}
                  >
                    <Option value="all">All operations</Option>
                    <Option value="read">Read</Option>
                    <Option value="write">Write</Option>
                  </Dropdown>
                </label>
                <label className="inline-field" htmlFor="tool-risk-filter">
                  <span>Risk</span>
                  <Dropdown
                    id="tool-risk-filter"
                    value={riskFilter === 'all' ? 'All' : sentenceCase(riskFilter)}
                    selectedOptions={[riskFilter]}
                    onOptionSelect={(_, data) => setRiskFilter(data.optionValue ?? 'all')}
                  >
                    <Option value="all">All risk levels</Option>
                    <Option value="low">Low</Option>
                    <Option value="medium">Medium</Option>
                    <Option value="high">High</Option>
                    <Option value="critical">Critical</Option>
                  </Dropdown>
                </label>
              </div>
            </div>
            {filtered.length === 0 ? (
              <EmptyPanel
                compact
                title="No tools match"
                description="Clear the search or filters to see the full reviewed catalog."
                action={
                  <Button appearance="secondary" size="small" onClick={clearFilters}>
                    Clear filters
                  </Button>
                }
              />
            ) : (
              <ul className="tool-list" aria-label="Reviewed tools">
                {filtered.map((tool) => {
                  const active = tool.name === selectedName;
                  return (
                    <li key={tool.name}>
                      <button
                        type="button"
                        className={`selectable-item tool-list-item ${active ? 'selected' : ''}`}
                        aria-pressed={active}
                        onClick={() => chooseTool(tool)}
                      >
                        <span className="tool-list-copy">
                          <span className="tool-list-title">
                            <strong>{tool.title}</strong>
                            <Badge
                              appearance="tint"
                              size="small"
                              color={tool.operation === 'write' ? 'warning' : 'informative'}
                            >
                              {sentenceCase(tool.operation)}
                            </Badge>
                          </span>
                          <code>{tool.name}</code>
                          <span className="tool-list-meta">
                            <span>{sentenceCase(tool.risk)} risk</span>
                            <span aria-hidden="true">·</span>
                            <span>{sensitivityLabel(tool.dataSensitivity)} data</span>
                            {tool.requiresApproval && (
                              <>
                                <span aria-hidden="true">·</span>
                                <span className="tool-approval-note">Approval</span>
                              </>
                            )}
                          </span>
                        </span>
                      </button>
                    </li>
                  );
                })}
              </ul>
            )}
          </section>

          <section className="panel detail-panel tool-detail" aria-labelledby="tool-detail-heading">
            {!selected ? (
              <EmptyPanel
                icon={<Wrench24Regular />}
                title="Select a tool"
                description="Choose a reviewed capability from the catalog to inspect its contract, schemas, and validation sandbox."
              />
            ) : (
              <>
                <div className="tool-detail-head">
                  <div className="detail-title-group">
                    <span className={`tool-glyph ${selected.operation}`} aria-hidden="true">
                      <Wrench24Regular />
                    </span>
                    <div>
                      <p className="eyebrow">
                        Reviewed capability · v{selected.version} · {selected.provider}
                      </p>
                      <h2 id="tool-detail-heading" className="detail-title">
                        {selected.title}
                      </h2>
                      <div className="inline-code-row">
                        <code>{selected.name}</code>
                        <CopyButton value={selected.name} label="tool name" />
                      </div>
                    </div>
                  </div>
                  <div className="badge-cluster">
                    <Badge appearance="tint" color={selected.operation === 'write' ? 'warning' : 'informative'}>
                      {sentenceCase(selected.operation)}
                    </Badge>
                    <Badge appearance="tint" color={riskTone(selected.risk)}>
                      {sentenceCase(selected.risk)} risk
                    </Badge>
                    <StatusBadge
                      value={selected.liveValidated ? 'live' : 'unverified'}
                      label={selected.liveValidated ? 'Live validated' : 'Live unvalidated'}
                      tone={selected.liveValidated ? 'success' : 'warning'}
                    />
                  </div>
                </div>
                <p className="detail-description">{selected.description}</p>

                <AdminTabs
                  items={DETAIL_TABS}
                  value={detailTab}
                  onChange={setDetailTab}
                  ariaLabel="Tool details"
                  idPrefix="tool-detail"
                />

                {detailTab === 'contract' && (
                  <div
                    id="tool-detail-panel-contract"
                    role="tabpanel"
                    aria-labelledby="tool-detail-tab-contract"
                    className="tab-panel"
                  >
                    <dl className="fact-grid tool-facts">
                      <div>
                        <dt>Operation</dt>
                        <dd>{selected.operation === 'write' ? 'Write · side effects' : 'Read only'}</dd>
                      </div>
                      <div>
                        <dt>Data sensitivity</dt>
                        <dd>{sensitivityLabel(selected.dataSensitivity)}</dd>
                      </div>
                      <div>
                        <dt>Human approval</dt>
                        <dd>{selected.requiresApproval ? 'Required every execution' : 'Not required'}</dd>
                      </div>
                      <div>
                        <dt>Rate-limit category</dt>
                        <dd>
                          <code>{selected.rateLimitCategory}</code>
                        </dd>
                      </div>
                      <div>
                        <dt>Provider timeout</dt>
                        <dd>{selected.timeoutSeconds} seconds</dd>
                      </div>
                      <div>
                        <dt>Resource argument</dt>
                        <dd>{selected.resourceArgument ? <code>{selected.resourceArgument}</code> : 'None'}</dd>
                      </div>
                    </dl>

                    {selected.operation === 'write' && (
                      <ContextBar tone="warning" label="Approval binding">
                        <strong>Approval binds the exact call.</strong> Every execution requires a human decision. After approval, the gateway re-validates the agent, policy version, tool version, identity, and canonical argument hash before consuming the approval once.
                      </ContextBar>
                    )}

                    <section className="detail-section">
                      <h3 className="detail-section-title">Supported authentication modes</h3>
                      <div className="badge-cluster">
                        {selected.supportedAuthenticationModes.map((mode) => (
                          <Badge
                            key={mode}
                            appearance="outline"
                            color={mode === 'mockDelegated' ? 'informative' : mode === 'workIqDelegated' ? 'warning' : 'brand'}
                          >
                            {authModeLabel(mode)}
                          </Badge>
                        ))}
                      </div>
                    </section>

                    <section className="detail-section">
                      <h3 className="detail-section-title">Required Microsoft Graph permissions</h3>
                      <div className="permission-groups">
                        <div>
                          <span className="field-label">Delegated</span>
                          <PermissionChips permissions={selected.requiredDelegatedPermissions} />
                        </div>
                        <div>
                          <span className="field-label">Application</span>
                          <PermissionChips permissions={selected.requiredApplicationPermissions} />
                        </div>
                      </div>
                      <p className="field-help">
                        Permissions are least-privilege candidates from the reviewed contract. Live tenant consent is not configured or verified by this console.
                      </p>
                    </section>
                  </div>
                )}

                {detailTab === 'schemas' && (
                  <div
                    id="tool-detail-panel-schemas"
                    role="tabpanel"
                    aria-labelledby="tool-detail-tab-schemas"
                    className="tab-panel schema-stack"
                  >
                    <section className="code-frame">
                      <div className="code-frame-head">
                        <div>
                          <h3 className="detail-section-title">Input schema</h3>
                          <p className="field-help">JSON Schema used by the gateway to validate tool arguments.</p>
                        </div>
                        <CopyButton value={pretty(selected.inputSchema)} label="input schema" iconOnly={false} copyLabel="Copy JSON" />
                      </div>
                      <pre className="code-block" tabIndex={0} aria-label={`${selected.title} input schema`}>
                        <code>{pretty(selected.inputSchema)}</code>
                      </pre>
                    </section>
                    <section className="code-frame">
                      <div className="code-frame-head">
                        <div>
                          <h3 className="detail-section-title">Output schema</h3>
                          <p className="field-help">Declared result envelope used by MCP clients. Tool output is not executed here.</p>
                        </div>
                        {selected.outputSchema && (
                          <CopyButton value={pretty(selected.outputSchema)} label="output schema" iconOnly={false} copyLabel="Copy JSON" />
                        )}
                      </div>
                      <pre className="code-block" tabIndex={0} aria-label={`${selected.title} output schema`}>
                        <code>{selected.outputSchema ? pretty(selected.outputSchema) : 'No structured output schema declared.'}</code>
                      </pre>
                    </section>
                  </div>
                )}

                {detailTab === 'test' && (
                  <div
                    id="tool-detail-panel-test"
                    role="tabpanel"
                    aria-labelledby="tool-detail-tab-test"
                    className="tab-panel validate-section"
                  >
                    <ContextBar label="Validation scope" icon={<Play24Regular />}>
                      <strong>Schema validation only.</strong> No tool is executed. No policy engine, token provider, or provider implementation is called, and no approval or audit event is created.
                    </ContextBar>
                    <div className="validate-head">
                      <div>
                        <h3 className="detail-section-title" id="validate-heading">
                          Validate arguments against the input schema
                        </h3>
                        <p className="field-help">Use a JSON object to test required properties, formats, and nested constraints.</p>
                      </div>
                      <div className="button-row">
                        <Button size="small" icon={<Braces24Regular />} onClick={formatJson}>
                          Format JSON
                        </Button>
                        <Button size="small" onClick={resetExample}>
                          Load example
                        </Button>
                      </div>
                    </div>
                    <label className="field-label" htmlFor="tool-args">
                      Example arguments (editable JSON)
                    </label>
                    <Textarea
                      id="tool-args"
                      value={argsText}
                      onChange={(_, data) => {
                        setArgsText(data.value);
                        setValidation(null);
                        setValidationError(undefined);
                      }}
                      rows={12}
                      resize="vertical"
                      className="mono-input"
                      spellCheck={false}
                      aria-describedby="tool-args-help"
                    />
                    <span id="tool-args-help" className="field-help">
                      Schema errors report the failing property path and rule, not secret values. {argsError ? `JSON syntax error: ${argsError}` : ''}
                    </span>
                    <div className="validate-actions">
                      <Button appearance="primary" icon={<CheckmarkCircle24Regular />} onClick={validate} disabled={validating}>
                        {validating ? 'Validating…' : 'Validate arguments'}
                      </Button>
                    </div>
                    {validationError && (
                      <MessageBar intent="error" layout="multiline">
                        <MessageBarBody role="alert">{validationError}</MessageBarBody>
                      </MessageBar>
                    )}
                    {validation && (
                      <MessageBar intent={validation.valid ? 'success' : 'error'} layout="multiline" role="status">
                        <MessageBarBody>
                          <strong>{validation.valid ? 'Valid input for this schema.' : 'Invalid input for this schema.'}</strong>{' '}
                          {validation.valid
                            ? 'No tool was executed. No policy decision was made and no token was requested.'
                            : validation.error ?? 'The arguments do not satisfy the reviewed input schema.'}
                        </MessageBarBody>
                      </MessageBar>
                    )}
                  </div>
                )}
              </>
            )}
          </section>
        </div>
      )}
    </section>
  );
}
