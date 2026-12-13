import { query, read, record } from './http';
import { runPath } from './experiments';
import { string, type JsonLine, type Row } from '../features/experiments/model';
import type { TrafficAccess, TrafficQuery, TrafficLine, TrafficPage, TrafficRequest } from '../features/experiments/traffic-model';

function integer(value: unknown): number {
  if (typeof value !== 'number' || !Number.isSafeInteger(value) || value < 0) throw new Error('Contador de tráfico inválido.');
  return value;
}
function text(value: unknown): string { if (typeof value !== 'string' || !value) throw new Error('Identidad de tráfico ausente.'); return value; }
function boolean(value: unknown): boolean { if (typeof value !== 'boolean') throw new Error('Estado de tráfico inválido.'); return value; }
function array(value: unknown): unknown[] { if (!Array.isArray(value)) throw new Error('Colección de tráfico inválida.'); return value; }
function entries(value: unknown): JsonLine[] { return array(value).map(item => { const row = record(item); return { line: integer(row.line), data: record(row.data) }; }); }
function issues(value: unknown): string[] { return array(value).map(item => { const row = record(item); return `${text(row.file)}${row.line == null ? '' : ` · L${integer(row.line)}`}: ${text(row.message)}`; }); }
function strings(value: unknown): string[] { return array(value).map(v => { if (typeof v !== 'string') throw new Error('Opción de filtro inválida.'); return v; }); }
function params(q: TrafficQuery) {
  return query(Object.fromEntries(Object.entries(q).filter(([, value]) => value !== '' && value !== undefined).map(([key, value]) => [key, String(value)])));
}
export function remoteTraffic(runKey: string): TrafficAccess {
  const path = `${runPath(runKey)}/traffic`;
  async function get<T>(url: string, decode: (row: Row) => T, signal: AbortSignal) { return (await read('pms', url, value => decode(record(value)), signal)).data; }
  return {
    page: (q, signal) => get<TrafficPage>(`${path}${params(q)}`, row => {
      const continuation = text(row.continuation);
      if (!['matches', 'scan-limit', 'end'].includes(continuation)) throw new Error('Continuación de tráfico inválida.');
      const next = row.nextAfterLine == null ? null : integer(row.nextAfterLine);
      const more = boolean(row.hasMore); const result = entries(row.entries);
      if ((continuation === 'end') === more || more && (next === null || (continuation === 'matches' ? next <= q.afterLine : next !== q.afterLine)) || result.some(e => e.line <= q.afterLine)) throw new Error('Cursor de tráfico inválido.');
      if (q.projection === 'requests' && result.some(e => typeof e.data.requestId !== 'string' || typeof e.data.eventCount !== 'number')) throw new Error('La API no admite solicitudes agrupadas. Actualizá Academic PMS y Lab Console.');
      return { entries: result, issues: issues(row.issues), issueCount: integer(row.issueCount), fileRevision: text(row.fileRevision),
        continuation: continuation as TrafficPage['continuation'], hasMore: more, nextAfterLine: next, scannedLines: integer(row.scannedLines),
        validRecords: integer(row.validRecords), invalidRecords: integer(row.invalidRecords),
        totalEvents: row.totalEvents == null ? null : integer(row.totalEvents), totalRequests: row.totalRequests == null ? null : integer(row.totalRequests),
        matched: row.matched == null ? null : integer(row.matched), methods: strings(row.methods), events: strings(row.events), faultIds: strings(row.faultIds) };
    }, signal),
    request: (id, revision, offset, signal) => get<TrafficRequest>(`${path}/requests${query({ requestId: id, revision, offset: String(offset), limit: '50' })}`, row => {
      if (!['valid', 'missing', 'scan-limit'].includes(string(row.kind))) throw new Error('Detalle de solicitud inválido.');
      const summary = row.summary == null ? undefined : record(row.summary);
      if (summary && summary.requestId !== id) throw new Error('La solicitud recibida no coincide con la seleccionada.');
      return { kind: row.kind as TrafficRequest['kind'], fileRevision: text(row.fileRevision), summary, entries: entries(row.entries),
        totalEvents: integer(row.totalEvents), offset: integer(row.offset), hasMore: boolean(row.hasMore), scannedLines: integer(row.scannedLines), issues: issues(row.issues), issueCount: integer(row.issueCount) };
    }, signal),
    line: (line, q, signal) => get<TrafficLine>(`${path}/lines/${line}${params(q)}`, row => {
      if (!['valid', 'invalid', 'empty', 'missing', 'scan-limit'].includes(string(row.kind)) || row.line !== line) throw new Error('La línea recibida no coincide con la solicitada.');
      return { kind: row.kind as TrafficLine['kind'], line, fileRevision: text(row.fileRevision), scannedLines: integer(row.scannedLines),
        data: row.data == null ? undefined : record(row.data), excluded: boolean(row.excluded) };
    }, signal),
  };
}
