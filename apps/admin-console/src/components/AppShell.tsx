import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Badge,
  Button,
  Dialog,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Menu,
  MenuDivider,
  MenuItem,
  MenuList,
  MenuPopover,
  MenuTrigger,
  MessageBar,
  MessageBarBody,
  Tooltip,
} from '@fluentui/react-components';
import {
  Alert24Regular,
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
  QuestionCircle24Regular,
  Search24Regular,
  Settings24Regular,
  Shield24Regular,
  ShieldError24Regular,
  WeatherMoon24Regular,
  WeatherSunny24Regular,
  Wrench24Regular,
} from '@fluentui/react-icons';
import { Link, NavLink, Route, Routes, useLocation, useNavigate } from 'react-router-dom';
import type { ThemeMode } from '../App';
import { apiGet } from '../lib/api';
import { dataModeLabel } from '../lib/format';
import { useAsync } from '../lib/hooks';
import type { GatewayControlsView, Overview, SessionInfo } from '../lib/types';
import { ADMINISTRATOR_ROLE, AUDITOR_ROLE, canChangeEmergencyControls, canReadEmergencyControls } from '../lib/emergencyControls';
import { EmptyPanel, LoadingPanel } from './Feedback';
import { CommandPalette, type PaletteCommand } from './CommandPalette';
import { ControlsBanner } from './ControlsBanner';

const OverviewPage = lazy(() => import('../pages/OverviewPage').then((module) => ({ default: module.OverviewPage })));
const AgentsPage = lazy(() => import('../pages/AgentsPage').then((module) => ({ default: module.AgentsPage })));
const ConnectionsPage = lazy(() => import('../pages/ConnectionsPage').then((module) => ({ default: module.ConnectionsPage })));
const ToolsPage = lazy(() => import('../pages/ToolsPage').then((module) => ({ default: module.ToolsPage })));
const PoliciesPage = lazy(() => import('../pages/PoliciesPage').then((module) => ({ default: module.PoliciesPage })));
const ApprovalsPage = lazy(() => import('../pages/ApprovalsPage').then((module) => ({ default: module.ApprovalsPage })));
const ActivityPage = lazy(() => import('../pages/ActivityPage').then((module) => ({ default: module.ActivityPage })));
const SecurityPage = lazy(() => import('../pages/SecurityPage').then((module) => ({ default: module.SecurityPage })));
const ControlsPage = lazy(() => import('../pages/ControlsPage').then((module) => ({ default: module.ControlsPage })));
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
  group: string;
  icon: React.ReactNode;
  end?: boolean;
  /** When set, the item is listed only for these session roles. Unset means every administrator-console user. */
  roles?: readonly string[];
}

interface NavGroup {
  title: string;
  items: NavItem[];
}

const navGroups: NavGroup[] = [
  {
    title: 'Manage',
    items: [
      { path: '/agents', label: 'Agents', group: 'Manage', description: 'Register agents, assign least-privilege tools, and manage API credentials.', icon: <Bot24Regular /> },
      { path: '/connections', label: 'Connections', group: 'Manage', description: 'Connect Microsoft 365 tenants with explicit authentication modes.', icon: <PlugConnected24Regular /> },
      { path: '/tools', label: 'Tools', group: 'Manage', description: 'Inspect reviewed tool contracts, schemas, risk, and permissions.', icon: <Wrench24Regular /> },
    ],
  },
  {
    title: 'Govern',
    items: [
      { path: '/policies', label: 'Policies', group: 'Govern', description: 'Author deny-by-default access policies and test decisions safely.', icon: <DocumentText24Regular /> },
      { path: '/approvals', label: 'Approvals', group: 'Govern', description: 'Review sensitive writes before the gateway executes them.', icon: <Clock24Regular /> },
      { path: '/security', label: 'Security', group: 'Govern', description: 'Review findings, permission exposure, credential readiness, and delegated sessions.', icon: <Shield24Regular /> },
      { path: '/controls', label: 'Emergency controls', group: 'Govern', description: 'Freeze agent tool calls, switch agents to read-only, or disable individual tools.', icon: <ShieldError24Regular />, roles: [ADMINISTRATOR_ROLE, AUDITOR_ROLE] },
    ],
  },
  {
    title: 'Monitor',
    items: [
      { path: '/activity', label: 'Activity', group: 'Monitor', description: 'Investigate policy decisions, authentication, and tool events.', icon: <Pulse24Regular /> },
      { path: '/diagnostics', label: 'Diagnostics', group: 'Monitor', description: 'Inspect runtime configuration, validation status, and evidence boundaries.', icon: <Pulse24Regular /> },
    ],
  },
];

