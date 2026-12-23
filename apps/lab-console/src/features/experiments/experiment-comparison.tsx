import { useEffect, useState } from 'react';
import { Badge, Notice } from '../../ui/evidence';
import { valueText, utc, EvidenceTable } from './evidence-ui';
import { conditions, conditionState, canonical, metricValue, metrics, type ExperimentRun, type Row } from './model';
const strategy = (run: ExperimentRun) => String(run.run.strategy || '').toUpperCase();

async function* values(run: ExperimentRun, collection: 'sample' | 'phases', signal: AbortSignal) {
  let cursor: string | undefined;
  do {
    const page = await run.access.collection(collection, { cursor, limit: 100, revision: run.revision }, signal);
    for (const { data } of page.items) {
      if (collection === 'sample') {
        if (![data.id, data.resourceId, data.rateId].every(value => typeof value === 'string' && value.length > 0)) throw new Error('Muestra incompleta.');
        yield canonical({ id: data.id, resourceId: data.resourceId, rateId: data.rateId });
      } else {
        if (!data.step || typeof data.step !== 'object' || !(data.step as Row).kind) throw new Error('Fase incompleta.');
        yield canonical(data.step);
      }
    }
    cursor = page.nextCursor ?? undefined;
  } while (cursor);
}
function useCollectionComparison(runs: ExperimentRun[]) {
  const [result, setResult] = useState<Record<string, string>>({});
  const key = runs.map(run => `${run.key}:${run.revision}:${run.importedAt}`).join('|');
  useEffect(() => {
    const abort = new AbortController(); setResult({});
    if (runs.length < 2) return () => abort.abort();
    for (const collection of ['sample', 'phases'] as const) void (async () => {
      const count = (run: ExperimentRun) => collection === 'sample' ? run.sampleCount : run.phaseCount;
      let state = 'Coincide';
      if (runs.some(run => !count(run))) state = 'Sin verificar';
      else if (new Set(runs.map(count)).size > 1) state = 'Difiere';
      else for (let i = 1; i < runs.length; i++) {
        const a = values(runs[0], collection, abort.signal); const b = values(runs[i], collection, abort.signal);
        for (;;) {
          const [left, right] = await Promise.all([a.next(), b.next()]);
          if (left.done !== right.done || left.value !== right.value) { state = 'Difiere'; break; }
          if (left.done) break;
        }
        if (state === 'Difiere') break;
      }
      if (!abort.signal.aborted) setResult(previous => ({ ...previous, [collection]: state }));
    })().catch(() => { if (!abort.signal.aborted) setResult(previous => ({ ...previous, [collection]: 'Sin verificar' })); });
    return () => abort.abort();
  }, [key]);
  return result;
}

export function Conditions({ runs }: { runs: ExperimentRun[] }) {
  const verified = useCollectionComparison(runs);
  const stateOf = (condition: typeof conditions[number]) => condition.collection ? verified[condition.collection] ?? "Verificando" : conditionState(condition, runs);
  const different = conditions.filter(condition => stateOf(condition) === 'Difiere');
  const unknown = conditions.filter(condition => ['Sin verificar', 'Verificando'].includes(stateOf(condition)));
  return <section className="sheet experiment-comparison" aria-labelledby="comparison-title">
    <h2 id="comparison-title">Condiciones de comparación</h2>
    {runs.length < 2 ? <Notice title="Seleccioná al menos dos corridas">Marcá Comparar en el registro para revisar condiciones y métricas lado a lado.</Notice> : <>
      <Notice title={different.length ? 'Condiciones diferentes: conservar como escenarios separados' : unknown.length ? 'Coinciden los valores disponibles; quedan condiciones sin verificar' : 'Las condiciones registradas coinciden'} error={different.length > 0}>
        {different.length ? `${different.map(item => item.label).join(', ')}. Las columnas conservan sus resultados individuales; no se calcula un promedio ni un ranking.` :
          'La comparación describe estas ejecuciones. No acredita variabilidad estadística ni igualdad de versiones de código sin registro.'}
        {unknown.length > 0 && <p>Sin verificar: {unknown.map(item => item.label).join(', ')}.</p>}
      </Notice>
      <EvidenceTable label="Condiciones por corrida" headings={['Condición y fuente', 'Correspondencia', ...runs.map(run => `${strategy(run)} · ${run.id}`)]}>
        {conditions.map(condition => {
          const state = stateOf(condition);
          return <tr key={condition.label}><th scope="row">{condition.label}<small>{condition.source}</small></th>
            <td><Badge tone={state === 'Difiere' ? 'attention' : state === 'Coincide' ? 'good' : 'neutral'}>{state}</Badge></td>
            {runs.map(run => {
              const value = condition.get(run);
              return <td key={run.key}>{typeof value === 'object' && value !== null ?
                <details><summary>{Array.isArray(value) ? `${value.length} registros` : 'Ver perfil'}</summary><pre>{valueText(value)}</pre></details> :
                <span className={condition.label.startsWith('SHA-256') ? 'experiment-hash' : undefined}>{value == null && condition.label === 'Versión de código' ? 'No registrada' : condition.collection ? `${valueText(value)} registros` : valueText(value)}</span>}</td>;
            })}</tr>;
        })}
      </EvidenceTable>
      <p className="muted">Una misma semilla no garantiza la misma muestra. Contrastá propiedad, recurso y tarifa. Los hashes corresponden a archivos de entrada, no al código ejecutado.</p>
      <MetricComparison runs={runs} />
    </>}
  </section>;
}

export function MetricComparison({ runs }: { runs: ExperimentRun[] }) {
  return <>
    <h3>Métricas exportadas</h3>
    {runs.map(run => <p className="source-line" key={run.key}>{run.id} · {run.origin.kind === 'api' ? 'API' : 'Local'} · {run.folder} · Lectura: {utc(run.importedAt)}</p>)}
    <p className="muted">Fuente: metrics.json de cada carpeta, con ID verificado contra run.json. Cero es un valor medido; Faltante indica evidencia insuficiente o no disponible.</p>
    <EvidenceTable label="Métricas por corrida" headings={['Métrica', 'Unidad y definición', ...runs.map(run => `${strategy(run)} · ${run.id}`)]}>
      {metrics.map(metric => <tr key={metric.key}>
        <th scope="row">{metric.label}<small>metrics.json · {metric.key}</small></th>
        <td>{metric.unit}<small>{metric.context}</small></td>
        {runs.map(run => <td className="experiment-number" key={run.key}>{metricValue(run, metric)}</td>)}
      </tr>)}
    </EvidenceTable>
    <p className="muted">Los intentos nativos de E2 y E3 tienen distinta unidad de conteo. La convergencia y la recuperación tienen la resolución y el costo del sondeo. Los duplicados describen el estado al corte.</p>
  </>;
}

