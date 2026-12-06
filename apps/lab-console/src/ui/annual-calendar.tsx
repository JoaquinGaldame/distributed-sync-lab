import { useId, useState, type KeyboardEvent, type ReactNode } from 'react';
import { Details, Notice, type Column } from './evidence';
import { rangeError, type DateRange } from './dates';
import { ViewSwitch } from './view-switch';

type CalendarTone = 'available' | 'unavailable' | 'reserved' | 'unknown' | 'missing' | 'unqueried' | 'outside';
export type CalendarMark = { tone: CalendarTone; label: string };
export type CalendarLayer<T> = {
  id: string; label: string; loaded: boolean; mark: (row: T) => CalendarMark | undefined;
};

const legend: Record<CalendarTone, string> = {
  available: 'Disponible / abierto', unavailable: 'Cerrado / no disponible', reserved: 'Reservado',
  unknown: 'Sin observación / configuración', missing: 'Sin registro devuelto',
  unqueried: 'Sin lectura exitosa', outside: 'Fuera del intervalo',
};
const states: Record<string, CalendarMark> = {
  available: { tone: 'available', label: 'Disponible (available)' },
  unavailable: { tone: 'unavailable', label: 'No disponible (unavailable)' },
  unobserved: { tone: 'unknown', label: 'Sin observación (unobserved)' },
  AVAILABLE: { tone: 'available', label: 'Disponible (AVAILABLE)' },
  CLOSED: { tone: 'unavailable', label: 'Cerrado (CLOSED)' },
  RESERVED: { tone: 'reserved', label: 'Reservado (RESERVED)' },
  OPEN: { tone: 'available', label: 'Abierto (OPEN)' },
  BLOCKED: { tone: 'unavailable', label: 'Bloqueado (BLOCKED)' },
  BOOKED: { tone: 'reserved', label: 'Reservado (BOOKED)' },
  UNCONFIGURED: { tone: 'unknown', label: 'Sin configuración (UNCONFIGURED)' },
};

export function availabilityMark(code: string | null | undefined): CalendarMark {
  return code ? states[code] ?? { tone: 'unknown', label: code } : { tone: 'unknown', label: 'Sin estado reportado' };
}

const monthFormat = new Intl.DateTimeFormat('es-AR', { month: 'long', timeZone: 'UTC' });
const dateFormat = new Intl.DateTimeFormat('es-AR', { dateStyle: 'full', timeZone: 'UTC' });
const weekdayNames = ['Lunes', 'Martes', 'Miércoles', 'Jueves', 'Viernes', 'Sábado', 'Domingo'];
const weekdayShort = ['Lu', 'Ma', 'Mi', 'Ju', 'Vi', 'Sá', 'Do'];

function isoDate(year: number, month: number, day: number) {
  return `${String(year).padStart(4, '0')}-${String(month + 1).padStart(2, '0')}-${String(day).padStart(2, '0')}`;
}

function monthWeeks(year: number, month: number): (string | null)[][] {
  const first = new Date(`${isoDate(year, month, 1)}T00:00:00Z`);
  const next = new Date(`${isoDate(month === 11 ? year + 1 : year, month === 11 ? 0 : month + 1, 1)}T00:00:00Z`);
  const offset = (first.getUTCDay() + 6) % 7;
  const count = Math.round((+next - +first) / 86400000);
  return Array.from({ length: 6 }, (_, week) => Array.from({ length: 7 }, (_, weekday) => {
    const day = week * 7 + weekday - offset + 1;
    return day >= 1 && day <= count ? isoDate(year, month, day) : null;
  }));
}

