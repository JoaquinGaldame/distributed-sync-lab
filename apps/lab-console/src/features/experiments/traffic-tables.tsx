import { Badge } from '../../ui/evidence';
import { EvidenceTable, valueText } from './evidence-ui';
import { TrafficResponse } from './evidence-messages';
import { object, rows, string, type JsonLine, type Row } from './model';
import { eventDescription, sequenceLabels, stringValues, trafficId } from './traffic-model';

export function TrafficTime({ value }: { value: unknown }) {
  return <span className="traffic-time">{typeof value === 'string' && value ? value : value === null ? 'Sin evidencia suficiente' : 'Timestamp ausente'}</span>;
}
export function RequestResponses({ summary }: { summary: Row }) {
  const responses = rows(summary.responses);
  return responses.length ? <>{responses.map((response, i) => <small key={i}>
    {response.origin === 'upstream_response' ? 'Simulador' : response.origin === 'proxy_response' ? 'Proxy' : 'Descartada'}:{' '}
    <Badge tone={typeof response.status === 'number' && response.status >= 400 ? 'attention' : 'neutral'}>{response.status == null ? 'Falta status' : String(response.status)}</Badge>
    {' '}({valueText(response.count)})</small>)}{typeof summary.responseVariants === 'number' && summary.responseVariants > 20 && <small>Primeras 20 combinaciones de {summary.responseVariants}. Consultá los eventos para verlas todas.</small>}</> : <small>Sin respuesta HTTP registrada</small>;
}
export function Applications({ summary }: { summary: Row }) {
  const applications = rows(summary.applications);
  return <>{applications.length ? applications.map((application, i) => <small key={i}>{valueText(application.id)}: <Badge tone={application.state === 'applied' ? 'attention' : 'neutral'}>
    {application.state === 'applied' ? 'Aplicación acreditada' : application.state === 'not-observed' ? 'Sin aplicación observada' : 'Aplicación sin determinar'}</Badge>
    {application.kind ? ` (${String(application.kind)})` : ' · tipo sin información'}</small>) : <small>{summary.missingRuleEvents ? 'Asociación a reglas sin determinar' : 'Sin regla asociada registrada'}</small>}
    {typeof summary.missingRuleEvents === 'number' && summary.missingRuleEvents > 0 && <small>{summary.missingRuleEvents} eventos con información de regla faltante o inválida</small>}</>;
}
export function RequestTable({ entries, selected, onOpen }: { entries: JsonLine[]; selected?: string; onOpen: (id: string, button: HTMLButtonElement) => void }) {
  return <EvidenceTable className="traffic-request-table" label="Solicitudes HTTP" headings={['Solicitud / recepción', 'Destino / método / endpoint', 'Respuestas observadas', 'Procesamiento / regla', 'Detalle']}>
    {entries.map(({ line, data }) => <tr key={line} className={selected === trafficId(data.requestId) ? 'traffic-selected' : undefined}>
      <th scope="row">{trafficId(data.requestId)}<small><TrafficTime value={data.ingressAtUtc} /></small><small>Primera evidencia: L{line}</small></th>
      <td>{stringValues(data.destinations).join(', ') || 'Destino sin registrar'} · {stringValues(data.methods).join(', ') || 'Método sin registrar'}
        {stringValues(data.paths).map(path => <small className="experiment-path" key={path}>{path}</small>)}</td>
      <td><RequestResponses summary={data} /></td>
      <td><Badge tone={data.sequence === 'incomplete' || data.sequence === 'interrupted' ? 'attention' : 'neutral'}>{sequenceLabels[string(data.sequence)] ?? 'Sin determinar'}</Badge>
        <small>{valueText(data.eventCount)} eventos · {valueText(object(data.counts).forward ?? 0)} envíos observados</small><Applications summary={data} /></td>
      <td>{data.summaryTruncated === true && <small>Resumen acotado; detalle completo por eventos</small>}<button className="text-button" aria-expanded={selected === trafficId(data.requestId)} aria-controls="traffic-request-detail" onClick={e => onOpen(trafficId(data.requestId), e.currentTarget)}>Ver solicitud</button></td>
    </tr>)}
  </EvidenceTable>;
}
export function EventTable({ entries, onEvidence, onRequest }: { entries: JsonLine[]; onEvidence: (entry: JsonLine) => void; onRequest?: (id: string, button: HTMLButtonElement) => void }) {
  return <EvidenceTable className="traffic-event-table" label="Eventos del proxy" headings={['Línea / hora UTC', 'Solicitud / evento', 'Destino / comunicación', 'Regla / respuesta / copia', 'Evidencia']}>
    {entries.map(entry => <tr key={entry.line}>
      <th scope="row">L{entry.line}<small><TrafficTime value={entry.data.atUtc} /></small></th>
      <td>{trafficId(entry.data.requestId) || 'Request ID ausente'}<small>{eventDescription(string(entry.data.event))}</small><small><code>{valueText(entry.data.event)}</code></small></td>
      <td>{valueText(entry.data.destination)} · {valueText(entry.data.method)}<small className="experiment-path">{valueText(entry.data.path)}</small></td>
      <td><TrafficResponse data={entry.data} /><small>Copia: {entry.data.copy === null ? ['forward', 'upstream_response'].includes(string(entry.data.event)) ? 'Falta evidencia' : 'No aplica' : entry.data.copy === undefined ? 'Evidencia ausente' : valueText(entry.data.copy)}</small></td>
      <td><button className="text-button" onClick={() => onEvidence(entry)}>Ver evento original</button>
        {onRequest && trafficId(entry.data.requestId) && <button className="text-button" onClick={e => onRequest(trafficId(entry.data.requestId), e.currentTarget)}>Ver solicitud completa</button>}</td>
    </tr>)}
  </EvidenceTable>;
}
