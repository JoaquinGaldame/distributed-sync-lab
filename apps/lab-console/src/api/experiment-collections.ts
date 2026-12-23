import { query, read, record } from './http';
import { runPath } from './experiments';
import { object, string, type CollectionPage, type CollectionQuery, type EvidenceIssue, type Row } from '../features/experiments/model';

export function delay(signal: AbortSignal, milliseconds = 500): Promise<void> {
  return new Promise((resolve, reject) => {
    signal.throwIfAborted();
    const abort = () => { clearTimeout(timer); reject(signal.reason); };
    const timer = setTimeout(() => { signal.removeEventListener('abort', abort); resolve(); }, milliseconds);
    signal.addEventListener('abort', abort, { once: true });
  });
}
export type Overview = { runKey: string; run: Row | null; metrics: Row | null; sampleCount: number; phaseCount: number; operationCount: number;
  revision: string; processing: { status: string; processed: number; code?: string; message?: string }; evidence: unknown[]; issues: EvidenceIssue[] };
export async function overview(key: string, signal: AbortSignal) {
  for (;;) {
    const response = await read('pms', `${runPath(key)}/summary`, value => record(value) as unknown as Overview, signal);
    if (response.data.runKey !== key || !string(response.data.revision)) throw new Error('Resumen de corrida inválido.');
    if (response.data.processing.status === 'failed') throw new Error(response.data.processing.message || 'No se pudo preparar la corrida.');
    if (response.data.processing.status === 'ready') return response;
    await delay(signal);
  }
}
export async function collection(key: string, name: string, q: CollectionQuery, signal: AbortSignal): Promise<CollectionPage> {
  if (!/^(?:sample|phases|operations|faults|journalOutcomes|phases\/\d+\/(?:mutations|expected))$/.test(name)) throw new Error('Colección no permitida.');
  const params = Object.fromEntries(Object.entries(q).filter(([, v]) => v !== undefined && v !== '').map(([k, v]) => [k, String(v)]));
  const response = await read('pms', `${runPath(key)}/${name}${query(params)}`, value => {
    const row = record(value);
    if (!Array.isArray(row.items) || typeof row.hasMore !== 'boolean' || !string(row.revision)) throw new Error('Página de evidencia inválida.');
    const items = row.items.map(value => { const item = record(value); if (!Number.isSafeInteger(item.index) || Number(item.index) < 0) throw new Error('Ordinal inválido.'); return { index: Number(item.index), data: record(item.data) }; });
    const nextCursor = row.nextCursor === null ? null : string(row.nextCursor);
    if (row.hasMore && (!nextCursor || nextCursor === q.cursor)) throw new Error('Cursor sin avance.');
    if (q.revision && row.revision !== q.revision) throw new Error('La revisión cambió. Recargá la corrida.');
    return { items, revision: string(row.revision), nextCursor, hasMore: row.hasMore, total: row.total === null ? null : Number(row.total),
      issues: Array.isArray(row.issues) ? row.issues.map(v => object(v) as EvidenceIssue) : [] };
  }, signal);
  return response.data;
}
