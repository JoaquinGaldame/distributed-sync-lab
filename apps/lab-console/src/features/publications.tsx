import { useContext, useState } from 'react';
import { pms, type Publication } from '../api/pms';
import { Link, useNavigation } from '../app/navigation';
import { Badge, Copy, Heading, Notice, RefreshContext, Result, SourceLine, Table, timestamp, type Column } from '../ui/evidence';
import { useRead } from '../ui/use-read';
import { PropertySelector } from './property-selector';

export function PropertyPublications({ id }: { id: string }) {
  const { href } = useNavigation();
  const { version } = useContext(RefreshContext);
  const [channel, setChannel] = useState('');
  const [desired, setDesired] = useState('');
  const [search, setSearch] = useState('');
  const channels = useRead('channels', pms.channels, version);
  const publications = useRead(id, signal => pms.publications(id, signal), version);
  return <section className="sheet">
    <h2>Publicaciones de la propiedad</h2>
    <p className="muted">El estado deseado corresponde a published en PMS. Consultá el historial para ver el estado observado reportado por cada operación.</p>
    <Result state={channels}>{channelRead => <Result state={publications} notFound="Propiedad inexistente">{read => {
      const channelOf = (row: Publication) => channelRead.data.find(item => String(item.id) === String(row.channelId));
      const columns: Column<Publication>[] = [
        { title: 'Propiedad PMS', render: row => <Link href={href('/propiedades', { property: row.propertyId })}><code>{row.propertyId}</code></Link> },
        { title: 'Canal', render: row => channelOf(row)?.name ?? String(row.channelId) },
        { title: 'Estado deseado', render: row => <Badge>{row.published ? 'Publicada' : 'No publicada'}</Badge> },
        { title: 'ID externo registrado', render: row => row.externalPropertyId ? <Copy value={row.externalPropertyId} /> : 'Sin registrar' },
        { title: 'Creada (UTC)', render: row => timestamp(row.createdAt) },
        { title: 'Actualizada (UTC)', render: row => timestamp(row.updatedAt) },
        { title: 'Navegación', render: row => <>
          <Link href={href('/sincronizaciones', { property: id, channel: String(row.channelId) })}>Historial de operaciones</Link>
          {row.externalPropertyId && ['ota-a', 'ota-b'].includes(channelOf(row)?.code ?? '') &&
            <p><Link href={href('/ota', { property: id, target: channelOf(row)!.code })}>Inspeccionar publicación externa</Link></p>}
        </> },
      ];
      const matching = read.data.filter(row => (!channel || String(row.channelId) === channel) &&
        (!desired || String(row.published) === desired) &&
        `${row.propertyId} ${row.externalPropertyId ?? ''}`.toLowerCase().includes(search.toLowerCase()));
      return <>
        <div className="filters">
          <label>Canal<select value={channel} onChange={event => setChannel(event.target.value)}>
            <option value="">Todos</option>{channelRead.data.map(item => <option key={item.id} value={String(item.id)}>{item.name}</option>)}
          </select></label>
          <label>Estado deseado<select value={desired} onChange={event => setDesired(event.target.value)}>
            <option value="">Todos</option><option value="true">Publicada</option><option value="false">No publicada</option>
          </select></label>
          <label>Buscar ID PMS o externo<input type="search" value={search} onChange={event => setSearch(event.target.value)} /></label>
        </div>
        <p>{read.data.length} publicaciones registradas para esta propiedad.</p>
        <SourceLine read={channelRead} /><SourceLine read={read} />
        <Table label="Publicaciones por canal" rows={matching} columns={columns} rowKey={row => String(row.channelId)}
          inspect={row => ({ ...read, title: `Publicación ${row.channelId}`, data: row })} />
        <Link href={href('/sincronizaciones', { property: id })}>Consultar operaciones de cualquier canal registrado</Link>
      </>;
    }}</Result>}</Result>
  </section>;
}

export function Publications() {
  const { params } = useNavigation();
  const id = params.get('property') ?? '';
  return <>
    <Heading title="Publicaciones" description="Asociaciones entre una propiedad PMS y sus canales de destino." />
    <PropertySelector key={id} destination="/publicaciones" />
    {id && <PropertyPublications key={id} id={id} />}
    <Notice title="Alcance por propiedad">La API del PMS permite consultar publicaciones por propiedad. El listado global y sus totales requieren un endpoint de lectura adicional.</Notice>
  </>;
}
