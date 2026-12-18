import { Badge, Button, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle, Spinner } from '@fluentui/react-components';
import { ArrowClockwise24Regular } from '@fluentui/react-icons';
import { sentenceCase, statusTone, type BadgeTone } from '../lib/format';

export function PageIntro({
  id,
  title,
  description,
  actions,
}: {
  id: string;
  title: string;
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
      <Spinner size="small" label={label} />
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
}: {
  intent?: 'info' | 'success' | 'warning' | 'error';
  title?: string;
  children: React.ReactNode;
}) {
  return (
    <MessageBar intent={intent} layout="multiline" className="feedback-bar">
      <MessageBarBody>
        {title && <MessageBarTitle>{title}</MessageBarTitle>}
        {children}
      </MessageBarBody>
    </MessageBar>
  );
}

export function EmptyPanel({
  title,
  description,
  action,
}: {
  title: string;
  description: string;
  action?: React.ReactNode;
}) {
  return (
    <div className="empty-state">
      <strong>{title}</strong>
      <p>{description}</p>
      {action}
    </div>
  );
}

export function StatusBadge({
  value,
  label,
  tone,
  appearance = 'tint',
}: {
  value?: string | null;
  label?: string;
  tone?: BadgeTone;
  appearance?: 'filled' | 'ghost' | 'outline' | 'tint';
}) {
  if (!value) return <span className="muted">—</span>;
  return (
    <Badge appearance={appearance} color={tone ?? statusTone(value)} className="status-badge">
      {label ?? sentenceCase(value)}
    </Badge>
  );
}

export function PermissionChips({ permissions }: { permissions: string[] }) {
  if (permissions.length === 0) return <span className="muted">No permissions</span>;
  return (
    <span className="chip-row">
      {permissions.map((permission) => (
        <code className="permission-chip" key={permission}>
          {permission}
        </code>
      ))}
    </span>
  );
}
