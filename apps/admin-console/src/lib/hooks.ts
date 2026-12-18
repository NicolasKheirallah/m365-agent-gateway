import { useCallback, useEffect, useState } from 'react';
import { errorMessage } from './api';

export interface AsyncState<T> {
  data: T | undefined;
  loading: boolean;
  error: string | undefined;
  reload: () => void;
}

/**
 * Small abort-aware data loader. A reload keeps the previous data visible while refreshing,
 * avoiding layout churn and preserving a useful error/retry surface.
 */
export function useAsync<T>(loader: (signal: AbortSignal) => Promise<T>, deps: unknown[]): AsyncState<T> {
  const [data, setData] = useState<T | undefined>(undefined);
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
          setData(value);
          setLoading(false);
        }
      })
      .catch((reason: unknown) => {
        if (controller.signal.aborted) return;
        setError(errorMessage(reason));
        setLoading(false);
      });
    return () => controller.abort();
    // The caller supplies the true dependency list; loader identity is intentionally not a dep.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, nonce]);

  return { data, loading, error, reload };
}

export function useRefreshEvent(reload: () => void): void {
  useEffect(() => {
    const handler = () => reload();
    window.addEventListener('m365-admin-refresh', handler);
    return () => window.removeEventListener('m365-admin-refresh', handler);
  }, [reload]);
}
