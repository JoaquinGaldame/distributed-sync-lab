import { useContext, useId, useState, type ReactNode } from 'react';
import { ota, validAId, validBId, type ADay, type BDay, type RemotePage, type RemoteCatalogItem } from '../api/ota';
import { pms } from '../api/pms';
import { Link, useNavigation, type Params } from '../app/navigation';
import { DateFilters, dayCount, rangeError, type DateRange } from '../ui/dates';
import {
  Badge, Copy, Details, Heading, InspectButton, Notice, RefreshContext, Result, SourceLine, Table, display, timestamp, type Column,
} from '../ui/evidence';
import { useRead, type ReadState } from '../ui/use-read';
import { RemoteContent } from './remote-content';
import { NumberedPagination } from '../ui/numbered-pagination';
import { availabilityMark, CalendarDisplay, type CalendarLayer } from '../ui/annual-calendar';
import { ObservationNavigation } from '../ui/observation-navigation';
import { OtaObservation, type DestinationContext } from './ota-observation';

type View = 'ambas' | 'ota-a' | 'ota-b';
type RemoteDates = {
  a: ReadState<ADay[]>;
  b: ReturnType<typeof useCalendarB>;
};

function useCalendarB(id: string, range: DateRange, days: number, version: number) {
  return useRead(validBId(id) && days > 0 ? JSON.stringify([id, range]) : null,
    signal => ota.bCalendar(id, range.from, range.until, signal), version);
}

function RemotePicker({ label, current, page, state, choose, move }: {
  label: string; current: string; page: string; state: ReadState<RemotePage>;
  choose: (id: string) => void; move: (page: string) => void;
}) {
  return <Result state={state}>{read => {
    if (read.data.totalCount === 0) return <><Notice title={`Sin ${label.toLowerCase()}s en el destino`} /><SourceLine read={read} /></>;
    const pageNumber = Number(page);
    const offPage = current && !read.data.items.some(item => String(item.id) === current);
    return <>
      <div className="filters">
        <label>{label}<select value={current} onChange={event => choose(event.target.value)}>
          <option value="">Elegir</option>
          {offPage && <option value={current}>ID {current} (otra página)</option>}
          {read.data.items.map(item => <option key={item.id} value={String(item.id)}>
            {item.name} · {item.id}{item.isActive ? '' : ' · Inactivo'}
          </option>)}
        </select></label>
        {pageNumber > 1 && <button className="secondary" onClick={() => move(String(pageNumber - 1))}>Anterior</button>}
        {pageNumber * 50 < read.data.totalCount && <button className="secondary" onClick={() => move(String(pageNumber + 1))}>Siguiente</button>}
      </div>
      <SourceLine read={read} />
      <Table label={label} rows={read.data.items} rowKey={row => String(row.id)} columns={[
        { title: 'Nombre', render: row => row.name },
        { title: 'ID', render: row => <code>{row.id}</code> },
        { title: 'Activo', render: row => display(row.isActive) },
        { title: 'Selección', render: row => <button className="text-button" onClick={() => choose(String(row.id))}>Inspeccionar</button> },
      ]} inspect={row => ({ ...read, title: `${label} ${row.id}`, data: row })} />
    </>;
  }}</Result>;
}

function Destination({ name, children }: { name: string; children: ReactNode }) {
  return <section className="sheet">
    <h2>Contenido observado en {name}</h2>
    {children}
  </section>;
}

function positivePage(value: string | null) {
  return value && /^[1-9]\d{0,5}$/.test(value) ? value : '1';
}

