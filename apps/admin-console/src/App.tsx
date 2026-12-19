import { useCallback, useEffect, useState } from 'react';
import { FluentProvider } from '@fluentui/react-components';
import { BrowserRouter } from 'react-router-dom';
import { AUTH_EXPIRED_EVENT, apiGet, errorMessage, getAdminKey, setAdminKey } from './lib/api';
import type { SessionInfo } from './lib/types';
import { AppShell } from './components/AppShell';
import { LoginScreen } from './components/LoginScreen';
import { appThemes } from './theme';

export type ThemeMode = 'light' | 'dark';

const THEME_STORAGE = 'm365-admin-theme';

function initialTheme(): ThemeMode {
  try {
    const stored = localStorage.getItem(THEME_STORAGE);
    if (stored === 'light' || stored === 'dark') return stored;
  } catch {
    // Storage may be unavailable; system preference remains the fallback.
  }
  return typeof window.matchMedia === 'function' && window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

export function App() {
  const [theme, setTheme] = useState<ThemeMode>(initialTheme);
  const [hasAdminKey, setHasAdminKey] = useState(() => Boolean(getAdminKey()));
  const [session, setSession] = useState<SessionInfo | null>(null);
  const [sessionError, setSessionError] = useState<string | undefined>(undefined);
  const [authNotice, setAuthNotice] = useState<string | undefined>(undefined);
  const [connecting, setConnecting] = useState(false);

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    document.documentElement.style.colorScheme = theme;
    try {
      localStorage.setItem(THEME_STORAGE, theme);
    } catch {
      // Preference persistence is best effort.
    }
  }, [theme]);

  useEffect(() => {
    const onExpired = () => {
      setAdminKey('');
      setHasAdminKey(false);
      setSession(null);
      setAuthNotice('Your administrator session is no longer valid. Sign in again to continue.');
    };
    window.addEventListener(AUTH_EXPIRED_EVENT, onExpired);
    return () => window.removeEventListener(AUTH_EXPIRED_EVENT, onExpired);
  }, []);

  useEffect(() => {
    if (!hasAdminKey || session) return;
    let active = true;
    setSessionError(undefined);
    apiGet<SessionInfo>('/api/admin/session')
      .then((value) => {
        if (active) setSession(value);
      })
      .catch((error: unknown) => {
        if (active) setSessionError(errorMessage(error));
      });
    return () => {
      active = false;
    };
  }, [hasAdminKey, session]);

  const connect = useCallback(async (key: string) => {
    setConnecting(true);
    setSessionError(undefined);
    setAuthNotice(undefined);
    setAdminKey(key);
    try {
      const value = await apiGet<SessionInfo>('/api/admin/session');
      setSession(value);
      setHasAdminKey(true);
    } catch (error) {
      setAdminKey('');
      setSession(null);
      setSessionError(errorMessage(error));
    } finally {
      setConnecting(false);
    }
  }, []);

  const signOut = useCallback(() => {
    setAdminKey('');
    setSession(null);
    setHasAdminKey(false);
    setSessionError(undefined);
    setAuthNotice(undefined);
  }, []);

  const toggleTheme = useCallback(() => setTheme((value) => (value === 'light' ? 'dark' : 'light')), []);
  const activeTheme = appThemes[theme];

  return (
    <FluentProvider theme={activeTheme} className="fluent-root">
      {hasAdminKey ? (
        <BrowserRouter basename="/admin">
          <AppShell
            session={session}
            theme={theme}
            onToggleTheme={toggleTheme}
            onSignOut={signOut}
            sessionError={sessionError}
          />
        </BrowserRouter>
      ) : (
        <LoginScreen
          onConnect={connect}
          connecting={connecting}
          error={sessionError ?? authNotice}
          theme={theme}
          onToggleTheme={toggleTheme}
        />
      )}
    </FluentProvider>
  );
}
