/// <reference lib="webworker" />
import { openDB, deleteDB, type IDBPDatabase } from 'idb';
import { streamObject, sourceLines, MAX_RECORD_BYTES, MAX_RESPONSE_BYTES, LIMIT_MESSAGE } from './stream-evidence';
import { parseEvidence } from './evidence-json';
import { object, rows, string, type Row, type CollectionQuery, type CollectionPage, type EvidenceIssue, type JsonLine } from './model';
import { describeTraffic, matchesTraffic, type TrafficGroup } from './traffic-projection';
import { trafficId, trafficInstant, type TrafficQuery } from './traffic-model';
import { change, counts, globals, idText, matchesTarget, type ObservationQuery, type LineQuery, type Prior } from './observations-model';

const scope = self as DedicatedWorkerGlobalScope;
const encoder = new TextEncoder();
const databaseName = `lab-evidence-${crypto.randomUUID()}`;
const controllers = new Map<number, AbortController>();
let db: IDBPDatabase;
let files = new Map<string, File>();
let run: Row = {}; let metrics: Row | null = null;
let sampleCount = 0; let phaseCount = 0; let operationCount = 0;
let revision = ''; let indexBytes = 0;
const issues: EvidenceIssue[] = [];
let observationBuild: Promise<void> | undefined; let trafficBuild: Promise<void> | undefined;
let observationCount = 0; let trafficCount = 0; let eventCount = 0; let requestCount = 0; let invalidTraffic = 0;
const trafficIssues: string[] = [];
const options = { methods: new Set<string>(), events: new Set<string>(), faultIds: new Set<string>() };
type RecordEntry = { collection: string; phase: number; index: number; data: Row; sort: string };
type EventEntry = JsonLine & { requestId: string; forward?: (string | number)[] };
type RequestEntry = { id: string; first: number; summary: Row; sequence: string; applied: string[] };

