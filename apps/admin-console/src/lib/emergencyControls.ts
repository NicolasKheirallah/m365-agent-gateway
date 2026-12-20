import type { GatewayControlsView } from './types';

// Role names as the gateway issues them in GET /api/admin/session and the Entra role mapping.
export const ADMINISTRATOR_ROLE = 'Gateway.Administrator';
export const AUDITOR_ROLE = 'Gateway.Auditor';

/** The editable part of the controls. Save requests send this plus the version that was read. */
export interface ControlsDraft {
  frozen: boolean;
  readOnly: boolean;
  disabledTools: string[];
}

/** GET /api/admin/controls is allowed for Administrator and Auditor only. */
export function canReadEmergencyControls(role?: string | null): boolean {
  return role === ADMINISTRATOR_ROLE || role === AUDITOR_ROLE;
}

/** PUT /api/admin/controls is Administrator only. */
export function canChangeEmergencyControls(role?: string | null): boolean {
  return role === ADMINISTRATOR_ROLE;
}

export function draftFrom(view: GatewayControlsView): ControlsDraft {
  return { frozen: view.frozen, readOnly: view.readOnly, disabledTools: sortedNames(view.disabledTools) };
}

export function isDraftDirty(view: GatewayControlsView, draft: ControlsDraft): boolean {
  return (
    view.frozen !== draft.frozen ||
    view.readOnly !== draft.readOnly ||
    sortedNames(view.disabledTools).join('\n') !== sortedNames(draft.disabledTools).join('\n')
  );
}

export function toSaveRequest(draft: ControlsDraft, expectedVersion: number) {
  return {
    frozen: draft.frozen,
    readOnly: draft.readOnly,
    disabledTools: sortedNames(draft.disabledTools),
    expectedVersion,
  };
}

/** Short statements for the banner. Empty when no control is active. */
export function activeControlSummary(view: GatewayControlsView): string[] {
  const lines: string[] = [];
  if (view.frozen) lines.push('Gateway frozen: agents see no tools and every tool call is refused.');
  if (view.readOnly) lines.push('Read-only mode: agents cannot run write tools.');
  const disabled = view.disabledTools.length;
  if (disabled > 0) lines.push(`${disabled} ${disabled === 1 ? 'tool is' : 'tools are'} disabled for agents.`);
  return lines;
}

export function describeChanges(view: GatewayControlsView, draft: ControlsDraft): string[] {
  const lines: string[] = [];
  if (view.frozen !== draft.frozen) lines.push(`Gateway freeze: ${onOff(view.frozen)} → ${onOff(draft.frozen)}`);
  if (view.readOnly !== draft.readOnly) lines.push(`Read-only mode: ${onOff(view.readOnly)} → ${onOff(draft.readOnly)}`);
  const disable = draft.disabledTools.filter((name) => !view.disabledTools.includes(name));
  const enable = view.disabledTools.filter((name) => !draft.disabledTools.includes(name));
  if (disable.length > 0) lines.push(`Disable for agents: ${disable.join(', ')}`);
  if (enable.length > 0) lines.push(`Enable for agents again: ${enable.join(', ')}`);
  return lines;
}

/** What agents experience once the draft is saved. Mirrors the gateway enforcement order. */
export function describeEffects(draft: ControlsDraft): string[] {
  if (draft.frozen) {
    const lines = ['Every agent tool call is refused and agents see no tools. Approved writes that have not run yet are refused and stay unconsumed.'];
    if (draft.readOnly || draft.disabledTools.length > 0) {
      lines.push('The read-only and disabled-tool settings are kept and apply again when the freeze is lifted.');
    }
    return lines;
  }
  const lines: string[] = [];
  if (draft.readOnly) lines.push('Write tools are hidden from agents and refused if called. Read tools keep working.');
  if (draft.disabledTools.length > 0) {
    const verb = draft.disabledTools.length === 1 ? 'is' : 'are';
    lines.push(`${draft.disabledTools.join(', ')} ${verb} hidden from agents and refused if called. Other tools keep working.`);
  }
  if (lines.length === 0) lines.push('No emergency restriction applies. Each agent keeps its own policy.');
  return lines;
}

function onOff(value: boolean): string {
  return value ? 'On' : 'Off';
}

function sortedNames(names: readonly string[]): string[] {
  return [...names].sort();
}
