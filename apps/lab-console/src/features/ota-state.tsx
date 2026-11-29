import { useContext, type ReactNode } from 'react';
import { ota, validAId, validBId, type ADay, type BDay, type RemotePage } from '../api/ota';
import { pms } from '../api/pms';
import { Link, useNavigation, type Params } from '../app/navigation';
import { DateFilters, dayCount, rangeError, type DateRange } from '../ui/dates';
import {
  Badge, Copy, Details, Heading, InspectButton, Notice, RefreshContext, Result, SourceLine, Table, display, timestamp, type Column,
} from '../ui/evidence';
import { useRead, type ReadState } from '../ui/use-read';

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
    </>;
  }}</Result>;
}

function Destination({ name, id, valid, children }: { name: string; id: string; valid: boolean; children: ReactNode }) {
  return <section className="sheet">
    <h2>{name}</h2>
    {!id ? <Notice title="Sin correspondencia externa registrada">El PMS no tiene un ID externo para este canal.</Notice> :
      !valid ? <Notice title="Referencia externa incompatible" error>Revisá el ID registrado para este destino. <Copy value={id} /></Notice> :
        children}
  </section>;
}

function positivePage(value: string | null) {
  return value && /^[1-9]\d{0,5}$/.test(value) ? value : '1';
}

