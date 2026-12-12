import { parse } from 'lossless-json';

export type Row = Record<string, unknown>;
export const object = (value: unknown): Row => value !== null && typeof value === 'object' && !Array.isArray(value)
  ? value as Row : {};
export const rows = (value: unknown): Row[] => Array.isArray(value) ? value.map(object) : [];
export const string = (value: unknown): string => typeof value === 'string' ? value : '';
export const number = (value: unknown): number | undefined => typeof value === 'number' && Number.isFinite(value) ? value : undefined;
export const evidenceNames = ['run.json', 'metrics.json', 'metrics.csv', 'phases.csv', 'operations.csv', 'faults.csv',
  'observations.jsonl', 'traffic.jsonl'] as const;

export type ImportedRun = {
  id: string;
  folder: string;
  importedAt: string;
  files: Map<string, File>;
  run: Row;
  metrics?: Row;
  issues: string[];
};

export function codeVersion(run: ImportedRun): string | undefined {
  return [run.run.codeVersion, run.run.gitCommit, run.run.commit].map(string).map(value => value.trim()).find(Boolean);
}

// Preserve large numeric identifiers without sacrificing ordinary numeric metrics.
export function parseEvidence(text: string): unknown {
  return parse(text.replace(/^\uFEFF/, ''), null, { parseNumber: value => {
    const parsed = Number(value);
    return Number.isInteger(parsed) && !Number.isSafeInteger(parsed) ? value : parsed;
  } });
}

async function readObject(file: File): Promise<Row> {
  const value = parseEvidence(await file.text());
  if (value === null || typeof value !== 'object' || Array.isArray(value)) throw new Error('Se esperaba un objeto JSON.');
  return value as Row;
}

export async function importFolders(files: File[]): Promise<{ runs: ImportedRun[]; issues: string[] }> {
  const groups = new Map<string, Map<string, File>>();
  for (const file of files) {
    if (!evidenceNames.some(name => name === file.name)) continue;
    const path = file.webkitRelativePath || file.name;
    const folder = path.slice(0, Math.max(0, path.lastIndexOf('/'))) || 'Carpeta seleccionada';
    const group = groups.get(folder) ?? new Map<string, File>();
    group.set(file.name, file);
    groups.set(folder, group);
  }
  const issues: string[] = [];
  const runs: ImportedRun[] = [];
  for (const [folder, entries] of groups) {
    const identity = entries.get('run.json');
    if (!identity) { issues.push(`${folder}: falta run.json; no se puede identificar la corrida.`); continue; }
    try {
      const run = await readObject(identity);
      const id = string(run.id).trim();
      if (!id) throw new Error('run.json no contiene un ID de corrida válido.');
      const warnings: string[] = [];
      let metrics: Row | undefined;
      const file = entries.get('metrics.json');
      if (file) {
        try {
          const value = await readObject(file);
          if (value.id !== id) throw new Error('El ID no coincide con run.json. Las métricas se excluyeron.');
          metrics = value;
          for (const key of ['strategy', 'status']) {
            if (run[key] !== value[key]) warnings.push(`metrics.json: ${key} difiere de run.json; revisar la exportación.`);
          }
        } catch (error) { warnings.push(`metrics.json: ${error instanceof Error ? error.message : 'No se pudo leer.'}`); }
      } else warnings.push('Falta metrics.json. Se conserva la evidencia de run.json.');
      if (!Array.isArray(run.sample) || !Array.isArray(run.phases) || !Object.keys(object(run.scenario)).length)
        warnings.push('run.json contiene condiciones incompletas: revisar muestra, fases y escenario.');
      if (runs.some(item => item.id === id)) {
        issues.push(`${folder}: ID duplicado ${id}; se conservó la primera carpeta de esta selección.`);
        continue;
      }
      runs.push({ id, folder, files: entries, run, metrics, issues: warnings, importedAt: new Date().toISOString() });
    } catch (error) { issues.push(`${folder}/run.json: ${error instanceof Error ? error.message : 'No se pudo leer.'}`); }
  }
  if (!groups.size) issues.push('No se encontraron archivos del Runner. Seleccioná results/raw o una carpeta de corrida.');
  return { runs, issues };
}

export type JsonLine = { line: number; data: Row };
export type LineEvidence = { entries: JsonLine[]; issues: string[] };

// Invoked only by the explicit detail action; keep valid lines when a run was interrupted.
export async function readLines(file: File): Promise<LineEvidence> {
  const entries: JsonLine[] = [];
  const issues: string[] = [];
  const lines = (await file.text()).split(/\r?\n/);
  for (let index = 0; index < lines.length; index++) {
    if (!lines[index].trim()) continue;
    try {
      const value = parseEvidence(lines[index]);
      if (value === null || typeof value !== 'object' || Array.isArray(value)) throw new Error();
      const row = value as Row;
      if (file.name === 'observations.jsonl' && (!Array.isArray(row.targets) || number(row.phase) === undefined)) throw new Error();
      if (file.name === 'traffic.jsonl' && !string(row.event)) throw new Error();
      entries.push({ line: index + 1, data: row });
    } catch { issues.push(`Línea ${index + 1}: registro inválido o incompleto; se omitió.`); }
  }
  return { entries, issues };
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

export type Condition = { label: string; source: string; get: (run: ImportedRun) => unknown; unknown?: (value: unknown) => boolean };
const scenario = (key: string) => (run: ImportedRun) => object(run.run.scenario)[key];
export const conditions: Condition[] = [
  { label: 'Escenario', source: 'run.json · scenario.name', get: scenario('name') },
  { label: 'Muestra efectiva (propiedad, recurso y tarifa)', source: 'run.json · sample', get: run => sorted(run.run.sample), unknown: value => !Array.isArray(value) || !value.length || value.some(item =>
    !string(object(item).id) || !string(object(item).resourceId) || !string(object(item).rateId)) },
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
  { label: 'Secuencia y parámetros de fases', source: 'run.json · phases[].step', get: run => Array.isArray(run.run.phases) ? rows(run.run.phases).map(phase => phase.step) : undefined,
    unknown: value => !Array.isArray(value) || !value.length || value.some(step => !string(object(step).kind)) },
  { label: 'Fallos aplicables', source: 'run.json · scenario.faults filtrados por strategy', get: run => {
    const faults = object(run.run.scenario).faults;
    return faults === null ? [] : Array.isArray(faults) ? sorted(faults.filter(fault =>
      object(fault).strategy == null || object(fault).strategy === run.run.strategy)) : undefined;
  } },
  ...['scenario', 'workload', 'pms', 'otaA', 'otaB'].map(key => ({
    label: `SHA-256 ${key}`, source: `run.json · inputSha256.${key}`, get: (run: ImportedRun) => object(run.run.inputSha256)[key],
    unknown: (value: unknown) => !/^[a-f0-9]{64}$/i.test(string(value)),
  })),
  { label: 'Versión de código', source: 'run.json · codeVersion / gitCommit / commit', get: codeVersion },
];

export function conditionState(condition: Condition, runs: ImportedRun[]): 'Coincide' | 'Difiere' | 'Sin verificar' {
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
export function metricValue(run: ImportedRun, metric: Metric): string {
  const value = run.metrics?.[metric.key];
  return value === null && metric.native && run.run.strategy === 'e1' ? 'No aplicable' : measured(value, metric.unit === '%');
}
