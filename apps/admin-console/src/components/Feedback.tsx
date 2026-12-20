import {
  Badge,
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
} from '@fluentui/react-components';
import { ArrowClockwise24Regular, DocumentBulletList24Regular } from '@fluentui/react-icons';
import { sentenceCase, statusTone, type BadgeTone } from '../lib/format';

export function PageHeader({
  id,
  title,
  description,
  actions,
  meta,
}: {
  id: string;
  title: React.ReactNode;
  description: React.ReactNode;
  actions?: React.ReactNode;
  meta?: React.ReactNode;
}) {
  return (
    <header className="page-header">
      <div className="page-header-copy">
        <h1 id={id} className="page-title">
          {title}
        </h1>
        <p className="page-description">{description}</p>
        {meta && <div className="page-header-meta">{meta}</div>}
      </div>
      {actions && <div className="page-actions">{actions}</div>}
    </header>
  );
}

/** @deprecated Use PageHeader for consistent page hierarchy. */
export function PageIntro({
  id,
  title,
  description,
  actions,
}: {
  id: string;
  title: React.ReactNode;
  description: React.ReactNode;
  actions?: React.ReactNode;
}) {
  return (
    <div className="page-intro">
      <div className="page-intro-copy">
        <h2 id={id} className="page-title">
          {title}
        </h2>
        <p className="page-description">{description}</p>
      </div>
      {actions && <div className="page-actions">{actions}</div>}
    </div>
  );
}

export function LoadingPanel({ label = 'Loading gateway data…' }: { label?: string }) {
  return (
    <div className="state-panel" role="status" aria-live="polite">
      <Spinner size="tiny" aria-label={label} />
      <span>{label}</span>
    </div>
  );
}

export function ErrorPanel({
  message,
  onRetry,
  title = 'Could not load this view',
}: {
  message: string;
  onRetry?: () => void;
  title?: string;
}) {
  return (
    <MessageBar intent="error" layout="multiline" className="feedback-bar">
      <MessageBarBody>
        <MessageBarTitle>{title}</MessageBarTitle>
        {message}
      </MessageBarBody>
      {onRetry && (
        <MessageBarActions>
          <Button size="small" appearance="secondary" icon={<ArrowClockwise24Regular />} onClick={onRetry}>
            Retry
          </Button>
        </MessageBarActions>
      )}
    </MessageBar>
  );
}

export function NoticeBar({
  intent = 'info',
  title,
  children,
  actions,
}: {
  intent?: 'info' | 'success' | 'warning' | 'error';
  title?: string;
  children: React.ReactNode;
  actions?: React.ReactNode;
}) {
  return (
    <MessageBar intent={intent} layout="multiline" className="feedback-bar">
      <MessageBarBody>
        {title && <MessageBarTitle>{title}</MessageBarTitle>}
        {children}
      </MessageBarBody>
      {actions && <MessageBarActions>{actions}</MessageBarActions>}
    </MessageBar>
  );
}

export function EmptyPanel({
  title,
  description,
  action,
  icon,
  compact = false,
}: {
  title: string;
  description: string;
  action?: React.ReactNode;
  icon?: React.ReactNode;
  compact?: boolean;
}) {
  return (
    <div className={`empty-state ${compact ? 'empty-compact' : ''}`}>
      <span className="empty-state-icon" aria-hidden="true">
        {icon ?? <DocumentBulletList24Regular />}
      </span>
      <strong>{title}</strong>
      <p>{description}</p>
      {action && <div className="empty-state-action">{action}</div>}
    </div>
  );
}

export function StatusBadge({
  value,
  label,
  tone,
  appearance = 'tint',
  size = 'medium',
}: {
  value?: string | null;
  label?: string;
  tone?: BadgeTone;
  appearance?: 'filled' | 'ghost' | 'outline' | 'tint';
  size?: 'tiny' | 'extra-small' | 'small' | 'medium' | 'large';
}) {
  if (!value) return <span className="muted">—</span>;
  const resolvedTone = tone ?? statusTone(value);
  const symbol =
    resolvedTone === 'success' ? '●' : resolvedTone === 'danger' || resolvedTone === 'severe' ? '✕' : resolvedTone === 'warning' ? '!' : resolvedTone === 'informative' ? 'i' : null;
  return (
    <Badge
      appearance={appearance}
      color={resolvedTone}
      size={size}
      className="status-badge"
    >
      {symbol && (
        <span className="status-badge-glyph" aria-hidden="true">
          {symbol}
        </span>
      )}
      {label ?? sentenceCase(value)}
    </Badge>
  );
}

export function PermissionChips({
  permissions,
  limit,
}: {
  permissions: string[];
  limit?: number;
}) {
  if (permissions.length === 0) return <span className="muted">None declared</span>;
  const shown = limit ? permissions.slice(0, limit) : permissions;
  return (
    <span className="chip-row">
      {shown.map((permission) => (
        <code className="permission-chip" key={permission}>
          {permission}
        </code>
      ))}
      {limit && permissions.length > limit && (
        <span className="permission-more">+{permissions.length - limit} more</span>
      )}
    </span>
  );
}

/** Single provenance badge pattern for synthetic vs live-unverified vs live-verified state (AGW-UX-006). */
export function ProvenanceBadge({ mode }: { mode: 'synthetic' | 'live-unverified' | 'live-verified' }) {
  const label = mode === 'synthetic' ? 'Synthetic demo' : mode === 'live-verified' ? 'Live verified' : 'Live unverified';
  const color = mode === 'live-verified' ? 'success' : mode === 'synthetic' ? 'informative' : 'warning';
  return (
    <Badge appearance="tint" color={color} className="status-badge">
      {label}
    </Badge>
  );
}
