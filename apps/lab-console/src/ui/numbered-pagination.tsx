import type { FormEvent } from 'react';
import { Link, useNavigation } from '../app/navigation';
import { count } from './evidence';

function visiblePages(current: number, total: number) {
  if (total <= 7) return Array.from({ length: total }, (_, index) => index + 1);
  if (current <= 4) return [1, 2, 3, 4, 5, total];
  if (current >= total - 3) return [1, total - 4, total - 3, total - 2, total - 1, total];
  return [1, current - 1, current, current + 1, total];
}

export function NumberedPagination({ current, total, href, label, jump = false }: {
  current: number; total: number; href: (page: number) => string; label: string; jump?: boolean;
}) {
  const { go } = useNavigation();
  if (total < 2) return null;

  const pages = visiblePages(current, total);
  function jumpToPage(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const page = Number(new FormData(event.currentTarget).get('page'));
    if (Number.isInteger(page) && page >= 1 && page <= total) go(href(page));
  }

  return <nav aria-label={label} className="numbered-pagination">
    <div className="page-links">
      {current > 1
        ? <Link className="button secondary page-button" href={href(current - 1)} rel="prev">Anterior</Link>
        : <button type="button" className="secondary page-button" disabled>Anterior</button>}
      {pages.map((page, index) => <span className="page-item" key={page}>
        {index > 0 && page - pages[index - 1] > 1 && <span className="page-gap" aria-hidden="true">…</span>}
        <Link className={`button page-button${page === current ? '' : ' secondary'}`}
          href={href(page)} aria-current={page === current ? 'page' : undefined} aria-label={`Página ${count.format(page)}`}>
          {count.format(page)}
        </Link>
      </span>)}
      {current < total
        ? <Link className="button secondary page-button" href={href(current + 1)} rel="next">Siguiente</Link>
        : <button type="button" className="secondary page-button" disabled>Siguiente</button>}
    </div>
    {jump && <form className="page-jump" key={current} onSubmit={jumpToPage}>
      <label>Ir a la página<input name="page" type="number" min={1} max={total} step={1} defaultValue={current} required /></label>
      <button className="secondary" type="submit">Ir</button>
    </form>}
  </nav>;
}
