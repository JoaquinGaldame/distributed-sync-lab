import { useEffect, useId, useState } from 'react';
import { object, string, type Row } from './model';
import { phaseLabel, type ObservationState } from './observations-model';

export type ObservationFilters = { phase: string; propertyId: string; destination: string; state: ObservationState; changesOnly: boolean };
export const initialFilters: ObservationFilters = { phase: '', propertyId: '', destination: '', state: 'all', changesOnly: false };
export function ObservationFilterBar({ value, phases, sample, timeline, onApply, onClear }: {
  value: ObservationFilters; phases: Row[]; sample: string[]; timeline: boolean;
  onApply: (next: ObservationFilters) => void; onClear: () => void;
}) {
  const [draft, setDraft] = useState(value);
  const [error, setError] = useState('');
  const suggestions = useId();
  useEffect(() => { setDraft(value); setError(''); }, [value]);
  const matches = sample.filter(id => id.includes(draft.propertyId)).slice(0, 20);
  return <form className="observation-filters" onSubmit={event => {
    event.preventDefault();
    const id = draft.propertyId.trim();
    if (id && !sample.includes(id)) { setError('Aplicá un ID PMS completo de la muestra efectiva. La comparación es textual exacta.'); return; }
    if (timeline && !id) { setError('Seleccioná un alojamiento de la muestra para consultar su evolución.'); return; }
    setError(''); onApply({ ...draft, propertyId: id });
  }}>
    <div className="filters">
      <label>Fase<select value={draft.phase} onChange={e => setDraft({ ...draft, phase: e.target.value })}>
        <option value="">Todas las fases</option>{phases.map(p => <option key={String(p.index)} value={String(p.index)} title={string(object(p.step).kind)}>{phaseLabel(phases, p.index)} ({string(object(p.step).kind) || 'kind sin registrar'})</option>)}
      </select></label>
      <label className="observation-property-search">ID PMS del alojamiento<input type="text" inputMode="numeric" list={suggestions} value={draft.propertyId}
        aria-describedby={`${suggestions}-help`} onChange={e => setDraft({ ...draft, propertyId: e.target.value })} />
        <datalist id={suggestions}>{matches.map(id => <option key={id} value={id} />)}</datalist>
      </label>
      <label>Destino<select value={draft.destination} onChange={e => setDraft({ ...draft, destination: e.target.value })}>
        <option value="">Todos los destinos</option><option value="ota-a">OTA A</option><option value="ota-b">OTA B</option>
      </select></label>
      <label>Estado del destino<select value={draft.state} onChange={e => setDraft({ ...draft, state: e.target.value as ObservationState })}>
        <option value="all">Todos</option><option value="different">Solo discrepancias</option><option value="reading-error">Solo problemas de lectura</option><option value="matching">Solo coincidencias</option>
      </select></label>
      {timeline && <label className="experiment-check"><input type="checkbox" checked={draft.changesOnly} onChange={e => setDraft({ ...draft, changesOnly: e.target.checked })} />Solo cambios de estado</label>}
      <button className="secondary" type="submit">Aplicar filtros</button>
      <button className="text-button" type="button" onClick={onClear}>Limpiar filtros</button>
    </div>
    <p id={`${suggestions}-help`} className="muted">Buscá por parte del ID y aplicá el ID completo. Se sugieren hasta 20 alojamientos de la muestra histórica; no se consulta el PMS actual.</p>
    {error && <p role="alert" className="field-error">{error}</p>}
  </form>;
}
