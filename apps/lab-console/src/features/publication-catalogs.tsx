import { useContext, useState } from 'react';
import { pms, type PublicationCatalogItem } from '../api/pms';
import { Link, useNavigation, type Params } from '../app/navigation';
import { DateFilters } from '../ui/dates';
import { Badge, Copy, Details, InspectButton, Notice, RefreshContext, Result, SourceLine, Table, count, display, timestamp, type Column } from '../ui/evidence';
import { NumberedPagination } from '../ui/numbered-pagination';
import { PublicationStateGuide } from '../ui/observation-navigation';
import { useRead } from '../ui/use-read';
import { ViewSwitch } from '../ui/view-switch';
import { PublicationOperationHistory, operationCommands, operationStatuses } from './publication-operation-history';

type CatalogKind = 'publications' | 'operations';

function catalogQuery(params: URLSearchParams, kind: CatalogKind): Record<string, string> {
  const keys = kind === 'publications' ? ['published'] : ['operation', 'status', 'from', 'until'];
  return {
    page: params.get('page') ?? '1', limit: params.get('limit') ?? '25',
    search: params.get('search') ?? '', channelId: params.get('channelId') ?? '',
    ...Object.fromEntries(keys.map(key => [key, params.get(key) ?? ''])),
  };
}

function CatalogFilters({ kind, values, apply }: { kind: CatalogKind; values: Record<string, string>; apply: (changes: Params) => void }) {
  const { version } = useContext(RefreshContext);
  const channels = useRead('channels', pms.channels, version);
  return <>
    <form className="filters" key={values.search} onSubmit={event => {
      event.preventDefault();
      apply({ search: String(new FormData(event.currentTarget).get('search') ?? '').trim() });
    }}>
      <label>{kind === 'publications' ? 'Buscar alojamiento, canal o ID' : 'Buscar alojamiento, ID o resultado'}<input type="search" name="search" maxLength={255} defaultValue={values.search} /></label>
      <button type="submit">Buscar</button>
      <button type="button" className="secondary" onClick={() => apply({
        search: null, channelId: null, published: null, operation: null, status: null, from: null, until: null,
      })}>Limpiar filtros</button>
    </form>
    <div className="filters">
      <label>Canal<select value={values.channelId} disabled={channels.kind !== 'success'} onChange={event => apply({ channelId: event.target.value })}>
        <option value="">Todos los canales</option>
        {channels.kind === 'success' && channels.value.data.map(channel => <option key={channel.id} value={String(channel.id)}>{channel.name} ({channel.code})</option>)}
      </select></label>
      {kind === 'publications' ? <label>Estado deseado<select value={values.published} onChange={event => apply({ published: event.target.value })}>
        <option value="">Todos</option><option value="true">Publicada</option><option value="false">No publicada</option>
      </select></label> : <>
        <label>Comando<select value={values.operation} onChange={event => apply({ operation: event.target.value })}>
          <option value="">Todos</option>{Object.entries(operationCommands).map(([key, name]) => <option key={key} value={key}>{name}</option>)}
        </select></label>
        <label>Resultado<select value={values.status} onChange={event => apply({ status: event.target.value })}>
          <option value="">Todos</option>{Object.entries(operationStatuses).map(([key, name]) => <option key={key} value={key}>{name}</option>)}
        </select></label>
      </>}
      <label>Registros por página<select value={values.limit} onChange={event => apply({ limit: event.target.value })}>
        {['10', '25', '50', '100'].map(size => <option key={size} value={size}>{size}</option>)}
      </select></label>
    </div>
    {channels.kind === 'error' && <Result state={channels}>{() => null}</Result>}
    {kind === 'operations' && <DateFilters key={`${values.from}/${values.until}`}
      range={{ from: values.from, until: values.until }} optional apply={apply} />}
  </>;
}

