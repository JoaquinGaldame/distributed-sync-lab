import type { ObservationAccess } from './observations-model';
import type { TrafficAccess } from './traffic-model';
export type Row = Record<string, unknown>;
export const object = (value: unknown): Row => value !== null && typeof value === 'object' && !Array.isArray(value)
  ? value as Row : {};
export const rows = (value: unknown): Row[] => Array.isArray(value) ? value.map(object) : [];
export const string = (value: unknown): string => typeof value === 'string' ? value : '';
export const number = (value: unknown): number | undefined => typeof value === 'number' && Number.isFinite(value) ? value : undefined;
export const evidenceNames = ['run.json', 'metrics.json', 'metrics.csv', 'phases.csv', 'operations.csv', 'faults.csv',
  'observations.jsonl', 'traffic.jsonl'] as const;

export type ExperimentOrigin =
  | { kind: 'local'; folder: string }
  | { kind: 'api'; runKey: string; endpoint: string };
export type EvidenceFile = { name: string; exists: boolean; size?: number; revision?: string };
export type JsonLine = { line: number; data: Row };
export type EvidenceIssue = { file: string; code: string; message: string; line?: number | null };
export type CollectionQuery = { cursor?: string; limit?: number; phase?: number; propertyId?: string; destination?: string; outcome?: string; search?: string; revision?: string };
export type CollectionPage = { items: { index: number; data: Row }[]; revision: string; nextCursor: string | null; hasMore: boolean; total: number | null; issues: EvidenceIssue[] };
export type EvidenceQuery = { afterLine: number; limit: number; phase?: string; destination?: string; faultsOnly?: boolean; revision?: string;
  projection?: string; propertyId?: string; state?: string; changesOnly?: boolean; context?: string };
export type EvidencePage = {
  entries: JsonLine[]; issues: string[]; nextAfterLine: number | null; hasMore: boolean; fileRevision: string;
  continuation: 'matches' | 'scan-limit' | 'end' | 'unknown';
  scannedLines?: number; validRecords?: number; invalidRecords?: number;
  nextContext?: string;
};
export type EvidenceAccess = {
  collection: (name: string, query: CollectionQuery, signal: AbortSignal) => Promise<CollectionPage>;
  dispose?: () => void;
  traffic: TrafficAccess;
  observations: ObservationAccess;
  loadPage: (name: string, query: EvidenceQuery, signal: AbortSignal) => Promise<EvidencePage>;
  download: (name: string, signal: AbortSignal) => Promise<Blob>;
};
export type ExperimentRun = {
  key: string;
  id: string;
  folder: string;
  importedAt: string;
  origin: ExperimentOrigin;
  files: Map<string, EvidenceFile>;
  run: Row;
  metrics?: Row;
  issues: string[];
  access: EvidenceAccess;
  revision?: string;
  sampleCount?: number;
  phaseCount?: number;
  operationCount?: number;
  evidenceIssues?: EvidenceIssue[];
};

export function codeVersion(run: ExperimentRun): string | undefined {
  return [run.run.codeVersion, run.run.gitCommit, run.run.commit].map(string).map(value => value.trim()).find(Boolean);
}

// Object key order and sample order do not determine experimental equivalence.
export function canonical(value: unknown): string {
  if (Array.isArray(value)) return `[${value.map(canonical).join(',')}]`;
  if (value !== null && typeof value === 'object') return `{${Object.keys(value).sort()
    .map(key => `${JSON.stringify(key)}:${canonical(object(value)[key])}`).join(',')}}`;
  return JSON.stringify(value) ?? 'undefined';
}
const sorted = (value: unknown) => Array.isArray(value)
  ? [...value].sort((a, b) => canonical(a).localeCompare(canonical(b))) : undefined;

export type Condition = { label: string; source: string; get: (run: ExperimentRun) => unknown; unknown?: (value: unknown) => boolean; collection?: 'sample' | 'phases' };
const scenario = (key: string) => (run: ExperimentRun) => object(run.run.scenario)[key];
export const conditions: Condition[] = [
  { label: 'Escenario', source: 'run.json · scenario.name', get: scenario('name') },
  { label: 'Muestra efectiva (propiedad, recurso y tarifa)', source: 'run.json · sample', collection: 'sample', get: run => run.sampleCount, unknown: value => typeof value !== 'number' || value === 0 },
  { label: 'Canales', source: 'run.json · channels', get: run => sorted(run.run.channels), unknown: value => !Array.isArray(value) || !value.length },
  ...['from', 'until', 'seed', 'sampleSize', 'pace', 'durationSeconds', 'pollSeconds', 'batchIntervalSeconds', 'setupSeconds',
    'dataset', 'profile', 'otaAProfile', 'otaBProfile'].map(key => ({
      label: ({ from: 'Inicio de calendario (inclusivo)', until: 'Fin de calendario (exclusivo)', seed: 'Semilla', sampleSize: 'Muestra solicitada', pace: 'Ritmo',
        durationSeconds: 'Límite de observación (s)', pollSeconds: 'Sondeo (s)', batchIntervalSeconds: 'Intervalo batch (s)', setupSeconds: 'Límite de preparación (s)',
        dataset: 'Procedencia del dataset', profile: 'Perfil PMS', otaAProfile: 'Perfil OTA A', otaBProfile: 'Perfil OTA B' } as Record<string, string>)[key],
      source: `run.json · scenario.${key}`, get: scenario(key),
      unknown: (value: unknown) => key === 'dataset' ? string(value).includes('Reemplazar') :
        ['profile', 'otaAProfile', 'otaBProfile'].includes(key) && !Object.keys(object(value)).length,
    })),
  { label: 'Secuencia y parámetros de fases', source: 'run.json · phases[].step', collection: 'phases', get: run => run.phaseCount, unknown: value => typeof value !== 'number' || value === 0 },
  { label: 'Fallos aplicables', source: 'run.json · scenario.faults filtrados por strategy', get: run => {
    const faults = object(run.run.scenario).faults;
    return faults === null ? [] : Array.isArray(faults) ? sorted(faults.filter(fault =>
      object(fault).strategy == null || object(fault).strategy === run.run.strategy)) : undefined;
  } },
  ...['scenario', 'workload', 'pms', 'otaA', 'otaB'].map(key => ({
    label: `SHA-256 ${key}`, source: `run.json · inputSha256.${key}`, get: (run: ExperimentRun) => object(run.run.inputSha256)[key],
    unknown: (value: unknown) => !/^[a-f0-9]{64}$/i.test(string(value)),
  })),
  { label: 'Versión de código', source: 'run.json · codeVersion / gitCommit / commit', get: codeVersion },
];

