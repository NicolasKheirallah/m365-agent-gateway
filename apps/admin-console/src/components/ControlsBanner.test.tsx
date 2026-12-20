import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { describe, expect, it } from 'vitest';
import { ControlsBanner } from './ControlsBanner';
import type { GatewayControlsView } from '../lib/types';

function controlsView(overrides: Partial<GatewayControlsView> = {}): GatewayControlsView {
  return { frozen: false, readOnly: false, disabledTools: [], version: 1, tools: [], ...overrides };
}

function banner(controls?: GatewayControlsView) {
  return (
    <FluentProvider theme={webLightTheme}>
      <MemoryRouter>
        <ControlsBanner controls={controls} />
      </MemoryRouter>
    </FluentProvider>
  );
}

describe('ControlsBanner', () => {
  it('stays silent while no control is active, with its status region still mounted', () => {
    const { container } = render(banner(controlsView()));
    expect(screen.queryByRole('note')).toBeNull();
    expect(container.querySelector('[role="status"]')).not.toBeNull();
  });

  it('announces an active freeze and links to the controls screen', () => {
    render(banner(controlsView({ frozen: true })));
    const note = screen.getByRole('note', { name: 'Emergency controls are active' });
    expect(note.textContent).toContain('Gateway frozen');
    expect(screen.getByRole('status')).toContainElement(note);
    expect(screen.getByRole('link', { name: 'Review emergency controls' }).getAttribute('href')).toBe('/controls');
  });

  it('updates inside the same live region when the active controls change', () => {
    const { container, rerender } = render(banner(controlsView()));
    const region = container.querySelector('[role="status"]');

    rerender(banner(controlsView({ readOnly: true, disabledTools: ['m365_send_email'] })));
    expect(container.querySelector('[role="status"]')).toBe(region);
    const note = screen.getByRole('note', { name: 'Emergency controls are active' });
    expect(note.textContent).toContain('Read-only mode: agents cannot run write tools.');
    expect(note.textContent).toContain('1 tool is disabled for agents.');

    rerender(banner(controlsView()));
    expect(screen.queryByRole('note')).toBeNull();
  });
});
