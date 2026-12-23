import { HttpError, query, read, record, type Read } from './http';
import { evidenceNames, object, string, type EvidenceFile, type EvidencePage, type EvidenceQuery, type Row } from '../features/experiments/model';

export type CatalogItem = {
  key: string; runKey: string; id?: string; strategy?: string; scenario?: string; status?: string;
  createdAtUtc?: string; sampleCount?: number; phaseCount?: number; metricsAvailable: boolean;
  evidence: EvidenceFile[]; issues: string[];
  processing?: string;
};
export type CatalogPage = { items: CatalogItem[]; page: number; limit: number; hasMore: boolean; issues: string[] };
export type RunDetail = { runKey: string; run: Row | null; metrics: Row | null; evidence: EvidenceFile[]; issues: string[] };
const base = '/experiments/runs';
export const remoteKey = (runKey: string) => `api:${window.location.origin}:${runKey}`;
export const runPath = (runKey: string) => `${base}/${encodeURIComponent(runKey)}`;

function array(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new Error('La API no devolvió una colección válida.');
  return value;
}
function integer(value: unknown): number {
  if (typeof value !== 'number' || !Number.isSafeInteger(value) || value < 0) throw new Error('La API devolvió un contador inválido.');
  return value;
}
function boolean(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new Error('La API devolvió un estado inválido.');
  return value;
}
function text(value: unknown): string {
  if (typeof value !== 'string' || !value.trim()) throw new Error('La API omitió un identificador requerido.');
  return value;
}
function issues(value: unknown): string[] {
  return array(value).map(entry => {
    const issue = record(entry);
    return `${text(issue.file)}${issue.line == null ? '' : ` · línea ${integer(issue.line)}`}: ${text(issue.message)}`;
  });
}
function files(value: unknown): EvidenceFile[] {
  const result = array(value).map(entry => {
    const file = record(entry);
    const name = text(file.name);
    if (!evidenceNames.some(allowed => allowed === name)) throw new Error('Archivo de evidencia inesperado.');
    return { name, exists: boolean(file.exists), size: file.size == null ? undefined : integer(file.size), revision: string(file.revision) || undefined };
  });
  if (new Set(result.map(file => file.name)).size !== result.length) throw new Error('Inventario de evidencia duplicado.');
  return result;
}
export function catalog(page: number, signal: AbortSignal): Promise<Read<CatalogPage>> {
  return read('pms', `${base}${query({ page: String(page), limit: '50' })}`, value => {
    const data = record(value);
    const items = array(data.items).map(entry => {
      const item = record(entry);
      const runKey = text(item.runKey);
      return { key: remoteKey(runKey), runKey, id: string(item.id) || undefined,
        strategy: string(item.strategy) || undefined, scenario: string(item.scenario) || undefined,
        status: string(item.status) || undefined, createdAtUtc: string(item.createdAtUtc) || undefined,
        sampleCount: item.sampleCount == null ? undefined : integer(item.sampleCount),
        phaseCount: item.phaseCount == null ? undefined : integer(item.phaseCount),
        metricsAvailable: boolean(item.metricsAvailable), evidence: files(item.evidence), issues: issues(item.issues), processing: string(item.processing) || 'ready' };
    });
    if (new Set(items.map(item => item.key)).size !== items.length) throw new Error('El catálogo contiene carpetas duplicadas.');
    return { items, page: integer(data.page), limit: integer(data.limit), hasMore: boolean(data.hasMore), issues: issues(data.issues) };
  }, signal);
}
export function detail(runKey: string, signal: AbortSignal): Promise<Read<RunDetail>> {
  return read('pms', runPath(runKey), value => {
    const data = record(value);
    if (data.runKey !== runKey) throw new Error('La carpeta recibida no coincide con la solicitada.');
    const run = data.run === null ? null : record(data.run);
    const metrics = data.metrics === null ? null : record(data.metrics);
    if (run && !string(run.id)) throw new Error('Falta la identidad de la corrida.');
    if (metrics && (!run || metrics.id !== run.id)) throw new Error('Las métricas recibidas no corresponden a la corrida.');
    return { runKey, run, metrics, evidence: files(data.evidence), issues: issues(data.issues) };
  }, signal);
}
export async function evidencePage(runKey: string, name: string, filter: EvidenceQuery, signal: AbortSignal): Promise<EvidencePage> {
  const path = `${runPath(runKey)}/${name === 'observations.jsonl' ? 'observations' : 'traffic'}${query({
    afterLine: String(filter.afterLine), limit: String(filter.limit), phase: name === 'observations.jsonl' ? filter.phase : undefined,
    destination: filter.destination, faultsOnly: name === 'traffic.jsonl' ? String(filter.faultsOnly ?? false) : undefined, revision: filter.revision,
    projection: filter.projection, propertyId: filter.propertyId, state: filter.state,
    changesOnly: filter.changesOnly === undefined ? undefined : String(filter.changesOnly), context: filter.context,
  })}`;
  return (await read('pms', path, value => {
    const data = record(value);
    const entries = array(data.entries).map(entry => { const row = record(entry); return { line: integer(row.line), data: record(row.data) }; });
    if (filter.projection && entries.some(entry => !entry.data.summary || typeof entry.data.summary !== 'object'))
      throw new Error('La API no admite los resúmenes de Observaciones. Actualizá Academic PMS y Lab Console.');
    const next = data.nextAfterLine == null ? null : integer(data.nextAfterLine);
    const more = boolean(data.hasMore);
    if ((more && (next === null || next <= filter.afterLine)) || entries.some(entry => entry.line <= filter.afterLine))
      throw new Error('El cursor de evidencia es inválido.');
    const continuation = data.continuation === undefined ? (more ? 'unknown' : 'end') : text(data.continuation);
    if (!['matches', 'scan-limit', 'end', 'unknown'].includes(continuation) ||
      (continuation === 'end') !== !more) throw new Error('La continuación de evidencia es inválida.');
    return { entries, issues: issues(data.issues), nextAfterLine: next, hasMore: more, fileRevision: text(data.fileRevision),
      continuation: continuation as EvidencePage['continuation'],
      scannedLines: data.scannedLines == null ? undefined : integer(data.scannedLines),
      validRecords: data.validRecords == null ? undefined : integer(data.validRecords),
      invalidRecords: data.invalidRecords == null ? undefined : integer(data.invalidRecords), nextContext: string(data.nextContext) || undefined };
  }, signal)).data;
}
export async function download(runKey: string, name: string, signal: AbortSignal): Promise<Blob> {
  if (!evidenceNames.some(allowed => allowed === name)) throw new Error('Archivo no permitido.');
  const path = `/api/pms${runPath(runKey)}/files/${encodeURIComponent(name)}`;
  const requestSignal = AbortSignal.any([signal, AbortSignal.timeout(12000)]);
  try {
    const response = await fetch(path, { signal: requestSignal, cache: 'no-store', redirect: 'error' });
    if (!response.ok) {
      const problem = await response.json().catch(() => ({}));
      throw new HttpError(response.status, 'No se pudo descargar la evidencia.', `GET ${path}`, new Date().toISOString(), string(object(problem).code) || undefined);
    }
    return await response.blob();
  } catch (error) {
    if (signal.aborted || error instanceof HttpError) throw error;
    throw new HttpError(0, 'No se pudo descargar la evidencia.', `GET ${path}`, new Date().toISOString(), requestSignal.aborted ? 'request_timeout' : 'network_error');
  }
}