function RemoteProperties({ property, format, aId, bId, aContext, bContext }: {
  property: string; format: View; aId: string; bId: string; aContext?: DestinationContext; bContext?: DestinationContext;
}) {
  const { params, href, go } = useNavigation();
  const { version } = useContext(RefreshContext);
  const sectionId = useId();
  const from = params.get('from') ?? '';
  const until = params.get('until') ?? '';
  const range = { from, until };
  const problem = rangeError(range, false, 730);
  const days = problem ? 0 : dayCount(range);
  const unit = params.get('unit') ?? '';
  const plan = params.get('plan') ?? '';
  const unitPage = positivePage(params.get('unitPage'));
  const planPage = positivePage(params.get('planPage'));
  const showA = format !== 'ota-b';
  const showB = format !== 'ota-a';
  const operation = params.get('external') && (params.get('target') === 'ota-a' || params.get('target') === 'ota-b')
    ? params.get('operation') ?? '' : '';
  const historicalTarget = params.get('target');
  const aValid = validAId(aId);
  const bValid = validBId(bId);
  const aProperty = useRead((property ? !!aContext?.channel : showA) && aValid
    ? JSON.stringify([property, aId, historicalTarget === 'ota-a' ? operation : '']) : null,
  signal => ota.aProperty(aId, signal), version);
  const bProperty = useRead((property ? !!bContext?.channel : showB) && bValid
    ? JSON.stringify([property, bId, historicalTarget === 'ota-b' ? operation : '']) : null,
  signal => ota.bProperty(bId, signal), version);
  const units = useRead(showA && aProperty.kind === 'success' ? JSON.stringify([aId, unitPage]) : null,
    signal => ota.aUnits(aId, unitPage, signal), version);
  const plans = useRead(showA && aProperty.kind === 'success' && validAId(unit) ? JSON.stringify([aId, unit, planPage]) : null,
    signal => ota.aPlans(aId, unit, planPage, signal), version);
  const unitDetail = useRead(showA && aProperty.kind === 'success' && validAId(unit) ? JSON.stringify([aId, unit]) : null,
    signal => ota.aUnit(aId, unit, signal), version);
  const planDetail = useRead(showA && aProperty.kind === 'success' && validAId(unit) && validAId(plan) ? JSON.stringify([aId, unit, plan]) : null,
    signal => ota.aPlan(aId, unit, plan, signal), version);
  const aCalendar = useRead(showA && aProperty.kind === 'success' && validAId(unit) && validAId(plan) && days > 0
    ? JSON.stringify([aId, unit, plan, from, days]) : null,
  signal => ota.aCalendar(aId, unit, plan, from, days, signal), version);
  const bCalendar = useCalendarB(showB && bProperty.kind === 'success' ? bId : '', range, days, version);
  function update(changes: Params) {
    go(href('/ota', { property, external: operation ? params.get('external') : property ? null : (showA ? aId : bId),
      operation, target: format, ...range, unit, plan, unitPage, planPage, ...changes }));
  }
  return <>
    {operation && <Notice title="Inspección de un ID histórico">
      El ID proviene del resultado de la operación <Copy value={operation} />. La lectura de la OTA se realiza ahora sobre esa referencia.
      {property && <p><Link href={href('/ota', { property })}>Volver a la publicación actual del PMS</Link></p>}
    </Notice>}
    <div className="destination-grid">
      {(property || showA) && <OtaObservation service="ota-a" property={property} id={aId} valid={aValid}
        state={aProperty} context={aContext} operation={historicalTarget === 'ota-a' ? operation : ''} />}
      {(property || showB) && <OtaObservation service="ota-b" property={property} id={bId} valid={bValid}
        state={bProperty} context={bContext} operation={historicalTarget === 'ota-b' ? operation : ''} />}
    </div>
    {property && !operation && <form className="filters" onSubmit={event => event.preventDefault()}>
      <label>Detalle y calendario<select value={format} onChange={event => update({ target: event.target.value })}>
        <option value="ambas">OTA A y OTA B</option><option value="ota-a">OTA A</option><option value="ota-b">OTA B</option>
      </select></label>
    </form>}
    <div className="reading-context">
      <strong>Contenido, precio y disponibilidad son observaciones separadas</strong>
      <p>La actividad de la publicación se lee en la ficha de cada OTA. El precio y la disponibilidad corresponden a las fechas del calendario y a sus propias horas de consulta. Actualizar relee primero las correspondencias del PMS.</p>
      <p>Estas lecturas no acreditan convergencia. Esa conclusión requiere la evidencia experimental del Runner.</p>
      <a href={`#${sectionId}-calendar`}>Ir a precios y disponibilidad</a>
    </div>
    <div className="destination-grid">
      {showA && aProperty.kind === 'success' && <Destination name="OTA A">
        <Copy value={aId} />
        <Result state={aProperty} notFound="OTA A no encontró ese ID">{read => <>
          <nav className="section-index" aria-label="Secciones de OTA A">
            <a href={`#${sectionId}-a-content`}>Contenido</a><a href={`#${sectionId}-a-resources`}>Unidades y planes</a>
            <a href={`#${sectionId}-calendar`}>Precios y disponibilidad</a>
          </nav>
          <h3 id={`${sectionId}-a-content`}>Contenido de la propiedad en OTA A</h3>
          <RemoteContent data={read.data} />
          <SourceLine read={read} /><InspectButton value={read} title="Propiedad observada en OTA A" />
          <p className="muted">Seleccioná la unidad y el plan mediante sus identificadores de OTA A para inspeccionar precios y disponibilidad.</p>
          <h3 id={`${sectionId}-a-resources`}>Unidad y plan del calendario</h3>
          <Details items={[
            ['Propiedad OTA A', <code>{aId}</code>],
            ['Unidad seleccionada', unit ? <Copy value={unit} /> : 'Pendiente de selección'],
            ['Plan seleccionado', plan ? <Copy value={plan} /> : 'Pendiente de selección'],
          ]} />
          <p className="selection-instruction">Seleccioná una unidad para consultar sus planes y luego elegí el plan tarifario. El calendario usa exactamente esta combinación.</p>
          <RemotePicker label="Unidad" current={unit} state={units} page={unitPage}
            choose={id => update({ unit: id, plan: null, planPage: null })} move={page => update({ unitPage: page })} />
          <RemotePicker label="Plan tarifario" current={plan} state={plans} page={planPage}
            choose={id => update({ plan: id })} move={page => update({ planPage: page })} />
          <Result state={unitDetail} notFound="La unidad no existe en esta propiedad">{detail => <>
            <h3>Detalle de unidad</h3><RemoteContent data={detail.data} /><SourceLine read={detail} />
          </>}</Result>
          <Result state={planDetail} notFound="El plan no existe en esta unidad">{detail => <>
            <h3>Detalle de plan tarifario</h3><RemoteContent data={detail.data} /><SourceLine read={detail} />
          </>}</Result>
        </>}</Result>
      </Destination>}
      {showB && bProperty.kind === 'success' && <Destination name="OTA B">
        <Copy value={bId} />
        <Result state={bProperty} notFound="OTA B no encontró ese ID">{read => <>
          <nav className="section-index" aria-label="Secciones de OTA B">
            <a href={`#${sectionId}-b-content`}>Contenido y condiciones</a><a href={`#${sectionId}-calendar`}>Precios y disponibilidad</a>
          </nav>
          <h3 id={`${sectionId}-b-content`}>Contenido del anuncio en OTA B</h3>
          <RemoteContent data={read.data} />
          <SourceLine read={read} /><InspectButton value={read} title="Anuncio observado en OTA B" />
        </>}</Result>
      </Destination>}
    </div>
    <section className="sheet" id={`${sectionId}-calendar`}>
      <h2>Observaciones de precio y disponibilidad por destino</h2>
      <div className="calendar-context">
        {showA && <Details items={[
          ['Propiedad OTA A', aId || 'Sin ID'], ['Unidad del calendario', unit || 'Sin seleccionar'], ['Plan del calendario', plan || 'Sin seleccionar'],
        ]} />}
        {showB && <Details items={[
          ['Listing OTA B', bId || 'Sin ID'], ['Unidad de los precios B', 'Unidades menores de la moneda informada por OTA B'],
        ]} />}
      </div>
      <p className="muted">Lecturas independientes. Los importes de OTA B se muestran en unidades menores y con su origen de precio.</p>
      <DateFilters key={`${from}/${until}`} range={range} max={730} apply={update} />
      {problem && (from || until) && <Notice title="Rango inválido" error>{problem}</Notice>}
      {!from && !until && <Notice title="Elegí un intervalo de hasta 730 días" />}
      {days > 0 && <>
        {showA && aProperty.kind === 'success' &&
          <CalendarStatus name="OTA A" state={aCalendar} empty="Elegí unidad y plan para consultar OTA A" />}
        {showB && bProperty.kind === 'success' && <CalendarStatus name="OTA B" state={bCalendar} />}
      </>}
      <CalendarTable reads={{ a: aCalendar, b: bCalendar }} range={range} showA={showA} showB={showB} queryYear={update} />
    </section>
  </>;
}