function bytes(value: unknown) { return encoder.encode(JSON.stringify(value)).length; }
function budget(value: unknown) { const size = bytes(value); if (size > MAX_RECORD_BYTES) throw new Error(LIMIT_MESSAGE); indexBytes += size * 3; if (indexBytes > 512 * 1024 * 1024) throw new Error('La importación supera la cuota local de índices de 512 MiB.'); }
function file(name: string) { const value = files.get(name); if (!value) throw new Error(`${name} no está disponible.`); return value; }
function fileRevision(name: string) { const value = file(name); return `${value.size}-${value.lastModified}`; }
function checkRevision(expected: string | undefined, current: string) { if (expected && expected !== current) throw new Error('La revisión cambió. Recargá desde el inicio.'); }
async function* walk(store: string, index: string | null, range: IDBKeyRange | undefined, key: (value: any) => IDBValidKey, signal: AbortSignal): AsyncGenerator<any> {
  let after: IDBValidKey | undefined;
  for (;;) {
    signal.throwIfAborted();
    const bounds = after === undefined ? range : range?.upper !== undefined ? IDBKeyRange.bound(after, range.upper, true, range.upperOpen) : IDBKeyRange.lowerBound(after, true);
    const values = index ? await db.getAllFromIndex(store, index, bounds, 16) : await db.getAll(store, bounds, 16);
    if (!values.length) break;
    for (const value of values) { signal.throwIfAborted(); yield value; }
    after = key(values.at(-1));
  }
}
async function initialize(entries: [string, File][], signal: AbortSignal) {
  files = new Map(entries);
  db = await openDB(databaseName, 1, { upgrade(database) {
    const records = database.createObjectStore('records', { keyPath: ['collection', 'phase', 'index'] });
    records.createIndex('order', ['collection', 'phase', 'sort', 'index']);
    records.createIndex('collection', ['collection', 'phase']);
    database.createObjectStore('lines', { keyPath: 'line' });
    const events = database.createObjectStore('events', { keyPath: 'line' }); events.createIndex('request', 'requestId'); events.createIndex('forward', 'forward');
    const requests = database.createObjectStore('requests', { keyPath: 'id' }); requests.createIndex('first', 'first');
    database.createObjectStore('overtaken');
  } });
  let batch: RecordEntry[] = [];
  async function flush() {
    if (!batch.length) return;
    const tx = db.transaction('records', 'readwrite'); for (const entry of batch) tx.store.put(entry); await tx.done; batch = [];
  }
  function insert(collection: string, phase: number, index: number, data: unknown) {
    const row = object(data); const sort = collection === 'sample' ? [row.id, row.resourceId, row.rateId].map(value => string(value).split('').map(character => character.charCodeAt(0).toString(16).padStart(4, '0')).join('')).join('/') : '';
    const entry = { collection, phase, index, data: row, sort }; budget(entry); batch.push(entry);
  }
  const rootFields = ['id', 'strategy', 'scenario', 'createdAtUtc', 'workloadStartedAtUtc', 'measurementEndedAtUtc', 'finishedAtUtc', 'finalStableAtUtc', 'status', 'error', 'inputSha256', 'channels', 'brokerOutages', 'collectionErrors', 'codeVersion', 'gitCommit', 'commit'];
  const phaseFields = ['index', 'step', 'requestId', 'activationStartedAtUtc', 'activationAcceptedAtUtc', 'activationError', 'startedAtUtc', 'observedAtUtc'];
  let currentPhase = -1; let phase: Row = {};
  function flushPhase() { if (currentPhase >= 0) { insert('phases', 0, currentPhase, phase); phaseCount++; } }
  try {
    await streamObject(file('run.json'), [...rootFields.map(k => `$.${k}`), '$.sample.*', ...phaseFields.map(k => `$.phases.*.${k}`), '$.phases.*.expected.*', '$.phases.*.mutations.*'], (path, value) => {
      if (path.length === 1) run[String(path[0])] = value;
      else if (path[0] === 'sample') { insert('sample', 0, Number(path[1]), value); sampleCount++; }
      else if (path[0] === 'phases') {
        const ordinal = Number(path[1]); if (ordinal !== currentPhase) { flushPhase(); currentPhase = ordinal; phase = {}; }
        if (path.length === 3) phase[String(path[2])] = value;
        else {
          const collection = String(path[2]); insert(collection, ordinal + 1, Number(path[3]), value);
          const counter = collection === 'expected' ? 'expectedCount' : 'confirmationCount'; phase[counter] = Number(phase[counter] ?? 0) + 1;
          const time = string(object(value).confirmedAtUtc);
          if (collection === 'mutations' && time) {
            if (!phase.firstConfirmedAtUtc || Date.parse(time) < Date.parse(string(phase.firstConfirmedAtUtc))) phase.firstConfirmedAtUtc = time;
            if (!phase.lastConfirmedAtUtc || Date.parse(time) > Date.parse(string(phase.lastConfirmedAtUtc))) phase.lastConfirmedAtUtc = time;
          }
        }
      }
    }, flush, signal);
    flushPhase(); await flush();
  } catch { throw new Error('run.json es inválido, incompleto o supera el presupuesto de registros.'); }
  if (!string(run.id).trim()) throw new Error('run.json no contiene un ID válido.');
  if (files.has('metrics.json')) {
    const result: Row = {};
    const fields = ['id', 'strategy', 'pace', 'status', 'observationSeconds', 'convergenceSeconds', 'finalTargetConvergenceRate', 'operationConvergenceRate', 'confirmedWorkloadUnits', 'verifiedWorkloadUnits', 'throughputPerSecond', 'httpAttempts', 'externalHttpRequests', 'externalWriteRequests', 'nativeDeliveryAttempts', 'nativeDeliveryRetries', 'externalDuplicates', 'knownExternalDuplicates', 'unattributedA', 'unattributedB'];
    try {
      await streamObject(file('metrics.json'), [...fields.map(k => `$.${k}`), '$.operations.*', '$.faults.*', '$.journalOutcomes.*'], (path, value) => {
        if (path.length === 1) result[String(path[0])] = value;
        else { insert(String(path[0]), 0, Number(path[1]), value); if (path[0] === 'operations') operationCount++; }
      }, flush, signal);
      if (result.id !== run.id) issues.push({ file: 'metrics.json', code: 'metrics_id_mismatch', message: 'El ID difiere de run.json.' });
      else { metrics = result; for (const key of ['strategy', 'status']) if (result[key] !== run[key]) issues.push({ file: 'metrics.json', code: 'metrics_inconsistent', message: `${key} difiere de run.json.` }); }
    } catch { batch = []; issues.push({ file: 'metrics.json', code: 'invalid_json', message: 'JSON inválido, incompleto o superior al presupuesto.' }); }
  } else issues.push({ file: 'metrics.json', code: 'missing_file', message: 'Archivo faltante.' });
  revision = `local:${fileRevision('run.json')}:${files.has('metrics.json') ? fileRevision('metrics.json') : 'missing'}`;
  const result = { run, metrics, sampleCount, phaseCount, operationCount, revision, processing: { status: 'ready' }, issues };
  if (bytes(result) > MAX_RESPONSE_BYTES) throw new Error(LIMIT_MESSAGE);
  return result;
}

