import { detail, download, evidencePage, remoteKey, runPath, type CatalogItem } from '../../api/experiments';
import { observationLine } from '../../api/observation-lines';
import { localObservations } from './local-observations';
import { localTraffic } from './local-traffic';
import { remoteTraffic } from '../../api/traffic';
import type { LineEvidence } from './files';
import { object, rows, string, type EvidenceAccess, type ExperimentRun, type Row } from './model';

export function localAccess(files: Map<string, File>, readLines: (file: File) => Promise<LineEvidence>, run: Row): EvidenceAccess {
  const cache = new Map<string, ReturnType<typeof readLines>>();
  return {
    traffic: localTraffic(files.get('traffic.jsonl'), run),
    observations: localObservations(files.get('observations.jsonl'), () => {
      const file = files.get('observations.jsonl');
      if (!file) return Promise.reject(new Error('Archivo no disponible.'));
      if (!cache.has(file.name)) cache.set(file.name, readLines(file).catch(error => { cache.delete(file.name); throw error; }));
      return cache.get(file.name)!;
    }),
    async loadPage(name, filter, signal) {
      const file = files.get(name);
      if (!file) throw new Error('El archivo no está disponible en la carpeta importada.');
      const fileRevision = `${file.size}-${file.lastModified}`;
      if (filter.revision && filter.revision !== fileRevision) throw new Error('La revisión local cambió. Recargá desde la primera página.');
      signal.throwIfAborted();
      if (!cache.has(name)) cache.set(name, readLines(file).catch(error => { cache.delete(name); throw error; }));
      const all = await cache.get(name)!;
      signal.throwIfAborted();
      const matches = all.entries.filter(entry => entry.line > filter.afterLine &&
        (!filter.phase || String(entry.data.phase) === filter.phase) &&
        (!filter.destination || (name === 'observations.jsonl' ? rows(entry.data.targets).some(target => target.destination === filter.destination) : entry.data.destination === filter.destination)) &&
        (name !== 'traffic.jsonl' || !filter.faultsOnly || typeof entry.data.faultId === 'string'));
      const entries = matches.slice(0, filter.limit);
      const hasMore = matches.length > entries.length;
      return { entries, issues: all.issues, hasMore, nextAfterLine: hasMore ? entries.at(-1)!.line : null, fileRevision,
        continuation: hasMore ? 'matches' : 'end', validRecords: all.entries.length, invalidRecords: all.issues.length };
    },
    async download(name, signal) {
      signal.throwIfAborted();
      const file = files.get(name);
      if (!file) throw new Error('El archivo no está disponible.');
      return file;
    },
  };
}
export async function loadRemoteRun(item: CatalogItem, signal: AbortSignal): Promise<ExperimentRun> {
  const read = await detail(item.runKey, signal);
  const data = read.data;
  return { key: remoteKey(item.runKey), id: string(data.run?.id), folder: `results/raw/${item.runKey}`,
    importedAt: read.observedAt, origin: { kind: 'api', runKey: item.runKey, endpoint: `/api/pms${runPath(item.runKey)}` },
    run: object(data.run), metrics: data.metrics ?? undefined, issues: data.issues,
    files: new Map(data.evidence.map(file => [file.name, file])),
    access: { traffic: remoteTraffic(item.runKey), observations: { page: (q, abort) => evidencePage(item.runKey, 'observations.jsonl', q, abort),
      line: (line, q, abort) => observationLine(item.runKey, line, q, abort) },
      loadPage: (name, filter, abort) => evidencePage(item.runKey, name, filter, abort), download: (name, abort) => download(item.runKey, name, abort) } };
}