function CalendarStatus<T>({ state, name, empty }: { state: ReadState<T>; name: string; empty?: string }) {
  return <div className="calendar-source"><strong>{name}</strong>
    <Result state={state} empty={empty} notFound={`${name} no encontró el recurso seleccionado`}>{read =>
      <SourceLine read={read} />}</Result>
  </div>;
}

type ObservedDay = { date: string; a?: ADay; b?: BDay };

function CalendarTable({ reads, range, showA, showB, queryYear }: {
  reads: RemoteDates; range: DateRange; showA: boolean; showB: boolean; queryYear: (range: DateRange) => void;
}) {
  const a = reads.a.kind === 'success' ? reads.a.value.data : undefined;
  const b = reads.b.kind === 'success' ? reads.b.value.data : undefined;
  const byDay = new Map<string, ObservedDay>();
  for (const day of a ?? []) byDay.set(day.date, { date: day.date, a: day });
  for (const day of b?.days ?? []) byDay.set(day.date, { ...byDay.get(day.date), date: day.date, b: day });
  const columns: Column<ObservedDay>[] = [{ title: 'Fecha', render: row => row.date }];
  if (a) columns.push(
    { title: 'Precio A', numeric: true, render: row => display(row.a?.price) },
    { title: 'Unidades A', numeric: true, render: row => display(row.a?.available_units) },
    { title: 'Código de cierre A', render: row => display(row.a?.closed) },
    { title: 'Disponibilidad A', render: row => row.a?.status ? <Badge>{row.a.status}</Badge> : 'Sin estado reportado' },
  );
  if (b) columns.push(
    { title: `Precio B (${b.currencyCode}, unid. menores)`, numeric: true, render: row => display(row.b?.amountMinor) },
    { title: 'Origen precio B', render: row => display(row.b?.priceSource) },
    { title: 'Disponibilidad B', render: row => <Badge>{row.b?.stateCode ?? 'Sin observación'}</Badge> },
  );
  const rows = [...byDay.values()].sort((left, right) => left.date.localeCompare(right.date));
  const layers: CalendarLayer<ObservedDay>[] = [];
  if (showA) layers.push({ id: 'A', label: 'OTA A', loaded: reads.a.kind === 'success',
    mark: row => row.a ? availabilityMark(row.a.status) : undefined });
  if (showB) layers.push({ id: 'B', label: 'OTA B', loaded: reads.b.kind === 'success',
    mark: row => row.b ? availabilityMark(row.b.stateCode) : undefined });
  return <CalendarDisplay label="Calendario de los destinos" rows={rows} columns={columns} range={range} layers={layers} queryYear={queryYear}>
    <Table label="Calendario observado en los destinos" rows={rows} columns={columns} rowKey={row => row.date} />
  </CalendarDisplay>;
}

