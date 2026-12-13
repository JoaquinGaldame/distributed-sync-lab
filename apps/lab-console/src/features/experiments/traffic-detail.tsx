import { useCallback, useEffect, useRef, useState } from 'react';
import { Badge, Notice } from '../../ui/evidence';
import { AvailabilityError, valueText } from './evidence-ui';
import { object, string, type ExperimentRun, type JsonLine } from './model';
import { sequenceLabels, stringValues, trafficId, type TrafficQuery } from './traffic-model';
import { Applications, EventTable, RequestResponses, TrafficTime } from './traffic-tables';
import { useTrafficRead } from './use-traffic-read';

export function TrafficRequestDetail({ run, id, revision, onClose, onEvidence, onEndpoint }: {
  run: ExperimentRun; id: string; revision?: string; onClose: () => void;
  onEvidence: (entry: JsonLine, readAt?: string) => void; onEndpoint: (path: string, destination: string, method: string) => void;
}) {
  const [offset, setOffset] = useState(0); const [attempt, setAttempt] = useState(0);
  const [pinned, setPinned] = useState(revision);
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => { heading.current?.focus({ preventScroll: true }); heading.current?.scrollIntoView({ block: 'start', behavior: 'instant' }); }, []);
  const read = useCallback((signal: AbortSignal) => run.access.traffic.request(id, pinned, offset, signal), [run.access, id, pinned, offset]);
  const state = useTrafficRead(JSON.stringify([id, pinned, offset]), read, true, attempt);
  const result = state?.data; const summary = result?.summary; const counts = object(summary?.counts);
  return <section id="traffic-request-detail" className="traffic-detail" aria-labelledby="traffic-detail-title">
    <div className="section-toolbar"><h4 id="traffic-detail-title" tabIndex={-1} ref={heading}>Solicitud {id}</h4><button className="text-button" onClick={onClose}>Volver a la consulta</button></div>
    {state?.loading && <p role="status">Recuperando la secuencia de la solicitud…</p>}
    {state?.error != null && <AvailabilityError error={state.error} previous={!!result} retry={() => setAttempt(n => n + 1)} />}
    {result?.kind === 'scan-limit' && <Notice title="Agrupación pendiente">Se exploraron {result.scannedLines} líneas. Todavía no se presenta una solicitud parcial como completa. <button className="text-button" disabled={state?.loading} onClick={() => { setPinned(result.fileRevision); setAttempt(n => n + 1); }}>Continuar exploración</button></Notice>}
    {result?.kind === 'missing' && <Notice title="Solicitud inexistente">No se encontró el Request ID exacto en los eventos válidos de esta revisión.{!!result.issueCount && ' Hay errores de lectura que pueden ocultar evidencia.'}</Notice>}
    {result?.kind === 'valid' && summary && <>
      <p className="source-line">{state?.error || state?.loading ? 'Lectura anterior' : run.origin.kind === 'api' ? 'Consulta' : 'Lectura local'}: <TrafficTime value={state?.readAt} />. Revisión: {result.fileRevision}</p>
      <p><Badge>{sequenceLabels[string(summary.sequence)] ?? 'Sin determinar'}</Badge> {valueText(summary.eventCount)} eventos recuperados del archivo completo, desde L{valueText(summary.firstLine)} hasta L{valueText(summary.lastLine)} (puede haber eventos intercalados).</p>
      {summary.summaryTruncated === true && <Notice title="Resumen acotado">Se muestran hasta 20 valores distintos por campo. La secuencia paginada conserva todos los eventos originales.</Notice>}
      {!!result.issueCount && <Notice title="Evidencia con avisos">El archivo contiene {result.issueCount} avisos de lectura. No se puede garantizar que estén presentes todos los eventos originales.<details><summary>Ver avisos (hasta 100)</summary><ul>{result.issues.map((issue, i) => <li key={i}>{issue}</li>)}</ul></details></Notice>}
      <dl className="traffic-facts">
        <div><dt>Destino y método registrados</dt><dd>{stringValues(summary.destinations).join(', ') || 'Sin registrar'} · {stringValues(summary.methods).join(', ') || 'Sin registrar'}</dd></div>
        <div><dt>Recepción UTC</dt><dd><TrafficTime value={summary.ingressAtUtc} /></dd></div>
        <div><dt>Finalización UTC</dt><dd><TrafficTime value={summary.finishAtUtc} /></dd></div>
        <div><dt>Duración observada del procesamiento en el proxy</dt><dd>{summary.durationMilliseconds == null ? 'Sin evidencia suficiente' : `${String(summary.durationMilliseconds)} ms`}</dd></div>
        <div><dt>Envíos y respuestas</dt><dd>{valueText(counts.forward ?? 0)} forwards observados<RequestResponses summary={summary} /></dd></div>
        <div><dt>Interrupciones registradas</dt><dd>{valueText(counts.transport_error ?? 0)} errores de transporte; {valueText(counts.cancelled ?? 0)} cancelaciones; {valueText(counts.response_discarded ?? 0)} respuestas descartadas</dd></div>
        <div><dt>Reglas asociadas</dt><dd><Applications summary={summary} /></dd></div>
      </dl>
      {stringValues(summary.paths).map(path => <div className="traffic-endpoint" key={path}><code>{path}</code><button className="text-button" onClick={() => onEndpoint(path,
        stringValues(summary.destinations).length === 1 ? stringValues(summary.destinations)[0] : '', stringValues(summary.methods).length === 1 ? stringValues(summary.methods)[0] : '')}>Consultar comunicaciones sobre este endpoint</button></div>)}
      <p className="muted">Secuencia ordenada por timestamp original, con línea física como desempate. Los timestamps ausentes o inválidos quedan al final. finish acredita finalización, sin confirmar entrega al cliente.</p>
      <EventTable entries={result.entries} onEvidence={entry => onEvidence(entry, state?.readAt)} />
      <nav className="pagination" aria-label="Eventos de la solicitud">
        <button className="secondary" disabled={!offset || state?.loading || state?.error != null} onClick={() => { setPinned(result.fileRevision); setOffset(n => Math.max(0, n - 50)); }}>Eventos anteriores</button>
        <span>{offset + 1}–{offset + result.entries.length} de {result.totalEvents} eventos</span>
        <button className="secondary" disabled={!result.hasMore || state?.loading || state?.error != null} onClick={() => { setPinned(result.fileRevision); setOffset(n => n + 50); }}>Eventos siguientes</button>
      </nav>
    </>}
  </section>;
}

