import { object, string, type CollectionPage, type ExperimentRun } from './model';
import type { Overview } from '../../api/experiment-collections';

export async function importWorkerFolder(folder: string, files: Map<string, File>, signal: AbortSignal): Promise<ExperimentRun> {
  const worker = new Worker(new URL('./evidence.worker.ts', import.meta.url), { type: 'module' });
  let sequence = 0; let disposed = false;
  const pending = new Map<number, { resolve: (value: unknown) => void; reject: (error: unknown) => void; clean: () => void }>();
  const dispose = () => {
    if (disposed) return; disposed = true;
    worker.postMessage({ method: 'dispose' });
    for (const request of pending.values()) { request.clean(); request.reject(new DOMException('Importación cerrada.', 'AbortError')); }
    pending.clear();
    setTimeout(() => worker.terminate(), 1000);
    window.removeEventListener('pagehide', dispose);
  };
  worker.onmessage = event => {
    const { id, result, error } = event.data; const request = pending.get(id);
    if (!request) return; pending.delete(id); request.clean();
    if (error) request.reject(new Error(error)); else request.resolve(result);
  };
  worker.onerror = event => { for (const request of pending.values()) { request.clean(); request.reject(new Error(event.message || 'Falló el lector local.')); } pending.clear(); };
  function call<T>(method: string, args: unknown[], abort: AbortSignal): Promise<T> {
    return new Promise((resolve, reject) => {
      abort.throwIfAborted(); if (disposed) throw new Error('La importación fue cerrada.');
      const id = ++sequence;
      const cancel = () => { worker.postMessage({ method: 'cancel', target: id }); pending.delete(id); reject(abort.reason); };
      abort.addEventListener('abort', cancel, { once: true });
      pending.set(id, { resolve: value => resolve(value as T), reject, clean: () => abort.removeEventListener('abort', cancel) });
      worker.postMessage({ id, method, args });
    });
  }
  window.addEventListener('pagehide', dispose, { once: true });
  try {
    const summary = await call<Overview>('init', [[...files]], signal);
    const run = object(summary.run); const id = string(run.id);
    if (!id) throw new Error('run.json no contiene una identidad validada.');
    const phases = await call<CollectionPage>('collection', ['phases', { limit: 100 }], signal);
    run.phases = phases.items.map(item => item.data);
    return { key: `local:${folder}`, id, folder, origin: { kind: 'local', folder }, importedAt: new Date().toISOString(),
      files: new Map([...files].map(([name, file]) => [name, { name, exists: true, size: file.size, revision: `${file.size}-${file.lastModified}` }])),
      run, metrics: summary.metrics ?? undefined, revision: summary.revision, sampleCount: summary.sampleCount,
      phaseCount: summary.phaseCount, operationCount: summary.operationCount, evidenceIssues: summary.issues,
      issues: summary.issues.map(issue => `${issue.file}: ${issue.message}`), access: {
        dispose,
        collection: (name, query, abort) => call('collection', [name, query], abort),
        observations: { page: (q, abort) => call('observations', [q], abort), line: (line, q, abort) => call('observationLine', [line, q], abort) },
        traffic: { page: (q, abort) => call('traffic', [q], abort), request: (id, revision, offset, abort) => call('trafficRequest', [id, revision, offset], abort), line: (line, q, abort) => call('trafficLine', [line, q], abort) },
        loadPage: (_name, _query, abort) => { abort.throwIfAborted(); return Promise.reject(new Error('Usá las consultas proyectadas de observaciones o tráfico.')); },
        download: async (name, abort) => { abort.throwIfAborted(); const file = files.get(name); if (!file) throw new Error('Archivo no disponible.'); return file; },
      } };
  } catch (error) { dispose(); throw error; }
}
