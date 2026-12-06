import { useContext, useState } from 'react';
import { pms, type Channel } from '../api/pms';
import { Link, useNavigation } from '../app/navigation';
import { Badge, Heading, RefreshContext, Result, SourceLine, Table, type Column } from '../ui/evidence';
import { useRead } from '../ui/use-read';

export function Channels() {
  const { params, href } = useNavigation();
  const { version } = useContext(RefreshContext);
  const [search, setSearch] = useState('');
  const [enabled, setEnabled] = useState('');
  const state = useRead('channels', pms.channels, version);
  const property = params.get('property');
  const columns: Column<Channel>[] = [
    { title: 'ID canal', render: row => <code>{row.id}</code> },
    { title: 'Código', render: row => <code>{row.code}</code> },
    { title: 'Nombre', render: row => row.name },
    { title: 'Habilitación', render: row => <Badge tone={row.isEnabled ? 'good' : 'neutral'}>{row.isEnabled ? 'Habilitado' : 'Deshabilitado'}</Badge> },
    { title: 'Inspección', render: row => <>
      {property && <Link href={href('/sincronizaciones', { property, channel: String(row.id) })}>Operaciones de la propiedad activa</Link>}
      {['ota-a', 'ota-b'].includes(row.code) && <p><Link href={href('/ota', { property, target: row.code })}>Consultar destino</Link></p>}
    </> },
  ];
  return <>
    <Heading title="Canales registrados" description="Destinos configurados en el Academic PMS y su habilitación global." />
    <div className="filters">
      <label>Buscar canal<input type="search" value={search} onChange={event => setSearch(event.target.value)} /></label>
      <label>Habilitación<select value={enabled} onChange={event => setEnabled(event.target.value)}>
        <option value="">Todos</option><option value="true">Habilitados</option><option value="false">Deshabilitados</option>
      </select></label>
    </div>
    <Result state={state}>{read => <>
      <SourceLine read={read} />
      <Table label="Canales" rows={read.data.filter(row =>
        `${row.id} ${row.code} ${row.name}`.toLocaleLowerCase().includes(search.toLocaleLowerCase()) &&
        (!enabled || String(row.isEnabled) === enabled))} columns={columns} rowKey={row => String(row.id)}
        inspect={row => ({ ...read, title: `Canal ${row.code}`, data: row })} />
    </>}</Result>
  </>;
}
