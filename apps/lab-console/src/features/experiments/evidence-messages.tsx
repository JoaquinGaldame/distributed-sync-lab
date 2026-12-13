import { Badge, Notice } from '../../ui/evidence';
import { object, rows, string, type EvidencePage, type ExperimentRun, type Row } from './model';

export function applicableFaults(run: ExperimentRun): Row[] | undefined {
  const configured = object(run.run.scenario).faults;
  if (configured === null) return [];
  if (!Array.isArray(configured)) return undefined;
  return rows(configured).filter(rule => rule.strategy == null || rule.strategy === run.run.strategy);
}

export function FaultContext({ run }: { run: ExperimentRun }) {
  const planned = applicableFaults(run);
  if (!planned) return <Notice title="Reglas sin verificar">run.json no permite determinar las reglas aplicables. Una consulta vacía no demuestra que no se hayan aplicado fallos.</Notice>;
  if (!planned.length) return <Notice title="Sin reglas de fallo aplicables">Esta corrida se ejecutó sin reglas de fallo aplicables. Desactivá el filtro para consultar el tráfico HTTP completo.</Notice>;
  const measured = rows(run.metrics?.faults);
  const verifiedZero = planned.every(rule => string(rule.id) && measured.some(fault => fault.id === rule.id && fault.applied === 0));
  if (verifiedZero) return <Notice title="Cero aplicaciones verificadas">metrics.json registra cero aplicaciones para las reglas aplicables. La consulta de eventos se conserva para auditar la evidencia.</Notice>;
  return <p className="muted">La asociación a una regla y su aplicación se investigan por separado. Los totales oficiales de aplicaciones provienen de metrics.json.faults y faults.csv.</p>;
}

export function EmptyEvidence({ evidence, filtered }: { evidence: EvidencePage; filtered: boolean }) {
  if (evidence.continuation === 'scan-limit') return <Notice title="Sin coincidencias en el tramo explorado">Se alcanzó el límite de escaneo. Quedan líneas sin explorar; usá Continuar exploración. No se conoce todavía el resultado de la búsqueda completa.</Notice>;
  if (evidence.continuation === 'unknown') return <Notice title="Sin coincidencias en esta página">El servidor permite continuar, pero no confirma otra coincidencia. Usá Continuar exploración para revisar las líneas restantes.</Notice>;
  if ((evidence.invalidRecords ?? evidence.issues.length) > 0) return <Notice title="Se encontraron registros inválidos o incompletos">No se encontraron filas para mostrar. Se omitieron registros con errores; revisá los avisos de lectura y el archivo original.{filtered ? ' Los filtros también pueden excluir registros válidos.' : ''}</Notice>;
  return <Notice title="Sin coincidencias">{filtered ? 'No se encontraron registros que cumplan los filtros seleccionados.' : 'No se encontraron filas de evidencia en esta lectura. Revisá el archivo original; no se puede determinar su integridad solo con este resultado.'}</Notice>;
}

export function TrafficResponse({ data }: { data: Row }) {
  const event = string(data.event);
  const responseEvent = ['upstream_response', 'proxy_response', 'response_discarded'].includes(event);
  const noResponseEvent = ['ingress', 'forward', 'finish', 'cancelled', 'transport_error'].includes(event);
  const status = data.status;
  const validStatus = typeof status === 'number' && Number.isInteger(status) && status >= 100 && status <= 599;
  const rule = data.faultId;
  const ruleLabel = rule === null ? 'Sin regla asociada' : typeof rule === 'string' && rule.trim()
    ? rule : 'Regla sin información suficiente';
  return <>
    <span>{ruleLabel}</span>
    <small>{event === 'transport_error' ? <Badge tone="attention">Error de transporte</Badge> :
      event === 'cancelled' ? <Badge>Solicitud cancelada</Badge> : null}</small>
    <small>HTTP: {validStatus ? <Badge tone={status >= 400 ? 'attention' : 'neutral'}>{status}</Badge> :
      status != null ? <><Badge tone="attention">Status inválido</Badge> {String(status)}</> :
      responseEvent ? <Badge tone="attention">Falta evidencia del status</Badge> :
      noResponseEvent ? 'No aplica' : 'Sin información suficiente'}</small>
    {event === 'upstream_response' && <small>Respuesta del simulador</small>}
    {event === 'proxy_response' && <small>Respuesta generada por el proxy</small>}
    {event === 'response_discarded' && <small>Respuesta descartada; no acredita entrega al cliente</small>}
  </>;
}
