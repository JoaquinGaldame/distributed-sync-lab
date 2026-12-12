import { object, string, type EvidencePage, type EvidenceQuery, type Row } from './model';

export type ObservationState = 'all' | 'matching' | 'different' | 'reading-error';
export type ObservationQuery = EvidenceQuery & { projection: 'summary' | 'timeline'; propertyId?: string; state: ObservationState; changesOnly: boolean; context?: string };
export type ObservationPage = EvidencePage & { nextContext?: string };
export type ObservationLine = { kind: 'valid' | 'invalid' | 'missing' | 'empty'; line: number; fileRevision: string; data?: Row; totalTargets: number; targetAfter: number; hasMoreTargets: boolean; excluded: boolean; rawText?: string };
export type LineQuery = { phase?: string; propertyId?: string; destination?: string; state?: ObservationState; revision?: string; targetAfter?: number; targetLimit?: number; raw?: boolean };
export type ObservationAccess = {
  page: (q: ObservationQuery, signal: AbortSignal) => Promise<ObservationPage>;
  line: (line: number, q: LineQuery, signal: AbortSignal) => Promise<ObservationLine>;
};
export const phaseNames: Record<string, string> = {
  publish: 'Publicación inicial', content: 'Actualización de contenido', price: 'Actualización de precio',
  availability: 'Actualización de disponibilidad', calendar: 'Actualización de calendario',
  close: 'Cierre', open: 'Reapertura', remove: 'Retiro', republish: 'Republicación',
};
export const phaseLabel = (phases: Row[], value: unknown) => {
  const phase = phases.find(p => String(p.index) === String(value));
  const kind = string(object(phase?.step).kind);
  return `${value == null ? 'Sin fase' : String(value)} · ${phaseNames[kind] || kind || 'Nombre sin registrar'}`;
};
export const idText = (value: unknown): string => typeof value === 'string' ? value : typeof value === 'number' && Number.isSafeInteger(value) ? String(value) : '';
export const targetState = (target: Row) => target.issue != null ? 'reading-error' : target.matchesAll === true ? 'matching' : target.matchesAll === false ? 'different' : 'unknown';
export const matchesTarget = (target: Row, q: LineQuery) => (!q.propertyId || idText(target.propertyId) === q.propertyId) &&
  (!q.destination || target.destination === q.destination) && (!q.state || q.state === 'all' || targetState(target) === q.state);
export const counts = (targets: Row[]) => ({ properties: new Set(targets.map(t => idText(t.propertyId)).filter(Boolean)).size,
  pairs: targets.length, matching: targets.filter(t => targetState(t) === 'matching').length,
  different: targets.filter(t => targetState(t) === 'different').length,
  readingErrors: targets.filter(t => targetState(t) === 'reading-error').length, unknown: targets.filter(t => targetState(t) === 'unknown').length });
export const globals = (row: Row) => Object.fromEntries(Object.entries(row).filter(([key]) => key !== 'targets'));
export type Prior = { line: number; phase: unknown; atUtc: unknown; target: Row };
export type Change = { kind: string; previousLine?: number; previousState?: string; fields: string[] };
export const isObservationTimestamp = (value: unknown): value is string => typeof value === 'string' &&
  /^\d{4}-\d{2}-\d{2}T.*(?:Z|[+-]\d{2}:\d{2})$/.test(value) && Number.isFinite(Date.parse(value));
function instant(value: unknown): bigint | undefined {
  if (!isObservationTimestamp(value)) return undefined;
  const ms = Date.parse(value);
  if (!Number.isFinite(ms)) return undefined;
  const fractionalTicks = (value.match(/\.(\d+)/)?.[1] ?? '').padEnd(7, '0').slice(3, 7);
  return BigInt(ms) * 10000n + BigInt(fractionalTicks || '0');
}
export function change(row: Row, target: Row, previous?: Prior): Change {
  const samePhase = previous?.phase === row.phase;
  const phaseKnown = !!previous && typeof previous.phase === 'number' && Number.isSafeInteger(previous.phase) && typeof row.phase === 'number' && Number.isSafeInteger(row.phase);
  const before = instant(previous?.atUtc); const now = instant(target.atUtc);
  const chronological = before !== undefined && now !== undefined && now >= before;
  const fields = previous && phaseKnown && samePhase && chronological ? ['lifecycle', 'content', 'price', 'availability', 'duplicates', 'issue', 'matchesAll']
    .filter(key => JSON.stringify(previous.target[key]) !== JSON.stringify(target[key])) : [];
  return { kind: !previous ? 'baseline' : !phaseKnown ? 'uncertain' : !samePhase ? 'phase-start' : !chronological ? 'uncertain' : fields.length ? 'changed' : 'unchanged',
    previousLine: previous?.line, previousState: previous ? targetState(previous.target) : undefined, fields };
}
