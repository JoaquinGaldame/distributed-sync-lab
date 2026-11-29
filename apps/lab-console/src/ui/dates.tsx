import { useState, type FormEvent } from 'react';

export type DateRange = { from: string; until: string };
const dayMs = 86400000;

function dayValue(value: string) {
  const instant = new Date(`${value}T00:00:00Z`);
  return /^\d{4}-\d{2}-\d{2}$/.test(value) && !Number.isNaN(+instant) &&
    instant.toISOString().slice(0, 10) === value ? +instant : Number.NaN;
}

export function dayCount({ from, until }: DateRange) {
  return (dayValue(until) - dayValue(from)) / dayMs;
}

export function rangeError(range: DateRange, optional = false, max?: number) {
  if (!range.from && !range.until) return optional ? '' : 'Indicá ambas fechas.';
  const days = dayCount(range);
  if (!Number.isInteger(days) || days < 1) return 'Indicá dos fechas válidas. Hasta debe ser posterior a Desde.';
  if (max && days > max) return `El rango admite hasta ${max} días.`;
  return '';
}

export function DateFilters({ range, optional = false, max, apply }: {
  range: DateRange; optional?: boolean; max?: number; apply: (range: DateRange) => void;
}) {
  const [draft, setDraft] = useState(range);
  const [error, setError] = useState('');
  function submit(event: FormEvent) {
    event.preventDefault();
    const problem = rangeError(draft, optional, max);
    setError(problem);
    if (!problem) apply(draft);
  }
  return <form className="filter-block" onSubmit={submit}>
    <div className="filters">
      <label>Desde<input type="date" value={draft.from} onChange={event => setDraft({ ...draft, from: event.target.value })} /></label>
      <label>Hasta (exclusivo)<input type="date" value={draft.until} onChange={event => setDraft({ ...draft, until: event.target.value })} /></label>
      <button type="submit">Consultar</button>
      {optional && (range.from || range.until || draft.from || draft.until) &&
        <button type="button" className="secondary" onClick={() => { setDraft({ from: '', until: '' }); setError(''); apply({ from: '', until: '' }); }}>Quitar fechas</button>}
    </div>
    {error && <p className="field-error" role="alert">{error}</p>}
  </form>;
}
