import { parse } from 'lossless-json';

import { evidenceNames, number, object, string, type Row, type ExperimentRun } from './model';
import { localAccess } from './sources';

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

export async function importFolders(files: File[]): Promise<{ runs: ExperimentRun[]; issues: string[] }> {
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
  const runs: ExperimentRun[] = [];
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
      runs.push({ key: `local:${folder}`, id, folder, origin: { kind: 'local', folder },
        files: new Map([...entries].map(([name, file]) => [name, { name, exists: true, size: file.size }])),
        access: localAccess(entries, readLines, run), run, metrics, issues: warnings, importedAt: new Date().toISOString() });
    } catch (error) { issues.push(`${folder}/run.json: ${error instanceof Error ? error.message : 'No se pudo leer.'}`); }
  }
  if (!groups.size) issues.push('No se encontraron archivos del Runner. Seleccioná results/raw o una carpeta de corrida.');
  return { runs, issues };
}

export type JsonLine = { line: number; data: Row };
export type LineEvidence = { entries: JsonLine[]; issues: string[]; lineCount: number; invalidLines: number[] };

// Invoked only by the explicit detail action; keep valid lines when a run was interrupted.
export async function readLines(file: File): Promise<LineEvidence> {
  const entries: JsonLine[] = [];
  const issues: string[] = [];
  const invalidLines: number[] = [];
  const lines = (await file.text()).split(/\r?\n/);
  if (lines.at(-1) === '') lines.pop();
  for (let index = 0; index < lines.length; index++) {
    if (!lines[index].trim()) continue;
    try {
      const value = parseEvidence(lines[index]);
      if (value === null || typeof value !== 'object' || Array.isArray(value)) throw new Error();
      const row = value as Row;
      if (file.name === 'observations.jsonl' && (!Array.isArray(row.targets) || number(row.phase) === undefined)) throw new Error();
      if (file.name === 'traffic.jsonl' && !string(row.event)) throw new Error();
      entries.push({ line: index + 1, data: row });
    } catch { invalidLines.push(index + 1); issues.push(`Línea ${index + 1}: registro inválido o incompleto; se omitió.`); }
  }
  return { entries, issues, lineCount: lines.length, invalidLines };
}

