import { useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { Badge, Copy, Details, Heading, InspectContext, ResetInspectContext, Notice, RefreshContext } from '../ui/evidence';
import { HttpError } from '../api/http';
import { type CatalogItem } from '../api/experiments';
import { importFolders } from './experiments/files';
import { useExperimentCatalog } from './experiments/use-experiment-catalog';
import { useExperimentDetails } from './experiments/use-experiment-details';
import { EmptyEvidence, FaultContext, TrafficResponse } from './experiments/evidence-messages';
import {
  codeVersion, conditions, conditionState, evidenceNames, measured, metricValue, metrics,
  number, object, rows, string, type ExperimentRun, type EvidencePage,
} from './experiments/model';

function valueText(value: unknown): string {
  if (value == null || value === '') return 'Sin registrar';
  if (typeof value === 'boolean') return value ? 'Sí' : 'No';
  if (typeof value === 'object') return JSON.stringify(value, null, 2);
  return String(value);
}
function utc(value: unknown): string {
  return string(value) ? string(value).replace(/\+00:00$/, 'Z') : 'Sin registrar';
}
const strategy = (run: ExperimentRun) => string(run.run.strategy).toUpperCase() || 'Sin estrategia';
const strategyNames: Record<string, string> = { e1: 'Batch', e2: 'Worker Orchestration (RabbitMQ)', e3: 'Event Driven (Kafka)' };
const strategyLabel = (run: ExperimentRun) => strategyNames[string(run.run.strategy).toLowerCase()]
  ? `${strategy(run)} — ${strategyNames[string(run.run.strategy).toLowerCase()]}` : strategy(run);
const source = (run: ExperimentRun, file: string) => run.origin.kind === 'api'
  ? `GET ${run.origin.endpoint}/files/${file}` : `${run.folder}/${file}`;

function EvidenceButton({ run, file, data, location, children = 'Ver evidencia' }: {
  run: ExperimentRun; file: string; data: unknown; location?: string; children?: ReactNode;
}) {
  const inspect = useContext(InspectContext);
  return <button className="text-button" onClick={() => inspect({
    title: `${file}${location ? ` · ${location}` : ''}`, source: `${source(run, file)}${location ? ` · ${location}` : ''}`,
    observedAt: run.importedAt, timeLabel: run.origin.kind === 'local' ? 'Importado' : 'Consultado', data,
  })}>{children}</button>;
}

function EvidenceTable({ label, headings, children }: { label: string; headings: string[]; children: ReactNode }) {
  return <div className="table-wrap experiment-table" role="region" tabIndex={0} aria-label={label}>
    <table aria-label={label}><thead><tr>{headings.map((heading, index) => <th scope="col" key={index}>{heading}</th>)}</tr></thead>
      <tbody>{children}</tbody></table>
  </div>;
}

function Conditions({ runs }: { runs: ExperimentRun[] }) {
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
              return <td key={run.key}>{typeof value === 'object' && value !== null ?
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

function MetricComparison({ runs }: { runs: ExperimentRun[] }) {
  return <>
    <h3>Métricas exportadas</h3>
    {runs.map(run => <p className="source-line" key={run.key}>{run.id} · {run.origin.kind === 'api' ? 'API' : 'Local'} · {run.folder} · Lectura: {utc(run.importedAt)}</p>)}
    <p className="muted">Fuente: metrics.json de cada carpeta, con ID verificado contra run.json. Cero es un valor medido; Faltante indica evidencia insuficiente o no disponible.</p>
    <EvidenceTable label="Métricas por corrida" headings={['Métrica', 'Unidad y definición', ...runs.map(run => `${strategy(run)} · ${run.id}`)]}>
      {metrics.map(metric => <tr key={metric.key}>
        <th scope="row">{metric.label}<small>metrics.json · {metric.key}</small></th>
        <td>{metric.unit}<small>{metric.context}</small></td>
        {runs.map(run => <td className="experiment-number" key={run.key}>{metricValue(run, metric)}</td>)}
      </tr>)}
    </EvidenceTable>
    <p className="muted">Los intentos nativos de E2 y E3 tienen distinta unidad de conteo. La convergencia y la recuperación tienen la resolución y el costo del sondeo. Los duplicados describen el estado al corte.</p>
  </>;
}

function AvailabilityError({ error, retry, previous = false }: { error: unknown; retry: () => void; previous?: boolean }) {
  const http = error instanceof HttpError ? error : undefined;
  const messages: Record<string, string> = {
    experiment_results_not_configured: 'La carpeta de resultados no está configurada en Academic PMS.',
    experiment_results_unavailable: 'Los resultados del laboratorio no están disponibles. La carpeta no existe o no se puede leer.',
    experiment_run_not_found: 'La carpeta de esta corrida ya no está disponible.',
    experiment_evidence_not_found: 'El archivo de evidencia solicitado ya no está disponible.',
    experiment_evidence_changed: 'El archivo cambió. Recargá la evidencia desde la primera página.',
    experiment_evidence_too_large: 'El archivo supera el límite de lectura configurado en el servidor.',
    offline_preview: 'Vite está en modo sin conexión. Podés trabajar con carpetas importadas.',
    deployment_not_configured: 'Configurá LAB_CONSOLE_ORIGIN y reiniciá Vite para consultar el catálogo del laboratorio.',
    request_timeout: 'La consulta agotó el tiempo de espera.',
    network_error: 'No se recibió una respuesta completa de la API.',
    invalid_response: 'La API respondió, pero los datos recibidos no se pudieron interpretar.',
  };
  return <Notice title={previous ? 'No se pudo actualizar. Se conserva una lectura anterior.' : 'Datos no disponibles'} error>
    <p>{messages[http?.code ?? ''] ?? (http ? `La consulta falló con HTTP ${http.status}.` : error instanceof Error ? error.message : 'No se pudo consultar la evidencia.')}</p>
    {http && <p className="source-line">{http.source} · Intento: {utc(http.observedAt)}</p>}
    <button className="text-button" onClick={retry}>Reintentar</button>
  </Notice>;
}

export function Experiments() {
  const { version, refresh } = useContext(RefreshContext);
  const resetInspect = useContext(ResetInspectContext);
  const [page, setPage] = useState(1);
  const catalog = useExperimentCatalog(page, version);
  const [locals, setLocals] = useState<ExperimentRun[]>([]);
  const [issues, setIssues] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [selection, setSelection] = useState<string[]>([]);
  const [activeKey, setActiveKey] = useState('');
  const [feedback, setFeedback] = useState('');
  const [remoteItems, setRemoteItems] = useState<Record<string, CatalogItem>>({});
  const input = useRef<HTMLInputElement>(null);
  const listHeading = useRef<HTMLHeadingElement>(null);
  const inspection = useRef<HTMLDivElement>(null);
  const [navigationRequest, setNavigationRequest] = useState(0);
  const generation = String(version);
  // Keep selected summaries across catalog pages; each selected detail is fetched independently.
  useEffect(() => {
    if (catalog.value) setRemoteItems(previous => ({ ...previous, ...Object.fromEntries(catalog.value!.data.items.map(item => [item.key, item])) }));
  }, [catalog.value]);
  const needed = [...new Set([...selection, activeKey])].filter(key => key.startsWith('api:'));
  const details = useExperimentDetails(needed, remoteItems, generation);
  const resolved = (key: string) => locals.find(run => run.key === key) ?? details[key]?.run;
  const active = resolved(activeKey);
  const activeState = details[activeKey];
  useEffect(() => {
    resetInspect(inspection.current);
  }, [activeKey, active?.access, resetInspect]);
  useEffect(() => {
    if (!navigationRequest) return;
    inspection.current?.focus({ preventScroll: true });
    inspection.current?.scrollIntoView({ block: 'start' });
  }, [navigationRequest]);
  function inspectRun(key: string) {
    resetInspect();
    setActiveKey(key);
    setNavigationRequest(value => value + 1);
  }
  function backToList() {
    listHeading.current?.focus({ preventScroll: true });
    listHeading.current?.scrollIntoView({ block: 'start' });
  }
  const compared = selection.map(resolved).filter((run): run is ExperimentRun => !!run && !!run.id);
  const pendingComparison = selection.some(key => key.startsWith('api:') && (!details[key] || details[key].loading || details[key].generation !== generation));
  const remote = catalog.value?.data.items ?? [];
  const entries = [...remote.map(item => ({ ...item, origin: 'API', folder: `results/raw/${item.runKey}` })),
    ...locals.map(run => ({ key: run.key, id: run.id, strategy: string(run.run.strategy), scenario: string(object(run.run.scenario).name),
      status: string(run.run.status), createdAtUtc: string(run.run.createdAtUtc), sampleCount: Array.isArray(run.run.sample) ? run.run.sample.length : undefined,
      phaseCount: Array.isArray(run.run.phases) ? run.run.phases.length : undefined, metricsAvailable: !!run.metrics,
      evidence: [...run.files.values()], issues: run.issues, origin: 'Local', folder: run.folder }))];
  async function importFiles(files: File[]) {
    setBusy(true); setFeedback('Leyendo run.json y metrics.json?');
    try {
      const result = await importFolders(files);
      const replaced = result.runs.filter(next => locals.some(previous => previous.id === next.id));
      setIssues([...result.issues, ...replaced.map(run => `${run.id}: se reemplazó la importación local anterior.`)]);
      setLocals(previous => [...previous.filter(run => !result.runs.some(next => next.id === run.id)), ...result.runs]);
      setFeedback(`${result.runs.length} corridas locales importadas.`);
      if (result.runs.length) inspectRun(result.runs[0].key);
    } catch (error) { setIssues([error instanceof Error ? error.message : 'No se pudieron leer los archivos.']); }
    finally { setBusy(false); }
  }
  return <div className="experiments">
    <Heading title="Experimentos" description="Consultá corridas del laboratorio, contrastá sus condiciones y seguí la evidencia hasta cada fase." />
    <section className="sheet experiment-import" aria-labelledby="import-title">
      <div className="section-toolbar"><div><h2 id="import-title" ref={listHeading} tabIndex={-1}>Corridas del laboratorio y carpetas locales</h2>
        <p>El catálogo proviene de Academic PMS. También podés importar results/raw o una carpeta de corrida desde tu equipo.</p></div>
        <button disabled={busy} onClick={() => input.current?.click()}>{busy ? 'Importando…' : 'Importar carpetas'}</button></div>
      <input ref={element => { input.current = element; element?.setAttribute('webkitdirectory', ''); }} className="visually-hidden" type="file" multiple tabIndex={-1}
        aria-label="Seleccionar carpeta de resultados" disabled={busy} onChange={event => {
          const files = Array.from(event.currentTarget.files ?? []); event.currentTarget.value = ''; if (files.length) void importFiles(files);
        }} />
      <p className="muted">Actualizar renueva el catálogo y los detalles de la API. Las importaciones permanecen en el navegador y se pierden al salir de esta pantalla o recargar; para renovarlas, importá otra vez.</p>
      <p className="source-line">La evidencia es histórica: no describe el estado actual de la base PMS. Cada entrada conserva su procedencia; una importación no reemplaza resultados de la API.</p>
      {catalog.loading && <p role="status">Consultando corridas del laboratorio…{catalog.value ? ' Se muestra la lectura anterior.' : ''}</p>}
      {catalog.error != null && <AvailabilityError error={catalog.error} retry={refresh} previous={!!catalog.value} />}
      {catalog.value && <p className="source-line">{catalog.value.source} ? {catalog.loading || catalog.error ? 'Lectura anterior' : 'Consultado'}: {utc(catalog.value.observedAt)}</p>}
      {catalog.value?.data.issues.length ? <Notice title="Advertencias del catálogo"><ul>{catalog.value.data.issues.map((issue, index) => <li key={index}>{issue}</li>)}</ul></Notice> : null}
      {!catalog.loading && !catalog.error && !remote.length && <Notice title="No hay corridas registradas en esta página de la carpeta de resultados." />}
      <p role="status" aria-live="polite">{feedback}</p>
      {issues.length > 0 && <Notice title="Avisos de importación"><ul>{issues.map((issue, index) => <li key={index}>{issue}</li>)}</ul></Notice>}
      {entries.length > 0 && <EvidenceTable label="Corridas disponibles" headings={['Comparar', 'Corrida y procedencia', 'Estrategia y escenario', 'Estado', 'Muestra / fases', 'Evidencia', 'Inspección']}>
        {entries.map(item => <tr key={item.key} className={item.key === activeKey ? 'experiment-active' : undefined}>
          <td><input type="checkbox" disabled={!item.id} aria-label={`Comparar ${item.id ?? item.folder} (${item.origin})`} checked={selection.includes(item.key)} onChange={event =>
            setSelection(previous => event.target.checked ? [...previous, item.key] : previous.filter(key => key !== item.key))} /></td>
          <th scope="row"><code className="experiment-id">{item.id || 'Carpeta sin identidad de corrida'}</code><small><Badge>{item.origin}</Badge> {item.folder}</small><small>Creada: {utc(item.createdAtUtc)}</small></th>
          <td><strong>{valueText(item.strategy).toUpperCase()}</strong><small>{valueText(item.scenario)}</small></td>
          <td><Badge tone={item.status === 'completed' ? 'good' : 'attention'}>{valueText(item.status)}</Badge>{item.issues.length > 0 && <small>Revisar evidencia</small>}</td>
          <td>{item.sampleCount ?? 'Faltante'} propiedades<small>{item.phaseCount ?? 'Faltante'} fases registradas</small></td>
          <td>{item.evidence.filter(file => file.exists).length}/{evidenceNames.length} archivos<small>Métricas {item.metricsAvailable ? 'vinculadas' : 'no disponibles'}</small></td>
          <td><button className="secondary" aria-pressed={item.key === activeKey} onClick={() => inspectRun(item.key)}>Inspeccionar</button></td>
        </tr>)}
      </EvidenceTable>}
      {catalog.value && <nav className="pagination" aria-label="Páginas del catálogo">
        <button className="secondary" disabled={catalog.loading || catalog.value.data.page <= 1} onClick={() => setPage(catalog.value!.data.page - 1)}>Anterior</button>
        <span>Página {catalog.value.data.page}</span>
        <button className="secondary" disabled={catalog.loading || !catalog.value.data.hasMore} onClick={() => setPage(catalog.value!.data.page + 1)}>Siguiente</button>
      </nav>}
      <div className="section-toolbar"><span>{selection.length} entradas seleccionadas para comparar</span><button className="text-button" disabled={!selection.length} onClick={() => setSelection([])}>Limpiar comparación</button></div>
    </section>
    {pendingComparison && <Notice title="Actualizando evidencia de las corridas seleccionadas">Las lecturas anteriores conservan su fecha de consulta hasta completar la actualización.</Notice>}
    {selection.filter(key => details[key]?.error != null).map(key => <div key={key} className="experiment-error"><p>{remoteItems[key]?.id ?? key}</p><AvailabilityError error={details[key].error} retry={refresh} previous={!!details[key].run} /></div>)}
    {compared.some(run => run.origin.kind === 'api' && (details[run.key]?.error || details[run.key]?.loading || details[run.key]?.generation !== generation)) &&
      <Notice title="La comparación incluye lecturas anteriores">Consultá las fechas y los errores de actualización antes de interpretar los resultados.</Notice>}
    <Conditions runs={compared} />
    {activeKey && <div className="experiment-inspection" ref={inspection} tabIndex={-1} role="region"
      aria-label={`Inspección de ${active?.id || remoteItems[activeKey]?.id || activeKey} (${activeKey.startsWith('api:') ? 'API' : 'Local'})`}>
      {!active && <div className="sheet"><h2>Inspección de corrida</h2>
        <code>{remoteItems[activeKey]?.id || activeKey}</code><Badge>{activeKey.startsWith('api:') ? 'API' : 'Local'}</Badge>
        <button className="text-button" onClick={backToList}>Volver al listado</button></div>}
      {activeKey.startsWith('api:') && (!activeState || activeState.loading || activeState.generation !== generation) && <Notice title="Consultando detalle de la corrida…">{active ? 'Se conserva la lectura anterior hasta completar la actualización.' : 'La evidencia se habilitará cuando termine la consulta.'}</Notice>}
      {activeState?.error != null && <AvailabilityError error={activeState.error} retry={refresh} previous={!!activeState.run} />}
      {active && <RunDetail key={`${active.key}:${active.importedAt}`} run={active} backToList={backToList}
        previous={active.origin.kind === 'api' && !!activeState && (activeState.loading || activeState.error != null || activeState.generation !== generation)} />}
    </div>}
  </div>;
}

function FileInventory({ run }: { run: ExperimentRun }) {
  const [error, setError] = useState<unknown>();
  const [downloading, setDownloading] = useState('');
  const controller = useRef<AbortController | null>(null);
  const lastDownload = useRef('');
  useEffect(() => () => controller.current?.abort(), []);
  async function download(name: string) {
    controller.current?.abort(); const abort = new AbortController(); controller.current = abort;
    lastDownload.current = name; setDownloading(name); setError(undefined);
    try {
      const blob = await run.access.download(name, abort.signal);
      if (abort.signal.aborted) return;
      const url = URL.createObjectURL(blob); const link = document.createElement('a');
      link.href = url; link.download = name; link.click(); window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (failure) { if (!abort.signal.aborted) setError(failure); }
    finally { if (!abort.signal.aborted) setDownloading(''); }
  }
  return <details className="remote-section"><summary>Archivos y procedencia de la evidencia</summary>
    <p className="source-line">{run.folder} · {run.origin.kind === 'local' ? 'Importada' : 'Consultada'}: {utc(run.importedAt)}. La presencia de un archivo no certifica su integridad.</p>
    {error != null && <AvailabilityError error={error} retry={() => void download(lastDownload.current)} />}
    <EvidenceTable label="Disponibilidad de archivos" headings={['Archivo', 'Disponibilidad', 'Lectura', 'Archivo original']}>
      {evidenceNames.map(name => { const file = run.files.get(name); return <tr key={name}><th scope="row">{name}</th>
        <td>{file?.exists ? file.size === 0 ? 'Vacío (0 bytes)' : file.size == null ? 'Tamaño sin registrar' : `${measured(file.size)} bytes` : 'Faltante'}</td>
        <td>{!file?.exists ? 'Sin archivo para leer' : name === 'run.json' ? 'Identidad leída' : name === 'metrics.json' ? run.metrics ? 'JSON leído e ID verificado' : 'Sin métricas utilizables' :
          name.endsWith('.jsonl') ? 'Bajo demanda, en el detalle inferior' : 'Disponible para descarga; no se usa para recalcular métricas'}</td>
        <td>{file?.exists ? <button className="text-button" disabled={!!downloading} onClick={() => void download(name)}>Descargar {name}</button> : 'Sin archivo'}</td></tr>; })}
    </EvidenceTable>
  </details>;
}

function RunDetail({ run, backToList, previous }: { run: ExperimentRun; backToList: () => void; previous: boolean }) {
  const phases = rows(run.run.phases);
  const faults = rows(run.metrics?.faults);
  const planned = object(run.run.scenario).faults;
  return <section className="sheet experiment-detail" aria-labelledby="run-detail-title">
    <header className="experiment-run-context">
      <div className="section-toolbar"><h2 id="run-detail-title">{strategyLabel(run)}</h2>
        <button className="text-button" onClick={backToList}>Volver al listado</button></div>
      <p className="experiment-scenario">{string(object(run.run.scenario).name) || 'Escenario sin registrar'}</p>
      <div className="experiment-run-identity">{run.id ? <Copy value={run.id} /> : <span>Carpeta sin identidad experimental</span>}
        <Badge>{run.origin.kind === 'api' ? 'API' : 'Local'}</Badge>
        {previous && <Badge tone="attention">Lectura anterior</Badge>}
        <Badge tone={run.run.status === 'completed' ? 'good' : 'neutral'}>{valueText(run.run.status)}</Badge>
        <span>{Array.isArray(run.run.sample) ? `${run.run.sample.length} propiedades` : 'Muestra sin registrar'}</span>
        <span>{Array.isArray(run.run.phases) ? `${run.run.phases.length} fases` : 'Fases sin registrar'}</span></div>
    </header>
    {!run.id && <Notice title="Esta carpeta no tiene una identidad experimental legible">Se conserva el inventario y las advertencias. No se puede incluir en una comparación hasta recuperar run.json.</Notice>}
    <p className="source-line">{run.origin.kind === 'api' ? 'API · Consultado' : 'Local · Importado'}: {utc(run.importedAt)}</p>
    <div className="section-toolbar"><p className="source-line">{source(run, 'run.json')}</p>
      <EvidenceButton run={run} file="run.json" data={run.run}>Abrir run.json</EvidenceButton></div>
    <Details items={[
      ['Inicio de carga (UTC)', utc(run.run.workloadStartedAtUtc)],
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

type PageRead = { evidence: EvidencePage; readAt: string; queryKey: string };
type LazyState = { kind: 'idle' | 'loading' | 'ready' | 'error'; result?: PageRead; error?: unknown };
function LazyEvidence({ run, name }: { run: ExperimentRun; name: 'observations.jsonl' | 'traffic.jsonl' }) {
  const [state, setState] = useState<LazyState>({ kind: 'idle' });
  const [enabled, setEnabled] = useState(false);
  const [phase, setPhase] = useState('');
  const [destination, setDestination] = useState('');
  const [faultsOnly, setFaultsOnly] = useState(false);
  const [afterLine, setAfterLine] = useState(0);
  const [history, setHistory] = useState<number[]>([]);
  const [attempt, setAttempt] = useState(0);
  const revision = useRef<string | undefined>(undefined);
  const file = run.files.get(name);
  const observation = name === 'observations.jsonl';
  const queryKey = JSON.stringify([name, phase, destination, faultsOnly, afterLine]);
  function reset() { setAfterLine(0); setHistory([]); revision.current = undefined; }
  function retry() { reset(); setEnabled(true); setAttempt(value => value + 1); }
  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    setState(previous => ({ kind: 'loading', result: previous.result?.queryKey === queryKey ? previous.result : undefined }));
    run.access.loadPage(name, { afterLine, limit: 50, phase: phase || undefined, destination: destination || undefined,
      faultsOnly, revision: afterLine > 0 ? revision.current : undefined }, controller.signal).then(evidence => {
      if (controller.signal.aborted) return;
      revision.current = evidence.fileRevision;
      setState({ kind: 'ready', result: { evidence, readAt: new Date().toISOString(), queryKey } });
    }, error => { if (!controller.signal.aborted) setState(previous => ({ kind: 'error', error,
      result: previous.result?.queryKey === queryKey ? previous.result : undefined })); });
    return () => controller.abort();
  }, [enabled, run, name, phase, destination, faultsOnly, afterLine, attempt, queryKey]);
  const result = state.result?.queryKey === queryKey ? state.result : undefined;
  const entries = result?.evidence.entries ?? [];
  const evidenceRun = result ? { ...run, importedAt: result.readAt } : run;
  const targets = entries.flatMap(entry => rows(entry.data.targets).map((target, index) => ({ ...entry, target, index })));
  const pageTargets = targets.filter(entry => !destination || entry.target.destination === destination);
  const pageTraffic = entries;
  const total = observation ? pageTargets.length : pageTraffic.length;
  const phases = rows(run.run.phases).map(item => String(item.index));
  const destinations = [...new Set([...rows(run.run.channels).map(item => string(item.code)), 'ota-a', 'ota-b'])].filter(Boolean);
  const pageEndpoint = run.origin.kind === 'api' ? `${run.origin.endpoint}/${observation ? 'observations' : 'traffic'}` : undefined;
  const continuation = result?.evidence.continuation;
  const exploratory = continuation === 'scan-limit' || continuation === 'unknown';
  return <section className="experiment-lazy" aria-label={observation ? 'Observaciones por campo' : 'Tráfico del proxy'}>
    <div className="section-toolbar"><h3>{observation ? 'Observaciones por campo y destino' : 'Tráfico y aplicaciones del proxy'}</h3>
      <button className="secondary" disabled={!file?.exists || state.kind === 'loading'} onClick={retry}>
        {state.kind === 'loading' ? 'Leyendo…' : state.kind === 'ready' ? `Recargar ${name}` : `Cargar ${name}`}</button></div>
    <p className="source-line">Corrida {run.id || run.folder} <Badge>{run.origin.kind === 'api' ? 'API' : 'Local'}</Badge></p>
    <details className="remote-section"><summary>Archivo original y consulta: {name}{file?.exists ? ` (${measured(file.size)} bytes en inventario)` : ' (faltante)'}</summary>
      <p className="source-line">Archivo original: {run.folder}/{name}</p>
      {pageEndpoint ? <>
        <p className="source-line">Consulta paginada: GET {pageEndpoint}. Los filtros se envían como parámetros de consulta.</p>
        <p className="source-line">Descarga original: {source(run, name)}</p>
      </> : <p className="source-line">Lectura de la carpeta importada, sin consultas HTTP.</p>}
    </details>
    {observation ? <p className="muted">Coincide y Difiere describen cada campo al sondeo. Sin evaluar no equivale a falso; con un error de lectura se muestra Sin evidencia. El retiro puede dejar campos sin evaluar. Estabilidad de escrituras no implica coincidencia del contenido.</p> :
      <p className="muted">Cada fila es un evento, no una solicitud única. requestId vincula sus eventos; faultId vincula la regla. proxy_response con status 503 acredita la respuesta inyectada. Los totales de aplicaciones provienen de metrics.json.</p>}
    {!file?.exists && <Notice title="Archivo no disponible">Actualizá el catálogo o importá nuevamente la carpeta para renovar el inventario.</Notice>}
    {file?.exists && file.size === 0 && <Notice title="Archivo vacío">El archivo existe, pero no contiene registros.</Notice>}
    {state.kind === 'idle' && file?.exists && file.size !== 0 && <p className="muted">Todavía no se leyó el contenido. Usá Cargar para abrir esta evidencia.</p>}
    {state.kind === 'loading' && <p role="status">Consultando página de evidencia…</p>}
    {state.kind === 'error' && <AvailabilityError error={state.error} retry={retry} previous={!!result} />}
    {enabled && <div className="filters">
      {observation && <label>Fase<select value={phase} onChange={event => { reset(); setPhase(event.target.value); }}><option value="">Todas las fases</option>{phases.map(value => <option key={value}>{value}</option>)}</select></label>}
      <label>Destino<select value={destination} onChange={event => { reset(); setDestination(event.target.value); }}><option value="">Todos los destinos</option>{destinations.map(value => <option key={value}>{value}</option>)}</select></label>
      {!observation && <label className="experiment-check"><input type="checkbox" checked={faultsOnly} onChange={event => { reset(); setFaultsOnly(event.target.checked); }} />Solo eventos con regla de fallo</label>}
    </div>}
    {enabled && !observation && faultsOnly && <FaultContext run={run} />}
    {result && <>
      <p className="source-line">{state.kind !== 'ready' ? 'Lectura anterior' : 'Página consultada'}: {utc(result.readAt)} · Revisión de archivo: {result.evidence.fileRevision}</p>
      {result.evidence.issues.length > 0 && <details className="remote-section"><summary>Evidencia incompleta: {result.evidence.issues.length} avisos de lectura</summary><ul>{result.evidence.issues.map((issue, index) => <li key={index}>{issue}</li>)}</ul></details>}
      {result.evidence.scannedLines != null && <p className="muted">Líneas exploradas en esta consulta: {result.evidence.scannedLines}. Registros válidos: {result.evidence.validRecords ?? 'Sin registrar'}. Inválidos: {result.evidence.invalidRecords ?? 'Sin registrar'}. Incluye la búsqueda acotada de continuación.</p>}
      {continuation === 'scan-limit' && entries.length > 0 && <Notice title="Límite de escaneo alcanzado">Quedan líneas por explorar; no se confirmó otra coincidencia. Continuar exploración conserva la revisión y avanza el cursor físico.</Notice>}
      {continuation === 'unknown' && entries.length > 0 && <Notice title="Continuación sin verificar">Esta versión del servidor no confirma coincidencias posteriores. Podés continuar explorando.</Notice>}
      <p role="status">{entries.length} registros JSON en esta página. {total} filas de evidencia. Hasta 50 registros por página; cada sondeo puede incluir varios destinos.</p>
      {!total ? file?.size === 0 ? null : <EmptyEvidence evidence={result.evidence} filtered={!!phase || !!destination || (!observation && faultsOnly)} /> : observation ?
        <EvidenceTable label="Sondeos por campo" headings={['Línea / fase', 'Hora destino / sondeo (UTC)', 'Propiedad / destino', 'Ciclo de vida', 'Ficha', 'Precio', 'Disponibilidad', 'Duplicados / coincidencia', 'Estabilidad / PMS', 'Evidencia']}>
          {pageTargets.map(entry => <tr key={`${entry.line}:${entry.index}`}>
            <th scope="row">L{entry.line}<small>Fase {valueText(entry.data.phase)}</small></th>
            <td>{utc(entry.target.atUtc)}<small>Sondeo: {utc(entry.data.atUtc)}</small></td>
            <td><code>{valueText(entry.target.propertyId)}</code><small>{valueText(entry.target.destination)}</small>{entry.target.issue != null && <small className="field-error">{valueText(entry.target.issue)}</small>}</td>
            {['lifecycle', 'content', 'price', 'availability'].map(field => <td key={field}><Match value={entry.target[field]} issue={entry.target.issue} /></td>)}
            <td>{measured(entry.target.duplicates)} duplicados<small>Destino: <Match value={entry.target.matchesAll} /></small><small>Sondeo: <Match value={entry.data.matchesAll} /></small></td>
            <td>Escrituras: {valueText(entry.data.writesStable)}<small>PMS: {valueText(entry.data.pmsLifecycleConfirmed)}</small></td>
            <td><EvidenceButton run={evidenceRun} file={name} location={`línea ${entry.line}`} data={entry.data} /></td>
          </tr>)}
        </EvidenceTable> : <EvidenceTable label="Eventos del proxy" headings={['Línea / hora UTC', 'Solicitud / evento', 'Destino / método / ruta', 'Regla / respuesta', 'Evidencia']}>
          {pageTraffic.map(entry => <tr key={entry.line}>
            <th scope="row">L{entry.line}<small>{utc(entry.data.atUtc)}</small></th>
            <td>{valueText(entry.data.requestId)}<small>{valueText(entry.data.event)}</small></td>
            <td>{valueText(entry.data.destination)} · {valueText(entry.data.method)}<small className="experiment-path">{valueText(entry.data.path)}</small></td>
            <td><TrafficResponse data={entry.data} /></td>
            <td><EvidenceButton run={evidenceRun} file={name} location={`línea ${entry.line}`} data={entry.data} /></td>
          </tr>)}
        </EvidenceTable>}
      <nav className="pagination" aria-label={`Páginas de ${name}`}>
        <button className="secondary" disabled={state.kind !== 'ready' || !history.length} onClick={() => { setAfterLine(history.at(-1)!); setHistory(previous => previous.slice(0, -1)); }}>Anterior</button>
        <span>Página de lectura {history.length + 1}</span>
        <button className="secondary" disabled={state.kind !== 'ready' || !result.evidence.hasMore || result.evidence.nextAfterLine === null} onClick={() => {
          setHistory(previous => [...previous, afterLine]); setAfterLine(result.evidence.nextAfterLine!);
        }}>{exploratory ? 'Continuar exploración' : 'Siguiente'}</button>
      </nav>
    </>}
  </section>;
}

function Match({ value, issue }: { value: unknown; issue?: unknown }) {
  return <Badge tone={value === false ? 'attention' : value === true ? 'good' : 'neutral'}>{value === true ? 'Coincide' : value === false ? 'Difiere' : issue != null ? 'Sin evidencia' : 'Sin evaluar'}</Badge>;
}
