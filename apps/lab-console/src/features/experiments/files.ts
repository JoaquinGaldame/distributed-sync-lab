import { evidenceNames, type ExperimentRun } from './model';
import { importWorkerFolder } from './worker-source';
export { parseEvidence } from './evidence-json';

export async function importFolders(files: File[], signal = new AbortController().signal): Promise<{ runs: ExperimentRun[]; issues: string[] }> {
  const groups = new Map<string, Map<string, File>>();
  for (const file of files) {
    if (!evidenceNames.some(name => name === file.name)) continue;
    const path = file.webkitRelativePath || file.name;
    const folder = path.slice(0, Math.max(0, path.lastIndexOf('/'))) || 'Carpeta seleccionada';
    const group = groups.get(folder) ?? new Map<string, File>(); group.set(file.name, file); groups.set(folder, group);
  }
  const issues: string[] = []; const runs: ExperimentRun[] = [];
  try {
    for (const [folder, entries] of groups) {
      signal.throwIfAborted();
      if (!entries.has('run.json')) { issues.push(`${folder}: falta run.json.`); continue; }
      try {
        const run = await importWorkerFolder(folder, entries, signal);
        if (runs.some(previous => previous.id === run.id)) { run.access.dispose?.(); issues.push(`${folder}: ID duplicado; se conserv? la primera carpeta.`); }
        else runs.push(run);
      } catch (error) {
        signal.throwIfAborted(); issues.push(`${folder}: ${error instanceof Error ? error.message : 'No se pudo importar.'}`);
      }
    }
  } catch (error) { for (const run of runs) run.access.dispose?.(); throw error; }
  if (!groups.size) issues.push('No se encontraron archivos de evidencia.');
  return { runs, issues };
}

