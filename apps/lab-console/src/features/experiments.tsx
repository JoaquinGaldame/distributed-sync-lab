import { useContext, useEffect, useRef, useState } from 'react';
import { Badge, Copy, Details, Heading, ResetInspectContext, Notice, RefreshContext } from '../ui/evidence';
import { type CatalogItem } from '../api/experiments';
import { valueText, utc, source, EvidenceButton, EvidenceTable, AvailabilityError } from './experiments/evidence-ui';
import { Observations } from './experiments/observations';
import { importFolders } from './experiments/files';
import { useExperimentCatalog } from './experiments/use-experiment-catalog';
import { useExperimentDetails } from './experiments/use-experiment-details';
import { Conditions, MetricComparison } from './experiments/experiment-comparison';
import { CollectionEvidence } from './experiments/collection-evidence';
import { TrafficEvidence } from './experiments/traffic-evidence';
import {
  codeVersion, evidenceNames, measured, object, string, type ExperimentRun,
} from './experiments/model';

const strategy = (run: ExperimentRun) => string(run.run.strategy).toUpperCase() || 'Sin estrategia';
const strategyNames: Record<string, string> = { e1: 'Batch', e2: 'Worker Orchestration (RabbitMQ)', e3: 'Event Driven (Kafka)' };
const strategyLabel = (run: ExperimentRun) => strategyNames[string(run.run.strategy).toLowerCase()]
  ? `${strategy(run)} — ${strategyNames[string(run.run.strategy).toLowerCase()]}` : strategy(run);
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
  const localsRef = useRef<ExperimentRun[]>([]);
  const importController = useRef<AbortController | null>(null);
  useEffect(() => { localsRef.current = locals; }, [locals]);
  useEffect(() => () => { importController.current?.abort(); for (const run of localsRef.current) run.access.dispose?.(); }, []);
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
      status: string(run.run.status), createdAtUtc: string(run.run.createdAtUtc), sampleCount: run.sampleCount,
      phaseCount: run.phaseCount, metricsAvailable: !!run.metrics, processing: "ready",
      evidence: [...run.files.values()], issues: run.issues, origin: 'Local', folder: run.folder }))];
  async function importFiles(files: File[]) {
    setBusy(true); setFeedback('Preparando las evidencias locales…');
    try {
      importController.current?.abort();
      const abort = new AbortController(); importController.current = abort;
      const result = await importFolders(files, abort.signal);
      for (const previous of localsRef.current) if (result.runs.some(next => next.id === previous.id)) previous.access.dispose?.();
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
          <td><Badge tone={item.status === 'completed' ? 'good' : 'attention'}>{item.processing && item.processing !== 'ready' ? item.processing === 'failed' ? 'Error de lectura' : 'Preparando evidencia' : valueText(item.status)}</Badge>{item.issues.length > 0 && <small>Revisar evidencia</small>}</td>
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
    if (run.origin.kind === 'api') {
      const link = document.createElement('a');
      link.href = `${run.origin.endpoint}/files/${encodeURIComponent(name)}`; link.download = name; link.click(); return;
    }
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
        <span>{run.sampleCount == null ? 'Muestra sin registrar' : `${run.sampleCount} propiedades`}</span>
        <span>{run.phaseCount == null ? 'Fases sin registrar' : `${run.phaseCount} fases`}</span></div>
    </header>
    {!run.id && <Notice title="Esta carpeta no tiene una identidad experimental legible">Se conserva el inventario y las advertencias. No se puede incluir en una comparación hasta recuperar run.json.</Notice>}
    <p className="source-line">{run.origin.kind === 'api' ? 'API · Consultado' : 'Local · Importado'}: {utc(run.importedAt)}</p>
    <div className="section-toolbar"><p className="source-line">{source(run, 'run.json')}</p>
      <EvidenceButton run={run} file="run.json" data={run.run}>Ver resumen de run.json</EvidenceButton></div>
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
      <pre>{JSON.stringify({ sampleCount: run.sampleCount, channels: run.run.channels, inputSha256: run.run.inputSha256, scenario: run.run.scenario }, null, 2)}</pre>
    </details>
    <MetricComparison runs={[run]} />
    {run.metrics && <EvidenceButton run={run} file="metrics.json" data={run.metrics}>Ver métricas agregadas con ID verificado</EvidenceButton>}
    <CollectionEvidence run={run} name="sample" title="Muestra efectiva" />
    <CollectionEvidence run={run} name="phases" title="Secuencia de fases" />
    <CollectionEvidence run={run} name="operations" file="metrics.json" title="Operaciones por propiedad y destino" />
    <CollectionEvidence run={run} name="faults" file="metrics.json" title="Fallos y recuperación exportados" />
    <h3>Fallos y recuperación</h3>
    <p className="muted">Fuente: metrics.json · faults y run.json · scenario.faults. Una regla configurada no prueba su aplicación. Los tiempos exportados no establecen causalidad por sí solos.</p>
    <details className="remote-section"><summary>Reglas configuradas y pausas de broker</summary><pre>{JSON.stringify({ faults: planned, brokerOutages: run.run.brokerOutages }, null, 2)}</pre></details>
    <Observations run={run} />
    <TrafficEvidence run={run} />
  </section>;
}
