import type { LineEvidence } from './files';
import { rows, type JsonLine } from './model';
import { change, counts, globals, idText, matchesTarget, type ObservationAccess, type Prior } from './observations-model';

export function localObservations(file: File | undefined, load: () => Promise<LineEvidence>): ObservationAccess {
  const revision = file ? `${file.size}-${file.lastModified}` : '';
  async function evidence(expected: string | undefined, signal: AbortSignal) {
    signal.throwIfAborted();
    if (!file) throw new Error('observations.jsonl no está disponible en esta importación.');
    if (file.size > 128 * 1024 * 1024) throw new Error('observations.jsonl supera el límite local de lectura de 128 MiB.');
    if (expected && expected !== revision) throw new Error('La evidencia local cambió. Recargá desde el inicio.');
    const data = await load(); signal.throwIfAborted(); return data;
  }
  return {
    async page(q, signal) {
      const all = await evidence(q.revision, signal);
      let previous: Record<string, Prior> = {};
      if (q.projection === 'timeline' && q.afterLine > 0) {
        if (!q.context) throw new Error('Falta el contexto de evolución. Recargá desde el inicio.');
        const context = JSON.parse(q.context) as { revision: string; propertyId: string; afterLine: number; previous: Record<string, Prior> };
        if (context.revision !== revision || context.propertyId !== q.propertyId || context.afterLine !== q.afterLine) throw new Error('El contexto de evolución cambió. Recargá desde el inicio.');
        previous = context.previous;
      }
      const byLine = new Map(all.entries.map(e => [e.line, e.data]));
      const invalid = new Set(all.invalidLines);
      const entries: JsonLine[] = []; const issues: string[] = [];
      let physical = q.afterLine; let scanned = 0; let valid = 0; let more = false;
      while (physical < all.lineCount && scanned < 10000) {
        signal.throwIfAborted(); physical++; scanned++;
        const row = byLine.get(physical);
        if (!row) { previous = {}; if (invalid.has(physical)) issues.push(`Línea ${physical}: registro inválido o incompleto; se omitió.`); continue; }
        valid++;
        const targets = rows(row.targets);
        let visible = targets.filter(t => matchesTarget(t, q));
        const changes: ReturnType<typeof change>[] = [];
        const ambiguous: string[] = [];
        const updates: Record<string, Prior> = {};
        if (q.projection === 'timeline') {
          visible = [];
          const selected = targets.filter(t => idText(t.propertyId) === q.propertyId);
          for (const destination of ['ota-a', 'ota-b']) {
            const group = selected.filter(t => t.destination === destination);
            if (group.length !== 1) {
              if (group.some(t => matchesTarget(t, q))) ambiguous.push(destination);
              continue;
            }
            const target = group[0];
            const delta = change(row, target, previous[destination]);
            if (matchesTarget(target, q) && (!q.changesOnly || delta.kind !== 'unchanged')) { visible.push(target); changes.push(delta); }
            updates[destination] = { line: physical, phase: row.phase, atUtc: target.atUtc, target };
          }
        }
        const matches = (!q.phase || String(row.phase) === q.phase) && (visible.length > 0 || ambiguous.length > 0 ||
          q.projection === 'summary' && !q.propertyId && !q.destination && q.state === 'all');
        if (matches && entries.length === q.limit) { more = true; physical--; break; }
        if (matches) entries.push({ line: physical, data: { ...globals(row), summary: counts(targets), visible: counts(visible),
          ...(q.projection === 'timeline' ? { targets: visible, changes, ambiguousPairs: ambiguous } : {}) } });
        if (q.projection === 'timeline') for (const dest of ['ota-a', 'ota-b']) {
          if (targets.filter(t => idText(t.propertyId) === q.propertyId && t.destination === dest).length !== 1) delete previous[dest];
          else previous[dest] = updates[dest];
        }
      }
      const continuation = more ? 'matches' : physical >= all.lineCount ? 'end' : 'scan-limit';
      const hasMore = continuation !== 'end';
      return { entries, issues, nextAfterLine: hasMore ? physical : null, hasMore, fileRevision: revision, continuation,
        scannedLines: scanned, validRecords: valid, invalidRecords: issues.length,
        nextContext: !hasMore || q.projection !== 'timeline' ? undefined : JSON.stringify({ revision, propertyId: q.propertyId, afterLine: physical, previous }) };
    },
    async line(line, q, signal) {
      const all = await evidence(q.revision, signal);
      const base = { line, fileRevision: revision, totalTargets: 0, targetAfter: q.targetAfter ?? 0, hasMoreTargets: false, excluded: false };
      if (line > all.lineCount) return { ...base, kind: 'missing' };
      const entry = all.entries.find(e => e.line === line);
      if (!entry) {
        const rawText = (await file!.text()).split(/\r?\n/)[line - 1]; signal.throwIfAborted();
        return { ...base, kind: all.invalidLines.includes(line) ? 'invalid' : 'empty', rawText };
      }
      const targets = rows(entry.data.targets).map((target, index) => ({ target, index }));
      const visible = targets.filter(t => matchesTarget(t.target, q));
      const slice = visible.slice(base.targetAfter, base.targetAfter + (q.targetLimit ?? 50));
      return { ...base, kind: 'valid', totalTargets: visible.length, hasMoreTargets: base.targetAfter + slice.length < visible.length,
        excluded: !!q.phase && String(entry.data.phase) !== q.phase || visible.length === 0 && targets.length > 0,
        data: q.raw ? entry.data : { ...globals(entry.data), summary: counts(targets.map(t => t.target)), visible: counts(visible.map(t => t.target)),
          targets: slice.map(t => t.target), targetIndexes: slice.map(t => t.index) } };
    },
  };
}
