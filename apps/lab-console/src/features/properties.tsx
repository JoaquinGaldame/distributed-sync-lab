import { useContext, useState, type FormEvent } from 'react';
import { pms, type CalendarDay, type Change, type Entity, type PropertyItem } from '../api/pms';
import { Link, useNavigation } from '../app/navigation';
import { DateFilters, rangeError, type DateRange } from '../ui/dates';
import {
  Badge, Copy, Details, Heading, InspectButton, Notice, Pager, RefreshContext, Result, SourceLine, Table,
  count, display, timestamp, type Column,
} from '../ui/evidence';
import { useRead } from '../ui/use-read';
import { NumberedPagination } from '../ui/numbered-pagination';
import { PropertyPublications } from './publications';
import { availabilityMark, CalendarDisplay } from '../ui/annual-calendar';

export function PropertySearch({ initial = '', limit }: { initial?: string; limit?: string }) {
  const [search, setSearch] = useState(initial);
  const { href, go } = useNavigation();
  function submit(event: FormEvent) {
    event.preventDefault();
    go(href('/propiedades', { search: search.trim(), limit }));
  }
  return <form className="filters" onSubmit={submit}>
    <label className="search-field">Buscar por ID o nombre<input type="search" value={search} onChange={event => setSearch(event.target.value)} /></label>
    <button type="submit">Buscar</button>
    {initial && <Link className="button secondary" href={href('/propiedades', { limit })}>Limpiar búsqueda</Link>}
  </form>;
}

function catalogParams(params: URLSearchParams) {
  return { search: params.get('search'), limit: params.get('limit'), page: params.get('page') };
}

function PropertyList() {
  const { params, href, go } = useNavigation();
  const { version } = useContext(RefreshContext);
  const search = params.get('search') ?? '';
  const requestedPage = params.get('page') ?? '1';
  const page = /^\d+$/.test(requestedPage) && Number(requestedPage) > 0 && Number(requestedPage) <= 2147483647
    ? requestedPage : '1';
  const pageSizes = ['10', '25', '50', '100'];
  const limit = pageSizes.find(size => size === params.get('limit')) ?? '50';
  const state = useRead(JSON.stringify([search, page, limit]), signal => pms.properties(search, page, limit, signal), version);
  const pageHref = (number: number) => href('/propiedades', { search, page: String(number), limit });
  return <>
    <Heading title="Propiedades PMS" description="Catálogo general del Academic PMS. Abrí una propiedad para consultar su estado y su historial operativo." />
    <PropertySearch key={search} initial={search} limit={limit} />
    <div className="filters"><label>Propiedades por página<select value={limit}
      onChange={event => go(href('/propiedades', { search, limit: event.target.value }))}>
      {pageSizes.map(size => <option key={size} value={size}>{size}</option>)}
    </select></label></div>
    <Result state={state}>{read => {
      const { page: current, totalPages, totalItems, pageSize, items } = read.data;
      const offset = (current - 1) * pageSize;
      const columns: Column<PropertyItem>[] = [
        { title: 'Propiedad', render: row => <Link href={href('/propiedades', { property: row.id, search, page: String(current), limit })}>{row.name}</Link> },
        { title: 'ID PMS', render: row => <code>{row.id}</code> },
        { title: 'Barrio', render: row => display(row.neighbourhood) },
        { title: 'Tipo', render: row => display(row.roomType) },
      ];
      return <>
        <SourceLine read={read} />
        <div className="catalog-count" role="status">
          <strong>{count.format(totalItems)} {totalItems === 1 ? 'propiedad' : 'propiedades'}{search ? ' en la búsqueda' : ' en total'}</strong>
          {items.length > 0 && <span>Registros {count.format(offset + 1)} a {count.format(offset + items.length)}</span>}
          <span>{totalPages ? `Página ${count.format(current)} de ${count.format(totalPages)}` : '0 páginas'}</span>
        </div>
        <NumberedPagination current={current} total={totalPages} href={pageHref} label="Paginación superior de propiedades" jump />
        {items.length > 0
          ? <Table label="Propiedades" rows={items} columns={columns} rowKey={row => row.id} />
          : search ? <Notice title="Sin propiedades para esta búsqueda">Probá con otro ID o fragmento del nombre.</Notice> :
            <Notice title="El catálogo no tiene propiedades" />}
        <NumberedPagination current={current} total={totalPages} href={pageHref} label="Paginación inferior de propiedades" />
      </>;
    }}</Result>
  </>;
}

