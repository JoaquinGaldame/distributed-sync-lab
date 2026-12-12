import { createContext, useContext, useState, type ReactNode } from 'react';
import { HttpError, type Read } from '../api/http';
import { Link } from '../app/navigation';
import type { Page } from '../api/pms';
import type { ReadState } from './use-read';

export type Evidence = { title: string; source: string; observedAt: string; data: unknown; timeLabel?: string };
export const InspectContext = createContext<(value: Evidence) => void>(() => {});
export const ResetInspectContext = createContext<(fallback?: HTMLElement | null) => void>(() => {});
export const RefreshContext = createContext({ version: 0, refresh: () => {} });

const utcFormat = new Intl.DateTimeFormat('es-AR', { dateStyle: 'short', timeStyle: 'medium', timeZone: 'UTC' });
export const count = new Intl.NumberFormat('es-AR');
export function timestamp(value: string | null | undefined) {
  if (!value) return 'Sin registrar';
  const instant = new Date(value);
  return Number.isNaN(+instant) ? value : `${utcFormat.format(instant)} UTC`;
}
export const display = (value: unknown) => value == null || value === '' ? 'Sin registrar' :
  typeof value === 'boolean' ? (value ? 'Sí' : 'No') : String(value);

export function Badge({ children, tone = 'neutral' }: { children: ReactNode; tone?: 'neutral' | 'good' | 'attention' }) {
  return <span className={`badge ${tone}`}>{children}</span>;
}

export function Notice({ title, children, error = false }: { title: string; children?: ReactNode; error?: boolean }) {
  return <div className={`notice${error ? ' notice-error' : ''}`} role={error ? 'alert' : 'status'}>
    <strong>{title}</strong>{children && <div>{children}</div>}
  </div>;
}

export function SourceLine({ read, timeLabel }: { read: Pick<Read<unknown>, 'source' | 'observedAt'>; timeLabel?: string }) {
  return <p className="source-line"><code>{read.source}</code><span>{timeLabel ?? (read instanceof HttpError ? 'Intento' : 'Consultado')} {timestamp(read.observedAt)}</span></p>;
}

export function Result<T>({ state, children, empty, notFound }: {
  state: ReadState<T>; children: (read: Read<T>) => ReactNode; empty?: string; notFound?: string;
}) {
  const { refresh } = useContext(RefreshContext);
  if (state.kind === 'idle') return empty ? <Notice title={empty} /> : null;
  if (state.kind === 'loading') return <Notice title="Consultando datos…" />;
  if (state.kind === 'error') {
    const error = state.error;
    const withSource = (notice: ReactNode) => <>{notice}{error instanceof HttpError && <SourceLine read={error} />}</>;
    if (error instanceof HttpError && error.code === 'offline_preview') {
      return <Notice title="Vista local sin conexión">Esta vista necesita las APIs del laboratorio para mostrar datos.</Notice>;
    }
    if (error instanceof HttpError && error.code === 'local_pms_only') {
      return <Notice title="OTA sin configurar en el modo local">Usá el perfil de Compose para consultar los simuladores.</Notice>;
    }
    if (error instanceof HttpError && error.code === 'deployment_not_configured') {
      return withSource(<Notice title="Despliegue sin configurar" error>
        Configurá LAB_CONSOLE_ORIGIN con el origen de la consola Compose y reiniciá Vite. PMS y ambas OTA deben usar ese mismo despliegue.
      </Notice>);
    }
    if (error instanceof HttpError && error.code === 'availability_not_configured') {
      return withSource(<Notice title="Intervalo sin configuración">{error.message}</Notice>);
    }
    if (error instanceof HttpError && error.status === 404) {
      return withSource(<Notice title={notFound ?? 'Recurso inexistente'}>{error.message}</Notice>);
    }
    if (error instanceof HttpError && error.status === 400) {
      return withSource(<Notice title="La API rechazó los filtros" error>{error.message}</Notice>);
    }
    const unavailable = error instanceof HttpError && (error.status === 0 || error.status >= 500);
    return withSource(<Notice title={unavailable ? 'API sin respuesta de datos' : 'No se pudo leer la respuesta'} error>
      {unavailable ? 'Comprobá el servicio del laboratorio y volvé a consultar.' : (error as Error).message}
      {' '}<button className="text-button" onClick={refresh}>Reintentar</button>
    </Notice>);
  }
  return state.kind === 'success' ? <>{children(state.value)}</> : null;
}

export type Column<T> = { title: string; render: (row: T) => ReactNode; numeric?: boolean };

export function Table<T>({ label, rows, columns, rowKey, inspect }: {
  label: string; rows: T[]; columns: Column<T>[]; rowKey: (row: T) => string;
  inspect?: (row: T) => Evidence;
}) {
  const show = useContext(InspectContext);
  if (rows.length === 0) return <Notice title="Sin registros para esta consulta">Podés cambiar los filtros o actualizar.</Notice>;
  return <div className="table-wrap" tabIndex={0} role="region" aria-label={label}>
    <table aria-label={label}>
      <thead><tr>{columns.map(column => <th key={column.title} scope="col" className={column.numeric ? 'numeric' : undefined}>{column.title}</th>)}
        {inspect && <th scope="col"><span className="visually-hidden">Detalle</span></th>}</tr></thead>
      <tbody>{rows.map(row => <tr key={rowKey(row)}>{columns.map(column =>
        <td key={column.title} className={column.numeric ? 'numeric' : undefined}>{column.render(row)}</td>)}
        {inspect && <td><button className="text-button" onClick={() => show(inspect(row))} aria-label={`Ver detalle ${rowKey(row)}`}>Detalle</button></td>}
      </tr>)}</tbody>
    </table>
  </div>;
}

export function Pager({ page, current, href }: { page: Page<unknown>; current: string; href: (cursor: string) => string }) {
  if (!current && !page.hasMore) return null;
  return <nav className="pagination" aria-label="Paginación">
    {current && <Link href={href('')}>Primera página</Link>}
    {page.hasMore && page.nextAfter !== null && <Link className="button secondary" href={href(String(page.nextAfter))}>Página siguiente</Link>}
  </nav>;
}

export function InspectButton({ value, title, children = 'Ver detalle' }: { value: Read<unknown>; title: string; children?: ReactNode }) {
  const show = useContext(InspectContext);
  return <button className="text-button" onClick={() => show({ ...value, title })}>{children}</button>;
}

export function Copy({ value }: { value: string }) {
  const [feedback, setFeedback] = useState('');
  return <span className="copy"><code>{value}</code><button className="text-button" aria-label={`Copiar ${value}`} onClick={async () => {
    try {
      await navigator.clipboard.writeText(value);
      setFeedback('Copiado');
    } catch {
      setFeedback('Seleccioná el texto para copiarlo');
    }
  }}>Copiar</button><span role="status">{feedback}</span></span>;
}

export function Details({ items }: { items: [string, ReactNode][] }) {
  return <dl className="details">{items.map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>;
}

export function Heading({ title, description, children }: { title: string; description?: string; children?: ReactNode }) {
  return <div className="heading"><div><h1>{title}</h1>{description && <p>{description}</p>}</div>{children}</div>;
}
