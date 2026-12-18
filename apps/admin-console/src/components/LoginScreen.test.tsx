import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { describe, expect, it, vi } from 'vitest';
import { LoginScreen } from './LoginScreen';

function renderLogin(overrides: Partial<React.ComponentProps<typeof LoginScreen>> = {}) {
  const props: React.ComponentProps<typeof LoginScreen> = {
    onConnect: vi.fn().mockResolvedValue(undefined),
    connecting: false,
    error: undefined,
    theme: 'light',
    onToggleTheme: vi.fn(),
    ...overrides,
  };
  render(
    <FluentProvider theme={webLightTheme}>
      <LoginScreen {...props} />
    </FluentProvider>,
  );
  return props;
}

describe('LoginScreen', () => {
  it('renders an accessible sign-in form with a disabled submit until a credential is entered', async () => {
    const user = userEvent.setup();
    const props = renderLogin();
    const credential = screen.getByLabelText('Administrator credential');
    const submit = screen.getByRole('button', { name: 'Connect to gateway' });
    expect(submit).toBeDisabled();
    expect(credential).toHaveAttribute('type', 'password');
    expect(credential).toHaveAccessibleDescription(/bootstrap key/i);

    await user.type(credential, '  m365adm_test-key  ');
    expect(submit).toBeEnabled();
    await user.click(submit);
    expect(props.onConnect).toHaveBeenCalledWith('m365adm_test-key');
  });

  it('shows an authentication error and exposes the theme control', async () => {
    const user = userEvent.setup();
    const props = renderLogin({ error: 'Authentication is required.' });
    expect(screen.getByText('Authentication is required.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Switch to dark theme' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Switch to dark theme' }));
    expect(props.onToggleTheme).toHaveBeenCalledTimes(1);
  });

  it('disables inputs while connecting and never embeds a credential value', () => {
    renderLogin({ connecting: true });
    expect(screen.getByLabelText('Administrator credential')).toBeDisabled();
    expect(screen.getByRole('button', { name: /Verifying credential/ })).toBeDisabled();
    expect(document.querySelector('input')?.value).toBe('');
    expect(document.body.textContent).not.toContain('m365adm_');
  });
});
