import { useEffect, useId, useState } from 'react';
import { eventDescription, eventDescriptions, trafficDefaults, type TrafficFilters, type TrafficPage } from './traffic-model';

export function TrafficFilterBar({ value, page, rules, onApply }: {
  value: TrafficFilters; page?: TrafficPage; rules: string[]; onApply: (filters: TrafficFilters) => void;
}) {
  const [draft, setDraft] = useState(value); const [error, setError] = useState(''); const id = useId();
  useEffect(() => { setDraft(value); setError(''); }, [value]);
  const set = (key: keyof TrafficFilters, next: string | boolean) => setDraft(old => ({ ...old, [key]: next }));
  return <form className="traffic-filters" onSubmit={event => {
    event.preventDefault();
    if (draft.status && !/^(?:[1-5]\d{2}|[1-5]xx)$/.test(draft.status)) { setError('Ingresá un código de 100 a 599 o una familia como 4xx.'); return; }
    setError(''); onApply({ ...draft, requestId: draft.requestId.trim() });
  }}>
    <div className="filters">
      <label>Request ID exacto<input value={draft.requestId} maxLength={256} onChange={e => set('requestId', e.target.value)} /></label>
      <label>Destino<select value={draft.destination} onChange={e => set('destination', e.target.value)}><option value="">Todos</option><option value="ota-a">OTA A</option><option value="ota-b">OTA B</option></select></label>
      <label className="traffic-path-filter">Endpoint contiene<input value={draft.path} maxLength={8192} placeholder="/availability" onChange={e => set('path', e.target.value)} /></label>
      <button type="submit">Aplicar filtros</button><button type="button" className="secondary" onClick={() => { setDraft(trafficDefaults); setError(''); onApply({ ...trafficDefaults }); }}>Limpiar filtros</button>
    </div>
    <details className="remote-section"><summary>Filtros avanzados{[draft.method, draft.status, draft.event, draft.faultId, draft.faultsOnly, draft.appliedOnly, draft.errorsOnly, draft.incompleteOnly].filter(Boolean).length ? ' · con condiciones seleccionadas' : ''}</summary>
      <div className="filters">
        <label>Método HTTP<input list={`${id}-methods`} maxLength={64} value={draft.method} onChange={e => set('method', e.target.value)} placeholder="Todos" /></label>
        <datalist id={`${id}-methods`}>{(page?.methods ?? []).map(method => <option key={method} value={method} />)}</datalist>
        <label>Código o familia HTTP<input list={`${id}-statuses`} value={draft.status} maxLength={3} onChange={e => set('status', e.target.value)} placeholder="Todos" /></label>
        <datalist id={`${id}-statuses`}>{['200', '201', '404', '409', '429', '503', '2xx', '3xx', '4xx', '5xx'].map(status => <option key={status} value={status} />)}</datalist>
        <label>Tipo de evento<input list={`${id}-events`} value={draft.event} maxLength={256} onChange={e => set('event', e.target.value)} placeholder="Todos" /></label>
        <datalist id={`${id}-events`}>{[...new Set([...Object.keys(eventDescriptions), ...(page?.events ?? [])])].slice(0, 200).map(event => <option key={event} value={event}>{eventDescription(event)}</option>)}</datalist>
        <label>Regla exacta<input list={`${id}-rules`} value={draft.faultId} maxLength={256} onChange={e => set('faultId', e.target.value)} placeholder="Todas" /></label>
        <datalist id={`${id}-rules`}>{[...new Set([...rules, ...(page?.faultIds ?? [])])].filter(Boolean).slice(0, 200).map(rule => <option key={rule} value={rule} />)}</datalist>
      </div>
      <div className="filters">
        {([['errorsOnly', 'Solo errores HTTP (4xx y 5xx)'], ['faultsOnly', 'Solo asociados a reglas'],
          ['appliedOnly', 'Solo aplicaciones acreditadas por evidencia'], ['incompleteOnly', 'Solo secuencias incompletas identificables']] as const).map(([key, label]) =>
          <label className="experiment-check" key={key}><input type="checkbox" checked={draft[key]} onChange={e => set(key, e.target.checked)} />{label}</label>)}
      </div>
      <p className="muted">Para errores de transporte o cancelaciones, elegí transport_error o cancelled. Se sugieren hasta 200 valores; podés escribir cualquier método, evento o regla registrados. Aplicá los filtros para consultar.</p>
    </details>
    {error && <p className="field-error" role="alert">{error}</p>}
  </form>;
}