const sections = [
  ['ficha', 'Ficha'], ['publicaciones', 'Publicaciones'], ['resources', 'Recursos'], ['rates', 'Tarifas'], ['reservations', 'Reservas'],
  ['maintenance-orders', 'Mantenimientos'], ['calendar', 'Calendario'], ['operational-changes', 'Cambios operativos'],
  ['experimental-provenance', 'Procedencia'],
] as const;

const value = (key: string, title: string, numeric = false): Column<Entity> => ({ title, numeric, render: row => display(row[key]) });
const identity = (key: string, title: string): Column<Entity> => ({
  title, render: row => row[key] == null ? 'Sin registrar' : <code>{String(row[key])}</code>,
});
const interval: Column<Entity>[] = [value('startsOn', 'Desde'), value('endsOn', 'Hasta (excl.)')];
const synthetic = value('isSynthetic', 'Sintético');
const evidenceColumns: Record<string, Column<Entity>[]> = {
  resources: [value('name', 'Recurso'), identity('id', 'ID recurso'), value('isActive', 'Activo'), value('isReservable', 'Reservable'), synthetic],
  rates: [...interval, identity('resourceId', 'ID recurso'), value('nightlyAmount', 'Importe por noche', true), value('currencyCode', 'Moneda'), synthetic],
  reservations: [...interval, identity('id', 'ID reserva'), value('status', 'Estado'), value('guestCount', 'Personas', true), synthetic],
  'maintenance-orders': [...interval, value('title', 'Mantenimiento'), identity('id', 'ID'), value('status', 'Estado'), synthetic],
  'operational-changes': [
    { title: 'Registrado (UTC)', render: row => timestamp(String(row.occurredAt)) },
    identity('sequence', 'Secuencia'), value('changeKind', 'Cambio'), identity('eventId', 'ID evento'), ...interval, synthetic,
  ],
  'experimental-provenance': [
    value('entityType', 'Entidad'), identity('entityId', 'ID entidad'), value('ruleVersion', 'Regla'),
    identity('seed', 'Semilla'), value('sourceSnapshot', 'Snapshot'),
  ],
};

function PropertyFacts({ id }: { id: string }) {
  const { version } = useContext(RefreshContext);
  const property = useRead(id, signal => pms.property(id, signal), version);
  const summary = useRead(id, signal => pms.summary(id, signal), version);
  const evaluationLabel: Record<string, string> = {
    pending: 'Pendiente', pendingReevaluation: 'Pendiente de reevaluación', evaluated: 'Evaluada', notApplicable: 'No aplica',
  };
  return <>
    <section className="sheet">
      <h2>Estado descriptivo</h2>
      <Result state={property} notFound="Propiedad inexistente">{read => <>
        <Details items={[
          ['ID PMS', <Copy value={read.data.id} />], ['Versión', display(read.data.version)],
          ['ID del dataset', read.data.sourceListingId ? <Copy value={read.data.sourceListingId} /> : 'Sin registrar'],
          ['Nombre', read.data.name], ['Barrio', display(read.data.neighbourhood)], ['Tipo', display(read.data.roomType)],
          ['Precio en la ficha', display(read.data.price)], ['Noches mínimas', display(read.data.minimumNights)],
          ['Latitud', display(read.data.latitude)], ['Longitud', display(read.data.longitude)],
          ['Actualizado', timestamp(read.data.updatedAt)],
        ]} />
        <SourceLine read={read} /><InspectButton value={read} title="Estado descriptivo" />
      </>}</Result>
    </section>
    <section className="sheet"><h2>Preparación operativa</h2>
      <Result state={summary} notFound="Propiedad inexistente">{read => <>
        <Details items={[
          ['Evaluación', evaluationLabel[read.data.evaluationStatus] ?? read.data.evaluationStatus],
          ['Resultado de evaluación', display(read.data.evaluationOutcome)], ['Regla', read.data.ruleVersion],
          ['Evaluada', timestamp(read.data.evaluatedAt)], ['Recursos', count.format(read.data.resourceCount)],
          ['Tarifas', count.format(read.data.rateCount)], ['Reservas', count.format(read.data.reservationCount)],
          ['Mantenimientos', count.format(read.data.maintenanceOrderCount)],
        ]} />
        <SourceLine read={read} /><InspectButton value={read} title="Preparación operativa" />
      </>}</Result>
    </section>
  </>;
}

