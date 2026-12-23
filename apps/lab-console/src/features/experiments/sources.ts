import { download, evidencePage, remoteKey, runPath, type CatalogItem } from '../../api/experiments';
import { observationLine } from '../../api/observation-lines';
import { remoteTraffic } from '../../api/traffic';
import { object, string, type ExperimentRun, type EvidenceFile } from './model';
import { overview, collection } from '../../api/experiment-collections';

export async function loadRemoteRun(item: CatalogItem, signal: AbortSignal): Promise<ExperimentRun> {
  const read = await overview(item.runKey, signal);
  const data = read.data;
  const phases = data.run ? await collection(item.runKey, "phases", { limit: 100, revision: data.revision }, signal) : undefined;
  if (data.run) data.run.phases = phases?.items.map(item => item.data) ?? [];
  return { key: remoteKey(item.runKey), id: string(data.run?.id), folder: `results/raw/${item.runKey}`,
    importedAt: read.observedAt, origin: { kind: 'api', runKey: item.runKey, endpoint: `/api/pms${runPath(item.runKey)}` },
    run: object(data.run), metrics: data.metrics ?? undefined, issues: data.issues.map(i => `${i.file}: ${i.message}`), evidenceIssues: data.issues,
    revision: data.revision, sampleCount: data.sampleCount, phaseCount: data.phaseCount, operationCount: data.operationCount,
    files: new Map((data.evidence as EvidenceFile[]).map(file => [file.name, file])),
    access: { collection: (name, q, abort) => collection(item.runKey, name, { ...q, revision: data.revision }, abort), traffic: remoteTraffic(item.runKey), observations: { page: (q, abort) => evidencePage(item.runKey, 'observations.jsonl', q, abort),
      line: (line, q, abort) => observationLine(item.runKey, line, q, abort) },
      loadPage: (name, filter, abort) => evidencePage(item.runKey, name, filter, abort), download: (name, abort) => download(item.runKey, name, abort) } };
}
