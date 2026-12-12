import { useEffect, useState } from 'react';
import type { ExperimentRun } from './model';
import type { ObservationPage, ObservationQuery } from './observations-model';

export function useObservationPage(run: ExperimentRun, query: ObservationQuery, enabled: boolean, attempt: number) {
  const key = JSON.stringify(query);
  const [state, setState] = useState<{ key: string; loading: boolean; page?: ObservationPage; readAt?: string; error?: unknown }>();
  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    setState(old => ({ key, loading: true, page: old?.key === key ? old.page : undefined, readAt: old?.key === key ? old.readAt : undefined }));
    run.access.observations.page(JSON.parse(key) as ObservationQuery, controller.signal).then(page => {
      if (!controller.signal.aborted) setState({ key, loading: false, page, readAt: new Date().toISOString() });
    }, error => { if (!controller.signal.aborted) setState(old => ({ key, loading: false, error,
      page: old?.key === key ? old.page : undefined, readAt: old?.key === key ? old.readAt : undefined })); });
    return () => controller.abort();
  }, [run, key, enabled, attempt]);
  return state?.key === key ? state : undefined;
}
