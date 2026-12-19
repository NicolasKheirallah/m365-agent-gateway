import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Badge,
  Button,
  MessageBar,
  MessageBarBody,
  Tooltip,
} from '@fluentui/react-components';
import {
  ArrowClockwise24Regular,
  ArrowExit24Regular,
  Bot24Regular,
  Clock24Regular,
  Dismiss24Regular,
  DocumentText24Regular,
  Home24Regular,
  Navigation24Regular,
  PlugConnected24Regular,
  Pulse24Regular,
  Search24Regular,
  Settings24Regular,
  Shield24Regular,
  WeatherMoon24Regular,
  WeatherSunny24Regular,
  Wrench24Regular,
} from '@fluentui/react-icons';
import { NavLink, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import type { ThemeMode } from '../App';
import { apiGet } from '../lib/api';
import { dataModeLabel } from '../lib/format';
import { useAsync } from '../lib/hooks';
import type { Overview, SessionInfo } from '../lib/types';
import { LoadingPanel } from './Feedback';
import { CommandPalette, type PaletteCommand } from './CommandPalette';

const OverviewPage = lazy(() => import('../pages/OverviewPage').then((module) => ({ default: module.OverviewPage })));
const AgentsPage = lazy(() => import('../pages/AgentsPage').then((module) => ({ default: module.AgentsPage })));
const ConnectionsPage = lazy(() => import('../pages/ConnectionsPage').then((module) => ({ default: module.ConnectionsPage })));
const ToolsPage = lazy(() => import('../pages/ToolsPage').then((module) => ({ default: module.ToolsPage })));
const PoliciesPage = lazy(() => import('../pages/PoliciesPage').then((module) => ({ default: module.PoliciesPage })));
const ApprovalsPage = lazy(() => import('../pages/ApprovalsPage').then((module) => ({ default: module.ApprovalsPage })));
const ActivityPage = lazy(() => import('../pages/ActivityPage').then((module) => ({ default: module.ActivityPage })));
const SecurityPage = lazy(() => import('../pages/SecurityPage').then((module) => ({ default: module.SecurityPage })));
const DiagnosticsPage = lazy(() => import('../pages/DiagnosticsPage').then((module) => ({ default: module.DiagnosticsPage })));
const SettingsPage = lazy(() => import('../pages/SettingsPage').then((module) => ({ default: module.SettingsPage })));

interface AppShellProps {
  session: SessionInfo | null;
  theme: ThemeMode;
  onToggleTheme: () => void;
  onSignOut: () => void;
  sessionError?: string;
}

interface NavItem {
  path: string;
  label: string;
  description: string;
  icon: React.ReactNode;
  end?: boolean;
}

interface NavGroup {
  title: string;
  items: NavItem[];
}

const navGroups: NavGroup[] = [
  {
    title: 'Monitor',
    items: [
      { path: '/', label: 'Overview', description: 'Gateway health, request volume, and provider status.', icon: <Home24Regular />, end: true },
      { path: '/activity', label: 'Activity', description: 'Correlated audit events, policy decisions, and errors.', icon: <Pulse24Regular /> },
      { path: '/approvals', label: 'Approvals', description: 'Review exact pending writes before execution.', icon: <Clock24Regular /> },
    ],
  },
  {
    title: 'Manage',
    items: [
      { path: '/agents', label: 'Agents', description: 'Connected agents, tool assignments, and credentials.', icon: <Bot24Regular /> },
      { path: '/connections', label: 'Connections', description: 'Microsoft 365 tenants and explicit authentication modes.', icon: <PlugConnected24Regular /> },
      { path: '/tools', label: 'Tools', description: 'Reviewed tool contracts, risk, permissions, and schemas.', icon: <Wrench24Regular /> },
      { path: '/policies', label: 'Policies', description: 'Versioned deny-by-default policy documents and simulation.', icon: <DocumentText24Regular /> },
    ],
  },
  {
    title: 'Govern',
    items: [
      { path: '/security', label: 'Security', description: 'Permission exposure, audit integrity, and findings.', icon: <Shield24Regular /> },
      { path: '/diagnostics', label: 'Diagnostics', description: 'Runtime configuration and validation evidence.', icon: <Pulse24Regular /> },
      { path: '/settings', label: 'Settings', description: 'Read-only runtime settings and metering disclosure.', icon: <Settings24Regular /> },
    ],
  },
];

const allNavItems = navGroups.flatMap((group) => group.items);

export function AppShell({ session, theme, onToggleTheme, onSignOut, sessionError }: AppShellProps) {
  const location = useLocation();
  const navigate = useNavigate();
  const mainRef = useRef<HTMLElement>(null);
  const sidebarRef = useRef<HTMLElement>(null);
  const closeNavRef = useRef<HTMLButtonElement>(null);
  const mobileNavButtonRef = useRef<HTMLButtonElement>(null);
  const restoreNavFocus = useRef(false);
  const [isMobileNav, setIsMobileNav] = useState(() => window.matchMedia('(max-width: 980px)').matches);
  const [navOpen, setNavOpen] = useState(false);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [announcement, setAnnouncement] = useState('');
  const overview = useAsync<Overview>((signal) => apiGet<Overview>('/api/admin/overview', signal), [location.pathname]);

  const activeItem = useMemo(() => {
    const path = location.pathname === '/' ? '/' : `/${location.pathname.split('/').filter(Boolean)[0] ?? ''}`;
    return allNavItems.find((item) => (item.end ? path === item.path : path.startsWith(item.path))) ?? allNavItems[0]!;
  }, [location.pathname]);

  useEffect(() => {
    document.title = `${activeItem.label} · Microsoft 365 Agent Gateway`;
    mainRef.current?.focus({ preventScroll: true });
    restoreNavFocus.current = false;
    setNavOpen(false);
  }, [activeItem.label, location.pathname]);

  useEffect(() => {
    const media = window.matchMedia('(max-width: 980px)');
    const onChange = () => {
      setIsMobileNav(media.matches);
      if (!media.matches) {
        restoreNavFocus.current = false;
        setNavOpen(false);
      }
    };
    media.addEventListener('change', onChange);
    return () => media.removeEventListener('change', onChange);
  }, []);

  useEffect(() => {
    if (!isMobileNav || !navOpen) return undefined;
    closeNavRef.current?.focus();
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault();
        restoreNavFocus.current = true;
        setNavOpen(false);
        return;
      }
      if (event.key !== 'Tab') return;
      const sidebar = sidebarRef.current;
      if (!sidebar) return;
      const focusable = Array.from(sidebar.querySelectorAll<HTMLElement>('a[href], button:not([disabled])'));
      if (focusable.length === 0) return;
      const first = focusable[0]!;
      const last = focusable[focusable.length - 1]!;
      const active = document.activeElement;
      if (event.shiftKey && (active === first || !sidebar.contains(active))) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && (active === last || !sidebar.contains(active))) {
        event.preventDefault();
        first.focus();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [isMobileNav, navOpen]);

  useEffect(() => {
    if (navOpen || !restoreNavFocus.current) return;
    restoreNavFocus.current = false;
    if (isMobileNav) mobileNavButtonRef.current?.focus();
  }, [isMobileNav, navOpen]);

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === 'k') {
        event.preventDefault();
        setPaletteOpen((value) => !value);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  const refresh = useCallback(() => {
    overview.reload();
    window.dispatchEvent(new CustomEvent('m365-admin-refresh'));
    setAnnouncement('Requested fresh data from the gateway.');
  }, [overview]);

  const pendingApprovals = overview.data?.metrics.pendingApprovals ?? 0;
  const dataMode = overview.data?.dataMode;

  const commands = useMemo<PaletteCommand[]>(() => {
    const pageCommands: PaletteCommand[] = allNavItems.map((item) => ({
      id: `nav-${item.label.toLowerCase()}`,
      label: item.label,
      group: 'Go to',
      hint: item.description,
      icon: item.icon,
      run: () => navigate(item.path),
    }));
    return [
      ...pageCommands,
      {
        id: 'action-refresh',
        label: 'Refresh current data',
        group: 'Action',
        hint: 'Reload data from the gateway',
        icon: <ArrowClockwise24Regular />,
        run: refresh,
      },
      {
        id: 'action-theme',
        label: theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme',
        group: 'Action',
        icon: theme === 'light' ? <WeatherMoon24Regular /> : <WeatherSunny24Regular />,
        run: onToggleTheme,
      },
      {
        id: 'action-signout',
        label: 'Sign out',
        group: 'Action',
        hint: 'Clear the administrator credential from this tab',
        icon: <ArrowExit24Regular />,
        run: onSignOut,
      },
    ];
  }, [navigate, onSignOut, onToggleTheme, refresh, theme]);

  return (
    <div className="app-shell" data-theme={theme}>
      <a href="#main-content" className="skip-link">
        Skip to main content
      </a>
      <div
        className={`sidebar-scrim ${navOpen ? 'open' : ''}`}
        aria-hidden="true"
        onClick={() => {
          restoreNavFocus.current = true;
          setNavOpen(false);
        }}
      />
      <aside
        ref={sidebarRef}
        id="primary-navigation"
        className={`sidebar ${navOpen ? 'open' : ''}`}
        aria-label="Primary navigation"
        aria-hidden={isMobileNav && !navOpen ? true : undefined}
        inert={isMobileNav && !navOpen}
      >
        <div className="sidebar-brand">
          <span className="brand-mark" aria-hidden="true">
            <span />
            <span />
            <span />
            <span />
          </span>
          <div className="brand-copy">
            <strong>Agent Gateway</strong>
            <span>Microsoft 365 control plane</span>
          </div>
          <button
            ref={closeNavRef}
            type="button"
            className="icon-button sidebar-close"
            onClick={() => {
              restoreNavFocus.current = true;
              setNavOpen(false);
            }}
            aria-label="Close navigation"
          >
            <Dismiss24Regular />
          </button>
        </div>

        <nav className="sidebar-nav">
          {navGroups.map((group) => (
            <div className="nav-group" key={group.title}>
              <p className="nav-group-title">{group.title}</p>
              <ul>
                {group.items.map((item) => (
                  <li key={item.path}>
                    <NavLink
                      to={item.path}
                      end={item.end}
                      className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`}
                      onClick={() => {
                        restoreNavFocus.current = false;
                        setNavOpen(false);
                      }}
                    >
                      <span className="nav-link-icon" aria-hidden="true">
                        {item.icon}
                      </span>
                      <span>{item.label}</span>
                      {item.path === '/approvals' && pendingApprovals > 0 && (
                        <span className="nav-badge" aria-label={`${pendingApprovals} pending approvals`}>
                          {pendingApprovals > 99 ? '99+' : pendingApprovals}
                        </span>
                      )}
                    </NavLink>
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </nav>

        <div className="sidebar-footer">
          <div className="sidebar-mode">
            <span className={`status-dot ${dataMode === 'synthetic-demo' ? 'synthetic' : 'neutral'}`} aria-hidden="true" />
            <div>
              <strong>{dataMode ? dataModeLabel(dataMode) : 'Loading data mode…'}</strong>
              <span>{session ? `${session.environmentName} · ${session.deploymentMode}` : 'Session details loading'}</span>
            </div>
          </div>
          <p className="sidebar-version">Gateway {session?.version ?? '0.1.0-alpha'}</p>
        </div>
      </aside>

      <div className="app-frame" inert={isMobileNav && navOpen}>
        <header className="topbar">
          <div className="topbar-left">
            <button
              ref={mobileNavButtonRef}
              type="button"
              className="icon-button mobile-nav-button"
              onClick={() => {
                restoreNavFocus.current = false;
                setNavOpen(true);
              }}
              aria-label="Open navigation"
              aria-controls="primary-navigation"
              aria-expanded={navOpen}
            >
              <Navigation24Regular />
            </button>
            <div>
              <p className="topbar-crumb">Administration / {activeItem.label}</p>
              <h1 className="topbar-title">{activeItem.label}</h1>
            </div>
          </div>
          <div className="topbar-actions">
            {dataMode && (
              <Badge appearance="tint" color={dataMode.startsWith('synthetic') ? 'informative' : 'warning'} className="topbar-mode-badge">
                {dataMode.startsWith('synthetic') ? 'Synthetic demo' : dataMode.startsWith('mixed') ? 'Mixed data' : 'Live unverified'}
              </Badge>
            )}
            <Tooltip content={`Refresh data (${navigator.platform.includes('Mac') ? '⌘' : 'Ctrl+'}K opens commands)`} relationship="description">
              <button type="button" className="icon-button" onClick={refresh} aria-label="Refresh current data">
                <ArrowClockwise24Regular />
              </button>
            </Tooltip>
            <button
              type="button"
              className="command-trigger"
              onClick={() => setPaletteOpen(true)}
              aria-haspopup="dialog"
            >
              <Search24Regular aria-hidden="true" />
              <span>Search</span>
              <kbd>{navigator.platform.includes('Mac') ? '⌘K' : 'Ctrl K'}</kbd>
            </button>
            <Tooltip content={theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'} relationship="description">
              <button
                type="button"
                className="icon-button"
                onClick={onToggleTheme}
                aria-label={theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'}
              >
                {theme === 'light' ? <WeatherMoon24Regular /> : <WeatherSunny24Regular />}
              </button>
            </Tooltip>
            <div className="operator-chip" title={session?.adminId ?? 'Administrator'}>
              <span className="operator-avatar" aria-hidden="true">
                {(session?.adminId ?? 'A').slice(0, 1).toUpperCase()}
              </span>
              <span className="operator-copy">
                <strong>{session?.adminId ?? 'Administrator'}</strong>
                <small>{session?.authType === 'bootstrap-key' ? 'Bootstrap administrator' : 'Entra administrator'}</small>
              </span>
            </div>
            <Tooltip content="Sign out" relationship="description">
              <button type="button" className="icon-button" onClick={onSignOut} aria-label="Sign out">
                <ArrowExit24Regular />
              </button>
            </Tooltip>
          </div>
        </header>

        {sessionError && (
          <div className="content-alert">
            <MessageBar intent="warning">
              <MessageBarBody>{sessionError}</MessageBarBody>
            </MessageBar>
          </div>
        )}
        {announcement && (
          <div className="sr-only" role="status" aria-live="polite">
            {announcement}
          </div>
        )}

        <main id="main-content" ref={mainRef} tabIndex={-1} className="content">
          <Suspense fallback={<div className="panel"><LoadingPanel label="Loading administration view…" /></div>}>
            <Routes>
              <Route path="/" element={<OverviewPage />} />
              <Route path="/agents" element={<AgentsPage />} />
              <Route path="/connections" element={<ConnectionsPage />} />
              <Route path="/tools" element={<ToolsPage />} />
              <Route path="/policies" element={<PoliciesPage />} />
              <Route path="/approvals" element={<ApprovalsPage />} />
              <Route path="/activity" element={<ActivityPage />} />
              <Route path="/security" element={<SecurityPage />} />
              <Route path="/diagnostics" element={<DiagnosticsPage />} />
              <Route path="/settings" element={<SettingsPage theme={theme} onToggleTheme={onToggleTheme} />} />
              <Route path="*" element={<NotFoundPage />} />
            </Routes>
          </Suspense>
        </main>
      </div>
      <CommandPalette open={paletteOpen} onOpenChange={setPaletteOpen} commands={commands} />
    </div>
  );
}

function NotFoundPage() {
  const navigate = useNavigate();
  return (
    <section className="page">
      <div className="empty-state">
        <strong>Page not found</strong>
        <p>This administration view does not exist. Return to the overview to continue.</p>
        <Button appearance="primary" onClick={() => navigate('/')}>
          Go to overview
        </Button>
      </div>
    </section>
  );
}
