import { useState } from 'react';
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
  MessageBar,
  MessageBarBody,
  Switch,
} from '@fluentui/react-components';
import { ErrorPanel, LoadingPanel, NoticeBar, PageHeader, PermissionChips } from '../components/Feedback';
import { ContextBar } from '../components/Primitives';
import { ApiError, apiGet, apiPut, errorMessage } from '../lib/api';
import {
  describeChanges,
  describeEffects,
  draftFrom,
  isDraftDirty,
  toSaveRequest,
  type ControlsDraft,
} from '../lib/emergencyControls';
import { formatDateTime } from '../lib/format';
import { useAsync } from '../lib/hooks';
import type { GatewayControlsView } from '../lib/types';

interface Notice {
  intent: 'success' | 'warning';
  text: string;
}

const CONFLICT_MESSAGE =
  'Someone else changed the emergency controls while you were editing, so your changes were not saved. The latest state is loaded below. Review it and make your change again.';

export function ControlsPage({ canChange, onChanged }: { canChange: boolean; onChanged: (view: GatewayControlsView) => void }) {
  const controls = useAsync<GatewayControlsView>((signal) => apiGet<GatewayControlsView>('/api/admin/controls', signal), []);
  const [notice, setNotice] = useState<Notice | undefined>(undefined);

  const header = (
    <PageHeader
      id="controls-heading"
      title="Emergency controls"
      description="Freeze agent tool calls, switch agents to read-only, or disable individual tools. Changes apply to agent calls within about 2 seconds."
    />
  );

  if (controls.loading && !controls.data) {
    return (
      <section className="page" aria-labelledby="controls-heading">
        {header}
        <div className="panel">
          <LoadingPanel label="Loading emergency controls…" />
        </div>
      </section>
    );
  }
  if (controls.error && !controls.data) {
    return (
      <section className="page" aria-labelledby="controls-heading">
        {header}
        <ErrorPanel message={controls.error} onRetry={controls.reload} />
      </section>
    );
  }
  if (!controls.data) return null;
  const view = controls.data;

  return (
    <section className="page" aria-labelledby="controls-heading">
      {header}
      <div role="status" aria-live="polite">
        {notice && <NoticeBar intent={notice.intent}>{notice.text}</NoticeBar>}
      </div>
      {controls.error && (
        <ErrorPanel title="Refresh failed. Showing the last loaded state." message={controls.error} onRetry={controls.reload} />
      )}
      {!canChange && (
        <ContextBar label="Access level">Read-only view. Only administrators can change emergency controls.</ContextBar>
      )}
      {/* Remounting on a new version resets the draft to the server state, so no save can overwrite unseen changes. */}
      <ControlsEditor
        key={view.version}
        view={view}
        canChange={canChange}
        onSaved={(updated) => {
          onChanged(updated);
          setNotice({
            intent: 'success',
            text: `Emergency controls saved as version ${updated.version}. Agent calls follow the new state within about 2 seconds.`,
          });
          controls.reload();
        }}
        onConflict={() => {
          setNotice({ intent: 'warning', text: CONFLICT_MESSAGE });
          controls.reload();
        }}
      />
    </section>
  );
}

