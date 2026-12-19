import { useCallback, useEffect, useRef, useState } from 'react';
import { errorMessage } from './api';

export interface AsyncState<T> {
  data: T | undefined;
  loading: boolean;
  error: string | undefined;
  reload: () => void;
}

export interface AsyncOptions {
  /** Hide previous data immediately when the dependency key changes (for filtered/scoped views). */
  clearOnDepsChange?: boolean;
}

function sameDeps(left: unknown[], right: unknown[]): boolean {
  return left.length === right.length && left.every((value, index) => Object.is(value, right[index]));
}

/**
 * Small abort-aware data loader. A reload keeps the previous data visible while refreshing,
 * avoiding layout churn and preserving a useful error/retry surface.
 */
export function useAsync<T>(loader: (signal: AbortSignal) => Promise<T>, deps: unknown[], options: AsyncOptions = {}): AsyncState<T> {
  const [data, setData] = useState<T | undefined>(undefined);
  const [dataDeps, setDataDeps] = useState<unknown[]>(deps);
  const dataDepsRef = useRef<unknown[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | undefined>(undefined);
  const [nonce, setNonce] = useState(0);
  const reload = useCallback(() => setNonce((value) => value + 1), []);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(undefined);
    loader(controller.signal)
      .then((value) => {
        if (!controller.signal.aborted) {
          dataDepsRef.current = [...deps];
          setDataDeps([...deps]);
          setData(value);
          setLoading(false);
        }
      })
      .catch((reason: unknown) => {
        if (controller.signal.aborted) return;
        if (options.clearOnDepsChange && !sameDeps(deps, dataDepsRef.current)) {
          dataDepsRef.current = [...deps];
          setDataDeps([...deps]);
          setData(undefined);
        }
        setError(errorMessage(reason));
        setLoading(false);
      });
    return () => controller.abort();
    // The caller supplies the true dependency list; loader identity is intentionally not a dep.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, nonce]);

  const depsChanged = Boolean(options.clearOnDepsChange) && !sameDeps(deps, dataDeps);
  return {
    data: depsChanged ? undefined : data,
    loading: loading || depsChanged,
    error: depsChanged ? undefined : error,
    reload,
  };
}

export function useRefreshEvent(reload: () => void): void {
  useEffect(() => {
    const handler = () => reload();
    window.addEventListener('m365-admin-refresh', handler);
    return () => window.removeEventListener('m365-admin-refresh', handler);
  }, [reload]);
}
