import { useEffect, useState } from 'react';
import type { Read } from '../api/http';

export type ReadState<T> =
  | { kind: 'idle' | 'loading' }
  | { kind: 'success'; value: Read<T> }
  | { kind: 'error'; error: unknown };

export function useRead<T>(key: string | null, load: (signal: AbortSignal) => Promise<Read<T>>, refresh: number): ReadState<T> {
  const [state, setState] = useState<{ key: string; refresh: number; result: ReadState<T> }>();
  useEffect(() => {
    if (key === null) return;
    const controller = new AbortController();
    load(controller.signal).then(
      value => { if (!controller.signal.aborted) setState({ key, refresh, result: { kind: 'success', value } }); },
      error => { if (!controller.signal.aborted) setState({ key, refresh, result: { kind: 'error', error } }); },
    );
    return () => controller.abort();
    // The caller's key includes every parameter used by load.
  }, [key, refresh]);

  if (key === null) return { kind: 'idle' } satisfies ReadState<T>;
  return state?.key === key && state.refresh === refresh ? state.result : { kind: 'loading' } satisfies ReadState<T>;
}
