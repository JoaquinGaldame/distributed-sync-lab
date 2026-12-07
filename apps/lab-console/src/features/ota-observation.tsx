import { useContext } from 'react';
import { HttpError, type Read } from '../api/http';
import { pms, type Channel, type Publication } from '../api/pms';
import { environment } from '../app/deployment';
import { Link, useNavigation } from '../app/navigation';
import { Badge, Copy, Details, Notice, RefreshContext, Result, SourceLine, display, timestamp } from '../ui/evidence';
import { useRead, type ReadState } from '../ui/use-read';
import { operationCommands, operationStatuses } from './publication-operation-history';

export type DestinationContext = {
  channel?: Channel;
  publication?: Publication;
  pmsRead: Read<Publication[]>;
};

type Observed = { title: string; code?: string; tone: 'neutral' | 'good' | 'attention' };

function observed(service: 'ota-a' | 'ota-b', state: ReadState<Record<string, unknown>>): Observed {
  if (state.kind === 'loading') return { title: 'Consultando estado…', tone: 'neutral' };
  if (state.kind === 'error') return {
    title: state.error instanceof HttpError && state.error.status === 404
      ? 'ID consultado no encontrado' : 'Estado sin verificar por fallo', tone: 'attention',
  };
  if (state.kind !== 'success') return { title: 'Estado sin verificar', tone: 'neutral' };
  const section = state.value.data[service === 'ota-a' ? 'property' : 'listing'];
  const raw = section && typeof section === 'object'
    ? (section as Record<string, unknown>)[service === 'ota-a' ? 'status' : 'statusCode'] : undefined;
  const code = typeof raw === 'string' ? raw : undefined;
  const titles: Record<string, string> = service === 'ota-a'
    ? { active: 'Activa', inactive: 'Inactiva o cerrada', draft: 'Borrador' }
    : { LIVE: 'Activa', HIDDEN: 'Inactiva o cerrada', DRAFT: 'Borrador', ARCHIVED: 'Archivada' };
  return { title: (code && Object.hasOwn(titles, code) && titles[code]) || 'Estado sin verificar: código no reconocido', code,
    tone: code === (service === 'ota-a' ? 'active' : 'LIVE') ? 'good' : 'attention' };
}

function OperationSummary({ property, channel, operation }: { property: string; channel: Channel; operation: string }) {
  const { version } = useContext(RefreshContext);
  const state = useRead(JSON.stringify([property, String(channel.id)]),
    signal => pms.operations(property, String(channel.id), signal), version);
  return <Result state={state}>{read => {
    const latest = operation ? read.data.find(row => row.operationId === operation) : read.data.reduce<(typeof read.data)[number] | undefined>(
      (current, row) => !current || BigInt(row.sequence) > BigInt(current.sequence) ? row : current, undefined);
    if (!latest) return <><Notice title={operation ? 'Operación histórica no encontrada en este alojamiento y canal' : 'Sin operaciones registradas'} /><SourceLine read={read} /></>;
    return <>
      <strong>{operation ? 'Operación histórica seleccionada' : 'Última operación registrada'}</strong>
      <Details items={[
        ['Pedido', `${operationCommands[latest.operation] ?? latest.operation} · ${timestamp(latest.requestedAt)}`],
        ['Operación', <Copy value={latest.operationId} />], ['Secuencia', String(latest.sequence)],
        ['Procesamiento', `${operationStatuses[latest.status] ?? latest.status} (${latest.status})`],
        ['Observación reportada', latest.observedState ?? 'Sin resultado observado registrado'],
        ['ID externo del resultado', latest.externalPropertyId ?? 'Sin registrar'],
        ['Resultado', display(latest.resultCode)], ['Mensaje', display(latest.resultMessage)],
        ['Finalizada', timestamp(latest.completedAt)],
      ]} />
      <SourceLine read={read} />
    </>;
  }}</Result>;
}

export function OtaObservation({ service, property, id, valid, state, context, operation }: {
  service: 'ota-a' | 'ota-b'; property: string; id: string; valid: boolean;
  state: ReadState<Record<string, unknown>>; context?: DestinationContext; operation: string;
}) {
  const { href } = useNavigation();
  const { refresh } = useContext(RefreshContext);
  const status: Observed = property && !context?.channel ? { title: 'Canal ausente', tone: 'attention' } :
    !id ? { title: 'Publicación sin vínculo', tone: 'attention' } :
      !valid ? { title: 'ID inválido', tone: 'attention' } : observed(service, state);
  const error = state.kind === 'error' && state.error instanceof HttpError ? state.error : undefined;
  return <section className="sheet ota-observation" aria-label={`Estado observado en ${service === 'ota-a' ? 'OTA A' : 'OTA B'}`}>
    <h2>{service === 'ota-a' ? 'OTA A' : 'OTA B'}</h2>
    <div className="observed-status" role="status"><Badge tone={status.tone}>{status.title}</Badge></div>
    <Details items={[
      ['Código original de la OTA', status.code ?? 'Sin código observado'],
      ['ID consultado', id && valid && (!property || context?.channel) ? <Copy value={id} /> : 'Sin consulta'],
      ['Referencia seleccionada', id ? <Copy value={id} /> : 'Sin ID externo'],
      ['Origen del ID', operation ? 'Resultado de una operación histórica' : property ? 'Correspondencia registrada en PMS' : 'Catálogo externo o ingreso manual'],
      ['Entorno configurado', environment],
      [error ? 'Hora del intento (UTC)' : 'Hora de lectura (UTC)', timestamp(state.kind === 'success' ? state.value.observedAt : error?.observedAt)],
    ]} />
    {state.kind === 'success' && <SourceLine read={state.value} />}
    {error && <>
      <p className="muted">{error.status === 404
        ? 'La OTA no encontró el ID consultado. Esto no descarta otra publicación del alojamiento.'
        : 'La consulta falló y el estado del destino queda sin verificar.'}</p>
      <p className="muted">{error.status ? `HTTP ${error.status} · ` : ''}{error.message}</p>
      <p className="source-line"><code>{error.source}</code><span>Intento {timestamp(error.observedAt)}</span></p>
      <button className="secondary" onClick={refresh}>Reintentar lectura</button>
    </>}
    {property && !context?.channel && <p className="muted">El PMS no registra el canal {service}.</p>}
    {property && context?.channel && !id && <p className="muted">No hay ID externo para consultar. La existencia en OTA queda sin verificar.</p>}
    {id && !valid && <p className="muted">La referencia no cumple el formato del destino. No se consultó la OTA.</p>}
    {context && <div className="pms-observation">
      <h3>Registro del PMS</h3>
      <Details items={[
        ['Intención actual', context.publication ? (context.publication.published ? 'Publicada' : 'No publicada') : 'Sin publicación registrada'],
        ['ID externo actual en PMS', context.publication?.externalPropertyId ?? 'Sin vínculo'],
      ]} />
      <SourceLine read={context.pmsRead} />
      {context.channel && <>
        <Link href={href('/sincronizaciones', { property, channel: String(context.channel.id) })}>Historial de este alojamiento y canal</Link>
        <OperationSummary property={property} channel={context.channel} operation={operation} />
      </>}
    </div>}
  </section>;
}
