import { object, rows, string, type JsonLine, type Row } from './model';
import { eventDescriptions, trafficId, trafficInstant, type TrafficQuery } from './traffic-model';

export type TrafficGroup = { id: string; entries: JsonLine[]; first: number; summary: Row; applied: Set<string>; sequence: string };
const values = (entries: JsonLine[], key: string) => [...new Set(entries.map(e => e.data[key]).filter((v): v is string => typeof v === 'string'))];
const statusNumber = (value: unknown) => typeof value === 'number' && Number.isInteger(value) ? value : undefined;
const numericId = (value: unknown): bigint | undefined => /^[+-]?\d+$/.test(trafficId(value)) ? BigInt(trafficId(value)) : undefined;

// Mirrors Evidence.MeasureFault for known proxy kinds; these are descriptive
// classifications, not replacements for metrics.json.faults or faults.csv.
export function overtakenForwards(entries: JsonLine[]): Set<number> {
  const endpoints = new Map<string, { line: number; at: bigint; id: bigint }[]>();
  for (const entry of entries) {
    if (entry.data.event !== 'forward') continue;
    const at = trafficInstant(entry.data.atUtc); const id = numericId(entry.data.requestId);
    if (at === undefined || id === undefined) continue;
    const key = JSON.stringify([entry.data.destination ?? null, entry.data.method ?? null, entry.data.path ?? null]);
    const group = endpoints.get(key) ?? []; group.push({ line: entry.line, at, id }); endpoints.set(key, group);
  }
  const result = new Set<number>();
  for (const group of endpoints.values()) {
    group.sort((a, b) => a.at < b.at ? -1 : a.at > b.at ? 1 : a.line - b.line);
    let maximum: bigint | undefined; let position = 0;
    while (position < group.length) {
      let end = position + 1; while (end < group.length && group[end].at === group[position].at) end++;
      for (let i = position; i < end; i++) if (maximum !== undefined && group[i].id < maximum) result.add(group[i].line);
      for (let i = position; i < end; i++) if (maximum === undefined || group[i].id > maximum) maximum = group[i].id;
      position = end;
    }
  }
  return result;
}