function PropertyRows({ id, section, title }: { id: string; section: string; title: string }) {
  const { params, href, go } = useNavigation();
  const { version } = useContext(RefreshContext);
  const after = params.get('after') ?? '';
  const canFilterDates = ['rates', 'reservations', 'maintenance-orders'].includes(section);
  const from = canFilterDates ? params.get('from') ?? '' : '';
  const until = canFilterDates ? params.get('until') ?? '' : '';
  const problem = canFilterDates ? rangeError({ from, until }, true) : '';
  const state = useRead(problem ? null : JSON.stringify([id, section, after, from, until]),
    signal => pms.entityPage(id, section, { after, from, until }, signal), version);
  const rowId = (row: Entity) => String(row.eventId ?? row.id);
  const pageHref = (cursor: string, range: DateRange = { from, until }) =>
    href('/propiedades', { ...catalogParams(params), property: id, tab: section, after: cursor, ...range });
  return <>
    {canFilterDates && <DateFilters key={`${from}/${until}`} range={{ from, until }} optional apply={range => go(pageHref('', range))} />}
    {problem && <Notice title="Rango inválido" error>{problem}</Notice>}
    {section === 'operational-changes' && <p className="muted">Secuencia de eventos operativos de esta propiedad.</p>}
    <Result state={state} notFound="Propiedad inexistente">{read => <>
      <SourceLine read={read} />
      <Table label={title} rows={read.data.items} columns={evidenceColumns[section]} rowKey={rowId}
        inspect={row => ({ ...read, title: `${title} · ${rowId(row)}`, data: row })} />
      <Pager page={read.data} current={after} href={pageHref} />
    </>}</Result>
  </>;
}

function PropertyCalendar({ id }: { id: string }) {
  const { params, href, go } = useNavigation();
  const { version } = useContext(RefreshContext);
  const from = params.get('from') ?? '';
  const until = params.get('until') ?? '';
  const problem = rangeError({ from, until }, false, 366);
  const state = useRead(problem ? null : JSON.stringify([id, from, until]), signal => pms.calendar(id, from, until, signal), version);
  const labels = { available: 'Disponible', unavailable: 'No disponible', unobserved: 'Sin observación' };
  const columns: Column<CalendarDay>[] = [
    { title: 'Fecha', render: row => row.date },
    { title: 'Observación del CSV', render: row => <Badge>{labels[row.status] ?? row.status}</Badge> },
    { title: 'Noches mínimas', numeric: true, render: row => display(row.minimumNights) },
    { title: 'Noches máximas', numeric: true, render: row => display(row.maximumNights) },
  ];
  return <>
    <p className="muted">Calendario observado en el snapshot de Inside Airbnb.</p>
    <DateFilters key={`${from}/${until}`} range={{ from, until }} max={366}
      apply={range => go(href('/propiedades', { ...catalogParams(params), property: id, tab: 'calendar', ...range }))} />
    {problem && (from || until) && <Notice title="Rango inválido" error>{problem}</Notice>}
    <Result state={state} empty={!from && !until ? 'Elegí un intervalo de hasta 366 días' : undefined} notFound="Propiedad inexistente">{read => <>
      <SourceLine read={read} />
    </>}</Result>
    <CalendarDisplay label="Calendario observado del PMS" rows={state.kind === 'success' ? state.value.data : []}
      columns={columns} range={{ from, until }} layers={[
        { id: 'PMS', label: 'Observación del CSV', loaded: state.kind === 'success', mark: row => availabilityMark(row.status) },
      ]} queryYear={range => go(href('/propiedades', { ...catalogParams(params), property: id, tab: 'calendar', ...range }))}>
      {state.kind === 'success' && <Table label="Calendario observado" rows={state.value.data} columns={columns} rowKey={row => row.date} />}
    </CalendarDisplay>
  </>;
}

