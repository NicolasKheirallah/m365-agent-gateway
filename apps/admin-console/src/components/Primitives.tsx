import { useEffect, useRef, useState } from 'react';
import {
  Button,
  Skeleton,
  SkeletonItem,
  Spinner,
  Tooltip,
} from '@fluentui/react-components';
import {
  Checkmark16Regular,
  Copy16Regular,
  ErrorCircle16Regular,
  Info16Regular,
  ArrowClockwise24Regular,
} from '@fluentui/react-icons';

export function CopyButton({
  value,
  label,
  copyLabel,
  copiedLabel = 'Copied',
  iconOnly = true,
  size = 'small',
  className,
}: {
  value: string;
  label: string;
  copyLabel?: string;
  copiedLabel?: string;
  iconOnly?: boolean;
  size?: 'small' | 'medium';
  className?: string;
}) {
  const [copied, setCopied] = useState(false);
  const timer = useRef<number | undefined>(undefined);

  useEffect(() => () => window.clearTimeout(timer.current), []);

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(value);
      setCopied(true);
      window.clearTimeout(timer.current);
      timer.current = window.setTimeout(() => setCopied(false), 1800);
    } catch {
      setCopied(false);
    }
  };

  const text = copied ? copiedLabel : copyLabel ?? `Copy ${label}`;
  if (iconOnly) {
    return (
      <Tooltip content={copied ? copiedLabel : `Copy ${label}`} relationship="label">
        <Button
          size={size}
          appearance="subtle"
          icon={copied ? <Checkmark16Regular /> : <Copy16Regular />}
          onClick={() => void copy()}
          aria-label={copied ? `${copiedLabel}: ${label}` : `Copy ${label}`}
          className={className ?? 'copy-button'}
        />
      </Tooltip>
    );
  }

  return (
    <Button
      size={size}
      appearance="subtle"
      icon={copied ? <Checkmark16Regular /> : <Copy16Regular />}
      onClick={() => void copy()}
      className={className}
    >
      {text}
    </Button>
  );
}

export function InfoDisclosure({
  label,
  children,
  defaultOpen = false,
  className,
}: {
  label: string;
  children: React.ReactNode;
  defaultOpen?: boolean;
  className?: string;
}) {
  return (
    <details className={`info-disclosure ${className ?? ''}`.trim()} open={defaultOpen}>
      <summary>
        <Info16Regular aria-hidden="true" />
        <span>{label}</span>
      </summary>
      <div className="info-disclosure-body">{children}</div>
    </details>
  );
}

export function ContextBar({
  children,
  tone = 'neutral',
  icon,
  action,
  label,
}: {
  children: React.ReactNode;
  tone?: 'neutral' | 'warning' | 'danger' | 'success';
  icon?: React.ReactNode;
  action?: React.ReactNode;
  label?: string;
}) {
  return (
    <div className={`context-bar context-${tone}`} role="note" aria-label={label}>
      <span className="context-bar-icon" aria-hidden="true">
        {icon ?? (tone === 'warning' || tone === 'danger' ? <ErrorCircle16Regular /> : <Info16Regular />)}
      </span>
      <div className="context-bar-copy">{children}</div>
      {action && <div className="context-bar-action">{action}</div>}
    </div>
  );
}

export type AdminTabItem<T extends string> = {
  value: T;
  label: string;
  count?: number;
};

export function AdminTabs<T extends string>({
  items,
  value,
  onChange,
  ariaLabel,
  idPrefix,
  className,
}: {
  items: readonly AdminTabItem<T>[];
  value: T;
  onChange: (value: T) => void;
  ariaLabel: string;
  idPrefix: string;
  className?: string;
}) {
  const refs = useRef<Record<string, HTMLButtonElement | null>>({});

  const move = (index: number) => {
    const next = items[(index + items.length) % items.length];
    if (!next) return;
    onChange(next.value);
    refs.current[next.value]?.focus();
  };

  return (
    <div className={`ui-tabs ${className ?? ''}`.trim()} role="tablist" aria-label={ariaLabel}>
      {items.map((item, index) => {
        const selected = item.value === value;
        return (
          <button
            key={item.value}
            ref={(node) => {
              refs.current[item.value] = node;
            }}
            id={`${idPrefix}-tab-${item.value}`}
            type="button"
            role="tab"
            className="ui-tab"
            aria-selected={selected}
            aria-controls={selected ? `${idPrefix}-panel-${item.value}` : undefined}
            tabIndex={selected ? 0 : -1}
            onClick={() => onChange(item.value)}
            onKeyDown={(event) => {
              if (event.key === 'ArrowRight') {
                event.preventDefault();
                move(index + 1);
              } else if (event.key === 'ArrowLeft') {
                event.preventDefault();
                move(index - 1);
              } else if (event.key === 'Home') {
                event.preventDefault();
                move(0);
              } else if (event.key === 'End') {
                event.preventDefault();
                move(items.length - 1);
              }
            }}
          >
            <span>{item.label}</span>
            {item.count != null && <span className="ui-tab-count">{item.count}</span>}
          </button>
        );
      })}
    </div>
  );
}

export function TableSkeleton({
  label,
  rows = 5,
  columns = 5,
}: {
  label: string;
  rows?: number;
  columns?: number;
}) {
  return (
    <div className="table-skeleton" role="status" aria-live="polite" aria-label={label}>
      <span className="sr-only">{label}</span>
      {Array.from({ length: rows }, (_, row) => (
        <div className="table-skeleton-row" key={row} aria-hidden="true">
          {Array.from({ length: columns }, (_, col) => (
            <Skeleton key={col} className="table-skeleton-cell">
              <SkeletonItem size={12} style={{ width: col === 0 ? '62%' : `${40 + ((row + col) % 3) * 14}%` }} />
            </Skeleton>
          ))}
        </div>
      ))}
    </div>
  );
}

export function InlineLoader({ label }: { label: string }) {
  return (
    <div className="inline-loader" role="status" aria-live="polite">
      <Spinner size="tiny" aria-label={label} />
      <span>{label}</span>
    </div>
  );
}

export function RetryButton({ onRetry }: { onRetry: () => void }) {
  return (
    <Button size="small" appearance="secondary" icon={<ArrowClockwise24Regular />} onClick={onRetry}>
      Retry
    </Button>
  );
}
