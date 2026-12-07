import type { Identifier, Read } from '../api/http';
import type { Operation } from '../api/pms';
import { Link, useNavigation } from '../app/navigation';
import { Badge, Copy, Details, InspectButton, Notice, Table, display, timestamp, type Column } from '../ui/evidence';
import { ViewSwitch } from '../ui/view-switch';

export const operationStatuses: Record<string, string> = {
  Requested: 'Solicitada', Succeeded: 'Exitosa', Failed: 'Fallida', OutcomeUnknown: 'Resultado desconocido',
};
export const operationCommands: Record<string, string> = { Publish: 'Publicar', Open: 'Abrir', Close: 'Cerrar', Remove: 'Retirar' };

export type OperationWithContext = Operation & {
  propertyId: string; channelId: Identifier; propertyName?: string; channelName?: string; channelCode?: string;
};

const operationColumns: Column<OperationWithContext>[] = [
  { title: 'Solicitada (UTC)', render: row => timestamp(row.requestedAt) },
  { title: 'Secuencia', render: row => <code>{row.sequence}</code> },
  { title: 'Operación', render: row => operationCommands[row.operation] ?? row.operation },
  { title: 'ID operación', render: row => <code>{row.operationId}</code> },
  { title: 'Estado de procesamiento', render: row => <Badge tone={row.status === 'Succeeded' ? 'good' : row.status === 'Requested' ? 'neutral' : 'attention'}>
    {operationStatuses[row.status] ?? row.status} ({row.status})
  </Badge> },
  { title: 'Estado observado reportado', render: row => display(row.observedState) },
  { title: 'ID externo del resultado', render: row => display(row.externalPropertyId) },
  { title: 'Código de resultado', render: row => display(row.resultCode) },
  { title: 'Mensaje de resultado', render: row => display(row.resultMessage) },
  { title: 'Finalizada (UTC)', render: row => timestamp(row.completedAt) },
];

export function PublicationOperationHistory({ rows, read, view, onViewChange, global = false }: {
  rows: OperationWithContext[]; read: Read<unknown>; global?: boolean;
  view: 'table' | 'timeline'; onViewChange: (view: 'table' | 'timeline') => void;
}) {
  const { href } = useNavigation();
  const columns: Column<OperationWithContext>[] = [...operationColumns];
  if (global) columns.unshift(
    { title: 'Alojamiento PMS', render: row => <Link href={href('/propiedades', { property: row.propertyId })}>{row.propertyName}<br /><code>{row.propertyId}</code></Link> },
    { title: 'Canal', render: row => <>{row.channelName}<br /><code>{row.channelCode}</code></> },
  );
  function navigation(row: OperationWithContext) {
    return <div className="filters">
      <Link href={href('/sincronizaciones', { property: row.propertyId, channel: String(row.channelId) })}>Historial de esta propiedad y canal</Link>
      <Link href={href('/publicaciones', { property: row.propertyId })}>Ver publicaciones</Link>
      {row.externalPropertyId && ['ota-a', 'ota-b'].includes(row.channelCode ?? '') &&
        <Link href={href('/ota', { property: row.propertyId, target: row.channelCode, external: row.externalPropertyId,
          operation: row.operationId })}>Inspeccionar ID histórico del resultado</Link>}
    </div>;
  }
  columns.push({ title: 'Navegación', render: navigation });
  return <>
    <ViewSwitch label="Representación del historial" value={view} onChange={onViewChange} options={[
      { value: 'table', label: 'Tabla' }, { value: 'timeline', label: 'Cronología' },
    ]} />
    {view === 'table' ? <Table label="Historial de operaciones de publicación" rows={rows} columns={columns} rowKey={row => row.operationId}
      inspect={row => ({ ...read, title: `Operación ${row.operationId}`, data: row })} /> :
      <div className="operation-timeline">
        {rows.length === 0 && <Notice title="Sin operaciones para estos filtros" />}
        {rows.map(row => <article className={`operation-entry operation-${row.status.toLowerCase()}`} key={row.operationId}>
          {global && <p><Link href={href('/propiedades', { property: row.propertyId })}>{row.propertyName}</Link> · {row.channelName} ({row.channelCode})</p>}
          <div className="section-toolbar"><h3>{operationCommands[row.operation] ?? row.operation} · Secuencia {row.sequence}</h3>
            <Badge tone={row.status === 'Succeeded' ? 'good' : row.status === 'Requested' ? 'neutral' : 'attention'}>
              {operationStatuses[row.status] ?? row.status} ({row.status})
            </Badge>
          </div>
          <ol className="operation-milestones">
            <li><strong>Solicitud registrada</strong><span>{timestamp(row.requestedAt)}</span></li>
            <li><strong>{row.completedAt ? 'Resultado registrado' : 'Finalización sin registrar'}</strong><span>{timestamp(row.completedAt)}</span></li>
          </ol>
          <Details items={[
            ['ID operación', <Copy value={row.operationId} />], ['Comando original', row.operation],
            ['Estado observado reportado', display(row.observedState)],
            ['ID externo del resultado', row.externalPropertyId ? <Copy value={row.externalPropertyId} /> : 'Sin registrar'],
            ['Código de resultado', display(row.resultCode)], ['Mensaje de resultado', display(row.resultMessage)],
          ]} />
          {global && <Details items={[
            ['ID PMS', <Copy value={row.propertyId} />], ['ID canal', String(row.channelId)],
          ]} />}
          {navigation(row)}
          <InspectButton value={{ ...read, data: row }} title={`Operación ${row.operationId}`} />
        </article>)}
      </div>}
  </>;
}