async function collection(name: string, q: CollectionQuery, signal: AbortSignal): Promise<CollectionPage> {
  const parts = name.split('/'); const c = parts.length === 3 ? parts[2] : name; const p = parts.length === 3 ? Number(parts[1]) : 0;
  if (!['sample', 'phases', 'operations', 'mutations', 'expected', 'faults', 'journalOutcomes'].includes(c)) throw new Error('Colección inválida.');
  if (['operations', 'faults', 'journalOutcomes'].includes(c) && !metrics) throw new Error('Las métricas no tienen identidad validada.');
  checkRevision(q.revision, revision);
  const signature = JSON.stringify([name, q.phase, q.propertyId, q.destination, q.outcome, q.search, revision]);
  let after: IDBValidKey | undefined;
  if (q.cursor) { const cursor = JSON.parse(q.cursor); if (cursor.signature !== signature) throw new Error('El cursor no corresponde a esta consulta.'); after = cursor.after; }
  const range = after ? IDBKeyRange.bound(after, [c, p, []], true, true) : IDBKeyRange.bound([c, p], [c, p, []], false, true);
  const items: CollectionPage['items'] = []; let responseBytes = 2048; let hasMore = false; let last: IDBValidKey | undefined;
  for await (const entry of walk('records', 'order', range, e => [e.collection, e.phase, e.sort, e.index], signal)) {
    const row = entry.data as Row;
    const snapshot = object(row.source);
    const propertyId = row.propertyId ?? row.id ?? object(snapshot.content).propertyId;
    const destination = row.destination ?? object(snapshot.publication).channelCode;
    if (q.propertyId && propertyId !== q.propertyId || q.destination && destination !== q.destination || q.outcome && row.outcome !== q.outcome || q.phase && row.phase !== q.phase || q.search && !string(row.id).includes(q.search)) continue;
    const size = bytes(row) + 64;
    if (items.length === (q.limit ?? 50) || responseBytes + size > MAX_RESPONSE_BYTES) { if (!items.length) throw new Error(LIMIT_MESSAGE); hasMore = true; break; }
    items.push({ index: entry.index, data: row }); responseBytes += size; last = [entry.collection, entry.phase, entry.sort, entry.index];
  }
  const filtered = !!(q.propertyId || q.destination || q.outcome || q.phase || q.search);
  return { items, revision, nextCursor: hasMore ? JSON.stringify({ signature, after: last }) : null, hasMore,
    total: filtered ? null : await db.countFromIndex('records', 'collection', [c, p]), issues: [] };
}