function ControlsEditor({
  view,
  canChange,
  onSaved,
  onConflict,
}: {
  view: GatewayControlsView;
  canChange: boolean;
  onSaved: (updated: GatewayControlsView) => void;
  onConflict: () => void;
}) {
  const [draft, setDraft] = useState<ControlsDraft>(() => draftFrom(view));
  const [confirming, setConfirming] = useState(false);
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | undefined>(undefined);
  const dirty = isDraftDirty(view, draft);

  const toggleTool = (name: string, checked: boolean) => {
    setDraft((current) => ({
      ...current,
      disabledTools: checked
        ? [...current.disabledTools, name]
        : current.disabledTools.filter((tool) => tool !== name),
    }));
  };

  const save = async () => {
    setSaving(true);
    setSaveError(undefined);
    try {
      const updated = await apiPut<GatewayControlsView>('/api/admin/controls', toSaveRequest(draft, view.version));
      setConfirming(false);
      onSaved(updated);
    } catch (error) {
      if (error instanceof ApiError && error.status === 409) {
        setConfirming(false);
        onConflict();
      } else {
        setSaveError(errorMessage(error));
      }
    } finally {
      setSaving(false);
    }
  };

  return (
    <>
      <div className="settings-grid">
        <section className="panel settings-card" aria-labelledby="controls-state-heading">
          <div className="panel-header">
            <div>
              <h2 id="controls-state-heading" className="panel-title">
                Current state
              </h2>
              <p className="panel-subtitle">Version {view.version}</p>
            </div>
          </div>
          <dl className="detail-list settings-list">
            <div>
              <dt>Gateway freeze</dt>
              <dd>
                <Badge appearance="tint" color={view.frozen ? 'danger' : 'subtle'}>
                  {view.frozen ? 'On' : 'Off'}
                </Badge>
              </dd>
            </div>
            <div>
              <dt>Read-only mode</dt>
              <dd>
                <Badge appearance="tint" color={view.readOnly ? 'warning' : 'subtle'}>
                  {view.readOnly ? 'On' : 'Off'}
                </Badge>
              </dd>
            </div>
            <div>
              <dt>Disabled tools</dt>
              <dd>{view.disabledTools.length > 0 ? <PermissionChips permissions={view.disabledTools} /> : <span className="muted">None</span>}</dd>
            </div>
            <div>
              <dt>Last changed</dt>
              <dd>{view.updatedAt ? `${formatDateTime(view.updatedAt)} by ${view.updatedBy ?? 'an unknown administrator'}` : 'Never changed'}</dd>
            </div>
          </dl>
        </section>

        <section className="panel settings-card" aria-labelledby="controls-edit-heading">
          <div className="panel-header">
            <div>
              <h2 id="controls-edit-heading" className="panel-title">
                {canChange ? 'Change controls' : 'Controls'}
              </h2>
              <p className="panel-subtitle">Each save is recorded in the audit log.</p>
            </div>
          </div>
          <div className="form-row">
            <Switch
              checked={draft.frozen}
              disabled={!canChange}
              onChange={(_, data) => setDraft((current) => ({ ...current, frozen: data.checked }))}
              label="Freeze gateway"
            />
            <span className="field-help">
              Refuses every agent tool call and hides all tools until the freeze is lifted. The admin console keeps working.
            </span>
          </div>
          <div className="form-row">
            <Switch
              checked={draft.readOnly}
              disabled={!canChange}
              onChange={(_, data) => setDraft((current) => ({ ...current, readOnly: data.checked }))}
              label="Read-only mode"
            />
            <span className="field-help">Hides write tools from agents and refuses write calls. Read tools keep working.</span>
          </div>
          <div className="form-row">
            <span className="field-label" id="disabled-tools-label">
              Disabled tools <span className="count-pill">{draft.disabledTools.length} selected</span>
            </span>
            <span className="field-help">Hides the selected tools from agents and refuses calls to them. Other tools keep working.</span>
            <div className="tools-check-grid" role="group" aria-labelledby="disabled-tools-label">
              {view.tools.map((tool) => (
                <Checkbox
                  key={tool.name}
                  className="tool-checkbox"
                  checked={draft.disabledTools.includes(tool.name)}
                  disabled={!canChange}
                  onChange={(_, data) => toggleTool(tool.name, Boolean(data.checked))}
                  label={
                    <span className="tool-check-copy">
                      <strong>{tool.title}</strong>
                      <small>
                        {tool.name} · {tool.operation === 'write' ? 'Write' : 'Read'}
                      </small>
                    </span>
                  }
                />
              ))}
            </div>
          </div>
          {canChange && (
            <div className="save-actions">
              <Button appearance="primary" disabled={!dirty || saving} onClick={() => setConfirming(true)}>
                Review changes…
              </Button>
              <Button appearance="secondary" disabled={!dirty || saving} onClick={() => setDraft(draftFrom(view))}>
                Discard changes
              </Button>
            </div>
          )}
        </section>
      </div>

      <Dialog open={confirming} onOpenChange={(_, data) => !data.open && !saving && setConfirming(false)}>
        <DialogSurface className="form-dialog confirm-dialog" aria-label="Confirm emergency controls">
          <DialogBody>
            <DialogTitle>Save emergency controls?</DialogTitle>
            <DialogContent>
              <p className="dialog-lede">
                These controls apply to agent calls only. The admin console and approval decisions are not restricted by them. The change reaches agent calls within about 2 seconds and is recorded in the audit log under your administrator ID.
              </p>
              <dl className="decision-recap">
                <div>
                  <dt>Changes</dt>
                  <dd>
                    <ul className="plain-list">
                      {describeChanges(view, draft).map((line) => (
                        <li key={line}>{line}</li>
                      ))}
                    </ul>
                  </dd>
                </div>
                <div>
                  <dt>Agents will</dt>
                  <dd>
                    <ul className="plain-list">
                      {describeEffects(draft).map((line) => (
                        <li key={line}>{line}</li>
                      ))}
                    </ul>
                  </dd>
                </div>
              </dl>
              {saveError && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody role="alert">{saveError}</MessageBarBody>
                </MessageBar>
              )}
            </DialogContent>
            <DialogActions>
              <Button appearance="secondary" onClick={() => setConfirming(false)} disabled={saving}>
                Cancel
              </Button>
              <Button appearance="primary" onClick={() => void save()} disabled={saving}>
                {saving ? 'Saving…' : 'Save changes'}
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </>
  );
}
