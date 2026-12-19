import { useEffect, useMemo, useRef, useState } from 'react';
import { Dialog, DialogBody, DialogContent, DialogSurface, Input } from '@fluentui/react-components';
import { ArrowEnterRegular, Search24Regular } from '@fluentui/react-icons';

export interface PaletteCommand {
  id: string;
  label: string;
  group: string;
  hint?: string;
  icon?: React.ReactNode;
  run: () => void;
}

interface CommandPaletteProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  commands: PaletteCommand[];
}

export function CommandPalette({ open, onOpenChange, commands }: CommandPaletteProps) {
  const [query, setQuery] = useState('');
  const [activeIndex, setActiveIndex] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);

  const filtered = useMemo(() => {
    const normalized = query.trim().toLowerCase();
    if (!normalized) return commands;
    const terms = normalized.split(/\s+/).filter(Boolean);
    return commands.filter((command) => {
      const haystack = `${command.label} ${command.group} ${command.hint ?? ''}`.toLowerCase();
      return terms.every((term) => haystack.includes(term));
    });
  }, [commands, query]);

  useEffect(() => {
    if (open) {
      setQuery('');
      setActiveIndex(0);
      const timer = window.setTimeout(() => inputRef.current?.focus(), 30);
      return () => window.clearTimeout(timer);
    }
    return undefined;
  }, [open]);

  useEffect(() => {
    setActiveIndex(0);
  }, [query]);

  const grouped = useMemo(() => {
    const result: Array<{ group: string; items: Array<{ command: PaletteCommand; index: number }> }> = [];
    filtered.forEach((command, index) => {
      const existing = result.find((entry) => entry.group === command.group);
      if (existing) existing.items.push({ command, index });
      else result.push({ group: command.group, items: [{ command, index }] });
    });
    return result;
  }, [filtered]);

  const run = (command: PaletteCommand | undefined) => {
    if (!command) return;
    onOpenChange(false);
    command.run();
  };

  return (
    <Dialog open={open} onOpenChange={(_, data) => onOpenChange(data.open)}>
      <DialogSurface className="command-surface" aria-label="Command palette">
        <DialogBody>
          <DialogContent>
            <div className="command-search">
              <Search24Regular aria-hidden="true" />
              <Input
                ref={inputRef}
                appearance="underline"
                value={query}
                onChange={(_, data) => setQuery(data.value)}
                placeholder="Search pages and actions…"
                aria-label="Search commands"
                aria-controls="command-results"
                aria-activedescendant={filtered[activeIndex] ? `command-${filtered[activeIndex]!.id}` : undefined}
                onKeyDown={(event) => {
                  if (event.key === 'ArrowDown') {
                    event.preventDefault();
                    setActiveIndex((index) => (filtered.length === 0 ? 0 : (index + 1) % filtered.length));
                  } else if (event.key === 'ArrowUp') {
                    event.preventDefault();
                    setActiveIndex((index) => (filtered.length === 0 ? 0 : (index - 1 + filtered.length) % filtered.length));
                  } else if (event.key === 'Enter') {
                    event.preventDefault();
                    run(filtered[activeIndex]);
                  }
                }}
                autoComplete="off"
                spellCheck={false}
              />
              <kbd>Esc</kbd>
            </div>
            <div id="command-results" className="command-results" role="listbox" aria-label="Commands">
              {filtered.length === 0 && (
                <div className="command-empty">
                  <strong>No matches for “{query}”</strong>
                  <span>Try a page name such as Agents, Policies, or Activity.</span>
                </div>
              )}
              {grouped.map((entry) => (
                <div className="command-group" key={entry.group} role="group" aria-label={entry.group}>
                  <p className="command-group-title">{entry.group}</p>
                  {entry.items.map(({ command, index }) => (
                    <div
                      key={command.id}
                      role="option"
                      aria-selected={index === activeIndex}
                      id={`command-${command.id}`}
                      className={`command-item ${index === activeIndex ? 'active' : ''}`}
                      onMouseEnter={() => setActiveIndex(index)}
                      onClick={() => run(command)}
                    >
                      <span className="command-icon" aria-hidden="true">
                        {command.icon}
                      </span>
                      <span className="command-copy">
                        <span>{highlight(command.label, query)}</span>
                        <small>{command.hint ?? command.group}</small>
                      </span>
                      {index === activeIndex && <ArrowEnterRegular aria-hidden="true" />}
                    </div>
                  ))}
                </div>
              ))}
            </div>
            <div className="command-footer" aria-hidden="true">
              <span>
                <kbd>↑</kbd> <kbd>↓</kbd> navigate
              </span>
              <span>
                <kbd>Enter</kbd> open
              </span>
              <span>
                <kbd>Esc</kbd> close
              </span>
            </div>
          </DialogContent>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function highlight(label: string, query: string): React.ReactNode {
  const term = query.trim();
  if (!term) return label;
  const index = label.toLowerCase().indexOf(term.toLowerCase());
  if (index < 0) return label;
  return (
    <>
      {label.slice(0, index)}
      <mark>{label.slice(index, index + term.length)}</mark>
      {label.slice(index + term.length)}
    </>
  );
}
