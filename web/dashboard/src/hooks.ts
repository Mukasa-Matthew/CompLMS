import { useCallback, useEffect, useRef, useState } from 'react';
import { api } from './api';

export interface Loaded<T> {
  data: T | undefined;
  error: string | undefined;
  /** True until the current path has answered (successfully or not). Earlier data stays visible meanwhile. */
  loading: boolean;
  /** When the current data last arrived. */
  updatedAt: Date | undefined;
  reload: () => void;
}

/** Fetches a dashboard API path, optionally refreshing every `refreshSeconds` while the tab is visible. */
export function useApi<T>(path: string | null, refreshSeconds?: number): Loaded<T> {
  const [state, setState] = useState<{ path: string | null; data?: T; error?: string; updatedAt?: Date }>({ path: null });
  const generation = useRef(0);

  const load = useCallback(() => {
    if (path === null) return;
    const current = ++generation.current;
    api
      .get<T>(path)
      .then((result) => {
        if (current === generation.current) setState({ path, data: result, updatedAt: new Date() });
      })
      .catch((e: unknown) => {
        if (current === generation.current) setState((s) => ({ ...s, path, error: e instanceof Error ? e.message : String(e) }));
      });
  }, [path]);

  useEffect(() => {
    load();
    if (!refreshSeconds) return;
    const timer = window.setInterval(() => {
      if (document.visibilityState === 'visible') load();
    }, refreshSeconds * 1000);
    return () => window.clearInterval(timer);
  }, [load, refreshSeconds]);

  return { data: state.data, error: state.error, loading: state.path !== path, updatedAt: state.updatedAt, reload: load };
}
