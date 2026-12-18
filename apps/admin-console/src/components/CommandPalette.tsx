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
    return commands.filter((command) => `${command.label} ${command.group}`.toLowerCase().includes(normalized));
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
            <ul id="command-results" className="command-results" role="listbox" aria-label="Commands">
              {filtered.length === 0 && <li className="command-empty">No pages or actions match “{query}”.</li>}
              {filtered.map((command, index) => (
                <li key={command.id} role="option" aria-selected={index === activeIndex} id={`command-${command.id}`}>
                  <button
                    type="button"
                    className={`command-item ${index === activeIndex ? 'active' : ''}`}
                    onMouseEnter={() => setActiveIndex(index)}
                    onClick={() => run(command)}
                  >
                    <span className="command-icon" aria-hidden="true">
                      {command.icon}
                    </span>
                    <span className="command-copy">
                      <span>{command.label}</span>
                      <small>{command.hint ?? command.group}</small>
                    </span>
                    {index === activeIndex && <ArrowEnterRegular aria-hidden="true" />}
                  </button>
                </li>
              ))}
            </ul>
          </DialogContent>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
