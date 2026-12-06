import { useContext, useState, type FormEvent } from 'react';
import { pms } from '../api/pms';
import { Link, useNavigation } from '../app/navigation';
import { Notice, RefreshContext, Result, SourceLine, Table, count } from '../ui/evidence';
import { useRead } from '../ui/use-read';

export function PropertySelector({ destination, optional = false }: { destination: '/publicaciones' | '/sincronizaciones'; optional?: boolean }) {
  const { params, href } = useNavigation();
  const { version } = useContext(RefreshContext);
  const [input, setInput] = useState('');
  const [query, setQuery] = useState<{ search: string; page: number } | null>(null);
  const state = useRead(query ? JSON.stringify(query) : null,
    signal => pms.properties(query!.search, String(query!.page), '10', signal), version);
  function search(event: FormEvent) {
    event.preventDefault();
    if (input.trim()) setQuery({ search: input.trim(), page: 1 });
  }
  return <section className="sheet">
    <h2>{optional ? 'Filtrar por una propiedad PMS (opcional)' : 'Seleccionar propiedad PMS'}</h2>
    <form className="filters" onSubmit={search}>
      <label>Buscar por ID o nombre<input type="search" value={input} required
        onChange={event => setInput(event.target.value)} /></label>
      <button type="submit" disabled={!input.trim()}>Buscar</button>
    </form>
    {optional && <p className="muted">El listado global se muestra debajo. Podés buscar un alojamiento para abrir su consulta individual.</p>}
    {!optional && !params.get('property') && !query && <Notice title="Seleccioná la propiedad que publicaste">
      La consulta muestra las publicaciones u operaciones de una propiedad PMS. Ingresá su ID o nombre y seleccioná el resultado.
    </Notice>}
    <Result state={state}>{read => <>
      <SourceLine read={read} />
      <p>{count.format(read.data.totalItems)} propiedades encontradas · Página {read.data.page} de {read.data.totalPages || 1}</p>
      <Table label="Seleccionar propiedad" rows={read.data.items} rowKey={row => row.id} columns={[
        { title: 'Propiedad', render: row => row.name },
        { title: 'ID PMS', render: row => <code>{row.id}</code> },
        { title: 'Consulta', render: row => <Link className="button secondary" href={href(destination, { property: row.id })}>
          {destination === '/publicaciones' ? 'Ver publicaciones' : 'Ver operaciones'}
        </Link> },
      ]} />
      {read.data.totalPages > 1 && <nav className="pagination" aria-label="Resultados de búsqueda de propiedades">
        <button className="secondary" disabled={read.data.page <= 1}
          onClick={() => setQuery({ search: query!.search, page: read.data.page - 1 })}>Anterior</button>
        <button className="secondary" disabled={read.data.page >= read.data.totalPages}
          onClick={() => setQuery({ search: query!.search, page: read.data.page + 1 })}>Siguiente</button>
      </nav>}
    </>}</Result>
  </section>;
}
