import { Badge } from '../../ui/evidence';
import { object, type Row } from './model';
import { isObservationTimestamp, targetState, type Change } from './observations-model';
import { utc, valueText } from './evidence-ui';

export function ObservationTime({ value }: { value: unknown }) {
  return <>{value === undefined ? 'Falta evidencia de hora' : value === null ? 'Hora sin determinar' : isObservationTimestamp(value) ? utc(value) :
    typeof value === 'string' ? `${value} (hora no interpretable)` : 'Hora no interpretable'}</>;
}
export function ExternalId({ value }: { value: unknown }) {
  return <>{value === undefined ? 'Falta evidencia' : value === null ? 'Sin ID externo registrado' : valueText(value)}</>;
}

export function FieldMatch({ value, issue }: { value: unknown; issue?: unknown }) {
  return <Badge tone={value === true ? 'good' : value === false ? 'attention' : 'neutral'}>
    {value === true ? 'Coincide' : value === false ? 'Difiere' : value === undefined ? 'Falta evidencia' : value === null ? issue != null ? 'Sin lectura' : 'No evaluado' : 'Valor no interpretable'}
  </Badge>;
}
export function RecordedBoolean({ value, nullText = 'No evaluado' }: { value: unknown; nullText?: string }) {
  return <>{value === true ? 'Sí' : value === false ? 'No' : value === null ? nullText : value === undefined ? 'Falta evidencia' : 'Valor no interpretable'}</>;
}
export function RecordedCount({ value }: { value: unknown }) {
  return <>{typeof value === 'number' && Number.isFinite(value) ? value : value === null ? 'Sin determinar' : value === undefined ? 'Falta evidencia' : 'Valor no interpretable'}</>;
}
export function TargetResult({ target }: { target: Row }) {
  const state = targetState(target);
  return <Badge tone={state === 'matching' ? 'good' : state === 'different' || state === 'reading-error' ? 'attention' : 'neutral'}>
    {state === 'matching' ? 'Coincide' : state === 'different' ? 'Difiere' : state === 'reading-error' ? 'Problema de lectura' : 'Sin determinar'}
  </Badge>;
}
export function PairCounts({ value }: { value: unknown }) {
  const c = object(value);
  return <><span>{String(c.matching ?? '?')}/{String(c.pairs ?? '?')} pares coincidentes</span>
    <small>{String(c.different ?? '?')} divergentes; {String(c.readingErrors ?? '?')} con problemas de lectura; {String(c.unknown ?? '?')} sin determinar</small></>;
}
const fieldNames: Record<string, string> = { lifecycle: 'Ciclo de vida', content: 'Ficha', price: 'Precio', availability: 'Disponibilidad', duplicates: 'Duplicados', issue: 'Lectura', matchesAll: 'Resultado del destino' };
export function ChangeLabel({ value, target }: { value: unknown; target: Row }) {
  const c = object(value) as Partial<Change>;
  const now = targetState(target);
  let label = c.kind === 'unchanged' ? 'Sin cambios' : c.kind === 'phase-start' ? 'Inicio de fase; nueva referencia' :
    c.kind === 'baseline' ? 'Sin antecedente utilizable; inicio o hueco de evidencia' : c.kind === 'uncertain' ? 'Orden temporal sin verificar; no se compara' :
    c.previousState === 'reading-error' && target.issue === null ? 'Problema de lectura resuelto en el registro' :
    c.previousState === 'unknown' && now === 'reading-error' ? 'Problema de lectura; antecedente sin determinar' :
    c.previousState !== 'reading-error' && now === 'reading-error' ? 'Aparece un problema de lectura' :
    c.previousState === 'matching' && now === 'different' ? 'Coincidencia a divergencia' :
    c.previousState === 'different' && now === 'matching' ? 'Divergencia a coincidencia' : 'Cambian los campos registrados';
  if (!c.kind) label = 'Contexto anterior no disponible';
  return <><span>{label}</span>{c.previousLine != null && <small>Antecedente: L{c.previousLine}</small>}
    {!!c.fields?.length && <small>{c.fields.map(f => fieldNames[f] || f).join(', ')}</small>}</>;
}
