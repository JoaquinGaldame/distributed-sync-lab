import { useContext, type ReactNode } from 'react';
import { InspectContext, Notice } from '../../ui/evidence';
import { HttpError } from '../../api/http';
import { string, type ExperimentRun } from './model';

export function valueText(value: unknown): string {
  if (value == null || value === '') return 'Sin registrar';
  if (typeof value === 'boolean') return value ? 'Sí' : 'No';
  if (typeof value === 'object') return JSON.stringify(value, null, 2);
  return String(value);
}
export function utc(value: unknown): string {
  return string(value) ? string(value).replace(/\+00:00$/, 'Z') : 'Sin registrar';
}
export const source = (run: ExperimentRun, file: string) => run.origin.kind === 'api'
  ? `GET ${run.origin.endpoint}/files/${file}` : `${run.folder}/${file}`;

export function EvidenceButton({ run, file, data, location, children = 'Ver evidencia' }: {
  run: ExperimentRun; file: string; data: unknown; location?: string; children?: ReactNode;
}) {
  const inspect = useContext(InspectContext);
  return <button className="text-button" onClick={() => inspect({
    title: `${file}${location ? ` · ${location}` : ''}`, source: `${source(run, file)}${location ? ` · ${location}` : ''}`,
    observedAt: run.importedAt, timeLabel: run.origin.kind === 'local' ? 'Importado' : 'Consultado', data,
  })}>{children}</button>;
}

export function EvidenceTable({ label, headings, children, className = '' }: { label: string; headings: string[]; children: ReactNode; className?: string }) {
  return <div className={`table-wrap experiment-table ${className}`} role="region" tabIndex={0} aria-label={label}>
    <table aria-label={label}><thead><tr>{headings.map((heading, index) => <th scope="col" key={index}>{heading}</th>)}</tr></thead>
      <tbody>{children}</tbody></table>
  </div>;
}

export function AvailabilityError({ error, retry, previous = false }: { error: unknown; retry: () => void; previous?: boolean }) {
  const http = error instanceof HttpError ? error : undefined;
  const messages: Record<string, string> = {
    evidence_changed: 'El original cambió. Recargá la corrida y reiniciá la consulta.',
    experiment_cache_unavailable: 'No se puede acceder al almacenamiento derivado de evidencias.',
    experiment_index_failed: 'No se pudo preparar el índice de evidencia.',
    processing_limit_exceeded: 'Un registro o una respuesta supera el presupuesto configurado. Descargá el original para inspeccionarlo.',
    metrics_identity_unverified: 'Las métricas no pudieron vincularse con una identidad validada de corrida.',
    experiment_results_not_configured: 'La carpeta de resultados no está configurada en Academic PMS.',
    experiment_results_unavailable: 'Los resultados del laboratorio no están disponibles. La carpeta no existe o no se puede leer.',
    experiment_run_not_found: 'La carpeta de esta corrida ya no está disponible.',
    experiment_evidence_not_found: 'El archivo de evidencia solicitado ya no está disponible.',
    experiment_observation_context_changed: 'El contexto de evolución cambió o el servidor se reinició. Recargá Observaciones desde el inicio.',
    experiment_evidence_changed: 'El archivo cambió. Recargá la evidencia desde la primera página.',
    experiment_evidence_too_large: 'El archivo supera el límite de lectura configurado en el servidor.',
    experiment_traffic_limit: 'La consulta agrupada admite hasta 32 MiB, 50000 líneas y 65536 caracteres por línea. Descargá el archivo original para investigar evidencia mayor.',
    offline_preview: 'Vite está en modo sin conexión. Podés trabajar con carpetas importadas.',
    deployment_not_configured: 'Configurá LAB_CONSOLE_ORIGIN y reiniciá Vite para consultar el catálogo del laboratorio.',
    request_timeout: 'La consulta agotó el tiempo de espera.',
    network_error: 'No se recibió una respuesta completa de la API.',
    invalid_response: 'La API respondió, pero los datos recibidos no se pudieron interpretar.',
  };
  return <Notice title={previous ? 'No se pudo actualizar. Se conserva una lectura anterior.' : 'Datos no disponibles'} error>
    <p>{messages[http?.code ?? ''] ?? (http ? `La consulta falló con HTTP ${http.status}.` : error instanceof Error ? error.message : 'No se pudo consultar la evidencia.')}</p>
    {http && <p className="source-line">{http.source} · Intento: {utc(http.observedAt)}</p>}
    <button className="text-button" onClick={retry}>Reintentar</button>
  </Notice>;
}