export function OtaState() {
  const { params, href } = useNavigation();
  const { version } = useContext(RefreshContext);
  const id = params.get('property') ?? '';
  const requested = params.get('target');
  const external = params.get('external') ?? '';
  const historical = !!params.get('operation') && !!external && (requested === 'ota-a' || requested === 'ota-b');
  const format: View = requested === 'ota-a' || requested === 'ota-b' ? requested : 'ambas';
  const channels = useRead(id || null, pms.channels, version);
  const publications = useRead(id || null, signal => pms.publications(id, signal), version);
  return <>
    <Heading title="Estado en OTA" description="Inspeccioná los catálogos de los simuladores o seguí los identificadores externos registrados en PMS." />
    {id && <ObservationNavigation property={id} />}
    {!id ? <>
      <Link href={href('/propiedades')}>Buscar una propiedad PMS y seguir sus identificadores externos</Link>
      <OtaCatalog key={requested ?? 'ota-a'} />
      {external && (requested === 'ota-a' || requested === 'ota-b') &&
        <RemoteProperties key={`${requested}/${external}`} property="" format={requested}
          aId={requested === 'ota-a' ? external : ''} bId={requested === 'ota-b' ? external : ''} />}
    </> :
      <Result state={channels}>{channelRead => <Result state={publications} notFound="Propiedad inexistente">{publicationRead => {
        const context = (code: string): DestinationContext => {
          const channel = channelRead.data.find(item => item.code === code);
          const publication = channel ? publicationRead.data.find(item => String(item.channelId) === String(channel.id)) : undefined;
          return { channel, publication, pmsRead: publicationRead };
        };
        const aContext = context('ota-a');
        const bContext = context('ota-b');
        return <>
          <Link href={href('/propiedades', { property: id, tab: 'publicaciones' })}>Volver a la propiedad PMS y sus publicaciones</Link>
          <Link href={href('/ota', { target: format === 'ambas' ? 'ota-a' : format })}>Explorar catálogo externo</Link>
          <RemoteProperties key={id} property={id} format={format} aContext={aContext} bContext={bContext}
            aId={historical && requested === 'ota-a' ? external : aContext.publication?.externalPropertyId ?? ''}
            bId={historical && requested === 'ota-b' ? external : bContext.publication?.externalPropertyId ?? ''} />
        </>;
      }}</Result>}</Result>}
  </>;
}

