import { useState, type FormEvent } from 'react';
import { Button, Input, MessageBar, MessageBarBody, Spinner } from '@fluentui/react-components';
import { ArrowRight16Regular, LockClosed24Regular, WeatherMoon24Regular, WeatherSunny24Regular } from '@fluentui/react-icons';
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
      <header className="login-topbar">
        <div className="brand-lockup">
          <span className="brand-mark" aria-hidden="true">
            <span />
            <span />
            <span />
            <span />
          </span>
          <span className="brand-lockup-copy">
            <strong>Agent Gateway</strong>
            <span>Microsoft 365</span>
          </span>
        </div>
        <Button
          appearance="subtle"
          icon={theme === 'light' ? <WeatherMoon24Regular /> : <WeatherSunny24Regular />}
          onClick={onToggleTheme}
          aria-label={theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'}
        >
          {theme === 'light' ? 'Dark theme' : 'Light theme'}
        </Button>
      </header>

      <main className="login-main">
        <section className="login-card" aria-labelledby="login-heading">
          <div className="login-brand">
            <span className="login-lock" aria-hidden="true">
              <LockClosed24Regular />
            </span>
            <div>
              <p className="eyebrow">Microsoft 365 Agent Gateway</p>
              <h1 id="login-heading">Administration console</h1>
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
              <MessageBar intent="error" layout="multiline" role="alert">
                <MessageBarBody>{error}</MessageBarBody>
              </MessageBar>
            )}
            <Button
              appearance="primary"
              type="submit"
              disabled={connecting || !key.trim()}
              icon={connecting ? <Spinner size="tiny" /> : <ArrowRight16Regular />}
              iconPosition="after"
              className="login-submit"
              size="large"
            >
              {connecting ? 'Verifying credential…' : 'Connect to gateway'}
            </Button>
          </form>
          <div className="login-assurances" aria-label="Console properties" style={{ display: 'flex', flexWrap: 'wrap', justifyContent: 'center', gap: 'var(--s2)' }}>
            <span>Local-first</span>
            <span>Deny by default</span>
            <span>Hash-chained audit</span>
          </div>
        </section>
      </main>

      <footer className="login-footer" style={{ display: 'flex', flexWrap: 'wrap', justifyContent: 'center', gap: 'var(--s2)', padding: 'var(--s4) var(--s3)', fontSize: 11, color: 'var(--f3)' }}>
        <span>Open-source gateway preview</span>
        <span aria-hidden="true">·</span>
        <span>v0.1.0-alpha</span>
      </footer>
    </div>
  );
}
