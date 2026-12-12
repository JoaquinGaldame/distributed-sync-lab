import { query, read, record } from './http';
import { runPath } from './experiments';
import { object, string } from '../features/experiments/model';
import type { LineQuery, ObservationLine } from '../features/experiments/observations-model';

export async function observationLine(runKey: string, line: number, q: LineQuery, signal: AbortSignal): Promise<ObservationLine> {
  return (await read('pms', `${runPath(runKey)}/observations/${line}${query({ phase: q.phase, propertyId: q.propertyId,
    destination: q.destination, state: q.state, revision: q.revision, targetAfter: String(q.targetAfter ?? 0),
    targetLimit: String(q.targetLimit ?? 50), raw: String(q.raw ?? false) })}`, value => {
    const row = record(value);
    if (!['valid', 'invalid', 'missing', 'empty'].includes(string(row.kind)) || row.line !== line || !string(row.fileRevision))
      throw new Error('La API no devolvió la línea de observación solicitada.');
    if (typeof row.totalTargets !== 'number' || !Number.isSafeInteger(row.totalTargets) || row.totalTargets < 0 ||
      typeof row.targetAfter !== 'number' || !Number.isSafeInteger(row.targetAfter) || row.targetAfter < 0 ||
      typeof row.hasMoreTargets !== 'boolean' || typeof row.excluded !== 'boolean') throw new Error('Detalle de destinos inválido.');
    return { kind: row.kind as ObservationLine['kind'], line, fileRevision: string(row.fileRevision),
      data: row.data == null ? undefined : object(row.data), totalTargets: row.totalTargets, targetAfter: row.targetAfter,
      hasMoreTargets: row.hasMoreTargets, excluded: row.excluded, rawText: typeof row.rawText === 'string' ? row.rawText : undefined };
  }, signal)).data;
}
