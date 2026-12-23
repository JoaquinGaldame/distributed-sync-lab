import { useEffect, useRef, useState } from 'react';
import { catalog, type CatalogPage } from '../../api/experiments';
import type { Read } from '../../api/http';

export function useExperimentCatalog(page: number, version: number) {
  const previous = useRef<Read<CatalogPage> | undefined>(undefined);
  const [state, setState] = useState<{ key: string; loading: boolean; value?: Read<CatalogPage>; error?: unknown }>();
  const key = `${page}:${version}`;
  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout> | undefined;
    setState({ key, loading: true, value: previous.current });
    const refresh = () => catalog(page, controller.signal).then(value => {
      if (controller.signal.aborted) return;
      previous.current = value;
      setState({ key, loading: false, value });
      if (value.data.items.some(item => item.processing === 'pending' || item.processing === 'building')) timer = setTimeout(refresh, 1000);
    }, error => {
      if (!controller.signal.aborted) setState({ key, loading: false, value: previous.current, error });
    });
    refresh();
    return () => { controller.abort(); clearTimeout(timer); };
  }, [key, page]);
  return state?.key === key ? state : { key, loading: true, value: previous.current };
}