export function describeTraffic(group: TrafficGroup, run: Row, overtaken: Set<number>, damaged: boolean) {
  const entries = group.entries;
  const ingress = entries.filter(e => e.data.event === 'ingress');
  const finish = entries.filter(e => e.data.event === 'finish');
  const rules = rows(object(run.scenario).faults).filter(f => f.strategy == null || f.strategy === run.strategy);
  const faults = values(entries, 'faultId');
  const applications = faults.map(id => {
    const rulesForId = rules.filter(f => f.id === id);
    const kind = rulesForId.length === 1 ? string(rulesForId[0].kind) : '';
    const related = entries.filter(e => e.data.faultId === id);
    let applied: boolean | undefined;
    switch (kind) {
      case 'unknown': applied = related.some(e => e.data.event === 'response_discarded'); break;
      case 'duplicate': applied = related.some(e => e.data.event === 'forward' && e.data.copy === 2); break;
      case 'http429': case 'http5xx': applied = related.some(e => e.data.event === 'proxy_response'); break;
      case 'unavailable': case 'timeout': case 'latency': applied = related.some(e => e.data.event === 'ingress'); break;
      case 'reorder': {
        const delayed = related.find(e => e.data.event === 'forward');
        applied = !!delayed && overtaken.has(delayed.line);
        break;
      }
    }
    if (trafficInstant(run.workloadStartedAtUtc) === undefined) applied = undefined;
    if (applied) group.applied.add(id);
    return { id, kind: kind || null, state: applied ? 'applied' : applied === false && !damaged && ingress.length === 1 && finish.length === 1 ? 'not-observed' : 'unknown' };
  });
  const interrupted = entries.some(e => ['cancelled', 'transport_error'].includes(string(e.data.event)));
  const responseMissing = entries.some(e => ['upstream_response', 'proxy_response', 'response_discarded'].includes(string(e.data.event)) &&
    !(typeof e.data.status === 'number' && Number.isInteger(e.data.status) && e.data.status >= 100 && e.data.status <= 599));
  const unknownEvent = entries.some(e => !Object.hasOwn(eventDescriptions, string(e.data.event)));
  const missingRuleEvents = entries.filter(e => e.data.faultId !== null && !string(e.data.faultId).trim()).length;
  const sends = entries.filter(e => e.data.event === 'forward');
  const responseCopies = new Set(entries.filter(e => e.data.event === 'upstream_response').map(e => statusNumber(e.data.copy)).filter(v => v !== undefined));
  const unmatchedSend = sends.some(e => { const copy = statusNumber(e.data.copy); return copy !== undefined && !responseCopies.has(copy); });
  const unspecifiedCopy = sends.some(e => statusNumber(e.data.copy) === undefined);
  const noOutcome = !interrupted && !entries.some(e => ['upstream_response', 'proxy_response', 'response_discarded'].includes(string(e.data.event)));
  const ambiguous = ['destination', 'method', 'path'].some(key => values(entries, key).length !== 1 || entries.some(e => typeof e.data[key] !== 'string'));
  const start = ingress.length === 1 ? trafficInstant(ingress[0].data.atUtc) : undefined;
  const end = finish.length === 1 ? trafficInstant(finish[0].data.atUtc) : undefined;
  const bounds = start !== undefined && end !== undefined && start <= end && entries.every(e => { const t = trafficInstant(e.data.atUtc); return t !== undefined && t >= start && t <= end; });
  group.sequence = !ingress.length || !finish.length || responseMissing || unmatchedSend && !interrupted ? 'incomplete' : damaged || ingress.length !== 1 || finish.length !== 1 || unknownEvent || ambiguous || !bounds || unspecifiedCopy || noOutcome ? 'unknown' : interrupted ? 'interrupted' : 'bounded';
  const responses = new Map<string, { origin: string; status: number | null; count: number }>();
  const counts: Record<string, number> = Object.create(null) as Record<string, number>;
  for (const { data } of entries) {
    const event = string(data.event); counts[event] = (counts[event] ?? 0) + 1;
    if (['upstream_response', 'proxy_response', 'response_discarded'].includes(event)) {
      const status = statusNumber(data.status) ?? null; const key = JSON.stringify([event, status]);
      const response = responses.get(key) ?? { origin: event, status, count: 0 }; response.count++; responses.set(key, response);
    }
  }
  group.summary = { requestId: group.id, firstLine: group.first, lastLine: entries.at(-1)!.line, eventCount: entries.length,
    destinations: values(entries, 'destination').slice(0, 20), methods: values(entries, 'method').slice(0, 20), paths: values(entries, 'path').slice(0, 20), faultIds: faults.slice(0, 20),
    summaryTruncated: ['destination', 'method', 'path', 'faultId', 'event'].some(key => values(entries, key).length > 20),
    ingressAtUtc: ingress.length === 1 ? ingress[0].data.atUtc : null, finishAtUtc: finish.length === 1 ? finish[0].data.atUtc : null,
    durationMilliseconds: bounds && start !== undefined && end !== undefined ? Number(end - start) / 10000 : null,
    sequence: group.sequence, applications: applications.slice(0, 20), missingRuleEvents,
    counts: Object.fromEntries(Object.entries(counts).filter(([key]) => Object.hasOwn(eventDescriptions, key))),
    responses: [...responses.values()].slice(0, 20), responseVariants: responses.size };
}

export function matchesTraffic(entry: JsonLine, q: TrafficQuery, group?: TrafficGroup): boolean {
  const row = entry.data; const status = statusNumber(row.status); const fault = string(row.faultId);
  return (!q.requestId || trafficId(row.requestId) === q.requestId) && (!q.destination || row.destination === q.destination) &&
    (!q.method || row.method === q.method) && (!q.path || string(row.path).includes(q.path)) && (!q.event || row.event === q.event) &&
    (!q.faultId || fault === q.faultId) && (!q.faultsOnly || !!fault) && (!q.errorsOnly || status !== undefined && status >= 400 && status <= 599) &&
    (!q.status || status !== undefined && (q.status.endsWith('xx') ? Math.floor(status / 100) === Number(q.status[0]) : String(status) === q.status)) &&
    (!q.appliedOnly || !!fault && group?.applied.has(fault) === true) && (!q.incompleteOnly || group?.sequence === 'incomplete');
}