export function conditionState(condition: Condition, runs: ExperimentRun[]): 'Coincide' | 'Difiere' | 'Sin verificar' {
  const values = runs.map(condition.get);
  if (values.some(value => value == null || value === '' || condition.unknown?.(value))) return 'Sin verificar';
  return new Set(values.map(canonical)).size === 1 ? 'Coincide' : 'Difiere';
}

export type Metric = { key: string; label: string; unit: string; context: string; native?: boolean };
export const metrics: Metric[] = [
  { key: 'observationSeconds', label: 'Ventana medida', unit: 's', context: 'Desde workloadStartedAtUtc hasta el corte de medición, limitado por durationSeconds.' },
  { key: 'convergenceSeconds', label: 'Convergencia final', unit: 's', context: 'Desde el último cambio fuente confirmado hasta finalStableAtUtc. No es la duración total.' },
  { key: 'finalTargetConvergenceRate', label: 'Convergencia del último sondeo', unit: '%', context: 'Pares propiedad/destino coincidentes en la fase final.' },
  { key: 'operationConvergenceRate', label: 'Convergencia por operación', unit: '%', context: 'Unidades verificadas en ambos destinos / unidades confirmadas en ambos destinos.' },
  { key: 'confirmedWorkloadUnits', label: 'Unidades confirmadas', unit: 'unidades', context: 'Una unidad es una propiedad por fase, confirmada en ambos destinos.' },
  { key: 'verifiedWorkloadUnits', label: 'Unidades verificadas', unit: 'unidades', context: 'Propiedades por fase verificadas en ambos destinos.' },
  { key: 'throughputPerSecond', label: 'Throughput observado', unit: 'unidades/s', context: 'Unidades verificadas / ventana medida. En ritmo sequential no mide capacidad bajo carga fija.' },
  { key: 'httpAttempts', label: 'Llegadas al proxy', unit: 'solicitudes', context: 'Tráfico de la estrategia durante la ventana medida; excluye lecturas del verificador.' },
  { key: 'externalHttpRequests', label: 'Envíos externos', unit: 'solicitudes', context: 'Envíos del proxy a las OTA, incluidas copias inyectadas y lecturas de la estrategia.' },
  { key: 'externalWriteRequests', label: 'Escrituras externas', unit: 'solicitudes', context: 'Subtotal de envíos externos de escritura.' },
  { key: 'nativeDeliveryAttempts', label: 'Intentos nativos', unit: 'intentos', context: 'E2 cuenta pedidos; E3 eventos por consumidor. No son una unidad común entre estrategias.', native: true },
  { key: 'nativeDeliveryRetries', label: 'Reintentos nativos', unit: 'reintentos', context: 'Ordinal de intento mayor a uno. E1 no tiene una medida equivalente.', native: true },
  { key: 'externalDuplicates', label: 'Duplicados externos', unit: 'registros', context: 'Excedentes correlacionados al corte. Sin total verificable si quedan filas sin atribuir.' },
  { key: 'knownExternalDuplicates', label: 'Duplicados conocidos', unit: 'registros', context: 'Excedentes correlacionados conocidos en la última observación.' },
  { key: 'unattributedA', label: 'Sin atribuir en OTA A', unit: 'registros', context: 'Filas de catálogo sin correlación en la observación final.' },
  { key: 'unattributedB', label: 'Sin atribuir en OTA B', unit: 'registros', context: 'Filas de catálogo sin correlación en la observación final.' },
];

const decimal = new Intl.NumberFormat('es-AR', { maximumFractionDigits: 7 });
export function measured(value: unknown, percent = false): string {
  const numeric = number(value);
  return numeric === undefined ? 'Faltante' : `${decimal.format(numeric * (percent ? 100 : 1))}${percent ? ' %' : ''}`;
}
export function metricValue(run: ExperimentRun, metric: Metric): string {
  const value = run.metrics?.[metric.key];
  return value === null && metric.native && run.run.strategy === 'e1' ? 'No aplicable' : measured(value, metric.unit === '%');
}
