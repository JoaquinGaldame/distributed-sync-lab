import { Fragment, useContext, useEffect, useRef, useState } from 'react';
import { Badge, InspectContext, Notice } from '../../ui/evidence';
import { ViewSwitch } from '../../ui/view-switch';
import { object, rows, string, type ExperimentRun } from './model';
import { AvailabilityError, EvidenceTable, source, utc } from './evidence-ui';
import { EmptyEvidence } from './evidence-messages';
import { ObservationFilterBar, initialFilters, type ObservationFilters } from './observation-filters';
import { ObservationTime, PairCounts, RecordedBoolean } from './observation-values';
import { ObservationDetail, TimelineTable, type OpenTarget } from './observation-targets';
import { idText, phaseLabel, type ObservationQuery } from './observations-model';
import { useObservationPage } from './use-observation-page';

type Cursor = { afterLine: number; context?: string; revision?: string };
export function Observations({ run }: { run: ExperimentRun }) {
  const inspect = useContext(InspectContext);
  const [view, setView] = useState<'summary' | 'timeline'>('summary');
  const [enabled, setEnabled] = useState(false);
  const [filters, setFilters] = useState<ObservationFilters>(initialFilters);
  const [cursor, setCursor] = useState<Cursor>({ afterLine: 0 });
  const [history, setHistory] = useState<Cursor[]>([]);
  const [attempt, setAttempt] = useState(0);
  const [expanded, setExpanded] = useState<number>();
  const [lineInput, setLineInput] = useState('');
  const [located, setLocated] = useState<number>();
  const [lineError, setLineError] = useState('');
  const [rawState, setRawState] = useState<{ loading: boolean; error?: unknown; line?: number }>({ loading: false });
  const rawController = useRef<AbortController | null>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const file = run.files.get('observations.jsonl');
  const phases = rows(run.run.phases);
  const sample = rows(run.run.sample).map(p => idText(p.id)).filter(Boolean);
  const query: ObservationQuery = { ...filters, phase: filters.phase || undefined, destination: filters.destination || undefined,
    propertyId: filters.propertyId || undefined, projection: view, changesOnly: view === 'timeline' && filters.changesOnly,
    limit: 50, ...cursor };
  const state = useObservationPage(run, query, enabled && (view === 'summary' || !!filters.propertyId), attempt);
  const page = state?.page;
  const lineQuery = { phase: query.phase, propertyId: query.propertyId, destination: query.destination, state: query.state,
    revision: page?.fileRevision ?? cursor.revision };
  const scopeKey = JSON.stringify(lineQuery);
  useEffect(() => () => rawController.current?.abort(), []);
  function reset() { setCursor({ afterLine: 0 }); setHistory([]); setExpanded(undefined); setLocated(undefined); }
  function apply(next: ObservationFilters) { setFilters(next); reset(); }
  function reload() { reset(); setEnabled(true); setAttempt(n => n + 1); }
  function explore(propertyId: string, destination: string) {
    if (!sample.includes(propertyId)) { setLineError('Ese ID no aparece en la muestra efectiva. Consultá el target original para auditar la evidencia.'); return; }
    setView('timeline'); apply({ ...filters, propertyId, destination, state: 'all', changesOnly: false });
    heading.current?.focus({ preventScroll: true }); heading.current?.scrollIntoView({ block: 'start' });
  }
  const openTarget: OpenTarget = (line, data, target, index, readAt) => {
    const context = Object.fromEntries(Object.entries(data).filter(([key]) => !['targets', 'summary', 'visible', 'changes', 'targetIndexes', 'ambiguousPairs'].includes(key)));
    inspect({ title: `observations.jsonl · L${line} · ${String(target.propertyId)} · ${String(target.destination)}`,
      source: `${source(run, 'observations.jsonl')} · L${line}${index != null && Number.isFinite(index) ? ` · targets[${index}]` : ''}`,
      observedAt: readAt ?? new Date().toISOString(), timeLabel: run.origin.kind === 'api' ? 'Consultado' : 'Leído localmente', data: { line, observation: context, target, ...(index != null && Number.isFinite(index) ? { targetIndex: index } : {}) } });
  };
  async function openOriginal(line: number) {
    rawController.current?.abort(); const abort = new AbortController(); rawController.current = abort;
    setRawState({ loading: true, line });
    try {
      const original = await run.access.observations.line(line, { raw: true, revision: page?.fileRevision ?? cursor.revision }, abort.signal);
      if (abort.signal.aborted) return;
      if (original.kind === 'missing') throw new Error(`El archivo no contiene L${line}.`);
      inspect({ title: `observations.jsonl · L${line} · original`, source: `${source(run, 'observations.jsonl')} · L${line}`,
        observedAt: new Date().toISOString(), timeLabel: 'Consultado', data: original.data ?? { line, rawText: original.rawText, kind: original.kind } });
      setRawState({ loading: false });
    } catch (error) { if (!abort.signal.aborted) setRawState({ loading: false, line, error }); }
  }
  return <section className="experiment-lazy observations" aria-labelledby="observations-title">
    <div className="section-toolbar"><h3 id="observations-title" tabIndex={-1} ref={heading}>Observaciones de sincronización</h3>
      <button className="secondary" disabled={!file?.exists || state?.loading} onClick={reload}>{state?.loading ? 'Leyendo…' : enabled ? 'Recargar observations.jsonl' : 'Cargar observations.jsonl'}</button></div>
    <p className="source-line">Corrida {run.id || run.folder} <Badge>{run.origin.kind === 'api' ? 'API' : 'Local'}</Badge></p>
    <details className="remote-section"><summary>Archivo original y consultas: observations.jsonl ({file?.size ?? 'tamaño sin registrar'} bytes en inventario)</summary>
      <p className="source-line">Archivo: {run.folder}/observations.jsonl</p>
      {run.origin.kind === 'api' ? <><p className="source-line">Listado: GET {run.origin.endpoint}/observations?projection={view}. Detalle: GET {run.origin.endpoint}/observations/&#123;línea&#125;.</p>
        <p className="source-line">Descarga original: {source(run, 'observations.jsonl')}</p></> : <p className="muted">Lectura histórica de la carpeta importada, sin solicitudes HTTP.</p>}
    </details>
    {!file?.exists ? <Notice title="Archivo no disponible">Actualizá el catálogo o importá nuevamente la carpeta.</Notice> :
      file.size === 0 ? <Notice title="Archivo vacío">El archivo existe, pero no contiene registros.</Notice> :
      !enabled && <p className="muted">Cargá la evidencia para consultar la evolución histórica. No se consulta el estado actual de PMS ni de las OTA.</p>}
    {enabled && <>
      <ViewSwitch label="Visualización de observaciones" value={view} options={[{ value: 'summary', label: 'Evolución por sondeo' }, { value: 'timeline', label: 'Evolución por alojamiento' }]}
        onChange={next => { setView(next); reset(); if (next === 'timeline' && !filters.propertyId && sample[0]) setFilters({ ...filters, propertyId: sample[0] }); }} />
      <ObservationFilterBar value={filters} phases={phases} sample={sample} timeline={view === 'timeline'} onApply={apply} onClear={() => apply(initialFilters)} />
      {view === 'timeline' && !filters.propertyId && <Notice title="Seleccioná un alojamiento">Buscá y aplicá el ID PMS de la muestra para consultar su evolución.</Notice>}
      <form className="filters" onSubmit={e => { e.preventDefault(); const value = Number(lineInput);
        if (!/^\d+$/.test(lineInput) || !Number.isSafeInteger(value) || value < 1) { setLineError('Ingresá un número de línea entero mayor que cero.'); return; }
        setLineError(''); setLocated(value); }}>
        <label>Ir a línea física<input type="text" inputMode="numeric" value={lineInput} onChange={e => setLineInput(e.target.value)} /></label>
        <button className="secondary" type="submit">Consultar línea</button>
      </form>
      {lineError && <p className="field-error" role="alert">{lineError}</p>}
      {located != null && <div className="observation-located"><button className="text-button" onClick={() => setLocated(undefined)}>Cerrar línea consultada</button>
        <ObservationDetail key={`lookup:${located}:${scopeKey}`} run={run} line={located} query={lineQuery} onOriginal={openOriginal} onTarget={openTarget} onExplore={explore} /></div>}
      {state?.loading && <p role="status">Consultando observaciones…{page ? ' Se conserva una lectura anterior de esta consulta.' : ''}</p>}
      {state?.error != null && <AvailabilityError error={state.error} retry={reload} previous={!!page} />}
      {rawState.loading && <p role="status">Leyendo evidencia original de L{rawState.line}…</p>}
      {rawState.error != null && <AvailabilityError error={rawState.error} retry={() => { if (rawState.line) void openOriginal(rawState.line); }} />}
      {page && <>
        <p className="source-line">{state?.loading || state?.error ? 'Lectura anterior' : 'Consulta de página'}: {utc(state?.readAt)}. Revisión: {page.fileRevision}</p>
        {!!page.issues.length && <Notice title="Evidencia incompleta"><ul>{page.issues.map((issue, i) => <li key={i}>{issue}</li>)}</ul></Notice>}
        {!page.entries.length ? <EmptyEvidence evidence={page} filtered={!!filters.phase || !!filters.propertyId || !!filters.destination || filters.state !== 'all' || query.changesOnly} /> : <>
          {view === 'summary' ? <>
            <p className="muted">Los conteos derivados describen el sondeo completo y el subconjunto que cumple todos los filtros. El resultado global registrado no cambia al filtrar destinos.</p>
            <EvidenceTable className="observation-summary-table" label="Evolución por sondeo" headings={['Línea / hora UTC / fase', 'Alcance observado', 'Pares por estado', 'Señales globales registradas', 'Detalle / evidencia']}>
              {page.entries.map(entry => <Fragment key={entry.line}><tr>
                <th scope="row">L{entry.line}<small><ObservationTime value={entry.data.atUtc} /></small><small title={string(object(phases.find(p => String(p.index) === String(entry.data.phase))?.step).kind)}>{phaseLabel(phases, entry.data.phase)}</small></th>
                <td>{String(object(entry.data.summary).properties ?? '?')} propiedades<small>{String(object(entry.data.summary).pairs ?? '?')} pares totales</small>
                  <small>{String(object(entry.data.visible).pairs ?? '?')} pares cumplen los filtros</small></td>
                <td><PairCounts value={entry.data.summary} /><details><summary>Subconjunto filtrado</summary><PairCounts value={entry.data.visible} /></details></td>
                <td>Coincidencia global: <Badge tone={entry.data.matchesAll === true ? 'good' : entry.data.matchesAll === false ? 'attention' : 'neutral'}><RecordedBoolean value={entry.data.matchesAll} nullText="Sin determinar" /></Badge>
                  <small>Escrituras estables: <RecordedBoolean value={entry.data.writesStable} nullText="Sin determinar" /></small>
                  <small>Ciclo de vida PMS: <RecordedBoolean value={entry.data.pmsLifecycleConfirmed} nullText="Sin evaluar" /></small></td>
                <td><button className="text-button" aria-expanded={expanded === entry.line} aria-controls={`observation-detail-${entry.line}`} onClick={() => setExpanded(expanded === entry.line ? undefined : entry.line)}>{expanded === entry.line ? 'Cerrar destinos' : 'Ver destinos'}</button>
                  <button className="text-button" onClick={() => void openOriginal(entry.line)}>Ver sondeo original</button></td>
              </tr>{expanded === entry.line && <tr><td colSpan={5}><div id={`observation-detail-${entry.line}`}>
                <ObservationDetail key={`${entry.line}:${scopeKey}`} run={run} line={entry.line} query={lineQuery} onOriginal={openOriginal} onTarget={openTarget} onExplore={explore} />
              </div></td></tr>}</Fragment>)}
            </EvidenceTable>
          </> : <><p className="muted">Alojamiento PMS {filters.propertyId}. Se comparan lecturas sucesivas de cada destino dentro de la misma fase, antes de aplicar filtros de estado. Un inicio de fase o hueco de evidencia no se presenta como degradación.</p>
            {filters.changesOnly && filters.state !== 'all' && <p className="muted">El filtro de estado también excluye transiciones hacia otros estados. Usá Todos para observar la recuperación.</p>}
            <TimelineTable entries={page.entries} phases={phases} onEvidence={openTarget} readAt={state?.readAt} /></>}
        </>}
        {page.continuation === 'scan-limit' && !!page.entries.length && <Notice title="Límite de escaneo alcanzado">Quedan líneas por explorar; no se confirmó otra coincidencia.</Notice>}
        <nav className="pagination" aria-label="Páginas de observaciones">
          <button className="secondary" disabled={!history.length || state?.loading || state?.error != null} onClick={() => { setCursor(history.at(-1)!); setHistory(h => h.slice(0, -1)); setExpanded(undefined); }}>Anterior</button>
          <span>Página de lectura {history.length + 1}</span>
          <button className="secondary" disabled={!page.hasMore || page.nextAfterLine == null || state?.loading || state?.error != null} onClick={() => {
            setHistory(h => [...h, { ...cursor, revision: page.fileRevision }]); setCursor({ afterLine: page.nextAfterLine!, context: page.nextContext, revision: page.fileRevision }); setExpanded(undefined);
          }}>{page.continuation === 'matches' ? 'Siguiente' : 'Continuar exploración'}</button>
        </nav>
      </>}
      <details className="remote-section"><summary>Interpretación de estados y conteos derivados</summary>
        <p>Los pares se clasifican por prioridad: issue no nulo → problema de lectura; matchesAll=true → coincidencia; matchesAll=false → divergencia; otro valor → sin determinar. Estos conteos facilitan la lectura y no son métricas oficiales del Runner.</p>
        <p>Un campo false difiere; true coincide. null con lectura válida significa no evaluado (por ejemplo, durante un retiro); un campo ausente es evidencia faltante. Cero es un valor registrado. La coincidencia de campos no acredita estabilidad de escrituras ni el inicio del tramo final estable.</p>
        <p>Las transiciones comparan ciclo de vida, ficha, precio, disponibilidad, duplicados, issue y resultado del mismo alojamiento, destino y fase. Se incluye la referencia inicial o posterior a un hueco para interpretar los cambios. No se atribuyen causas automáticamente.</p>
      </details>
    </>}
  </section>;
}
