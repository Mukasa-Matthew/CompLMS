import { useCallback, useEffect, useRef, useState } from 'react';
import { api } from './api';

export interface Loaded<T> {
  data: T | undefined;
  error: string | undefined;
  loading: boolean;
  reload: () => void;
}

/** Fetches a dashboard API path, optionally refreshing every `refreshSeconds` while the tab is visible. */
export function useApi<T>(path: string | null, refreshSeconds?: number): Loaded<T> {
  const [data, setData] = useState<T>();
  const [error, setError] = useState<string>();
  const [loading, setLoading] = useState(true);
  const generation = useRef(0);

  const load = useCallback(() => {
    if (path === null) return;
    const current = ++generation.current;
    api
      .get<T>(path)
      .then((result) => {
        if (current === generation.current) {
          setData(result);
          setError(undefined);
        }
      })
      .catch((e: unknown) => {
        if (current === generation.current) setError(e instanceof Error ? e.message : String(e));
      })
      .finally(() => {
        if (current === generation.current) setLoading(false);
      });
  }, [path]);

  useEffect(() => {
    setLoading(true);
    load();
    if (!refreshSeconds) return;
    const timer = window.setInterval(() => {
      if (document.visibilityState === 'visible') load();
    }, refreshSeconds * 1000);
    return () => window.clearInterval(timer);
  }, [load, refreshSeconds]);

  return { data, error, loading, reload: load };
}
