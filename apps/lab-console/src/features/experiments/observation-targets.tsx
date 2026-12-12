import { useEffect, useState } from 'react';
import { Details, Notice } from '../../ui/evidence';
import { object, rows, string, type ExperimentRun, type Row } from './model';
import { AvailabilityError, EvidenceTable, utc, valueText } from './evidence-ui';
import { ChangeLabel, ExternalId, FieldMatch, ObservationTime, RecordedBoolean, RecordedCount, TargetResult } from './observation-values';
import { idText, phaseLabel, type LineQuery, type ObservationLine } from './observations-model';

export type OpenTarget = (line: number, data: Row, target: Row, index?: number, readAt?: string) => void;
export function TargetCells({ target }: { target: Row }) {
  return <>{['lifecycle', 'content', 'price', 'availability'].map(field => <td key={field}><FieldMatch value={target[field]} issue={target.issue} /></td>)}
    <td><RecordedCount value={target.duplicates} /></td><td><TargetResult target={target} />
      {target.issue != null && <small className="field-error">{valueText(target.issue)}</small>}
      {target.issue === undefined && <small>issue: falta evidencia</small>}</td></>;
}

export function TimelineTable({ entries, phases, onEvidence, readAt }: { entries: { line: number; data: Row }[]; phases: Row[]; onEvidence: OpenTarget; readAt?: string }) {
  const ambiguous = entries.filter(e => Array.isArray(e.data.ambiguousPairs) && e.data.ambiguousPairs.length > 0);
  return <>{ambiguous.length > 0 && <Notice title="Pares repetidos; evolución ambigua">No se comparan targets repetidos de la misma propiedad y destino. Consultá estas líneas mediante Ir a línea: {ambiguous.map(e => `L${e.line}`).join(', ')}.</Notice>}
    <EvidenceTable label="Evolución histórica del alojamiento" headings={['Línea / hora UTC / fase', 'Destino', 'Ciclo de vida', 'Ficha', 'Precio', 'Disponibilidad', 'Duplicados', 'Resultado', 'Cambios derivados', 'Evidencia']}>
    {entries.flatMap(entry => rows(entry.data.targets).map((target, index) => <tr key={`${entry.line}:${index}`}>
      <th scope="row">L{entry.line}<small title={string(object(phases.find(p => String(p.index) === String(entry.data.phase))?.step).kind)}>{phaseLabel(phases, entry.data.phase)}</small>
        <small>Destino: <ObservationTime value={target.atUtc} /></small><small>Sondeo: <ObservationTime value={entry.data.atUtc} /></small></th>
      <td>{target.destination === undefined ? 'Falta evidencia del destino' : valueText(target.destination)}<small>ID externo: <ExternalId value={target.externalId} /></small></td>
      <TargetCells target={target} />
      <td><ChangeLabel value={rows(entry.data.changes)[index]} target={target} /></td>
      <td><button className="text-button" onClick={() => onEvidence(entry.line, entry.data, target, undefined, readAt)}>Ver target original</button></td>
    </tr>))}
  </EvidenceTable></>;
}