async function prepareObservations(signal: AbortSignal) {
  if (!observationBuild) observationBuild = (async () => {
    await db.clear('lines'); observationCount = 0; let batch: Row[] = [];
    async function flush() { const tx = db.transaction('lines', 'readwrite'); for (const row of batch) tx.store.put(row); await tx.done; batch = []; }
    for await (const line of sourceLines(file('observations.jsonl'), signal)) {
      const row = { line: line.line, offset: line.offset, length: line.length }; budget(row); batch.push(row); observationCount = line.line;
      if (batch.length >= 500) await flush();
    }
    if (batch.length) await flush();
  })().catch(error => { observationBuild = undefined; throw error; });
  await observationBuild;
}
async function observationAt(line: number): Promise<{ data?: Row; rawText?: string; kind: string }> {
  const entry = await db.get('lines', line); if (!entry) return { kind: 'missing' };
  const rawText = await file('observations.jsonl').slice(entry.offset, entry.offset + entry.length).text();
  if (!rawText.trim()) return { kind: 'empty', rawText };
  try { const data = object(parseEvidence(rawText)); if (!Array.isArray(data.targets) || typeof data.phase !== 'number') throw new Error(); return { kind: 'valid', data }; }
  catch { return { kind: 'invalid', rawText }; }
}
async function observations(q: ObservationQuery, signal: AbortSignal) {
  await prepareObservations(signal); const rev = fileRevision('observations.jsonl'); checkRevision(q.revision, rev);
  let previous: Record<string, Prior> = {};
  if (q.projection === 'timeline' && q.afterLine > 0) {
    if (!q.context) throw new Error('Falta contexto de evolución.'); const context = JSON.parse(q.context);
    if (context.revision !== rev || context.propertyId !== q.propertyId || context.afterLine !== q.afterLine) throw new Error('El contexto cambió.'); previous = context.previous;
  }
  let physical = q.afterLine; let scanned = 0; let valid = 0; let more = false; let responseBytes = 4096;
  const entries: JsonLine[] = []; const warnings: string[] = [];
  while (physical < observationCount && scanned < 10000) {
    signal.throwIfAborted(); physical++; scanned++;
    const observation = await observationAt(physical); const row = observation.data;
    if (!row) { previous = {}; if (observation.kind === 'invalid') warnings.push(`L${physical}: registro inválido.`); continue; }
    valid++; const targets = rows(row.targets); let visible = targets.filter(t => matchesTarget(t, q));
    const changes: ReturnType<typeof change>[] = []; const ambiguous: string[] = []; const updates: Record<string, Prior> = {};
    if (q.projection === 'timeline') {
      visible = [];
      for (const destination of ['ota-a', 'ota-b']) {
        const group = targets.filter(t => idText(t.propertyId) === q.propertyId && t.destination === destination);
        if (group.length !== 1) { if (group.some(t => matchesTarget(t, q))) ambiguous.push(destination); continue; }
        const target = group[0]; const delta = change(row, target, previous[destination]);
        if (matchesTarget(target, q) && (!q.changesOnly || delta.kind !== 'unchanged')) { visible.push(target); changes.push(delta); }
        updates[destination] = { line: physical, phase: row.phase, atUtc: target.atUtc, target };
      }
    }
    const matches = (!q.phase || String(row.phase) === q.phase) && (visible.length > 0 || ambiguous.length > 0 || q.projection === 'summary' && !q.propertyId && !q.destination && q.state === 'all');
    if (matches) {
      const data = { ...globals(row), summary: counts(targets), visible: counts(visible), ...(q.projection === 'timeline' ? { targets: visible, changes, ambiguousPairs: ambiguous } : {}) };
      const size = bytes(data) + 64;
      if (entries.length === q.limit || responseBytes + size > MAX_RESPONSE_BYTES) { if (!entries.length) throw new Error(LIMIT_MESSAGE); more = true; physical--; break; }
      entries.push({ line: physical, data }); responseBytes += size;
    }
    if (q.projection === 'timeline') for (const destination of ['ota-a', 'ota-b']) { if (updates[destination]) previous[destination] = updates[destination]; else delete previous[destination]; }
  }
  const continuation = more ? 'matches' : physical >= observationCount ? 'end' : 'scan-limit'; const hasMore = continuation !== 'end';
  return { entries, issues: warnings, nextAfterLine: hasMore ? physical : null, hasMore, fileRevision: rev, continuation, scannedLines: scanned, validRecords: valid, invalidRecords: warnings.length,
    nextContext: hasMore && q.projection === 'timeline' ? JSON.stringify({ revision: rev, propertyId: q.propertyId, afterLine: physical, previous }) : undefined };
}
async function observationLine(line: number, q: LineQuery, signal: AbortSignal) {
  await prepareObservations(signal); const rev = fileRevision('observations.jsonl'); checkRevision(q.revision, rev);
  const result = await observationAt(line); const row = result.data; const targetAfter = q.targetAfter ?? 0;
  const base = { kind: result.kind, line, fileRevision: rev, totalTargets: 0, targetAfter, hasMoreTargets: false, excluded: false, rawText: result.rawText };
  if (!row) return base;
  const targets = rows(row.targets).map((target, index) => ({ target, index })); const visible = targets.filter(t => matchesTarget(t.target, q)); const selected = visible.slice(targetAfter, targetAfter + (q.targetLimit ?? 50));
  const value = { ...base, totalTargets: visible.length, hasMoreTargets: targetAfter + selected.length < visible.length,
    excluded: !!q.phase && String(row.phase) !== q.phase || visible.length === 0 && targets.length > 0,
    data: q.raw ? row : { ...globals(row), summary: counts(targets.map(t => t.target)), visible: counts(visible.map(t => t.target)), targets: selected.map(t => t.target), targetIndexes: selected.map(t => t.index) } };
  if (bytes(value) > MAX_RESPONSE_BYTES) throw new Error(LIMIT_MESSAGE); return value;
}

