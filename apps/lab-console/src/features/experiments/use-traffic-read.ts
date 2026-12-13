import { useEffect, useState } from 'react';

// Callers memoize the read function using the source and the serialized query.
// A late response can never replace a different query or imported source.
export function useTrafficRead<T>(key: string, read: (signal: AbortSignal) => Promise<T>, enabled: boolean, attempt = 0) {
  const [state, setState] = useState<{ key: string; loading: boolean; data?: T; readAt?: string; error?: unknown }>();
  useEffect(() => {
    if (!enabled) return;
    const abort = new AbortController();
    setState(old => ({ key, loading: true, data: old?.key === key ? old.data : undefined, readAt: old?.key === key ? old.readAt : undefined }));
    read(abort.signal).then(data => { if (!abort.signal.aborted) setState({ key, loading: false, data, readAt: new Date().toISOString() }); },
      error => { if (!abort.signal.aborted) setState(old => ({ key, loading: false, error, data: old?.key === key ? old.data : undefined, readAt: old?.key === key ? old.readAt : undefined })); });
    return () => abort.abort();
  }, [key, read, enabled, attempt]);
  return state?.key === key ? state : undefined;
}