export function ObservationDetail({ run, line, query, onOriginal, onTarget, onExplore }: {
  run: ExperimentRun; line: number; query: LineQuery; onOriginal: (line: number) => void; onTarget: OpenTarget;
  onExplore: (property: string, destination: string) => void;
}) {
  const [offset, setOffset] = useState(0);
  const [ignoreFilters, setIgnoreFilters] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [state, setState] = useState<{ value?: ObservationLine; readAt?: string; error?: unknown; loading: boolean }>({ loading: true });
  const key = JSON.stringify(ignoreFilters ? { revision: query.revision } : query);
  useEffect(() => {
    const controller = new AbortController();
    setState({ loading: true });
    run.access.observations.line(line, { ...(JSON.parse(key) as LineQuery), targetAfter: offset, targetLimit: 50 }, controller.signal).then(value => {
      if (!controller.signal.aborted) setState({ value, loading: false, readAt: new Date().toISOString() });
    }, error => { if (!controller.signal.aborted) setState({ loading: false, error }); });
    return () => controller.abort();
  }, [run, line, key, offset, attempt]);
  const result = state.value;
  const data = result?.data;
  return <section className="observation-detail" aria-label={`Detalle de L${line}`} aria-busy={state.loading}>
    <div className="section-toolbar"><h4>Detalle de L{line}</h4><button className="text-button" onClick={() => onOriginal(line)}>Abrir sondeo original</button></div>
    {state.loading && <p role="status">Leyendo línea y destinos…</p>}
    {state.error != null && <AvailabilityError error={state.error} retry={() => setAttempt(n => n + 1)} />}
    {result && <p className="source-line">Consulta del detalle: {utc(state.readAt)}. Revisión: {result.fileRevision}</p>}
    {result?.kind === 'missing' && <Notice title="Línea inexistente">El archivo no contiene L{line}.</Notice>}
    {result?.kind === 'empty' && <Notice title="Línea vacía">L{line} existe, pero no contiene un registro JSON.</Notice>}
    {result?.kind === 'invalid' && <Notice title="Registro inválido o incompleto">L{line} existe, pero no tiene un sondeo interpretable. Abrí la línea original para revisar el texto.</Notice>}
    {result?.excluded && <Notice title="Línea excluida por los filtros">L{line} existe y contiene un sondeo, pero no cumple la fase o la combinación de propiedad, destino y estado seleccionados.
      <p><button className="text-button" onClick={() => { setIgnoreFilters(true); setOffset(0); }}>Consultar esta línea sin filtros</button></p></Notice>}
    {data && result?.kind === 'valid' && <>
      <Details items={[
        ['Hora del sondeo (UTC)', <ObservationTime value={data.atUtc} />], ['Fase', <>{phaseLabel(rows(run.run.phases), data.phase)}<small>Nombre técnico: <code>{string(object(rows(run.run.phases).find(p => String(p.index) === String(data.phase))?.step).kind) || 'Sin registrar'}</code></small></>],
        ['Coincidencia global registrada (matchesAll)', <RecordedBoolean value={data.matchesAll} nullText="Sin determinar" />],
        ['Estabilidad de escrituras (writesStable)', <RecordedBoolean value={data.writesStable} nullText="Sin determinar" />],
        ['Confirmación del ciclo de vida PMS', <RecordedBoolean value={data.pmsLifecycleConfirmed} nullText="Sin evaluar en este sondeo" />],
        ['No asociados en OTA A (unmatchedA)', <RecordedCount value={data.unmatchedA} />],
        ['No asociados en OTA B (unmatchedB)', <RecordedCount value={data.unmatchedB} />],
        ['Escrituras activas', <RecordedCount value={data.activeWrites} />], ['Revisión de escrituras', <RecordedCount value={data.writeRevision} />],
      ]} />
      {!result.excluded && <>
        <p className="muted">{result.totalTargets} targets cumplen los filtros del detalle. Hasta 50 visibles a la vez. Los valores globales anteriores pertenecen al sondeo completo.</p>
        <EvidenceTable label={`Destinos observados en L${line}`} headings={['Alojamiento PMS / destino', 'Hora de lectura UTC / ID externo', 'Ciclo de vida', 'Ficha', 'Precio', 'Disponibilidad', 'Duplicados', 'Resultado', 'Investigar']}>
          {rows(data.targets).map((target, index) => <tr key={index}>
            <th scope="row"><code>{target.propertyId === undefined ? 'Falta ID PMS' : valueText(target.propertyId)}</code><small>{target.destination === undefined ? 'Falta evidencia del destino' : valueText(target.destination)}</small></th>
            <td><ObservationTime value={target.atUtc} /><small>ID externo: <ExternalId value={target.externalId} /></small></td>
            <TargetCells target={target} />
            <td><button className="text-button" onClick={() => onTarget(line, data, target, Number((data.targetIndexes as unknown[] | undefined)?.[index]), state.readAt)}>Ver target original</button>
              <button className="text-button" onClick={() => onExplore(idText(target.propertyId), string(target.destination))}>Ver evolución</button></td>
          </tr>)}
        </EvidenceTable>
        <nav className="pagination" aria-label={`Destinos de L${line}`}>
          <button className="secondary" disabled={offset === 0 || state.loading} onClick={() => setOffset(n => Math.max(0, n - 50))}>Destinos anteriores</button>
          <span>Desde el destino {result.totalTargets ? offset + 1 : 0}</span>
          <button className="secondary" disabled={!result.hasMoreTargets || state.loading} onClick={() => setOffset(n => n + 50)}>Más destinos</button>
        </nav>
      </>}
    </>}
  </section>;
}
