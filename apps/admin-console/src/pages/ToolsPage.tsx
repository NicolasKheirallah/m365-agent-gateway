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
import { Braces24Regular, CheckmarkCircle24Regular, Play24Regular, Search24Regular } from '@fluentui/react-icons';
import {
  EmptyPanel,
  ErrorPanel,
  LoadingPanel,
  NoticeBar,
  PageIntro,
  PermissionChips,
  StatusBadge,
} from '../components/Feedback';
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

export function ToolsPage() {
  const tools = useAsync<ToolsResponse>((signal) => apiGet('/api/admin/tools', signal), []);
  useRefreshEvent(tools.reload);
  const [search, setSearch] = useState('');
  const [riskFilter, setRiskFilter] = useState('all');
  const [operationFilter, setOperationFilter] = useState('all');
  const [selectedName, setSelectedName] = useState('');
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
      if (!query) return true;
      return `${tool.name} ${tool.title} ${tool.description} ${tool.requiredDelegatedPermissions.join(' ')} ${tool.requiredApplicationPermissions.join(' ')}`
        .toLowerCase()
        .includes(query);
    });
  }, [allTools, operationFilter, riskFilter, search]);

  const chooseTool = (tool: ToolView) => {
    if (tool.name === selectedName) return;
    applyToolSelection(tool);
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
      <PageIntro
        id="tools-heading"
        title="Reviewed tool contracts"
        description={`Explore the ${allTools.length || 11} reviewed Microsoft 365 capabilities exposed over MCP. Each contract pins its schemas, scopes, authentication modes, risk, sensitivity, and approval rule.`}
        actions={
          <Button appearance="secondary" icon={<Play24Regular />} onClick={() => selected && chooseTool(selected)} disabled={!selected}>
            Schema validation never executes a tool
          </Button>
        }
      />
      <NoticeBar intent="info" title="Static catalog · no live validation claim">
        Tool input and output schemas are enforced by the gateway, and arbitrary Graph requests are not exposed. Argument validation below uses the real input schema only; it does not execute the tool, evaluate policy, acquire a token, or verify a live Microsoft 365 response.
      </NoticeBar>
      {tools.error && tools.data && <ErrorPanel title="Refresh failed — showing the last loaded catalog" message={tools.error} onRetry={tools.reload} />}
      {tools.loading && !tools.data && <LoadingPanel label="Loading tool catalog…" />}
      {tools.error && !tools.data && <ErrorPanel message={tools.error} onRetry={tools.reload} />}

      {tools.data && (
        <div className="master-detail tools-layout">
          <section className="panel master-panel" aria-labelledby="tool-list-heading">
            <div className="master-head">
              <div>
                <h3 id="tool-list-heading" className="panel-title">
                  Tool catalog
                </h3>
                <p className="panel-subtitle">
                  v{tools.data.catalogVersion} · {filtered.length} of {tools.data.tools.length} shown
                </p>
              </div>
            </div>
            <div className="master-filters">
              <Input
                value={search}
                onChange={(_, data) => setSearch(data.value)}
                placeholder="Search tools or permissions…"
                aria-label="Search tools"
                contentBefore={<Search24Regular aria-hidden="true" />}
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
              <EmptyPanel title="No tools match" description="Clear the search or filters to see the full reviewed catalog." />
            ) : (
              <ul className="tool-list" aria-label="Reviewed tools">
                {filtered.map((tool) => (
                  <li key={tool.name}>
                    <button
                      type="button"
                      className={`tool-list-item ${tool.name === selectedName ? 'selected' : ''}`}
                      aria-pressed={tool.name === selectedName}
                      onClick={() => chooseTool(tool)}
                    >
                      <span className="tool-list-copy">
                        <strong>{tool.title}</strong>
                        <code>{tool.name}</code>
                        <span className="tool-list-badges">
                          <Badge appearance="tint" color={tool.operation === 'write' ? 'warning' : 'informative'}>
                            {sentenceCase(tool.operation)}
                          </Badge>
                          <Badge appearance="tint" color={riskTone(tool.risk)}>
                            {sentenceCase(tool.risk)} risk
                          </Badge>
                          {tool.requiresApproval && (
                            <Badge appearance="outline" color="important">
                              Approval required
                            </Badge>
                          )}
                        </span>
                      </span>
                    </button>
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section className="panel detail-panel" aria-labelledby="tool-detail-heading">
            {!selected ? (
              <EmptyPanel title="Select a tool" description="Choose a reviewed capability from the catalog to inspect its contract." />
            ) : (
              <>
                <div className="detail-head">
                  <div>
                    <p className="eyebrow">Reviewed capability · v{selected.version}</p>
                    <h3 id="tool-detail-heading" className="detail-title">
                      {selected.title}
                    </h3>
                    <code className="detail-tool-name">{selected.name}</code>
                  </div>
                  <div className="badge-cluster">
                    <Badge appearance="tint" color={selected.operation === 'write' ? 'warning' : 'informative'}>
                      {sentenceCase(selected.operation)}
                    </Badge>
                    <Badge appearance="tint" color={riskTone(selected.risk)}>
                      {sentenceCase(selected.risk)} risk
                    </Badge>
                    <StatusBadge value={selected.liveValidated ? 'live' : 'unverified'} label={selected.liveValidated ? 'Live validated' : 'Live unvalidated'} tone={selected.liveValidated ? 'success' : 'warning'} />
                  </div>
                </div>
                <p className="detail-description">{selected.description}</p>

                <div className="contract-facts">
                  <div>
                    <span className="fact-label">Operation</span>
                    <span className="fact-value">{selected.operation === 'write' ? 'Write · side effects' : 'Read only'}</span>
                  </div>
                  <div>
                    <span className="fact-label">Data sensitivity</span>
                    <span className="fact-value">{sensitivityLabel(selected.dataSensitivity)}</span>
                  </div>
                  <div>
                    <span className="fact-label">Human approval</span>
                    <span className="fact-value">{selected.requiresApproval ? 'Required every execution' : 'Not required'}</span>
                  </div>
                  <div>
                    <span className="fact-label">Rate-limit category</span>
                    <span className="fact-value">
                      <code>{selected.rateLimitCategory}</code>
                    </span>
                  </div>
                  <div>
                    <span className="fact-label">Provider timeout</span>
                    <span className="fact-value">{selected.timeoutSeconds} seconds</span>
                  </div>
                  <div>
                    <span className="fact-label">Resource argument</span>
                    <span className="fact-value">{selected.resourceArgument ? <code>{selected.resourceArgument}</code> : 'None'}</span>
                  </div>
                </div>

                {selected.operation === 'write' && (
                  <NoticeBar intent="warning" title="Approval binds the exact call">
                    Every execution requires a human decision. After approval, the gateway re-validates the agent, policy version, tool version, identity, and canonical argument hash before consuming the approval once.
                  </NoticeBar>
                )}

                <div className="detail-section">
                  <h4 className="detail-section-title">Supported authentication modes</h4>
                  <div className="badge-cluster">
                    {selected.supportedAuthenticationModes.map((mode) => (
                      <Badge key={mode} appearance="outline" color={mode === 'mockDelegated' ? 'informative' : mode === 'workIqDelegated' ? 'warning' : 'brand'}>
                        {authModeLabel(mode)}
                      </Badge>
                    ))}
                  </div>
                </div>

                <div className="detail-section">
                  <h4 className="detail-section-title">Required Microsoft Graph permissions</h4>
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
                </div>

                <div className="detail-section">
                  <h4 className="detail-section-title">Input schema</h4>
                  <pre className="code-block" tabIndex={0} aria-label={`${selected.title} input schema`}>
                    <code>{pretty(selected.inputSchema)}</code>
                  </pre>
                </div>

                <details className="detail-section schema-details">
                  <summary className="detail-section-title">Output schema</summary>
                  <pre className="code-block" tabIndex={0} aria-label={`${selected.title} output schema`}>
                    <code>{selected.outputSchema ? pretty(selected.outputSchema) : 'No structured output schema declared.'}</code>
                  </pre>
                </details>

                <div className="detail-section validate-section">
                  <div className="validate-head">
                    <div>
                      <h4 className="detail-section-title" id="validate-heading">
                        Validate arguments against the input schema
                      </h4>
                      <p className="field-help">Runs JSON Schema validation only. No tool, policy engine, token provider, or provider implementation is called.</p>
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
                    rows={10}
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
              </>
            )}
          </section>
        </div>
      )}
    </section>
  );
}