async function loadGroup(id: string): Promise<TrafficGroup> {
  const entries: EventEntry[] = []; let size = 0;
  const tx = db.transaction('events'); let cursor = await tx.store.index('request').openCursor(id);
  while (cursor) {
    const value = cursor.value as EventEntry; size += bytes(value);
    if (size > MAX_RECORD_BYTES || entries.length >= 20000) throw new Error(LIMIT_MESSAGE);
    entries.push(value); cursor = await cursor.continue();
  }
  return { id, entries, first: entries[0]?.line ?? 0, summary: {}, sequence: 'unknown', applied: new Set() };
}
async function prepareTraffic(signal: AbortSignal) {
  if (!trafficBuild) trafficBuild = (async () => {
    await db.clear('events'); await db.clear('requests'); await db.clear('overtaken'); trafficCount = 0; eventCount = 0; requestCount = 0; invalidTraffic = 0;
    let batch: EventEntry[] = []; let batchBytes = 0;
    async function flush() { const tx = db.transaction('events', 'readwrite'); for (const entry of batch) tx.store.put(entry); await tx.done; batch = []; batchBytes = 0; }
    for await (const line of sourceLines(file('traffic.jsonl'), signal)) {
      trafficCount = line.line;
      if (!line.text.trim()) continue;
      try {
        const data = object(parseEvidence(line.text)); if (!string(data.event)) throw new Error();
        const requestId = trafficId(data.requestId); const entry: EventEntry = { line: line.line, data, requestId };
        const time = trafficInstant(data.atUtc);
        if (data.event === 'forward' && time !== undefined) entry.forward = [string(data.destination), string(data.method), string(data.path), time.toString().padStart(24, '0'), line.line];
        budget(entry); batch.push(entry); batchBytes += bytes(entry); eventCount++;
        for (const [name, field] of [['methods', 'method'], ['events', 'event'], ['faultIds', 'faultId']] as const) if (typeof data[field] === 'string' && options[name].size < 200) options[name].add(data[field] as string);
        if (!requestId && trafficIssues.length < 100) trafficIssues.push(`L${line.line}: falta requestId.`);
      } catch (error) { if (error instanceof Error && error.message.includes('presupuesto') || error instanceof Error && error.message.includes('cuota')) throw error; invalidTraffic++; if (trafficIssues.length < 100) trafficIssues.push(`L${line.line}: registro inválido.`); }
      if (batch.length >= 500 || batchBytes >= MAX_RESPONSE_BYTES) await flush();
    }
    if (batch.length) await flush();
    const needsOvertaken = rows(object(run.scenario).faults).some(rule => rule.kind === 'reorder' && (rule.strategy == null || rule.strategy === run.strategy));
    let endpoint = ''; let instant = ''; let maximum: bigint | undefined; let instantMaximum: bigint | undefined;
    if (needsOvertaken) for await (const entry of walk('events', 'forward', undefined, e => e.forward, signal)) {
      const key = JSON.stringify(entry.forward.slice(0, 3)); const time = String(entry.forward[3]);
      if (key !== endpoint) { endpoint = key; instant = ''; maximum = undefined; instantMaximum = undefined; }
      if (time !== instant) { if (instantMaximum !== undefined && (maximum === undefined || instantMaximum > maximum)) maximum = instantMaximum; instantMaximum = undefined; instant = time; }
      if (/^-?\d+$/.test(entry.requestId)) { const id = BigInt(entry.requestId); if (maximum !== undefined && id < maximum) await db.put('overtaken', true, entry.line); if (instantMaximum === undefined || id > instantMaximum) instantMaximum = id; }
    }
    let lastId = ''; let requestBatch: RequestEntry[] = [];
    async function flushRequests() { const tx = db.transaction('requests', 'readwrite'); for (const request of requestBatch) tx.store.put(request); await tx.done; requestBatch = []; }
    for await (const entry of walk('events', 'request', undefined, e => e.requestId, signal)) {
      signal.throwIfAborted(); if (!entry.requestId || entry.requestId === lastId) continue; lastId = entry.requestId;
      const group = await loadGroup(lastId); const overtaken = new Set<number>();
      if (needsOvertaken) for (const event of group.entries) if (await db.get('overtaken', event.line)) overtaken.add(event.line);
      describeTraffic(group, run, overtaken, invalidTraffic > 0 || trafficIssues.length > 0);
      const record = { id: group.id, first: group.first, summary: group.summary, sequence: group.sequence, applied: [...group.applied] }; budget(record); requestBatch.push(record); requestCount++;
      if (requestBatch.length >= 500) await flushRequests();
    }
    if (requestBatch.length) await flushRequests();
  })().catch(error => { trafficBuild = undefined; throw error; });
  await trafficBuild;
}
function groupFrom(record: RequestEntry | undefined): TrafficGroup | undefined { return record ? { id: record.id, first: record.first, entries: [], summary: record.summary, sequence: record.sequence as TrafficGroup['sequence'], applied: new Set(record.applied) } : undefined; }
async function traffic(q: TrafficQuery, signal: AbortSignal) {
  await prepareTraffic(signal); const rev = fileRevision('traffic.jsonl'); checkRevision(q.revision, rev);
  const entries: JsonLine[] = []; let more = false; let responseBytes = 4096;
  const source = q.projection === 'requests' ? walk('requests', 'first', IDBKeyRange.lowerBound(q.afterLine, true), e => e.first, signal) : walk('events', null, IDBKeyRange.lowerBound(q.afterLine, true), e => e.line, signal);
  for await (const record of source) {
    let match: boolean; let entry: JsonLine;
    if (q.projection === 'requests') {
      const group = groupFrom(record)!; const events = (await loadGroup(record.id)).entries;
      match = events.some(event => matchesTraffic(event, q, group)); entry = { line: record.first, data: record.summary };
    } else {
      const request = record.requestId ? await db.get('requests', record.requestId) : undefined;
      match = matchesTraffic(record, q, groupFrom(request)); entry = { line: record.line, data: record.data };
    }
    if (!match) continue;
    const size = bytes(entry);
    if (entries.length === q.limit || responseBytes + size > MAX_RESPONSE_BYTES) { if (!entries.length) throw new Error(LIMIT_MESSAGE); more = true; break; }
    entries.push(entry); responseBytes += size;
  }
  return { entries, issues: trafficIssues, issueCount: trafficIssues.length, fileRevision: rev, continuation: more ? 'matches' : 'end', hasMore: more,
    nextAfterLine: more ? entries.at(-1)!.line : null, scannedLines: trafficCount, validRecords: eventCount, invalidRecords: invalidTraffic,
    totalEvents: eventCount, totalRequests: requestCount, matched: null, methods: [...options.methods], events: [...options.events], faultIds: [...options.faultIds] };
}
async function trafficRequest(id: string, expected: string | undefined, offset: number, signal: AbortSignal) {
  await prepareTraffic(signal); const rev = fileRevision('traffic.jsonl'); checkRevision(expected, rev);
  const record = await db.get('requests', id); const group = await loadGroup(id);
  const ordered = group.entries.sort((a, b) => { const x = trafficInstant(a.data.atUtc); const y = trafficInstant(b.data.atUtc); if (x === y) return a.line - b.line; if (x === undefined) return 1; if (y === undefined) return -1; return x < y ? -1 : 1; });
  const result = { kind: record ? 'valid' : 'missing', fileRevision: rev, summary: record?.summary, entries: ordered.slice(offset, offset + 50), totalEvents: ordered.length, offset,
    hasMore: offset + 50 < ordered.length, scannedLines: trafficCount, issues: trafficIssues, issueCount: trafficIssues.length };
  if (bytes(result) > MAX_RESPONSE_BYTES) throw new Error(LIMIT_MESSAGE); return result;
}
async function trafficLine(line: number, q: TrafficQuery, signal: AbortSignal) {
  await prepareTraffic(signal); const rev = fileRevision('traffic.jsonl'); checkRevision(q.revision, rev);
  const entry = await db.get('events', line); const request = entry?.requestId ? await db.get('requests', entry.requestId) : undefined;
  const result = { kind: entry ? 'valid' : line > trafficCount ? 'missing' : 'invalid', line, fileRevision: rev, data: entry?.data, excluded: !!entry && !matchesTraffic(entry, q, groupFrom(request)), scannedLines: trafficCount };
  if (bytes(result) > MAX_RESPONSE_BYTES) throw new Error(LIMIT_MESSAGE); return result;
}