export function GlobalPublications() {
  const { params, href, go } = useNavigation();
  const { version } = useContext(RefreshContext);
  const [view, setView] = useState<'table' | 'relations'>('table');
  const values = catalogQuery(params, 'publications');
  const state = useRead(JSON.stringify(values), signal => pms.publicationCatalog(values, signal), version);
  const apply = (changes: Params) => go(href('/publicaciones', { ...values, page: '1', ...changes }));
  const pageHref = (page: number) => href('/publicaciones', { ...values, page: String(page) });
  function navigation(row: PublicationCatalogItem) {
    return <div className="filters">
      <Link href={href('/publicaciones', { property: row.propertyId })}>Publicaciones de esta propiedad</Link>
      <Link href={href('/sincronizaciones', { property: row.propertyId, channel: String(row.channelId) })}>Historial de operaciones</Link>
      {row.externalPropertyId && ['ota-a', 'ota-b'].includes(row.channelCode) &&
        <Link href={href('/ota', { property: row.propertyId, target: row.channelCode })}>Ver en OTA</Link>}
    </div>;
  }
  const columns: Column<PublicationCatalogItem>[] = [
    { title: 'Alojamiento PMS', render: row => <Link href={href('/propiedades', { property: row.propertyId })}>{row.propertyName}<br /><code>{row.propertyId}</code></Link> },
    { title: 'Canal', render: row => <>{row.channelName}<br /><code>{row.channelCode}</code></> },
    { title: 'Canal habilitado', render: row => display(row.channelIsEnabled) },
    { title: 'Estado deseado', render: row => <Badge>{row.published ? 'Publicada' : 'No publicada'}</Badge> },
    { title: 'ID externo registrado', render: row => row.externalPropertyId ? <Copy value={row.externalPropertyId} /> : 'Sin registrar' },
    { title: 'Creada (UTC)', render: row => timestamp(row.createdAt) },
    { title: 'Actualizada (UTC)', render: row => timestamp(row.updatedAt) },
    { title: 'Navegación', render: navigation },
  ];
  return <section className="sheet">
    <h2>Publicaciones de todos los alojamientos</h2>
    <p className="muted">Asociaciones registradas en PMS, ordenadas por actualización más reciente. Los filtros se aplican a todo el conjunto.</p>
    <PublicationStateGuide />
    <CatalogFilters kind="publications" values={values} apply={apply} />
    <Result state={state}>{read => <>
      <p role="status">{count.format(read.data.totalItems)} publicaciones encontradas · Página {read.data.page} de {read.data.totalPages || 1}</p>
      <SourceLine read={read} />
      <ViewSwitch label="Representación de las publicaciones" value={view} onChange={setView} options={[
        { value: 'table', label: 'Tabla' }, { value: 'relations', label: 'Relaciones PMS y OTA' },
      ]} />
      {view === 'table' ? <Table label="Publicaciones globales" rows={read.data.items} columns={columns}
        rowKey={row => `${row.propertyId}/${row.channelId}`} inspect={row => ({ ...read, title: `Publicación ${row.propertyId}/${row.channelId}`, data: row })} /> :
        <div className="publication-relations">
          {read.data.items.length === 0 && <Notice title="Sin publicaciones para estos filtros" />}
          {read.data.items.map(row => <article className="publication-relation" key={`${row.propertyId}/${row.channelId}`}>
            <h3>{row.propertyName} · {row.channelName}</h3>
            <div className="relation-path">
              <div><span>Propiedad de origen · PMS</span><Link href={href('/propiedades', { property: row.propertyId })}>{row.propertyName}</Link><Copy value={row.propertyId} /></div>
              <span className="relation-connector" aria-hidden="true">→</span>
              <div><span>Canal</span><strong>{row.channelName}</strong><code>{row.channelCode}</code></div>
              <span className="relation-connector" aria-hidden="true">→</span>
              <div><span>ID externo registrado</span>{row.externalPropertyId ? <Copy value={row.externalPropertyId} /> : 'Sin registrar'}</div>
            </div>
            <Details items={[
              ['Estado deseado en PMS', row.published ? 'Publicada' : 'No publicada'], ['Canal habilitado', display(row.channelIsEnabled)],
              ['Creada (UTC)', timestamp(row.createdAt)], ['Actualizada (UTC)', timestamp(row.updatedAt)],
            ]} />
            {navigation(row)}<InspectButton value={{ ...read, data: row }} title={`Publicación ${row.propertyId}/${row.channelId}`} />
          </article>)}
        </div>}
      <NumberedPagination current={read.data.page} total={read.data.totalPages} href={pageHref} label="Paginación global de publicaciones" jump />
    </>}</Result>
  </section>;
}

export function GlobalPublicationOperations() {
  const { params, href, go } = useNavigation();
  const { version } = useContext(RefreshContext);
  const [view, setView] = useState<'table' | 'timeline'>('table');
  const values = catalogQuery(params, 'operations');
  const state = useRead(JSON.stringify(values), signal => pms.operationCatalog(values, signal), version);
  const apply = (changes: Params) => go(href('/sincronizaciones', { ...values, page: '1', ...changes }));
  return <section className="sheet">
    <h2>Operaciones de todos los alojamientos</h2>
    <p className="muted">Solicitudes más recientes primero. La secuencia pertenece a cada pareja propiedad y canal. Los filtros y las fechas de solicitud UTC se aplican en el servidor.</p>
    <PublicationStateGuide />
    <CatalogFilters kind="operations" values={values} apply={apply} />
    <Result state={state}>{read => <>
      <p role="status">{count.format(read.data.totalItems)} operaciones encontradas · Página {read.data.page} de {read.data.totalPages || 1}</p>
      <SourceLine read={read} />
      <PublicationOperationHistory rows={read.data.items} read={read} view={view} onViewChange={setView} global />
      <NumberedPagination current={read.data.page} total={read.data.totalPages} label="Paginación global de operaciones" jump
        href={page => href('/sincronizaciones', { ...values, page: String(page) })} />
    </>}</Result>
  </section>;
}