function OtaCatalog() {
  const { params, href, go } = useNavigation();
  const { version } = useContext(RefreshContext);
  const service = params.get('target') === 'ota-b' ? 'ota-b' : 'ota-a';
  const page = positivePage(params.get('page'));
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState('');
  const [external, setExternal] = useState('');
  const valid = service === 'ota-a' ? validAId(external) : validBId(external);
  const state = useRead(JSON.stringify([service, page]), signal => ota.catalog(service, page, signal), version);
  const columns: Column<RemoteCatalogItem>[] = [
    { title: 'ID externo', render: row => <Link href={href('/ota', { target: service, page, external: String(row.id) })}><code>{row.id}</code></Link> },
    { title: 'Nombre', render: row => display(row.name ?? row.title) },
    { title: 'Estado en OTA', render: row => <Badge>{display(row.status ?? row.statusCode)}</Badge> },
    { title: 'Código externo de origen', render: row => display(row.externalCode) },
    { title: 'Actualizado (UTC)', render: row => timestamp(typeof row.updatedAt === 'string' ? row.updatedAt : null) },
  ];
  return <section className="sheet">
    <h2>Catálogos externos</h2>
    <p className="selection-instruction">Elegí el destino y abrí un identificador externo de la tabla para inspeccionar su contenido y calendario.</p>
    <div className="filters">
      <label>Destino<select value={service} onChange={event => go(href('/ota', { target: event.target.value }))}>
        <option value="ota-a">OTA A</option><option value="ota-b">OTA B</option>
      </select></label>
      <label>Buscar en la página actual<input type="search" value={search} onChange={event => setSearch(event.target.value)} /></label>
      <label>Estado en la página actual<input value={status} onChange={event => setStatus(event.target.value)} /></label>
    </div>
    <form className="filters" onSubmit={event => {
      event.preventDefault();
      if (valid) go(href('/ota', { target: service, external }));
    }}>
      <label>Abrir por ID externo<input value={external} onChange={event => setExternal(event.target.value.trim())} required
        aria-invalid={external.length > 0 && !valid} /></label>
      <button disabled={!valid}>Inspeccionar</button>
      {external && !valid && <span role="status">{service === 'ota-a' ? 'Ingresá un entero positivo de 64 bits.' : 'Ingresá un UUID válido.'}</span>}
    </form>
    <p className="muted">Los simuladores paginan sus catálogos. La búsqueda y el filtro de estado se aplican a los 25 registros de la página consultada. La relación con PMS se navega desde sus publicaciones registradas.</p>
    <Result state={state}>{read => <>
      <p>{read.data.total} registros en {service === 'ota-a' ? 'OTA A' : 'OTA B'} · Página {read.data.page}</p>
      <SourceLine read={read} />
      <Table label="Catálogo externo" rows={read.data.items.filter(row =>
        `${row.id} ${row.name ?? row.title ?? ''} ${row.externalCode ?? ''}`.toLowerCase().includes(search.toLowerCase()) &&
        (!status || String(row.status ?? row.statusCode).toLowerCase().includes(status.toLowerCase())))}
        columns={columns} rowKey={row => String(row.id)} inspect={row => ({ ...read, title: `Registro ${row.id}`, data: row })} />
      <NumberedPagination current={read.data.page} total={Math.ceil(read.data.total / read.data.pageSize)} label="Paginación de catálogo externo"
        href={number => href('/ota', { target: service, page: String(number) })} />
    </>}</Result>
  </section>;
}
