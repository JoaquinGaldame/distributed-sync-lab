import { useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { Badge, Details, Heading, InspectContext, Notice } from '../ui/evidence';
import {
  codeVersion, conditions, conditionState, evidenceNames, importFolders, measured, metricValue, metrics,
  number, object, readLines, rows, string, type ImportedRun, type LineEvidence,
} from './experiments/files';

function valueText(value: unknown): string {
  if (value == null || value === '') return 'Sin registrar';
  if (typeof value === 'boolean') return value ? 'Sí' : 'No';
  if (typeof value === 'object') return JSON.stringify(value, null, 2);
  return String(value);
}
function utc(value: unknown): string {
  return string(value) ? string(value).replace(/\+00:00$/, 'Z') : 'Sin registrar';
}
const strategy = (run: ImportedRun) => string(run.run.strategy).toUpperCase() || 'Sin estrategia';
const source = (run: ImportedRun, file: string) => `${run.folder}/${file}`;

function EvidenceButton({ run, file, data, location, children = 'Ver evidencia' }: {
  run: ImportedRun; file: string; data: unknown; location?: string; children?: ReactNode;
}) {
  const inspect = useContext(InspectContext);
  return <button className="text-button" onClick={() => inspect({
    title: `${file}${location ? ` · ${location}` : ''}`, source: `${source(run, file)}${location ? ` · ${location}` : ''}`,
    observedAt: run.importedAt, timeLabel: 'Importado', data,
  })}>{children}</button>;
}

function EvidenceTable({ label, headings, children }: { label: string; headings: string[]; children: ReactNode }) {
  return <div className="table-wrap experiment-table" role="region" tabIndex={0} aria-label={label}>
    <table aria-label={label}><thead><tr>{headings.map(heading => <th scope="col" key={heading}>{heading}</th>)}</tr></thead>
      <tbody>{children}</tbody></table>
  </div>;
}

function Conditions({ runs }: { runs: ImportedRun[] }) {
  const different = conditions.filter(condition => conditionState(condition, runs) === 'Difiere');
  const unknown = conditions.filter(condition => conditionState(condition, runs) === 'Sin verificar');
  return <section className="sheet experiment-comparison" aria-labelledby="comparison-title">
    <h2 id="comparison-title">Condiciones de comparación</h2>
    {runs.length < 2 ? <Notice title="Seleccioná al menos dos corridas">Marcá Comparar en el registro para revisar condiciones y métricas lado a lado.</Notice> : <>
      <Notice title={different.length ? 'Condiciones diferentes: conservar como escenarios separados' : unknown.length ? 'Coinciden los valores disponibles; quedan condiciones sin verificar' : 'Las condiciones registradas coinciden'} error={different.length > 0}>
        {different.length ? `${different.map(item => item.label).join(', ')}. Las columnas conservan sus resultados individuales; no se calcula un promedio ni un ranking.` :
          'La comparación describe estas ejecuciones. No acredita variabilidad estadística ni igualdad de versiones de código sin registro.'}
        {unknown.length > 0 && <p>Sin verificar: {unknown.map(item => item.label).join(', ')}.</p>}
      </Notice>
      <EvidenceTable label="Condiciones por corrida" headings={['Condición y fuente', 'Correspondencia', ...runs.map(run => `${strategy(run)} · ${run.id}`)]}>
        {conditions.map(condition => {
          const state = conditionState(condition, runs);
          return <tr key={condition.label}><th scope="row">{condition.label}<small>{condition.source}</small></th>
            <td><Badge tone={state === 'Difiere' ? 'attention' : state === 'Coincide' ? 'good' : 'neutral'}>{state}</Badge></td>
            {runs.map(run => {
              const value = condition.get(run);
              return <td key={run.id}>{typeof value === 'object' && value !== null ?
                <details><summary>{Array.isArray(value) ? `${value.length} registros` : 'Ver perfil'}</summary><pre>{valueText(value)}</pre></details> :
                <span className={condition.label.startsWith('SHA-256') ? 'experiment-hash' : undefined}>{value == null && condition.label === 'Versión de código' ? 'No registrada' : valueText(value)}</span>}</td>;
            })}</tr>;
        })}
      </EvidenceTable>
      <p className="muted">Una misma semilla no garantiza la misma muestra. Contrastá propiedad, recurso y tarifa. Los hashes corresponden a archivos de entrada, no al código ejecutado.</p>
      <MetricComparison runs={runs} />
    </>}
  </section>;
}

function MetricComparison({ runs }: { runs: ImportedRun[] }) {
  return <>
    <h3>Métricas exportadas</h3>
    <p className="muted">Fuente: metrics.json de cada carpeta, con ID verificado contra run.json. Cero es un valor medido; Faltante indica evidencia insuficiente o no disponible.</p>
    <EvidenceTable label="Métricas por corrida" headings={['Métrica', 'Unidad y definición', ...runs.map(run => `${strategy(run)} · ${run.id}`)]}>
      {metrics.map(metric => <tr key={metric.key}>
        <th scope="row">{metric.label}<small>metrics.json · {metric.key}</small></th>
        <td>{metric.unit}<small>{metric.context}</small></td>
        {runs.map(run => <td className="experiment-number" key={run.id}>{metricValue(run, metric)}</td>)}
      </tr>)}
    </EvidenceTable>
    <p className="muted">Los intentos nativos de E2 y E3 tienen distinta unidad de conteo. La convergencia y la recuperación tienen la resolución y el costo del sondeo. Los duplicados describen el estado al corte.</p>
  </>;
}

export function Experiments() {
  const [runs, setRuns] = useState<ImportedRun[]>([]);
  const [issues, setIssues] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [selection, setSelection] = useState<string[]>([]);
  const [activeId, setActiveId] = useState('');
  const [feedback, setFeedback] = useState('');
  const input = useRef<HTMLInputElement>(null);
  const active = runs.find(run => run.id === activeId);
  async function importFiles(files: File[]) {
    setBusy(true);
    setFeedback('Leyendo run.json y metrics.json…');
    try {
      const result = await importFolders(files);
      const replaced = result.runs.filter(next => runs.some(previous => previous.id === next.id));
      setIssues([...result.issues, ...replaced.map(run => `${run.id}: se reemplazó la importación anterior por la carpeta recién seleccionada.`)]);
      setRuns(previous => [...previous.filter(run => !result.runs.some(next => next.id === run.id)), ...result.runs]);
      setFeedback(`${result.runs.length} corridas importadas. ${result.issues.length} avisos de importación.`);
      if (result.runs.length) setActiveId(result.runs[0].id);
    } catch (error) {
      setIssues([error instanceof Error ? error.message : 'No se pudieron leer los archivos. Volvé a seleccionar la carpeta.']);
      setFeedback('La importación no se completó.');
    } finally { setBusy(false); }
  }
  return <div className="experiments">
    <Heading title="Experimentos" description="Importá corridas del Runner, contrastá sus condiciones y seguí la evidencia hasta cada fase." />
    <section className="sheet experiment-import" aria-labelledby="import-title">
      <div className="section-toolbar"><div><h2 id="import-title">Registro local de corridas</h2>
        <p>Seleccioná results/raw o una carpeta de corrida. Los archivos permanecen en este navegador.</p></div>
        <button disabled={busy} onClick={() => input.current?.click()}>{busy ? 'Importando…' : 'Importar carpetas'}</button>
      </div>
      <input ref={element => { input.current = element; element?.setAttribute('webkitdirectory', ''); }}
        className="visually-hidden" type="file" multiple tabIndex={-1} aria-label="Seleccionar carpeta de resultados" disabled={busy}
        onChange={event => { const files = Array.from(event.currentTarget.files ?? []); event.currentTarget.value = ''; if (files.length) void importFiles(files); }} />
      <p className="muted">Se leen inicialmente run.json y metrics.json. Observaciones y tráfico se abren a pedido. La selección se pierde al salir de esta pantalla o recargar; Actualizar no relee los archivos. Para renovar la evidencia, importá la carpeta otra vez.</p>
      <p className="source-line">La procedencia es la carpeta importada, independiente del entorno de APIs indicado en la barra superior. Las horas de evidencia se muestran en UTC.</p>
      <p role="status" aria-live="polite">{feedback}</p>
      {issues.length > 0 && <Notice title="Avisos de importación"><ul>{issues.map((issue, index) => <li key={index}>{issue}</li>)}</ul></Notice>}
      {!runs.length ? <Notice title="Todavía no hay corridas importadas">Usá Importar carpetas. Cada corrida necesita un run.json legible con su ID; los demás archivos pueden faltar.</Notice> : <>
        <EvidenceTable label="Corridas importadas" headings={['Comparar', 'Corrida y procedencia', 'Estrategia y escenario', 'Estado', 'Muestra / fases', 'Evidencia', 'Inspección']}>
          {runs.map(run => <tr key={run.id} className={run.id === activeId ? 'experiment-active' : undefined}>
            <td><input type="checkbox" aria-label={`Comparar ${run.id}`} checked={selection.includes(run.id)} onChange={event =>
              setSelection(previous => event.target.checked ? [...previous, run.id] : previous.filter(id => id !== run.id))} /></td>
            <th scope="row"><code className="experiment-id">{run.id}</code><small>{run.folder}</small><small>Creada: {utc(run.run.createdAtUtc)}</small></th>
            <td><strong>{strategy(run)}</strong><small>{valueText(object(run.run.scenario).name)}</small></td>
            <td><Badge tone={run.run.status === 'completed' ? 'good' : 'attention'}>{valueText(run.run.status)}</Badge>
              {(run.issues.length > 0 || (Array.isArray(run.run.collectionErrors) && run.run.collectionErrors.length > 0) || run.run.error != null) ? <small>Revisar evidencia</small> : null}</td>
            <td>{Array.isArray(run.run.sample) ? run.run.sample.length : 'Faltante'} propiedades<small>{Array.isArray(run.run.phases) ? run.run.phases.length : 'Faltante'} fases registradas</small></td>
            <td>{evidenceNames.filter(name => run.files.has(name)).length}/{evidenceNames.length} archivos<small>Métricas {run.metrics ? 'vinculadas' : 'no disponibles'}</small></td>
            <td><button className="secondary" aria-pressed={run.id === activeId} onClick={() => {
              setActiveId(run.id);
              requestAnimationFrame(() => {
                const heading = document.getElementById('run-detail-title');
                heading?.focus({ preventScroll: true });
                heading?.scrollIntoView({ block: 'start' });
              });
            }}>Inspeccionar</button></td>
          </tr>)}
        </EvidenceTable>
        <div className="section-toolbar"><span>{selection.length} corridas seleccionadas para comparar</span>
          <button className="text-button" disabled={!selection.length} onClick={() => setSelection([])}>Limpiar comparación</button></div>
      </>}
    </section>
    {runs.length > 0 && <Conditions runs={runs.filter(run => selection.includes(run.id))} />}
    {active && <RunDetail key={`${active.id}:${active.importedAt}`} run={active} />}
  </div>;
}

function FileInventory({ run }: { run: ImportedRun }) {
  function download(file: File) {
    const url = URL.createObjectURL(file);
    const link = document.createElement('a');
    link.href = url; link.download = file.name; link.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
  return <details className="remote-section"><summary>Archivos y procedencia de la importación</summary>
    <p className="source-line">{run.folder} · Importada: {utc(run.importedAt)}. No se certifica la integridad de los archivos no leídos.</p>
    <EvidenceTable label="Disponibilidad de archivos" headings={['Archivo', 'Disponibilidad', 'Lectura', 'Archivo original']}>
      {evidenceNames.map(name => {
        const file = run.files.get(name);
        return <tr key={name}><th scope="row">{name}</th><td>{file ? file.size ? `${measured(file.size)} bytes` : 'Vacío (0 bytes)' : 'Faltante'}</td>
          <td>{!file ? 'Sin archivo para leer' : name === 'run.json' ? 'Identidad leída' : name === 'metrics.json' ? run.metrics ? 'JSON leído e ID verificado' : 'Sin métricas utilizables' :
            name.endsWith('.jsonl') ? 'Bajo demanda, en el detalle inferior' : 'Disponible para descarga; no se usa para recalcular métricas'}</td>
          <td>{file ? <button className="text-button" onClick={() => download(file)}>Descargar {name}</button> : 'Sin archivo'}</td></tr>;
      })}
    </EvidenceTable>
  </details>;
}

function RunDetail({ run }: { run: ImportedRun }) {
  const phases = rows(run.run.phases);
  const faults = rows(run.metrics?.faults);
  const planned = object(run.run.scenario).faults;
  return <section className="sheet experiment-detail" aria-labelledby="run-detail-title">
    <div className="section-toolbar"><h2 id="run-detail-title" tabIndex={-1}>Inspección de corrida · {strategy(run)}</h2>
      <EvidenceButton run={run} file="run.json" data={run.run}>Abrir run.json</EvidenceButton></div>
    <code className="experiment-id">{run.id}</code>
    <p className="source-line">{source(run, 'run.json')} · Escenario: {valueText(object(run.run.scenario).name)}</p>
    <Details items={[
      ['Estado registrado', valueText(run.run.status)], ['Inicio de carga (UTC)', utc(run.run.workloadStartedAtUtc)],
      ['Fin de medición (UTC)', utc(run.run.measurementEndedAtUtc)], ['Inicio del tramo final estable (UTC)', utc(run.run.finalStableAtUtc)],
      ['Versión de código', codeVersion(run) ?? 'No registrada'],
    ]} />
    {run.issues.length > 0 && <Notice title="Evidencia incompleta o inconsistente"><ul>{run.issues.map(issue => <li key={issue}>{issue}</li>)}</ul></Notice>}
    {run.run.error != null && <Notice title="Error registrado por el Runner" error><pre>{valueText(run.run.error)}</pre></Notice>}
    {Array.isArray(run.run.collectionErrors) && run.run.collectionErrors.length > 0 && <Notice title="Errores de recolección" error><pre>{valueText(run.run.collectionErrors)}</pre></Notice>}
    {string(object(run.run.scenario).dataset).includes('Reemplazar') && <Notice title="Procedencia del dataset pendiente">El escenario conserva un texto de ejemplo. Los hashes de los dumps no completan la fecha y fuente del dataset.</Notice>}
    <FileInventory run={run} />
    <details className="remote-section"><summary>Muestra y condiciones de esta corrida</summary>
      <pre>{JSON.stringify({ sample: run.run.sample, channels: run.run.channels, inputSha256: run.run.inputSha256, scenario: run.run.scenario }, null, 2)}</pre>
    </details>
    <MetricComparison runs={[run]} />
    {run.metrics && <EvidenceButton run={run} file="metrics.json" data={run.metrics}>Abrir metrics.json con ID verificado</EvidenceButton>}
    <h3>Secuencia de fases</h3>
    <p className="muted">Fuente: run.json · phases. Confirmación fuente, primera observación y estabilidad final son hitos distintos. Una fase observada no garantiza estabilidad posterior.</p>
    {!phases.length ? <Notice title="Sin fases disponibles" /> : <EvidenceTable label="Secuencia de fases" headings={['Fase / operación', 'Programación e inicio (UTC)', 'Confirmación fuente (UTC)', 'Activación (UTC)', 'Estado observado', 'Evidencia']}>
      {phases.map((phase, index) => {
        const mutations = rows(phase.mutations);
        const confirmations = mutations.map(mutation => string(mutation.confirmedAtUtc)).filter(Boolean).sort();
        return <tr key={index}><th scope="row">{valueText(phase.index)} · {valueText(object(phase.step).kind)}</th>
          <td>Desde +{valueText(object(phase.step).atSeconds)} s<small>{utc(phase.startedAtUtc)}</small></td>
          <td>{Array.isArray(phase.mutations) ? `${confirmations.length} confirmaciones` : 'Confirmaciones faltantes'}<small>Primera: {utc(confirmations[0])}</small><small>Última: {utc(confirmations.at(-1))}</small></td>
          <td>Inicio: {utc(phase.activationStartedAtUtc)}<small>Aceptada: {utc(phase.activationAcceptedAtUtc)}</small>{phase.activationError != null && <small className="field-error">{valueText(phase.activationError)}</small>}</td>
          <td><Badge tone={phase.observedAtUtc ? 'good' : 'neutral'}>{phase.observedAtUtc ? 'Observada' : phase.startedAtUtc ? 'Sin observación completa' : 'No iniciada'}</Badge><small>{utc(phase.observedAtUtc)}</small></td>
          <td><EvidenceButton run={run} file="run.json" location={`phases[${index}]`} data={phase} /></td></tr>;
      })}
    </EvidenceTable>}
    <h3>Operaciones por propiedad y destino</h3>
    <p className="muted">Fuente: metrics.json · operations (equivalente a operations.csv). Latencia desde la confirmación fuente hasta la primera observación que acredita esa operación.</p>
    {!Array.isArray(run.metrics?.operations) ? <Notice title="Sin operaciones exportadas utilizables" /> : <EvidenceTable label="Operaciones verificadas" headings={['Fase / operación', 'Propiedad / destino', 'Confirmación fuente (UTC)', 'Primera observación (UTC)', 'Resultado / latencia', 'Evidencia']}>
      {rows(run.metrics?.operations).map((operation, index) => <tr key={index}>
        <th scope="row">{valueText(operation.phase)} · {valueText(operation.kind)}</th>
        <td><code>{valueText(operation.propertyId)}</code><small>{valueText(operation.destination)}</small></td>
        <td>{utc(operation.sourceConfirmedAtUtc)}</td><td>{utc(operation.observedAtUtc)}</td>
        <td>{valueText(operation.outcome)}<small>{measured(operation.latencySeconds)}{number(operation.latencySeconds) !== undefined ? ' s' : ''}</small></td>
        <td><EvidenceButton run={run} file="metrics.json" location={`operations[${index}]`} data={operation} /></td>
      </tr>)}
    </EvidenceTable>}
    <h3>Fallos y recuperación</h3>
    <p className="muted">Fuente: metrics.json · faults y run.json · scenario.faults. Una regla configurada no prueba su aplicación. Los tiempos exportados no establecen causalidad por sí solos.</p>
    <details className="remote-section"><summary>Reglas configuradas y pausas de broker</summary><pre>{JSON.stringify({ faults: planned, brokerOutages: run.run.brokerOutages }, null, 2)}</pre></details>
    {!run.metrics || !Array.isArray(run.metrics.faults) ? <Notice title="Faltan resultados de fallos" /> : !faults.length ?
      <Notice title="Sin resultados de fallos aplicables">Contrastá las reglas configuradas. En corridas base faults.csv contiene únicamente el encabezado.</Notice> :
      <EvidenceTable label="Aplicación y recuperación de fallos" headings={['Fallo / destino', 'Coincidencias / aplicaciones', 'Punto de partida (UTC)', 'Recuperación observada (UTC)', 'Tiempo exportado', 'Evidencia']}>
        {faults.map((fault, index) => <tr key={index}><th scope="row">{valueText(fault.id)}<small>{valueText(fault.kind)} · {valueText(fault.destination)}</small></th>
          <td>{fault.kind === 'broker-pause' && fault.matchedRequests === null ? 'Coincidencias HTTP: no aplicable' : `${measured(fault.matchedRequests)} coincidencias`}<small>{measured(fault.applied)} aplicaciones</small></td>
          <td>{utc(fault.recoveryClockAtUtc)}<small>{fault.kind === 'broker-pause' ? 'Reanudación confirmada del broker.' : 'El posterior entre fin de ventana HTTP y fin de la última solicitud afectada.'}</small></td>
          <td>{utc(fault.recoveredAtUtc)}<small>Primera observación estable después del punto de partida, con divergencia previa en la misma fase.</small></td>
          <td>{measured(fault.recoverySeconds)}{number(fault.recoverySeconds) !== undefined ? ' s' : ''}<small>No es el tiempo desde el primer error ni la latencia de la operación.</small></td>
          <td><EvidenceButton run={run} file="metrics.json" location={`faults[${index}]`} data={fault} /></td></tr>)}
      </EvidenceTable>}
    <LazyEvidence run={run} name="observations.jsonl" />
    <LazyEvidence run={run} name="traffic.jsonl" />
  </section>;
}

type LazyState = { kind: 'idle' | 'loading' } | { kind: 'error'; message: string } | { kind: 'ready'; evidence: LineEvidence };
function LazyEvidence({ run, name }: { run: ImportedRun; name: 'observations.jsonl' | 'traffic.jsonl' }) {
  const [state, setState] = useState<LazyState>({ kind: 'idle' });
  const [phase, setPhase] = useState('');
  const [destination, setDestination] = useState('');
  const [faultsOnly, setFaultsOnly] = useState(true);
  const [page, setPage] = useState(0);
  const mounted = useRef(true);
  useEffect(() => { mounted.current = true; return () => { mounted.current = false; }; }, []);
  const file = run.files.get(name);
  const observation = name === 'observations.jsonl';
  async function load() {
    if (!file) return;
    setState({ kind: 'loading' });
    try {
      const evidence = await readLines(file);
      if (mounted.current) setState({ kind: 'ready', evidence });
    } catch (error) {
      if (mounted.current) setState({ kind: 'error', message: error instanceof Error ? error.message : 'No se pudo leer el archivo.' });
    }
  }
  const entries = state.kind === 'ready' ? state.evidence.entries : [];
  const targets = entries.flatMap(entry => rows(entry.data.targets).map((target, index) => ({ ...entry, target, index })));
  const filteredTargets = targets.filter(entry => (!phase || String(entry.data.phase) === phase) && (!destination || entry.target.destination === destination));
  const filteredTraffic = entries.filter(entry => (!destination || entry.data.destination === destination) && (!faultsOnly || entry.data.faultId != null));
  const total = observation ? filteredTargets.length : filteredTraffic.length;
  const pageCount = Math.max(1, Math.ceil(total / 50));
  const current = Math.min(page, pageCount - 1);
  const pageTargets = filteredTargets.slice(current * 50, (current + 1) * 50);
  const pageTraffic = filteredTraffic.slice(current * 50, (current + 1) * 50);
  const destinations = [...new Set((observation ? targets.map(entry => entry.target.destination) : entries.map(entry => entry.data.destination)).map(string).filter(Boolean))];
  return <section className="experiment-lazy" aria-label={observation ? 'Observaciones por campo' : 'Tráfico del proxy'}>
    <div className="section-toolbar"><h3>{observation ? 'Observaciones por campo y destino' : 'Tráfico y aplicaciones del proxy'}</h3>
      <button className="secondary" disabled={!file || state.kind === 'loading' || state.kind === 'ready'} onClick={() => void load()}>
        {state.kind === 'loading' ? 'Leyendo…' : state.kind === 'ready' ? 'Archivo leído' : `Cargar ${name}`}</button></div>
    <p className="source-line">{source(run, name)}{file ? ` · ${measured(file.size)} bytes` : ' · Faltante'}</p>
    {observation ? <p className="muted">Coincide y Difiere describen cada campo al sondeo. Sin evaluar no equivale a falso; con un error de lectura se muestra Sin evidencia. El retiro puede dejar campos sin evaluar. Estabilidad de escrituras no implica coincidencia del contenido.</p> :
      <p className="muted">Cada fila es un evento, no una solicitud única. requestId vincula sus eventos; faultId vincula la regla. proxy_response con status 503 acredita la respuesta inyectada. Los totales de aplicaciones provienen de metrics.json.</p>}
    {!file && <Notice title="Archivo no disponible">Importá nuevamente una carpeta que contenga este archivo para inspeccionar el detalle.</Notice>}
    {state.kind === 'idle' && file && <p className="muted">Todavía no se leyó el contenido. Usá Cargar para abrir esta evidencia.</p>}
    {state.kind === 'error' && <Notice title="No se pudo cargar la evidencia" error>{state.message} Podés reintentar la carga.</Notice>}
    {state.kind === 'ready' && <>
      {state.evidence.issues.length > 0 && <details className="remote-section"><summary>{state.evidence.issues.length} líneas omitidas por formato inválido</summary><ul>{state.evidence.issues.map(issue => <li key={issue}>{issue}</li>)}</ul></details>}
      <div className="filters">
        {observation && <label>Fase<select value={phase} onChange={event => { setPhase(event.target.value); setPage(0); }}><option value="">Todas las fases</option>
          {[...new Set(entries.map(entry => String(entry.data.phase)))].map(value => <option key={value}>{value}</option>)}</select></label>}
        <label>Destino<select value={destination} onChange={event => { setDestination(event.target.value); setPage(0); }}><option value="">Todos los destinos</option>{destinations.map(value => <option key={value}>{value}</option>)}</select></label>
        {!observation && <label className="experiment-check"><input type="checkbox" checked={faultsOnly} onChange={event => { setFaultsOnly(event.target.checked); setPage(0); }} />Solo eventos con regla de fallo</label>}
      </div>
      <p role="status">{entries.length} registros JSON válidos. {total} filas con estos filtros.</p>
      {!total ? <Notice title={entries.length ? 'Sin filas para estos filtros' : 'Sin registros válidos'}>Cambiá los filtros o revisá el archivo y los avisos de lectura.</Notice> : observation ?
        <EvidenceTable label="Sondeos por campo" headings={['Línea / fase', 'Hora destino / sondeo (UTC)', 'Propiedad / destino', 'Ciclo de vida', 'Ficha', 'Precio', 'Disponibilidad', 'Duplicados / coincidencia', 'Estabilidad / PMS', 'Evidencia']}>
          {pageTargets.map(entry => <tr key={`${entry.line}:${entry.index}`}>
            <th scope="row">L{entry.line}<small>Fase {valueText(entry.data.phase)}</small></th>
            <td>{utc(entry.target.atUtc)}<small>Sondeo: {utc(entry.data.atUtc)}</small></td>
            <td><code>{valueText(entry.target.propertyId)}</code><small>{valueText(entry.target.destination)}</small>{entry.target.issue != null && <small className="field-error">{valueText(entry.target.issue)}</small>}</td>
            {['lifecycle', 'content', 'price', 'availability'].map(field => <td key={field}><Match value={entry.target[field]} issue={entry.target.issue} /></td>)}
            <td>{measured(entry.target.duplicates)} duplicados<small>Destino: <Match value={entry.target.matchesAll} /></small><small>Sondeo: <Match value={entry.data.matchesAll} /></small></td>
            <td>Escrituras: {valueText(entry.data.writesStable)}<small>PMS: {valueText(entry.data.pmsLifecycleConfirmed)}</small></td>
            <td><EvidenceButton run={run} file={name} location={`línea ${entry.line}`} data={entry.data} /></td>
          </tr>)}
        </EvidenceTable> : <EvidenceTable label="Eventos del proxy" headings={['Línea / hora UTC', 'Solicitud / evento', 'Destino / método / ruta', 'Regla / respuesta', 'Evidencia']}>
          {pageTraffic.map(entry => <tr key={entry.line}>
            <th scope="row">L{entry.line}<small>{utc(entry.data.atUtc)}</small></th>
            <td>{valueText(entry.data.requestId)}<small>{valueText(entry.data.event)}</small></td>
            <td>{valueText(entry.data.destination)} · {valueText(entry.data.method)}<small className="experiment-path">{valueText(entry.data.path)}</small></td>
            <td>{valueText(entry.data.faultId)}<small>HTTP: {valueText(entry.data.status)}</small></td>
            <td><EvidenceButton run={run} file={name} location={`línea ${entry.line}`} data={entry.data} /></td>
          </tr>)}
        </EvidenceTable>}
      {pageCount > 1 && <nav className="pagination" aria-label={`Páginas de ${name}`}>
        <button className="secondary" disabled={!current} onClick={() => setPage(current - 1)}>Anterior</button>
        <span>Página {current + 1} de {pageCount} · hasta 50 filas</span>
        <button className="secondary" disabled={current + 1 >= pageCount} onClick={() => setPage(current + 1)}>Siguiente</button>
      </nav>}
    </>}
  </section>;
}

function Match({ value, issue }: { value: unknown; issue?: unknown }) {
  return <Badge tone={value === false ? 'attention' : value === true ? 'good' : 'neutral'}>{value === true ? 'Coincide' : value === false ? 'Difiere' : issue != null ? 'Sin evidencia' : 'Sin evaluar'}</Badge>;
}