function GlobalChanges() {
  const { params, href } = useNavigation();
  const { version } = useContext(RefreshContext);
  const after = params.get('after') ?? '';
  const state = useRead(after, signal => pms.changes(after, signal), version);
  const columns: Column<Change>[] = [
    { title: 'Secuencia', render: row => <code>{row.sequence}</code> },
    { title: 'Fecha (UTC)', render: row => timestamp(row.event.occurredAt) },
    { title: 'ID evento', render: row => <code>{row.event.eventId}</code> },
    { title: 'ID PMS', render: row => <Link href={href('/propiedades', { property: row.event.propertyId })}><code>{row.event.propertyId}</code></Link> },
    { title: 'Versión', numeric: true, render: row => row.event.version },
  ];
  return <>
    <Heading title="Cambios descriptivos" description="Flujo global del PMS. La tabla muestra la página consultada, ordenada por secuencia." />
    <Link href={href('/propiedades')}>Volver a propiedades</Link>
    <Result state={state}>{read => <>
      <SourceLine read={read} />
      <Table label="Flujo descriptivo global" rows={read.data.items} columns={columns} rowKey={row => row.event.eventId}
        inspect={row => ({ ...read, title: `Evento ${row.event.eventId}`, data: row })} />
      <Pager page={read.data} current={after} href={cursor => href('/propiedades', { tab: 'cambios-descriptivos', after: cursor })} />
    </>}</Result>
  </>;
}

export function Properties() {
  const { params, href } = useNavigation();
  const id = params.get('property') ?? '';
  const selected = params.get('tab') ?? 'ficha';
  if (selected === 'cambios-descriptivos') return <GlobalChanges />;
  if (!id) return <><PropertyList /><Link href={href('/propiedades', { tab: 'cambios-descriptivos' })}>Consultar cambios descriptivos globales</Link></>;
  const [section, title] = sections.find(([key]) => key === selected) ?? sections[0];
  return <>
    <Link href={href('/propiedades', catalogParams(params))}>Volver al listado</Link>
    <Heading title="Propiedad PMS">
      <Link href={href('/sincronizaciones', { property: id })}>Historial de operaciones</Link>
      <Link href={href('/ota', { property: id })}>Inspeccionar OTA A y OTA B</Link>
      <Link href={href('/propiedades', { tab: 'cambios-descriptivos' })}>Cambios descriptivos globales</Link>
    </Heading>
    <nav className="tabs" aria-label="Datos de la propiedad">{sections.map(([key, name]) =>
      <Link key={key} href={href('/propiedades', { ...catalogParams(params), property: id, tab: key === 'ficha' ? null : key })}
        aria-current={section === key ? 'page' : undefined}>{name}</Link>)}</nav>
    {section === 'ficha' ? <PropertyFacts id={id} /> : section === 'publicaciones' ? <PropertyPublications key={id} id={id} /> :
      <section className="sheet"><h2>{title}</h2>
        {section === 'calendar' ? <PropertyCalendar id={id} /> : <PropertyRows id={id} section={section} title={title} />}
      </section>}
  </>;
}
