import { useEffect, useState } from 'react';
import { Notice } from '../../ui/evidence';
import { AvailabilityError, EvidenceButton, EvidenceTable, utc, valueText } from './evidence-ui';
import { object, type CollectionPage, type CollectionQuery, type ExperimentRun } from './model';

export function CollectionEvidence({ run, name, title, file = 'run.json' }: { run: ExperimentRun; name: string; title: string; file?: string }) {
  const [enabled, setEnabled] = useState(false);
  const [query, setQuery] = useState<CollectionQuery>({ limit: 50 });
  const [history, setHistory] = useState<(string | undefined)[]>([]);
  const [state, setState] = useState<{ loading: boolean; page?: CollectionPage; error?: unknown }>({ loading: false });
  const [attempt, setAttempt] = useState(0);
  const key = JSON.stringify(query);
  useEffect(() => {
    if (!enabled) return;
    const abort = new AbortController();
    setState({ loading: true });
    run.access.collection(name, query, abort.signal).then(page => { if (!abort.signal.aborted) setState({ loading: false, page }); },
      error => { if (!abort.signal.aborted) setState({ loading: false, error }); });
    return () => abort.abort();
  }, [run.access, name, key, enabled, attempt]);
  const page = state.page;
  const operations = name === 'operations'; const phases = name === 'phases';
  const faults = name === 'faults';
  function filters(next: CollectionQuery) { setHistory([]); setQuery({ ...next, cursor: undefined }); }
  return <section className="experiment-lazy">
    <div className="section-toolbar"><h3>{title}</h3><button className="secondary" disabled={state.loading} onClick={() => { setEnabled(true); setAttempt(v => v + 1); }}>{state.loading ? 'Consultando…' : enabled ? 'Recargar' : 'Consultar'}</button></div>
    <p className="source-line">Fuente: {file} · {name}. Se muestran hasta 50 registros por página, con sus posiciones originales.</p>
    {enabled && <>
      {(operations || name === 'sample' || name.endsWith('/mutations') || name.endsWith('/expected')) && <form className="filters" onSubmit={event => {
        event.preventDefault(); const data = new FormData(event.currentTarget);
        filters({ limit: 50, propertyId: String(data.get('propertyId') || '') || undefined,
          phase: data.get('phase') ? Number(data.get('phase')) : undefined, destination: String(data.get('destination') || '') || undefined, outcome: String(data.get('outcome') || '') || undefined });
      }}>
        <label>ID PMS<input name="propertyId" /></label>
        {operations && <label>Fase<input name="phase" type="number" min="1" /></label>}
        {name !== 'sample' && <label>Destino<select name="destination"><option value="">Todos</option><option>ota-a</option><option>ota-b</option></select></label>}
        {operations && <label>Resultado<select name="outcome"><option value="">Todos</option>{['verified', 'superseded', 'unverified', 'not_confirmed'].map(v => <option key={v}>{v}</option>)}</select></label>}
        <button className="secondary">Aplicar</button><button type="reset" className="text-button" onClick={() => filters({ limit: 50 })}>Limpiar</button>
      </form>}
      {state.loading && <p role="status">Consultando evidencia… La primera consulta puede preparar un índice.</p>}
      {state.error != null && <AvailabilityError error={state.error} retry={() => setAttempt(v => v + 1)} />}
      {page && <>
        <p>{page.total == null ? 'Total sin determinar' : `${page.total} registros coincidentes`}</p>
        {!page.items.length ? <Notice title="Sin registros para esta consulta" /> : <EvidenceTable label={title} headings={operations ? ['Fase / operación', 'Alojamiento / destino', 'Confirmación / observación UTC', 'Resultado / latencia', 'Evidencia'] : phases ? ['Fase / operación', 'Programación / inicio UTC', 'Confirmaciones fuente', 'Activación / observación UTC', 'Evidencia'] : faults ? ['Fallo / destino', 'Coincidencias / aplicaciones', 'Punto de partida UTC', 'Recuperación / tiempo', 'Evidencia'] : ['Posición original', 'Registro', 'Evidencia']}>
          {page.items.map(({ index, data }) => <tr key={index}>
            {operations ? <><th scope="row">{valueText(data.phase)} · {valueText(data.kind)}</th><td>{valueText(data.propertyId)}<small>{valueText(data.destination)}</small></td>
              <td>{utc(data.sourceConfirmedAtUtc)}<small>{utc(data.observedAtUtc)}</small></td><td>{valueText(data.outcome)}<small>{valueText(data.latencySeconds)} s</small></td></> : phases ? <>
                <th scope="row">{valueText(data.index)} · {valueText(object(data.step).kind)}</th><td>+{valueText(object(data.step).atSeconds)} s<small>{utc(data.startedAtUtc)}</small></td>
                <td>{valueText(data.confirmationCount)}<small>{utc(data.firstConfirmedAtUtc)}</small><small>{utc(data.lastConfirmedAtUtc)}</small></td>
                <td>{utc(data.activationStartedAtUtc)}<small>{utc(data.activationAcceptedAtUtc)}</small><small>{utc(data.observedAtUtc)}</small>{data.activationError != null && <small>{valueText(data.activationError)}</small>}</td></> : faults ? <>
                  <th scope="row">{valueText(data.id)}<small>{valueText(data.kind)} · {valueText(data.destination)}</small></th>
                  <td>{data.kind === 'broker-pause' && data.matchedRequests == null ? 'HTTP: no aplicable' : valueText(data.matchedRequests)}<small>{valueText(data.applied)} aplicaciones</small></td>
                  <td>{utc(data.recoveryClockAtUtc)}</td><td>{utc(data.recoveredAtUtc)}<small>{valueText(data.recoverySeconds)} s</small></td></> : <><th scope="row">{index}</th><td><pre>{JSON.stringify(data, null, 2).slice(0, 1200)}</pre></td></>}
            <td><EvidenceButton run={run} file={file} location={name.startsWith('phases/') ? `phases[${Number(name.split('/')[1]) - 1}].${name.split('/')[2]}[${index}]` : `${name}[${index}]`} data={data} /></td>
          </tr>)}
        </EvidenceTable>}
        <nav className="pagination" aria-label={`Páginas de ${title}`}>
          <button className="secondary" disabled={!history.length || state.loading} onClick={() => { setQuery({ ...query, cursor: history.at(-1) }); setHistory(v => v.slice(0, -1)); }}>Anterior</button>
          <span>Página {history.length + 1}</span>
          <button className="secondary" disabled={!page.hasMore || state.loading} onClick={() => { setHistory(v => [...v, query.cursor]); setQuery({ ...query, cursor: page.nextCursor!, revision: page.revision }); }}>Siguiente</button>
        </nav>
        {phases && <PhaseEvidence run={run} />}
      </>}
    </>}
  </section>;
}

function PhaseEvidence({ run }: { run: ExperimentRun }) {
  const [phase, setPhase] = useState('1'); const [active, setActive] = useState('');
  return <details><summary>Mutaciones y estados esperados de una fase</summary>
    <form className="filters" onSubmit={event => { event.preventDefault(); if (/^[1-9]\d*$/.test(phase)) setActive(phase); }}>
      <label>Fase<input type="number" min="1" value={phase} onChange={event => setPhase(event.target.value)} /></label><button className="secondary">Seleccionar fase</button>
    </form>
    {active && <><CollectionEvidence key={`m${active}`} run={run} name={`phases/${active}/mutations`} title={`Mutaciones · fase ${active}`} />
      <CollectionEvidence key={`e${active}`} run={run} name={`phases/${active}/expected`} title={`Estados esperados · fase ${active}`} /></>}
  </details>;
}
