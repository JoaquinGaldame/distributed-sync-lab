import { useEffect, useRef, useState } from 'react';
import { Badge, Notice } from '../../ui/evidence';
import { measured, rows, string, type ExperimentRun, type EvidencePage } from './model';
import { AvailabilityError, EvidenceButton, EvidenceTable, source, utc, valueText } from './evidence-ui';
import { EmptyEvidence, FaultContext, TrafficResponse } from './evidence-messages';

type PageRead = { evidence: EvidencePage; readAt: string; queryKey: string };
type LazyState = { kind: 'idle' | 'loading' | 'ready' | 'error'; result?: PageRead; error?: unknown };
export function TrafficEvidence({ run }: { run: ExperimentRun }) {
  const name = 'traffic.jsonl';
  const [state, setState] = useState<LazyState>({ kind: 'idle' });
  const [enabled, setEnabled] = useState(false);
  const [destination, setDestination] = useState('');
  const [faultsOnly, setFaultsOnly] = useState(false);
  const [afterLine, setAfterLine] = useState(0);
  const [history, setHistory] = useState<number[]>([]);
  const [attempt, setAttempt] = useState(0);
  const revision = useRef<string | undefined>(undefined);
  const file = run.files.get(name);
  const queryKey = JSON.stringify([name, destination, faultsOnly, afterLine]);
  function reset() { setAfterLine(0); setHistory([]); revision.current = undefined; }
  function retry() { reset(); setEnabled(true); setAttempt(value => value + 1); }
  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    setState(previous => ({ kind: 'loading', result: previous.result?.queryKey === queryKey ? previous.result : undefined }));
    run.access.loadPage(name, { afterLine, limit: 50, destination: destination || undefined,
      faultsOnly, revision: afterLine > 0 ? revision.current : undefined }, controller.signal).then(evidence => {
      if (controller.signal.aborted) return;
      revision.current = evidence.fileRevision;
      setState({ kind: 'ready', result: { evidence, readAt: new Date().toISOString(), queryKey } });
    }, error => { if (!controller.signal.aborted) setState(previous => ({ kind: 'error', error,
      result: previous.result?.queryKey === queryKey ? previous.result : undefined })); });
    return () => controller.abort();
  }, [enabled, run, name, destination, faultsOnly, afterLine, attempt, queryKey]);
  const result = state.result?.queryKey === queryKey ? state.result : undefined;
  const entries = result?.evidence.entries ?? [];
  const evidenceRun = result ? { ...run, importedAt: result.readAt } : run;
  const pageTraffic = entries;
  const total = entries.length;
  const destinations = [...new Set([...rows(run.run.channels).map(item => string(item.code)), 'ota-a', 'ota-b'])].filter(Boolean);
  const pageEndpoint = run.origin.kind === 'api' ? `${run.origin.endpoint}/traffic` : undefined;
  const continuation = result?.evidence.continuation;
  const exploratory = continuation === 'scan-limit' || continuation === 'unknown';
  return <section className="experiment-lazy" aria-label="Tráfico del proxy">
    <div className="section-toolbar"><h3>Tráfico y aplicaciones del proxy</h3>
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
    <p className="muted">Cada fila es un evento, no una solicitud única. requestId vincula sus eventos; faultId vincula la regla. proxy_response con status 503 acredita la respuesta inyectada. Los totales de aplicaciones provienen de metrics.json.</p>
    {!file?.exists && <Notice title="Archivo no disponible">Actualizá el catálogo o importá nuevamente la carpeta para renovar el inventario.</Notice>}
    {file?.exists && file.size === 0 && <Notice title="Archivo vacío">El archivo existe, pero no contiene registros.</Notice>}
    {state.kind === 'idle' && file?.exists && file.size !== 0 && <p className="muted">Todavía no se leyó el contenido. Usá Cargar para abrir esta evidencia.</p>}
    {state.kind === 'loading' && <p role="status">Consultando página de evidencia…</p>}
    {state.kind === 'error' && <AvailabilityError error={state.error} retry={retry} previous={!!result} />}
    {enabled && <div className="filters">
      <label>Destino<select value={destination} onChange={event => { reset(); setDestination(event.target.value); }}><option value="">Todos los destinos</option>{destinations.map(value => <option key={value}>{value}</option>)}</select></label>
      <label className="experiment-check"><input type="checkbox" checked={faultsOnly} onChange={event => { reset(); setFaultsOnly(event.target.checked); }} />Solo eventos con regla de fallo</label>
    </div>}
    {enabled && faultsOnly && <FaultContext run={run} />}
    {result && <>
      <p className="source-line">{state.kind !== 'ready' ? 'Lectura anterior' : 'Página consultada'}: {utc(result.readAt)} · Revisión de archivo: {result.evidence.fileRevision}</p>
      {result.evidence.issues.length > 0 && <details className="remote-section"><summary>Evidencia incompleta: {result.evidence.issues.length} avisos de lectura</summary><ul>{result.evidence.issues.map((issue, index) => <li key={index}>{issue}</li>)}</ul></details>}
      {result.evidence.scannedLines != null && <p className="muted">Líneas exploradas en esta consulta: {result.evidence.scannedLines}. Registros válidos: {result.evidence.validRecords ?? 'Sin registrar'}. Inválidos: {result.evidence.invalidRecords ?? 'Sin registrar'}. Incluye la búsqueda acotada de continuación.</p>}
      {continuation === 'scan-limit' && entries.length > 0 && <Notice title="Límite de escaneo alcanzado">Quedan líneas por explorar; no se confirmó otra coincidencia. Continuar exploración conserva la revisión y avanza el cursor físico.</Notice>}
      {continuation === 'unknown' && entries.length > 0 && <Notice title="Continuación sin verificar">Esta versión del servidor no confirma coincidencias posteriores. Podés continuar explorando.</Notice>}
      <p role="status">{entries.length} registros JSON en esta página. {total} filas de evidencia. Hasta 50 registros por página; cada sondeo puede incluir varios destinos.</p>
      {!total ? file?.size === 0 ? null : <EmptyEvidence evidence={result.evidence} filtered={!!destination || faultsOnly} /> : <EvidenceTable label="Eventos del proxy" headings={['Línea / hora UTC', 'Solicitud / evento', 'Destino / método / ruta', 'Regla / respuesta', 'Evidencia']}>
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