const overviewNav: NavItem = {
  path: '/',
  label: 'Overview',
  group: 'Overview',
  description: 'Gateway health, pending work, provider status, and recent activity.',
  icon: <Home24Regular />,
  end: true,
};

const settingsNav: NavItem = {
  path: '/settings',
  label: 'Settings',
  group: 'Settings',
  description: 'Appearance and read-only runtime settings.',
  icon: <Settings24Regular />,
};

const allNavItems: NavItem[] = [overviewNav, ...navGroups.flatMap((group) => group.items), settingsNav];

function isNavItemVisible(item: NavItem, role: string | undefined): boolean {
  return !item.roles || (role !== undefined && item.roles.includes(role));
}

function isCurrentNav(item: NavItem, pathname: string): boolean {
  if (item.end) return pathname === '/';
  const path = pathname === '/' ? '/' : `/${pathname.split('/').filter(Boolean)[0] ?? ''}`;
  return path === item.path || path.startsWith(`${item.path}/`);
}

export function AppShell({ session, theme, onToggleTheme, onSignOut, sessionError }: AppShellProps) {
  const location = useLocation();
  const navigate = useNavigate();
  const mainRef = useRef<HTMLElement>(null);
  const sidebarRef = useRef<HTMLElement>(null);
  const closeNavRef = useRef<HTMLButtonElement>(null);
  const mobileNavButtonRef = useRef<HTMLButtonElement>(null);
  const restoreNavFocus = useRef(false);
  const [isMobileNav, setIsMobileNav] = useState(() => window.matchMedia('(max-width: 1024px)').matches);
  const [navOpen, setNavOpen] = useState(false);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [helpOpen, setHelpOpen] = useState(false);
  const [announcement, setAnnouncement] = useState('');
  const overview = useAsync<Overview>((signal) => apiGet<Overview>('/api/admin/overview', signal), [location.pathname]);
  const role = session?.role;
  const canReadControls = canReadEmergencyControls(role);
  const canChangeControls = canChangeEmergencyControls(role);
  const [controlsStatus, setControlsStatus] = useState<GatewayControlsView | undefined>(undefined);
  const [controlsRevision, setControlsRevision] = useState(0);

  useEffect(() => {
    // Roles that cannot read controls never request them, so they see no banner and no error.
    if (!canReadControls) {
      setControlsStatus(undefined);
      return undefined;
    }
    const controller = new AbortController();
    apiGet<GatewayControlsView>('/api/admin/controls', controller.signal)
      .then((value) => setControlsStatus(value))
      .catch(() => {
        // The banner is advisory: a failed read hides it instead of raising an error on every page.
        if (!controller.signal.aborted) setControlsStatus(undefined);
      });
    return () => controller.abort();
  }, [canReadControls, location.pathname, controlsRevision]);

  const visibleNavGroups = useMemo(
    () => navGroups.map((group) => ({ ...group, items: group.items.filter((item) => isNavItemVisible(item, role)) })),
    [role],
  );

  const activeItem = useMemo(() => {
    return allNavItems.find((item) => isCurrentNav(item, location.pathname)) ?? overviewNav;
  }, [location.pathname]);

  useEffect(() => {
    document.title = `${activeItem.label} · Microsoft 365 Agent Gateway`;
    mainRef.current?.focus({ preventScroll: true });
    restoreNavFocus.current = false;
    setNavOpen(false);
  }, [activeItem.label, location.pathname]);

  useEffect(() => {
    const media = window.matchMedia('(max-width: 1024px)');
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
    // Wait for the off-canvas visibility change to commit before moving focus into it.
    const focusFrame = window.requestAnimationFrame(() => closeNavRef.current?.focus());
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
    return () => {
      window.cancelAnimationFrame(focusFrame);
      window.removeEventListener('keydown', onKeyDown);
    };
  }, [isMobileNav, navOpen]);

  useEffect(() => {
    if (navOpen || !restoreNavFocus.current) return undefined;
    restoreNavFocus.current = false;
    if (!isMobileNav) return undefined;
    // The background frame becomes non-inert in this commit; focus after styles settle.
    const focusFrame = window.requestAnimationFrame(() => mobileNavButtonRef.current?.focus());
    return () => window.cancelAnimationFrame(focusFrame);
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
    setControlsRevision((value) => value + 1);
    window.dispatchEvent(new CustomEvent('m365-admin-refresh'));
    setAnnouncement('Requested fresh data from the gateway.');
  }, [overview]);

  const closeNav = useCallback((restoreFocus: boolean) => {
    restoreNavFocus.current = restoreFocus;
    setNavOpen(false);
  }, []);

  const pendingApprovals = overview.data?.metrics.pendingApprovals ?? 0;
  const dataMode = overview.data?.dataMode;
  const isMac = typeof navigator !== 'undefined' && navigator.platform.includes('Mac');
  const modeLabel = dataMode ? dataModeLabel(dataMode) : 'Data mode loading';

  const commands = useMemo<PaletteCommand[]>(() => {
    const pageCommands: PaletteCommand[] = allNavItems.filter((item) => isNavItemVisible(item, role)).map((item) => ({
      id: `nav-${item.label.toLowerCase()}`,
      label: item.label,
      group: item.group,
      hint: item.description,
      icon: item.icon,
      run: () => navigate(item.path),
    }));
    return [
      ...pageCommands,
      {
        id: 'action-refresh',
        label: 'Refresh current data',
        group: 'Actions',
        hint: 'Reload gateway data for the current view',
        icon: <ArrowClockwise24Regular />,
        run: refresh,
      },
      {
        id: 'action-theme',
        label: theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme',
        group: 'Actions',
        hint: 'Change only this console’s appearance',
        icon: theme === 'light' ? <WeatherMoon24Regular /> : <WeatherSunny24Regular />,
        run: onToggleTheme,
      },
      {
        id: 'action-help',
        label: 'Help and keyboard shortcuts',
        group: 'Actions',
        hint: 'Open the console quick guide',
        icon: <QuestionCircle24Regular />,
        run: () => setHelpOpen(true),
      },
      {
        id: 'action-signout',
        label: 'Sign out',
        group: 'Actions',
        hint: 'Clear the administrator credential from this tab',
        icon: <ArrowExit24Regular />,
        run: onSignOut,
      },
    ];
  }, [navigate, onSignOut, onToggleTheme, refresh, role, theme]);

  const controlsElement = !session ? (
    <div className="panel">
      <LoadingPanel label="Checking access…" />
    </div>
  ) : canReadControls ? (
    <ControlsPage canChange={canChangeControls} onChanged={setControlsStatus} />
  ) : (
    <NotFoundPage />
  );

  return (
    <div className="app-shell" data-theme={theme}>
      <a href="#main-content" className="skip-link">
        Skip to main content
      </a>
      <div
        className={`sidebar-scrim ${navOpen ? 'open' : ''}`}
        aria-hidden="true"
        onClick={() => closeNav(true)}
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
          <Link
            to="/"
            className="brand-link"
            onClick={() => closeNav(false)}
          >
            <span className="brand-mark" aria-hidden="true">
              <span />
              <span />
              <span />
              <span />
            </span>
            <span className="brand-copy">
              <strong>Agent Gateway</strong>
              <span>Microsoft 365 control plane</span>
            </span>
          </Link>
          <button
            ref={closeNavRef}
            type="button"
            className="icon-button sidebar-close"
            onClick={() => closeNav(true)}
            aria-label="Close navigation"
          >
            <Dismiss24Regular />
          </button>
        </div>

        <nav className="sidebar-nav" aria-label="Administration">
          <NavLink
            to="/"
            end
            className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`}
            onClick={() => closeNav(false)}
          >
            <span className="nav-link-icon" aria-hidden="true">
              {overviewNav.icon}
            </span>
            <span>Overview</span>
          </NavLink>

          {visibleNavGroups.map((group) => (
            <div className="nav-group" key={group.title}>
              <p className="nav-group-title">{group.title}</p>
              <ul>
                {group.items.map((item) => (
                  <li key={item.path}>
                    <NavLink
                      to={item.path}
                      end={item.end}
                      className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`}
                      onClick={() => closeNav(false)}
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

        <div className="sidebar-utility">
          <NavLink
            to={settingsNav.path}
            className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`}
            onClick={() => closeNav(false)}
          >
            <span className="nav-link-icon" aria-hidden="true">
              {settingsNav.icon}
            </span>
            <span>Settings</span>
          </NavLink>
          <div className="sidebar-mode">
            <span className={`status-dot ${dataMode?.startsWith('synthetic') ? 'synthetic' : 'neutral'}`} aria-hidden="true" />
            <div>
              <strong>{dataMode ? modeLabel : 'Loading data mode…'}</strong>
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
            <nav className="breadcrumb" aria-label="Breadcrumb">
              <ol>
                <li className="breadcrumb-root">Agent Gateway</li>
                {activeItem.group !== 'Overview' && <li>{activeItem.group}</li>}
                <li aria-current="page">{activeItem.label}</li>
              </ol>
            </nav>
          </div>
          <div className="topbar-actions">
            {dataMode && (
              <Badge appearance="tint" color={dataMode.startsWith('synthetic') ? 'informative' : 'warning'} className="topbar-mode-badge" size="small">
                {modeLabel}
              </Badge>
            )}
            <Tooltip content="Reload console data from the gateway" relationship="description">
              <button type="button" className="icon-button topbar-action-desktop" onClick={refresh} aria-label="Refresh current data">
                <ArrowClockwise24Regular />
              </button>
            </Tooltip>
            <button
              type="button"
              className="command-trigger"
              onClick={() => setPaletteOpen(true)}
              aria-haspopup="dialog"
              aria-label={`Search ${isMac ? '⌘K' : 'Ctrl K'}`}
            >
              <Search24Regular aria-hidden="true" />
              <span className="command-trigger-label">Search</span>
              <kbd aria-hidden="true">{isMac ? '⌘K' : 'Ctrl K'}</kbd>
            </button>
            <Tooltip content={theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'} relationship="description">
              <button
                type="button"
                className="icon-button topbar-action-desktop"
                onClick={onToggleTheme}
                aria-label={theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'}
              >
                {theme === 'light' ? <WeatherMoon24Regular /> : <WeatherSunny24Regular />}
              </button>
            </Tooltip>
            <span className="notify-wrap">
              <Tooltip content={pendingApprovals > 0 ? `${pendingApprovals} approval${pendingApprovals === 1 ? '' : 's'} waiting` : 'No approvals waiting'} relationship="description">
                <button
                  type="button"
                  className="icon-button"
                  onClick={() => navigate('/approvals')}
                  aria-label={pendingApprovals > 0 ? `Approvals waiting: ${pendingApprovals}` : 'Approvals: none waiting'}
                >
                  <Alert24Regular />
                </button>
              </Tooltip>
              {pendingApprovals > 0 && (
                <span className="notify-count" aria-hidden="true">
                  {pendingApprovals > 99 ? '99+' : pendingApprovals}
                </span>
              )}
            </span>
            <Tooltip content="Help and shortcuts" relationship="description">
              <button
                type="button"
                className="icon-button topbar-action-desktop"
                onClick={() => setHelpOpen(true)}
                aria-label="Open help and shortcuts"
              >
                <QuestionCircle24Regular />
              </button>
            </Tooltip>
            <Menu>
              <MenuTrigger disableButtonEnhancement>
                <button type="button" className="profile-trigger">
                  <span className="operator-avatar" aria-hidden="true">
                    {(session?.adminId ?? 'A').slice(0, 1).toUpperCase()}
                  </span>
                  <span className="operator-copy">
                    <strong>{session?.adminId ?? 'Administrator'}</strong>
                    <small>{session?.authType === 'bootstrap-key' ? 'Bootstrap administrator' : 'Entra administrator'}</small>
                  </span>
                </button>
              </MenuTrigger>
              <MenuPopover>
                <MenuList>
                  <MenuItem icon={<WeatherMoon24Regular />} onClick={onToggleTheme}>
                    {theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'}
                  </MenuItem>
                  <MenuItem icon={<ArrowClockwise24Regular />} onClick={refresh}>
                    Refresh data
                  </MenuItem>
                  <MenuItem icon={<QuestionCircle24Regular />} onClick={() => setHelpOpen(true)}>
                    Help and shortcuts
                  </MenuItem>
                  <MenuItem icon={<Settings24Regular />} onClick={() => navigate('/settings')}>
                    Settings
                  </MenuItem>
                  <MenuDivider />
                  <MenuItem icon={<ArrowExit24Regular />} onClick={onSignOut}>
                    Sign out
                  </MenuItem>
                </MenuList>
              </MenuPopover>
            </Menu>
          </div>
        </header>

        {sessionError && (
          <div className="content-alert">
            <MessageBar intent="warning">
              <MessageBarBody>{sessionError}</MessageBarBody>
            </MessageBar>
          </div>
        )}
        <ControlsBanner controls={controlsStatus} />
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
              <Route path="/controls" element={controlsElement} />
              <Route path="/diagnostics" element={<DiagnosticsPage />} />
              <Route path="/settings" element={<SettingsPage theme={theme} onToggleTheme={onToggleTheme} />} />
              <Route path="*" element={<NotFoundPage />} />
            </Routes>
          </Suspense>
        </main>
      </div>

      <CommandPalette open={paletteOpen} onOpenChange={setPaletteOpen} commands={commands} />
      <HelpDialog
        open={helpOpen}
        onOpenChange={setHelpOpen}
        dataMode={dataMode}
        isMac={isMac}
        onOpenSettings={() => {
          setHelpOpen(false);
          navigate('/settings');
        }}
      />
    </div>
  );
}

function HelpDialog({
  open,
  onOpenChange,
  dataMode,
  isMac,
  onOpenSettings,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  dataMode?: string;
  isMac: boolean;
  onOpenSettings: () => void;
}) {
  return (
    <Dialog open={open} onOpenChange={(_, data) => onOpenChange(data.open)}>
      <DialogSurface className="form-dialog help-dialog" aria-label="Help and keyboard shortcuts">
        <DialogBody>
          <DialogTitle>Help and shortcuts</DialogTitle>
          <DialogContent>
            <div className="help-section">
              <h3 className="detail-section-title">Move quickly</h3>
              <dl className="shortcut-list">
                <div>
                  <dt>Open command search</dt>
                  <dd>
                    <kbd>{isMac ? '⌘' : 'Ctrl'}</kbd> <kbd>K</kbd>
                  </dd>
                </div>
                <div>
                  <dt>Close menus, dialogs, and drawers</dt>
                  <dd>
                    <kbd>Esc</kbd>
                  </dd>
                </div>
                <div>
                  <dt>Move between tabs</dt>
                  <dd>
                    <kbd>←</kbd> <kbd>→</kbd> <kbd>Home</kbd> <kbd>End</kbd>
                  </dd>
                </div>
                <div>
                  <dt>Skip to page content</dt>
                  <dd>
                    <kbd>Tab</kbd> from the top of the page
                  </dd>
                </div>
              </dl>
            </div>
            <div className="help-section">
              <h3 className="detail-section-title">Data provenance</h3>
              <p className="field-help">
                This session is labelled <strong>{dataMode ? dataModeLabel(dataMode) : 'loading data mode'}</strong>. Synthetic connections return deterministic sample data and never contact Microsoft Graph. Live Graph configuration is reported as unverified until you validate it against your own tenant.
              </p>
            </div>
            <div className="help-section">
              <h3 className="detail-section-title">Built to keep secrets out</h3>
              <p className="field-help">
                Credentials, Graph client secrets, tokens, and raw tool arguments do not pass through this console. Agent API keys are shown once; approval arguments are decrypted only while you review a pending request. Policy simulation evaluates the saved policy without executing a tool.
              </p>
            </div>
          </DialogContent>
          <div className="dialog-footer-row">
            <Button appearance="secondary" onClick={onOpenSettings}>
              Open settings
            </Button>
            <Button appearance="primary" onClick={() => onOpenChange(false)}>
              Close
            </Button>
          </div>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function NotFoundPage() {
  const navigate = useNavigate();
  return (
    <section className="page">
      <div className="panel">
        <EmptyPanel
          title="Page not found"
          description="This administration view does not exist. Return to the overview to continue."
          action={
            <Button appearance="primary" onClick={() => navigate('/')}>
              Go to overview
            </Button>
          }
        />
      </div>
    </section>
  );
}