function RemoteProperties({ property, format, aId, bId }: { property: string; format: View; aId: string; bId: string }) {
  const { params, href, go } = useNavigation();
  const { version } = useContext(RefreshContext);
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
  const aValid = validAId(aId);
  const bValid = validBId(bId);
  const aProperty = useRead(showA && aValid ? aId : null, signal => ota.aProperty(aId, signal), version);
  const bProperty = useRead(showB && bValid ? bId : null, signal => ota.bProperty(bId, signal), version);
  const units = useRead(aProperty.kind === 'success' ? JSON.stringify([aId, unitPage]) : null,
    signal => ota.aUnits(aId, unitPage, signal), version);
  const plans = useRead(aProperty.kind === 'success' && validAId(unit) ? JSON.stringify([aId, unit, planPage]) : null,
    signal => ota.aPlans(aId, unit, planPage, signal), version);
  const aCalendar = useRead(aProperty.kind === 'success' && validAId(unit) && validAId(plan) && days > 0
    ? JSON.stringify([aId, unit, plan, from, days]) : null,
  signal => ota.aCalendar(aId, unit, plan, from, days, signal), version);
  const bCalendar = useCalendarB(bProperty.kind === 'success' ? bId : '', range, days, version);
  function update(changes: Params) {
    go(href('/ota', { property, target: format, ...range, unit, plan, unitPage, planPage, ...changes }));
  }
  return <>
    <form className="filters" onSubmit={event => event.preventDefault()}>
      <label>Destino<select value={format} onChange={event => update({ target: event.target.value })}>
        <option value="ambas">OTA A y OTA B</option><option value="ota-a">OTA A</option><option value="ota-b">OTA B</option>
      </select></label>
    </form>
    <div className="destination-grid">
      {showA && <Destination name="OTA A" id={aId} valid={aValid}>
        <Copy value={aId} />
        <Result state={aProperty} notFound="OTA A no encontró ese ID">{read => <>
          <Details items={[
            ['Propiedad', read.data.name], ['Estado', read.data.status],
            ['ID moneda', read.data.currencyId], ['Actualizada', timestamp(read.data.updatedAt)],
          ]} />
          <SourceLine read={read} /><InspectButton value={read} title="Propiedad observada en OTA A" />
          <p className="muted">Selección manual de unidad y plan. La correspondencia secundaria con el PMS aún no está registrada.</p>
          <RemotePicker label="Unidad" current={unit} state={units} page={unitPage}
            choose={id => update({ unit: id, plan: null, planPage: null })} move={page => update({ unitPage: page })} />
          <RemotePicker label="Plan tarifario" current={plan} state={plans} page={planPage}
            choose={id => update({ plan: id })} move={page => update({ planPage: page })} />
        </>}</Result>
      </Destination>}
      {showB && <Destination name="OTA B" id={bId} valid={bValid}>
        <Copy value={bId} />
        <Result state={bProperty} notFound="OTA B no encontró ese ID">{read => <>
          <Details items={[
            ['Anuncio', read.data.title], ['Estado', read.data.statusCode],
            ['Moneda', read.data.currencyCode], ['Actualizado', timestamp(read.data.updatedAt)],
          ]} />
          <SourceLine read={read} /><InspectButton value={read} title="Anuncio observado en OTA B" />
        </>}</Result>
      </Destination>}
    </div>
    <section className="sheet">
      <h2>Calendario por destino</h2>
      <p className="muted">Lecturas independientes. Los importes de OTA B se muestran en unidades menores y con su origen de precio.</p>
      <DateFilters key={`${from}/${until}`} range={range} max={730} apply={update} />
      {problem && (from || until) && <Notice title="Rango inválido" error>{problem}</Notice>}
      {!from && !until && <Notice title="Elegí un intervalo de hasta 730 días" />}
      {days > 0 && <>
        {showA && aProperty.kind === 'success' &&
          <CalendarStatus name="OTA A" state={aCalendar} empty="Elegí unidad y plan para consultar OTA A" />}
        {showB && bProperty.kind === 'success' && <CalendarStatus name="OTA B" state={bCalendar} />}
        <CalendarTable reads={{ a: aCalendar, b: bCalendar }} />
      </>}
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

function CalendarTable({ reads }: { reads: RemoteDates }) {
  const a = reads.a.kind === 'success' ? reads.a.value.data : undefined;
  const b = reads.b.kind === 'success' ? reads.b.value.data : undefined;
  if (!a && !b) return null;
  const byDay = new Map<string, ObservedDay>();
  for (const day of a ?? []) byDay.set(day.date, { date: day.date, a: day });
  for (const day of b?.days ?? []) byDay.set(day.date, { ...byDay.get(day.date), date: day.date, b: day });
  const columns: Column<ObservedDay>[] = [{ title: 'Fecha', render: row => row.date }];
  if (a) columns.push(
    { title: 'Precio A', numeric: true, render: row => display(row.a?.price) },
    { title: 'Unidades A', numeric: true, render: row => display(row.a?.available_units) },
    { title: 'Estado A', render: row => row.a?.status ? <Badge>{row.a.status}</Badge> : 'Sin configurar' },
  );
  if (b) columns.push(
    { title: `Precio B (${b.currencyCode}, unid. menores)`, numeric: true, render: row => display(row.b?.amountMinor) },
    { title: 'Origen precio B', render: row => display(row.b?.priceSource) },
    { title: 'Estado B', render: row => <Badge>{row.b?.stateCode ?? 'Sin configurar'}</Badge> },
  );
  return <Table label="Calendario observado en los destinos" rows={[...byDay.values()].sort((left, right) => left.date.localeCompare(right.date))}
    columns={columns} rowKey={row => row.date} />;
}

export function OtaState() {
  const { params, href } = useNavigation();
  const { version } = useContext(RefreshContext);
  const id = params.get('property') ?? '';
  const requested = params.get('target');
  const format: View = requested === 'ota-a' || requested === 'ota-b' ? requested : 'ambas';
  const channels = useRead(id || null, pms.channels, version);
  const publications = useRead(id || null, signal => pms.publications(id, signal), version);
  return <>
    <Heading title="Estado en OTA" description="Consultá el estado que devuelve cada simulador para los IDs externos registrados en el PMS." />
    {!id ? <Notice title="Elegí una propiedad"><Link href={href('/propiedades')}>Buscar en el PMS</Link></Notice> :
      <Result state={channels}>{channelRead => <Result state={publications} notFound="Propiedad inexistente">{publicationRead => {
        const externalId = (code: string) => {
          const channel = channelRead.data.find(item => item.code === code);
          return channel ? publicationRead.data.find(item => String(item.channelId) === String(channel.id))?.externalPropertyId ?? '' : '';
        };
        return <>
          <SourceLine read={publicationRead} />
          <RemoteProperties property={id} format={format} aId={externalId('ota-a')} bId={externalId('ota-b')} />
        </>;
      }}</Result>}</Result>}
  </>;
}
