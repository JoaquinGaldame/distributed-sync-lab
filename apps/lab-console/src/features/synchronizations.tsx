import { useContext, useState } from 'react';
import { pms, type Operation } from '../api/pms';
import { Link, useNavigation } from '../app/navigation';
import { DateFilters, type DateRange } from '../ui/dates';
import {
  Badge, Copy, Details, Heading, Notice, RefreshContext, Result, SourceLine, Table, display, timestamp, type Column,
} from '../ui/evidence';
import { useRead } from '../ui/use-read';

const statuses: Record<string, string> = {
  Requested: 'Solicitada', Succeeded: 'Exitosa', Failed: 'Fallida', OutcomeUnknown: 'Resultado desconocido',
};
const commands: Record<string, string> = { Publish: 'Publicar', Open: 'Abrir', Close: 'Cerrar', Remove: 'Retirar' };
const statusLabel = (status: string) => statuses[status] ?? status;
const columns: Column<Operation>[] = [
  { title: 'Solicitada (UTC)', render: row => timestamp(row.requestedAt) },
  { title: 'Secuencia', render: row => <code>{row.sequence}</code> },
  { title: 'Operación', render: row => commands[row.operation] ?? row.operation },
  { title: 'ID operación', render: row => <code>{row.operationId}</code> },
  { title: 'Resultado reportado', render: row => <Badge tone={row.status === 'Succeeded' ? 'good' : row.status === 'Requested' ? 'neutral' : 'attention'}>{statusLabel(row.status)}</Badge> },
  { title: 'Estado reportado', render: row => display(row.observedState) },
  { title: 'Finalizada (UTC)', render: row => timestamp(row.completedAt) },
];

function Operations({ id, channel }: { id: string; channel: string }) {
  const { version } = useContext(RefreshContext);
  const [status, setStatus] = useState('');
  const [command, setCommand] = useState('');
  const [range, setRange] = useState<DateRange>({ from: '', until: '' });
  const state = useRead(JSON.stringify([id, channel]), signal => pms.operations(id, channel, signal), version);
  return <section className="sheet">
    <h2>Operaciones de publicación del PMS</h2>
    <p className="muted">Orden por secuencia del canal. Los filtros se aplican al historial recibido y el intervalo a la fecha de solicitud en UTC.</p>
    <div className="filters">
      <label>Comando<select value={command} onChange={event => setCommand(event.target.value)}>
        <option value="">Todos</option>{Object.entries(commands).map(([key, name]) => <option key={key} value={key}>{name}</option>)}
      </select></label>
      <label>Resultado<select value={status} onChange={event => setStatus(event.target.value)}>
        <option value="">Todos</option>{Object.entries(statuses).map(([key, name]) => <option key={key} value={key}>{name}</option>)}
      </select></label>
    </div>
    <DateFilters range={range} optional apply={setRange} />
    <Result state={state} notFound="La propiedad o el canal no existen">{read => {
      const matching = read.data.filter(row => {
        const requested = new Date(row.requestedAt).toISOString().slice(0, 10);
        return (!status || row.status === status) && (!command || row.operation === command) &&
          (!range.from || (requested >= range.from && requested < range.until));
      });
      return <>
        <SourceLine read={read} />
        <Table label="Línea temporal de publicación" rows={matching} rowKey={row => row.operationId} columns={columns}
          inspect={row => ({ ...read, title: `Operación ${row.operationId}`, data: { propertyId: id, channelId: channel, ...row } })} />
      </>;
    }}</Result>
  </section>;
}

export function Synchronizations() {
  const { params, href, go } = useNavigation();
  const { version } = useContext(RefreshContext);
  const id = params.get('property') ?? '';
  const requestedChannel = params.get('channel') ?? '';
  const channels = useRead(id || null, pms.channels, version);
  const publications = useRead(id || null, signal => pms.publications(id, signal), version);
  return <>
    <Heading title="Sincronizaciones" description="Seguí los comandos de publicación registrados para una propiedad y su destino." />
    {!id ? <Notice title="Elegí una propiedad"><Link href={href('/propiedades')}>Buscar en el PMS</Link></Notice> :
      <Result state={channels}>{channelRead => <Result state={publications} notFound="Propiedad inexistente">{publicationRead => {
        const channel = channelRead.data.find(item => String(item.id) === requestedChannel) ??
          channelRead.data.find(item => publicationRead.data.some(row => String(row.channelId) === String(item.id))) ?? channelRead.data[0];
        if (!channel) return <Notice title="Sin canales configurados" />;
        const publication = publicationRead.data.find(item => String(item.channelId) === String(channel.id));
        return <>
          <section className="sheet">
            <div className="filters"><label>Canal<select value={String(channel.id)}
              onChange={event => go(href('/sincronizaciones', { property: id, channel: event.target.value }))}>
              {channelRead.data.map(item => <option key={item.id} value={String(item.id)}>{item.name} ({item.code})</option>)}
            </select></label>
            {['ota-a', 'ota-b'].includes(channel.code) &&
              <Link className="button secondary" href={href('/ota', { property: id, target: channel.code })}>Consultar destino</Link>}</div>
            <Details items={[
              ['Canal habilitado', display(channel.isEnabled)],
              ['Publicación deseada', publication ? (publication.published ? 'Publicada' : 'No publicada') : 'Sin publicación registrada'],
              ['ID externo registrado', publication?.externalPropertyId ? <Copy value={publication.externalPropertyId} /> : 'Sin correspondencia externa registrada'],
              ['Actualizada', timestamp(publication?.updatedAt)],
            ]} />
            <SourceLine read={channelRead} /><SourceLine read={publicationRead} />
          </section>
          <Operations key={`${id}/${channel.id}`} id={id} channel={String(channel.id)} />
        </>;
      }}</Result>}</Result>}
    <Notice title="Jobs e intentos aún no disponibles">El historial de ejecución estará disponible cuando las estrategias registren y expongan sus trabajos.</Notice>
  </>;
}