export function TrafficLineDetail({ run, line, query, onClose, onEvidence, onRequest }: {
  run: ExperimentRun; line: number; query: TrafficQuery; onClose: () => void;
  onEvidence: (entry: JsonLine, readAt?: string) => void; onRequest: (id: string, button: HTMLButtonElement, revision?: string) => void;
}) {
  const [attempt, setAttempt] = useState(0); const heading = useRef<HTMLHeadingElement>(null);
  const [scanRevision, setScanRevision] = useState<string>();
  const key = JSON.stringify([line, { ...query, revision: query.revision ?? scanRevision }]);
  const read = useCallback((signal: AbortSignal) => { const [number, filter] = JSON.parse(key) as [number, TrafficQuery]; return run.access.traffic.line(number, filter, signal); }, [run.access, key]);
  const state = useTrafficRead(key, read, true, attempt); const result = state?.data;
  useEffect(() => { heading.current?.focus({ preventScroll: true }); heading.current?.scrollIntoView({ block: 'start', behavior: 'instant' }); }, [line]);
  return <section className="traffic-detail" aria-labelledby="traffic-line-title">
    <div className="section-toolbar"><h4 id="traffic-line-title" tabIndex={-1} ref={heading}>Línea física L{line}</h4><button className="text-button" onClick={onClose}>Cerrar línea consultada</button></div>
    {state?.loading && <p role="status">Buscando la línea original…</p>}
    {state?.error != null && <AvailabilityError error={state.error} previous={!!result} retry={() => setAttempt(n => n + 1)} />}
    {result && <>
      <p className="source-line">{state?.loading || state?.error ? 'Lectura anterior' : 'Lectura'}: <TrafficTime value={state?.readAt} />. Revisión: {result.fileRevision}</p>
      {result.kind === 'scan-limit' ? <Notice title="Límite de escaneo alcanzado">Se exploraron {result.scannedLines} líneas. <button className="text-button" disabled={state?.loading} onClick={() => { setScanRevision(result.fileRevision); setAttempt(n => n + 1); }}>Continuar exploración</button></Notice> :
        result.kind === 'missing' ? <Notice title="Línea inexistente">El archivo termina antes de L{line}.</Notice> :
        result.kind === 'invalid' ? <Notice title="Registro inválido">L{line} existe, pero no contiene un evento JSON válido. Consultá la descarga original.</Notice> :
        result.kind === 'empty' ? <Notice title="Línea vacía">L{line} existe, pero no contiene un registro.</Notice> : result.data && <>
          {result.excluded && <Notice title="Línea excluida por los filtros">Se muestra el evento original fuera de la consulta filtrada. Podés abrir su solicitud completa sin alterar los filtros.</Notice>}
          {!trafficId(result.data.requestId) && <Notice title="Sin Request ID">Este evento no puede atribuirse a una solicitud.</Notice>}
          <EventTable entries={[{ line, data: result.data }]} onEvidence={entry => onEvidence(entry, state?.readAt)} onRequest={(id, button) => onRequest(id, button, result.fileRevision)} />
        </>}
    </>}
  </section>;
}
