import { useEffect, useRef, useState } from 'react';
import type { CatalogItem } from '../../api/experiments';
import type { ExperimentRun } from './model';
import { loadRemoteRun } from './sources';

type DetailState = { generation: string; loading: boolean; run?: ExperimentRun; error?: unknown };
type Slot = { generation: string; controller: AbortController; settled: boolean };

// Reconcile individual requests instead of restarting all selected details.
// Comparison membership never invalidates an already loaded inspection.
export function useExperimentDetails(keys: string[], items: Record<string, CatalogItem>, generation: string) {
  const [details, setDetails] = useState<Record<string, DetailState>>({});
  const requests = useRef(new Map<string, Slot>());
  const needed = JSON.stringify(keys);
  useEffect(() => {
    const wanted = new Set(JSON.parse(needed) as string[]);
    for (const [key, slot] of requests.current) {
      if (slot.generation !== generation || (!wanted.has(key) && !slot.settled)) {
        slot.controller.abort();
        requests.current.delete(key);
      }
    }
    for (const key of wanted) {
      const item = items[key];
      if (!item || requests.current.has(key)) continue;
      const slot: Slot = { generation, controller: new AbortController(), settled: false };
      requests.current.set(key, slot);
      setDetails(previous => ({ ...previous, [key]: { generation, loading: true, run: previous[key]?.run } }));
      loadRemoteRun(item, slot.controller.signal).then(run => {
        if (slot.controller.signal.aborted) return;
        slot.settled = true;
        setDetails(previous => ({ ...previous, [key]: { generation, loading: false, run } }));
      }, error => {
        if (slot.controller.signal.aborted) return;
        slot.settled = true;
        setDetails(previous => ({ ...previous, [key]: { generation, loading: false, run: previous[key]?.run, error } }));
      });
    }
  }, [needed, items, generation]);
  useEffect(() => {
    const slots = requests.current;
    return () => { for (const slot of slots.values()) slot.controller.abort(); slots.clear(); };
  }, []);
  return details;
}