scope.onmessage = async event => {
  const { id, method, args = [], target } = event.data;
  if (method === 'cancel') { controllers.get(target)?.abort(); return; }
  if (method === 'dispose') { for (const controller of controllers.values()) controller.abort(); db?.close(); await deleteDB(databaseName); scope.close(); return; }
  const controller = new AbortController(); controllers.set(id, controller);
  try {
    let result: unknown;
    switch (method) {
      case 'init': result = await initialize(args[0], controller.signal); break;
      case 'collection': result = await collection(args[0], args[1], controller.signal); break;
      case 'observations': result = await observations(args[0], controller.signal); break;
      case 'observationLine': result = await observationLine(args[0], args[1], controller.signal); break;
      case 'traffic': result = await traffic(args[0], controller.signal); break;
      case 'trafficRequest': result = await trafficRequest(args[0], args[1], args[2], controller.signal); break;
      case 'trafficLine': result = await trafficLine(args[0], args[1], controller.signal); break;
      default: throw new Error('Consulta local inválida.');
    }
    controller.signal.throwIfAborted(); scope.postMessage({ id, result });
  } catch (error) { scope.postMessage({ id, error: error instanceof Error ? error.name === 'QuotaExceededError' ? 'No hay espacio disponible para el índice local. Liberá la importación o consultá la API.' : error.message : 'No se pudo leer la evidencia.' }); }
  finally { controllers.delete(id); }
};
