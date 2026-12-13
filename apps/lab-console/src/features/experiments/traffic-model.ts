import type { EvidencePage, JsonLine, Row } from './model';

export type TrafficView = 'requests' | 'events';
export type TrafficFilters = {
  requestId: string; destination: string; method: string; path: string; status: string; event: string; faultId: string;
  faultsOnly: boolean; appliedOnly: boolean; errorsOnly: boolean; incompleteOnly: boolean;
};
export const trafficDefaults: TrafficFilters = { requestId: '', destination: '', method: '', path: '', status: '', event: '', faultId: '',
  faultsOnly: false, appliedOnly: false, errorsOnly: false, incompleteOnly: false };
export type TrafficQuery = TrafficFilters & { projection: TrafficView; afterLine: number; limit: number; revision?: string };
export type TrafficPage = EvidencePage & { totalEvents: number | null; totalRequests: number | null; matched: number | null;
  methods: string[]; events: string[]; faultIds: string[]; issueCount: number };
export type TrafficRequest = { kind: 'valid' | 'missing' | 'scan-limit'; fileRevision: string; summary?: Row; entries: JsonLine[];
  totalEvents: number; offset: number; hasMore: boolean; scannedLines: number; issues: string[]; issueCount: number };
export type TrafficLine = { kind: 'valid' | 'invalid' | 'missing' | 'empty' | 'scan-limit'; line: number; fileRevision: string;
  data?: Row; excluded: boolean; scannedLines: number };
export type TrafficAccess = {
  page: (query: TrafficQuery, signal: AbortSignal) => Promise<TrafficPage>;
  request: (id: string, revision: string | undefined, offset: number, signal: AbortSignal) => Promise<TrafficRequest>;
  line: (line: number, query: TrafficQuery, signal: AbortSignal) => Promise<TrafficLine>;
};
export const eventDescriptions: Record<string, string> = {
  ingress: 'Solicitud recibida por el proxy', forward: 'Envío al simulador', upstream_response: 'Respuesta del simulador',
  proxy_response: 'Respuesta generada por el proxy', response_discarded: 'Respuesta descartada', cancelled: 'Solicitud cancelada',
  transport_error: 'Error de comunicación', finish: 'Finalización del procesamiento',
};
export const eventDescription = (event: string) => Object.hasOwn(eventDescriptions, event) ? eventDescriptions[event] : 'Evento histórico sin descripción';
export const sequenceLabels: Record<string, string> = { bounded: 'Inicio y final registrados', incomplete: 'Secuencia incompleta',
  interrupted: 'Con interrupción registrada', unknown: 'Integridad sin determinar' };
export const trafficId = (value: unknown): string => typeof value === 'string' ? value : typeof value === 'number' && Number.isSafeInteger(value) ? String(value) : '';
export const stringValues = (value: unknown): string[] => Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string') : [];

// Compare original ISO timestamps at the Runner's 100ns precision. Display uses the original string.
export function trafficInstant(value: unknown): bigint | undefined {
  if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}T.*(?:Z|[+-]\d{2}:\d{2})$/.test(value)) return undefined;
  const ms = Date.parse(value);
  if (!Number.isFinite(ms)) return undefined;
  return BigInt(ms) * 10000n + BigInt((value.match(/\.(\d+)/)?.[1] ?? '').padEnd(7, '0').slice(3, 7));
}
