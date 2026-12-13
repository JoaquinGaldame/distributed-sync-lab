import { useCallback, useContext, useRef, useState } from 'react';
import { Badge, InspectContext, Notice } from '../../ui/evidence';
import { ViewSwitch } from '../../ui/view-switch';
import { AvailabilityError, source } from './evidence-ui';
import { applicableFaults, EmptyEvidence, FaultContext } from './evidence-messages';
import { string, type ExperimentRun, type JsonLine } from './model';
import { TrafficFilterBar } from './traffic-filters';
import { TrafficLineDetail, TrafficRequestDetail } from './traffic-detail';
import { EventTable, RequestTable, TrafficTime } from './traffic-tables';
import { trafficDefaults, trafficId, type TrafficFilters, type TrafficQuery, type TrafficView } from './traffic-model';
import { useTrafficRead } from './use-traffic-read';
import { TrafficHelp } from './traffic-help';

type Cursor = { afterLine: number; revision?: string };
export function TrafficEvidence({ run }: { run: ExperimentRun }) {
  const [enabled, setEnabled] = useState(false); const [view, setView] = useState<TrafficView>('requests');
  const [filters, setFilters] = useState<TrafficFilters>({ ...trafficDefaults });
  const [cursor, setCursor] = useState<Cursor>({ afterLine: 0 }); const [history, setHistory] = useState<Cursor[]>([]);
  const [attempt, setAttempt] = useState(0); const [selected, setSelected] = useState<{ id: string; revision?: string }>();
  const [lineInput, setLineInput] = useState(''); const [located, setLocated] = useState<number>(); const [lineError, setLineError] = useState('');
  const returnFocus = useRef<HTMLButtonElement | null>(null); const lineButton = useRef<HTMLButtonElement>(null); const heading = useRef<HTMLHeadingElement>(null);
  const inspect = useContext(InspectContext); const file = run.files.get('traffic.jsonl');
  const query: TrafficQuery = { ...filters, ...cursor, projection: view, limit: 50 };
  const key = JSON.stringify(query);
  const read = useCallback((signal: AbortSignal) => run.access.traffic.page(JSON.parse(key) as TrafficQuery, signal), [run.access, key]);
  const state = useTrafficRead(key, read, enabled, attempt); const page = state?.data;
  function reset() { setCursor({ afterLine: 0 }); setHistory([]); setSelected(undefined); setLocated(undefined); setLineInput(''); setLineError(''); }
  function reload() { reset(); setEnabled(true); setAttempt(n => n + 1); }
  function apply(next: TrafficFilters) { setFilters(next); reset(); }
  function openRequest(id: string, button: HTMLButtonElement, revision?: string) {
    returnFocus.current = button;
    const nextRevision = revision ?? page?.fileRevision ?? cursor.revision;
    if (selected?.id === id && selected.revision === nextRevision) {
      const detailHeading = document.getElementById('traffic-detail-title');
      detailHeading?.focus({ preventScroll: true }); detailHeading?.scrollIntoView({ block: 'start', behavior: 'instant' });
    }
    setSelected({ id, revision: nextRevision });
  }
  function closeRequest() { setSelected(undefined); const target = returnFocus.current?.isConnected ? returnFocus.current : heading.current; target?.focus({ preventScroll: true }); target?.scrollIntoView({ block: 'nearest', behavior: 'instant' }); }
  function openEvidence(entry: JsonLine, readAt = state?.readAt) {
    inspect({ title: `traffic.jsonl · L${entry.line} · solicitud ${trafficId(entry.data.requestId) || 'sin ID'} · ${string(entry.data.event)}`,
      source: `${run.id || run.folder} · ${run.origin.kind === 'api' ? 'API' : 'Local'} · ${source(run, 'traffic.jsonl')} · L${entry.line}`,
      observedAt: readAt ?? run.importedAt, timeLabel: run.origin.kind === 'api' ? 'Consultado' : 'Leído localmente', data: entry.data });
  }
  return <section className="experiment-lazy traffic" aria-labelledby="traffic-title">
    <div className="section-toolbar"><h3 id="traffic-title" ref={heading} tabIndex={-1}>Tráfico HTTP</h3>
      <button className="secondary" disabled={!file?.exists || state?.loading} onClick={reload}>{state?.loading ? 'Leyendo…' : enabled ? 'Recargar traffic.jsonl' : 'Cargar traffic.jsonl'}</button></div>
    <p className="source-line">Corrida {run.id || run.folder} <Badge>{run.origin.kind === 'api' ? 'API' : 'Local'}</Badge></p>
    <details className="remote-section"><summary>Archivo original y consultas: traffic.jsonl ({file?.size ?? 'tamaño sin registrar'} bytes en inventario)</summary>
      <p className="source-line">Archivo: {run.folder}/traffic.jsonl</p>
      {run.origin.kind === 'api' ? <><p className="source-line">Listado: GET {run.origin.endpoint}/traffic?projection={view}. Solicitud: /traffic/requests?requestId=…; línea: /traffic/lines/&#123;línea&#125;.</p><p className="source-line">Descarga original: {source(run, 'traffic.jsonl')}</p></> : <p className="muted">Lectura de la carpeta importada. No se consulta el estado actual de PMS ni de las OTA.</p>}
    </details>
    {!file?.exists ? <Notice title="Archivo no disponible">Actualizá el catálogo o importá nuevamente la carpeta.</Notice> : file.size === 0 ? <Notice title="Archivo vacío">El archivo existe, pero no contiene registros.</Notice> : !enabled && <p className="muted">Cargá la evidencia para investigar las solicitudes y los eventos históricos del proxy.</p>}
    {enabled && <>
      <ViewSwitch label="Visualización de tráfico HTTP" value={view} options={[{ value: 'requests', label: 'Solicitudes HTTP' }, { value: 'events', label: 'Eventos del proxy' }]} onChange={next => { setView(next); reset(); }} />
      <TrafficFilterBar value={filters} page={page} rules={(applicableFaults(run) ?? []).map(rule => string(rule.id))} onApply={apply} />
      <p className="muted">{view === 'requests' ? 'Los filtros seleccionan solicitudes completas cuando un mismo evento cumple todas las condiciones.' : 'Los filtros seleccionan eventos individuales; podés abrir la solicitud completa desde cada evento.'} El filtro de secuencia se evalúa sobre el grupo; el de aplicación exige una regla acreditada en esa solicitud.</p>
      {(filters.faultsOnly || filters.appliedOnly || !!filters.faultId) && <FaultContext run={run} />}
      {filters.appliedOnly && <p className="muted">Se seleccionan asociaciones a reglas cuya aplicación cumple el criterio de Evidence.MeasureFault para el tipo configurado. No se suman eventos como aplicaciones.</p>}
      <form className="filters" onSubmit={event => { event.preventDefault(); const line = Number(lineInput);
        if (!/^\d+$/.test(lineInput) || !Number.isSafeInteger(line) || line < 1) { setLineError('Ingresá una línea física entera mayor que cero.'); return; }
        setLineError(''); setLocated(line); setSelected(undefined);
      }}><label>Ir a línea física<input value={lineInput} inputMode="numeric" onChange={e => setLineInput(e.target.value)} /></label><button ref={lineButton} type="submit" className="secondary">Consultar línea</button></form>
      {lineError && <p className="field-error" role="alert">{lineError}</p>}
      {located != null && <TrafficLineDetail key={located} run={run} line={located} query={{ ...query, revision: page?.fileRevision ?? cursor.revision }}
        onClose={() => { setLocated(undefined); lineButton.current?.focus(); }} onEvidence={openEvidence} onRequest={openRequest} />}
      {selected && <TrafficRequestDetail key={`${selected.id}:${selected.revision ?? ''}`} run={run} id={selected.id} revision={selected.revision} onClose={closeRequest} onEvidence={openEvidence}
        onEndpoint={(path, destination, method) => { apply({ ...trafficDefaults, path, destination, method }); setView('requests'); heading.current?.focus({ preventScroll: true }); heading.current?.scrollIntoView({ block: 'start', behavior: 'instant' }); }} />}
      {state?.loading && <p role="status">Consultando tráfico HTTP…{page ? ' Se conserva la lectura anterior de esta consulta.' : ''}</p>}
      {state?.error != null && <AvailabilityError error={state.error} retry={reload} previous={!!page} />}
      {page && <>
        <p className="source-line">{state?.loading || state?.error ? 'Lectura anterior' : run.origin.kind === 'api' ? 'Consulta de página' : 'Lectura local'}: <TrafficTime value={state?.readAt} />. Revisión: {page.fileRevision}</p>
        {!!page.issueCount && <Notice title="Evidencia con avisos">{page.issueCount} avisos de lectura. Los eventos válidos se conservan.<details><summary>Ver avisos (hasta 100)</summary><ul>{page.issues.map((issue, i) => <li key={i}>{issue}</li>)}</ul></details></Notice>}
        {page.continuation === 'scan-limit' ? <Notice title="Agrupación todavía en preparación">Se exploraron {page.scannedLines} líneas. Usá Continuar exploración para completar la recuperación. No se muestran solicitudes parciales como completas.</Notice> : <>
          <p className="traffic-counts" role="status">Archivo: <strong>{page.totalRequests}</strong> solicitudes identificadas y <strong>{page.totalEvents}</strong> eventos válidos. Consulta: <strong>{page.matched}</strong> {view === 'requests' ? 'solicitudes' : 'eventos'} coincidentes. Página: <strong>{page.entries.length}</strong> elementos.</p>
          {!page.entries.length ? file?.size === 0 ? null : <EmptyEvidence evidence={page} filtered={Object.values(filters).some(Boolean)} /> : view === 'requests' ?
            <RequestTable entries={page.entries} selected={selected?.id} onOpen={openRequest} /> : <EventTable entries={page.entries} onEvidence={entry => openEvidence(entry)} onRequest={openRequest} />}
        </>}
        <nav className="pagination" aria-label="Páginas de tráfico HTTP">
          <button className="secondary" disabled={!history.length || state?.loading || state?.error != null} onClick={() => { setCursor(history.at(-1)!); setHistory(h => h.slice(0, -1)); setSelected(undefined); }}>Anterior</button>
          <span>Página {history.length + 1} · hasta 50 {view === 'requests' ? 'solicitudes' : 'eventos'}</span>
          <button className="secondary" disabled={!page.hasMore || state?.loading || state?.error != null} onClick={() => {
            if (page.continuation === 'scan-limit') { setCursor(c => ({ ...c, revision: page.fileRevision })); setAttempt(n => n + 1); return; }
            if (page.nextAfterLine == null) return;
            setHistory(h => [...h, { ...cursor, revision: page.fileRevision }]); setCursor({ afterLine: page.nextAfterLine, revision: page.fileRevision }); setSelected(undefined);
          }}>{page.continuation === 'scan-limit' ? 'Continuar exploración' : 'Siguiente'}</button>
        </nav>
      </>}
      <TrafficHelp />
    </>}
  </section>;
}