export function CalendarDisplay<T extends { date: string }>({ label, rows, columns, range, layers, queryYear, children }: {
  label: string; rows: T[]; columns: Column<T>[]; range: DateRange; layers: CalendarLayer<T>[];
  queryYear: (range: DateRange) => void; children: ReactNode;
}) {
  const [view, setView] = useState<'list' | 'annual'>('annual');
  const fromYear = Number(range.from.slice(0, 4));
  const anchor = Number.isInteger(fromYear) && fromYear >= 1 && fromYear <= 9998 ? fromYear : new Date().getUTCFullYear();
  const [navigation, setNavigation] = useState({ anchor, year: anchor });
  const year = navigation.anchor === anchor ? navigation.year : anchor;
  const [selected, setSelected] = useState('');
  const [focusMonth, setFocusMonth] = useState<number | null>(null);
  const [source, setSource] = useState('all');
  const detailId = useId();
  const byDate = new Map<string, T>(rows.map(row => [row.date, row]));
  const validRange = !rangeError(range);
  const visibleLayers = source === 'all' ? layers : layers.filter(layer => layer.id === source);
  const activeLayers = visibleLayers.length ? visibleLayers : layers;
  const selectedDate = selected.startsWith(`${String(year).padStart(4, '0')}-`) ? selected : '';
  const selectedRow = byDate.get(selectedDate);
  const visibleMonths = focusMonth === null ? Array.from({ length: 12 }, (_, month) => month) : [focusMonth];

  function mark(date: string, layer: CalendarLayer<T>): CalendarMark {
    if (validRange && (date < range.from || date >= range.until)) return { tone: 'outside', label: legend.outside };
    if (!validRange || !layer.loaded) return { tone: 'unqueried', label: legend.unqueried };
    const row = byDate.get(date);
    return (row && layer.mark(row)) || { tone: 'missing', label: legend.missing };
  }

  function changeYear(value: number) {
    if (Number.isInteger(value) && value >= 1 && value <= 9998) {
      setNavigation({ anchor, year: value });
      setSelected('');
    }
  }

  function moveFocus(event: KeyboardEvent<HTMLButtonElement>, date: string) {
    const steps: Record<string, number> = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7 };
    const step = steps[event.key];
    if (step === undefined) return;
    event.preventDefault();
    const next = new Date(`${date}T00:00:00Z`);
    next.setUTCDate(next.getUTCDate() + step);
    const target = next.toISOString().slice(0, 10);
    event.currentTarget.closest('.annual-calendar')?.querySelector<HTMLButtonElement>(`button[data-date="${target}"]`)?.focus();
  }

  function selectDate(date: string) {
    setSelected(date);
    document.getElementById(detailId)?.scrollIntoView({ block: 'nearest' });
  }

  function returnToDay() {
    const calendar = document.getElementById(detailId)?.parentElement;
    calendar?.querySelector<HTMLButtonElement>(`button[data-date="${selectedDate}"]`)?.focus();
  }

  return <div className="calendar-display">
    <div className="section-toolbar">
      <ViewSwitch label="Vista del calendario" value={view} onChange={setView} options={[
        { value: 'list', label: 'Lista' }, { value: 'annual', label: 'Calendario anual' },
      ]} />
      <p className="calendar-coverage">{validRange
        ? <>Lectura del <strong>{range.from}</strong> al <strong>{range.until}</strong> (fin exclusivo)</>
        : 'Consultá un intervalo o un año para ver sus datos.'}</p>
    </div>
    {view === 'list' ? children : <>
      <div className="year-toolbar">
        <div className="year-navigation">
          <button className="secondary" aria-label="Año anterior" disabled={year <= 1} onClick={() => changeYear(year - 1)}>‹</button>
          <strong aria-live="polite">{year}</strong>
          <button className="secondary" aria-label="Año siguiente" disabled={year >= 9998} onClick={() => changeYear(year + 1)}>›</button>
        </div>
        <form className="filters" key={year} onSubmit={event => {
          event.preventDefault();
          changeYear(Number(new FormData(event.currentTarget).get('year')));
        }}>
          <label>Ir al año<input name="year" type="number" min="1" max="9998" defaultValue={year} required /></label>
          <button className="secondary" type="submit">Ir</button>
        </form>
        {layers.length > 1 && <label>Fuente<select value={source} onChange={event => setSource(event.target.value)}>
          <option value="all">Comparar OTA A y OTA B</option>
          {layers.map(layer => <option key={layer.id} value={layer.id}>{layer.label}</option>)}
        </select></label>}
        <button onClick={() => queryYear({ from: isoDate(year, 0, 1), until: isoDate(year + 1, 0, 1) })}>Consultar año {year}</button>
        {focusMonth !== null && <button className="secondary" onClick={() => setFocusMonth(null)}>Ver los doce meses</button>}
      </div>
      <ul className="calendar-legend" aria-label="Leyenda del calendario">{Object.entries(legend).map(([tone, text]) =>
        <li key={tone}><span className={`calendar-swatch tone-${tone}`} aria-hidden="true" />{text}</li>)}</ul>
      <p className="calendar-help">Seleccioná un día para consultar su detalle. El nombre del mes permite ampliarlo. Las flechas del teclado recorren los días.</p>
      {activeLayers.length > 1 && <p className="calendar-help">Cada día muestra dos franjas, en orden {activeLayers.map(layer => layer.label).join(' y ')}. Cada franja conserva el estado de su fuente.</p>}
      <div className={`calendar-workspace${selectedDate ? ' has-day-detail' : ''}`}>
        <div className={`annual-calendar${focusMonth !== null ? ' expanded-month' : ''}`} role="group" aria-label={`${label}, año ${year}`}>
          {visibleMonths.map(month => {
            const first = new Date(`${isoDate(year, month, 1)}T00:00:00Z`);
            return <section className="calendar-month" key={month}>
              <h3><button className="month-title" onClick={() => setFocusMonth(focusMonth === month ? null : month)}
                aria-expanded={focusMonth === month} aria-label={`Ampliar o reducir ${monthFormat.format(first)} de ${year}`}>
                {monthFormat.format(first)} <span>{year}</span>
              </button></h3>
              <table className="month-table" aria-label={`${monthFormat.format(first)} ${year}`}>
                <thead><tr>{weekdayShort.map((day, index) => <th scope="col" key={day}><abbr title={weekdayNames[index]}>{day}</abbr></th>)}</tr></thead>
                <tbody>{monthWeeks(year, month).map((week, index) => <tr key={index}>{week.map((date, weekday) => {
                  if (!date) return <td key={weekday} className="empty-day" />;
                  const marks = activeLayers.map(layer => ({ layer, value: mark(date, layer) }));
                  const description = marks.map(({ layer, value }) => `${layer.label}, ${value.label}`).join('. ');
                  return <td key={weekday}>
                    <button type="button" data-date={date}
                      className={`calendar-day ${marks.length === 1 ? `tone-${marks[0].value.tone}` : 'comparison-day'}`}
                      aria-pressed={selectedDate === date} aria-controls={detailId}
                      aria-label={`${dateFormat.format(new Date(`${date}T00:00:00Z`))}. ${description}`} title={description}
                      onKeyDown={event => moveFocus(event, date)} onClick={() => selectDate(date)}>
                      <span className="day-number">{Number(date.slice(8))}</span>
                      {marks.length > 1 && <span className="day-stripes" aria-hidden="true">{marks.map(({ layer, value }) =>
                        <span key={layer.id} className={`day-stripe tone-${value.tone}`}>{layer.id}</span>)}</span>}
                    </button>
                  </td>;
                })}</tr>)}</tbody>
              </table>
            </section>;
          })}
        </div>
        <aside id={detailId} className="calendar-day-detail" aria-label="Detalle del día" aria-live="polite">
          {selectedDate ? <>
            <div className="section-toolbar"><h3>{dateFormat.format(new Date(`${selectedDate}T00:00:00Z`))}</h3>
              <button className="text-button" onClick={() => setSelected('')}>Cerrar detalle</button></div>
            <Details items={layers.map((layer): [string, ReactNode] => [layer.label, mark(selectedDate, layer).label])} />
            {selectedRow ? <Details items={columns.map((column): [string, ReactNode] => [column.title, column.render(selectedRow)])} /> :
              <Notice title="Sin valores registrados para mostrar">Revisá el intervalo consultado y el estado de lectura de cada fuente.</Notice>}
            <button className="secondary" onClick={returnToDay}>Volver al día seleccionado</button>
          </> : <div className="calendar-detail-placeholder">
            <h3>Detalle del día</h3>
            <p>Seleccioná una fecha del calendario.</p>
            <p>Aquí se muestran el estado, los precios y las restricciones que devuelve cada fuente.</p>
          </div>}
        </aside>
      </div>
    </>}
  </div>;
}
