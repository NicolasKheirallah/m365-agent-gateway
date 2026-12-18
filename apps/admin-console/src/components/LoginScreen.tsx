import { useState, type FormEvent } from 'react';
import { Button, Input, MessageBar, MessageBarBody, Spinner } from '@fluentui/react-components';
import { WeatherMoon24Regular, WeatherSunny24Regular } from '@fluentui/react-icons';
import type { ThemeMode } from '../App';

interface LoginScreenProps {
  onConnect: (key: string) => Promise<void>;
  connecting: boolean;
  error?: string;
  theme: ThemeMode;
  onToggleTheme: () => void;
}

export function LoginScreen({ onConnect, connecting, error, theme, onToggleTheme }: LoginScreenProps) {
  const [key, setKey] = useState('');

  const submit = (event: FormEvent) => {
    event.preventDefault();
    const trimmed = key.trim();
    if (trimmed) void onConnect(trimmed);
  };

  return (
    <div className="login-page" data-theme={theme}>
      <button
        type="button"
        className="icon-button login-theme-toggle"
        onClick={onToggleTheme}
        aria-label={theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'}
        title={theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'}
      >
        {theme === 'light' ? <WeatherMoon24Regular /> : <WeatherSunny24Regular />}
      </button>
      <main className="login-card">
        <div className="login-brand">
          <span className="brand-mark brand-mark-large" aria-hidden="true">
            <span />
            <span />
            <span />
            <span />
          </span>
          <div>
            <p className="eyebrow">Microsoft 365 Agent Gateway</p>
            <h1>Administration console</h1>
          </div>
        </div>
        <p className="login-lede">
          Review connected agents, govern Microsoft 365 tools, and approve sensitive actions from one self-hosted control plane.
        </p>
        <form onSubmit={submit} className="login-form" aria-describedby="login-help">
          <label className="field-label" htmlFor="admin-key">
            Administrator credential
          </label>
          <Input
            id="admin-key"
            type="password"
            autoComplete="off"
            spellCheck={false}
            autoFocus
            value={key}
            onChange={(_, data) => setKey(data.value)}
            placeholder="m365adm_…"
            aria-describedby="login-help"
            disabled={connecting}
            size="large"
            className="login-input"
          />
          <p id="login-help" className="field-help">
            Use the bootstrap key from <code>data/dev-admin-key</code> for local development, or an Entra access token carrying the gateway administrator role. The credential stays in this browser tab.
          </p>
          {error && (
            <MessageBar intent="error" layout="multiline">
              <MessageBarBody>{error}</MessageBarBody>
            </MessageBar>
          )}
          <Button appearance="primary" type="submit" disabled={connecting || !key.trim()} icon={connecting ? <Spinner size="tiny" /> : undefined} className="login-submit">
            {connecting ? 'Verifying credential…' : 'Connect to gateway'}
          </Button>
        </form>
        <div className="login-foot">
          <span>Local-first</span>
          <span aria-hidden="true">·</span>
          <span>Deny by default</span>
          <span aria-hidden="true">·</span>
          <span>Audited</span>
        </div>
      </main>
      <footer className="login-footer">
        <span>Open-source gateway preview</span>
        <span className="version-chip">v0.1.0-alpha</span>
      </footer>
    </div>
  );
}
