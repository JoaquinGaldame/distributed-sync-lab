import { useContext, useState } from 'react';
import { pms, type Publication } from '../api/pms';
import { Link, useNavigation } from '../app/navigation';
import { Badge, Copy, Details, Heading, InspectButton, Notice, RefreshContext, Result, SourceLine, Table, display, timestamp, type Column } from '../ui/evidence';
import { useRead } from '../ui/use-read';
import { PropertySelector } from './property-selector';
import { ViewSwitch } from '../ui/view-switch';
import { ObservationNavigation, PublicationStateGuide } from '../ui/observation-navigation';
import { GlobalPublications } from './publication-catalogs';

export function PropertyPublications({ id }: { id: string }) {
  const { href } = useNavigation();
  const { version } = useContext(RefreshContext);
  const [channel, setChannel] = useState('');
  const [desired, setDesired] = useState('');
  const [search, setSearch] = useState('');
  const [view, setView] = useState<'table' | 'relations'>('table');
  const channels = useRead('channels', pms.channels, version);
  const publications = useRead(id, signal => pms.publications(id, signal), version);
  return <section className="sheet">
    <h2>Publicaciones de la propiedad</h2>
    <p className="muted">El estado deseado corresponde a published en PMS. Consultá el historial para ver el estado observado reportado por cada operación.</p>
    <PublicationStateGuide />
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
        <ViewSwitch label="Representación de las publicaciones" value={view} onChange={setView} options={[
          { value: 'table', label: 'Tabla' }, { value: 'relations', label: 'Relaciones PMS y OTA' },
        ]} />
        {view === 'table' ? <Table label="Publicaciones por canal" rows={matching} columns={columns} rowKey={row => String(row.channelId)}
          inspect={row => ({ ...read, title: `Publicación ${row.channelId}`, data: row })} /> :
          <div className="publication-relations">
            {matching.length === 0 && <Notice title="Sin publicaciones para estos filtros" />}
            {matching.map(row => {
              const destination = channelOf(row);
              return <article className="publication-relation" key={String(row.channelId)}>
                <h3>{destination?.name ?? `Canal ${row.channelId}`}</h3>
                <div className="relation-path">
                  <div><span>Propiedad de origen · PMS</span><Link href={href('/propiedades', { property: row.propertyId })}><code>{row.propertyId}</code></Link></div>
                  <span className="relation-connector" aria-hidden="true">→</span>
                  <div><span>Canal de publicación</span><strong>{destination?.name ?? String(row.channelId)}</strong><code>{destination?.code}</code></div>
                  <span className="relation-connector" aria-hidden="true">→</span>
                  <div><span>Identificador del destino</span>{row.externalPropertyId ? <Copy value={row.externalPropertyId} /> : <strong>Sin registrar</strong>}</div>
                </div>
                <Details items={[
                  ['Estado deseado en PMS', <Badge>{row.published ? 'Publicada' : 'No publicada'}</Badge>],
                  ['Canal habilitado', display(destination?.isEnabled)],
                  ['Creada (UTC)', timestamp(row.createdAt)], ['Actualizada (UTC)', timestamp(row.updatedAt)],
                ]} />
                <div className="filters">
                  <Link href={href('/sincronizaciones', { property: id, channel: String(row.channelId) })}>Historial de operaciones</Link>
                  {row.externalPropertyId && ['ota-a', 'ota-b'].includes(destination?.code ?? '') &&
                    <Link href={href('/ota', { property: id, target: destination!.code })}>Inspeccionar publicación externa</Link>}
                  <InspectButton value={{ ...read, data: row }} title={`Publicación ${row.channelId}`} />
                </div>
              </article>;
            })}
          </div>}
        <Link href={href('/sincronizaciones', { property: id })}>Consultar operaciones de cualquier canal registrado</Link>
      </>;
    }}</Result>}</Result>
  </section>;
}

export function Publications() {
  const { params, href } = useNavigation();
  const id = params.get('property') ?? '';
  return <>
    <Heading title="Publicaciones" description="Consultá las publicaciones registradas de todos los alojamientos o filtrá por una propiedad." />
    <PropertySelector key={id} destination="/publicaciones" optional={!id} />
    {!id && <GlobalPublications />}
    {id && <Link className="button secondary" href={href('/publicaciones')}>Ver todas las publicaciones</Link>}
    {id && <ObservationNavigation property={id} />}
    {id && <PropertyPublications key={id} id={id} />}
  </>;
}
