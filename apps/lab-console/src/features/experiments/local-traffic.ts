import { parseEvidence } from './files';
import { object, string, type JsonLine, type Row } from './model';
import { describeTraffic, matchesTraffic, overtakenForwards, type TrafficGroup } from './traffic-projection';
import { trafficId, trafficInstant, type TrafficAccess } from './traffic-model';

export function localTraffic(file: File | undefined, run: Row): TrafficAccess {
  let lines: string[] | undefined;
  let initialization: Promise<void> | undefined;
  let scanned = 0; let complete = false;
  const entries: JsonLine[] = []; const issues: string[] = []; const invalid = new Set<number>();
  const groups = new Map<string, TrafficGroup>();
  const fileRevision = file ? `${file.size}-${file.lastModified}` : '';
  const limitMessage = 'La consulta agrupada admite hasta 32 MiB, 50000 líneas y 65536 caracteres por línea. Descargá el archivo original para investigar evidencia mayor.';
  // Local Files are immutable and this closure is replaced on every import.
  let queue: Promise<unknown> = Promise.resolve();
  async function prepare(revision: string | undefined, signal: AbortSignal) {
    if (!file) throw new Error('El archivo traffic.jsonl no está disponible en la carpeta importada.');
    if (revision && revision !== fileRevision) throw new Error('La revisión cambió. Recargá Tráfico HTTP desde el inicio.');
    if (file.size > 32 * 1024 * 1024) throw new Error(limitMessage);
    signal.throwIfAborted();
    if (!initialization) initialization = file.text().then(text => {
      const result = text.split(/\r\n|\n|\r/); if (result.at(-1) === '') result.pop();
      if (result.length > 50000 || result.some(line => line.length > 65536)) throw new Error(limitMessage);
      lines = result;
    }).catch(error => { initialization = undefined; throw error; });
    await initialization;
    const task = queue.then(async () => {
      signal.throwIfAborted();
      if (complete) return;
      const end = Math.min(scanned + 10000, lines!.length);
      while (scanned < end) {
        if (scanned % 256 === 0) { await new Promise<void>(resolve => setTimeout(resolve, 0)); signal.throwIfAborted(); }
        const text = lines![scanned++];
        if (!text.trim()) continue;
        try {
          const row = object(parseEvidence(text)); if (!string(row.event)) throw new Error();
          const entry = { line: scanned, data: row }; entries.push(entry);
          const id = trafficId(row.requestId);
          if (!id) { issues.push(`L${scanned}: evento sin requestId; disponible solo en Eventos.`); continue; }
          let group = groups.get(id);
          if (!group) { group = { id, entries: [], first: scanned, summary: {}, sequence: 'unknown', applied: new Set() }; groups.set(id, group); }
          group.entries.push(entry);
        } catch { invalid.add(scanned); issues.push(`L${scanned}: registro inválido o incompleto; se omitió.`); }
      }
      if (scanned === lines!.length) {
        const overtaken = overtakenForwards(entries);
        for (const group of groups.values()) describeTraffic(group, run, overtaken, issues.length > 0);
        complete = true;
      }
    });
    queue = task.catch(() => {}); await task; signal.throwIfAborted();
  }
  const values = (key: string) => [...new Set(entries.map(e => e.data[key]).filter((v): v is string => typeof v === 'string'))];
  return {
    async page(q, signal) {
      await prepare(q.revision, signal);
      const matches = !complete ? [] : q.projection === 'requests' ? [...groups.values()].filter(g => g.entries.some(e => matchesTraffic(e, q, g)))
        .map(g => ({ line: g.first, data: g.summary })) : entries.filter(e => matchesTraffic(e, q, groups.get(trafficId(e.data.requestId))));
      const remaining = matches.filter(e => e.line > q.afterLine); const page = remaining.slice(0, q.limit); const more = remaining.length > page.length;
      return { entries: page, issues: issues.slice(0, 100), issueCount: issues.length, fileRevision,
        continuation: !complete ? 'scan-limit' : more ? 'matches' : 'end', hasMore: !complete || more,
        nextAfterLine: !complete ? q.afterLine : more ? page.at(-1)!.line : null, scannedLines: scanned,
        validRecords: entries.length, invalidRecords: invalid.size, totalEvents: complete ? entries.length : null,
        totalRequests: complete ? groups.size : null, matched: complete ? matches.length : null,
        methods: values('method').slice(0, 200), events: values('event').slice(0, 200), faultIds: values('faultId').slice(0, 200) };
    },
    async request(id, revision, offset, signal) {
      await prepare(revision, signal); const group = complete ? groups.get(id) : undefined;
      const ordered = group ? [...group.entries].sort((a, b) => {
        const x = trafficInstant(a.data.atUtc); const y = trafficInstant(b.data.atUtc);
        if (x === y) return a.line - b.line; if (x === undefined) return 1; if (y === undefined) return -1; return x < y ? -1 : 1;
      }) : [];
      return { kind: !complete ? 'scan-limit' : group ? 'valid' : 'missing', fileRevision, summary: group?.summary,
        entries: ordered.slice(offset, offset + 50), totalEvents: ordered.length, offset, hasMore: offset + 50 < ordered.length,
        scannedLines: scanned, issues: issues.slice(0, 100), issueCount: issues.length };
    },
    async line(line, q, signal) {
      await prepare(q.revision, signal); const entry = complete ? entries.find(e => e.line === line) : undefined;
      return { kind: !complete ? 'scan-limit' : line > scanned ? 'missing' : entry ? 'valid' : invalid.has(line) ? 'invalid' : 'empty',
        line, fileRevision, scannedLines: scanned, data: entry?.data, excluded: !!entry && !matchesTraffic(entry, q, groups.get(trafficId(entry.data.requestId))) };
    },
  };
}
