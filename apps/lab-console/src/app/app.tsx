import { useCallback, useEffect, useRef, useState } from 'react';
import { pms } from '../api/pms';
import { Properties } from '../features/properties';
import { Observability, Overview } from '../features/overview';
import { Experiments } from '../features/experiments';
import { Synchronizations } from '../features/synchronizations';
import { OtaState } from '../features/ota-state';
import { Channels } from '../features/channels';
import { Publications } from '../features/publications';
import { Copy, InspectContext, ResetInspectContext, Notice, RefreshContext, SourceLine, type Evidence } from '../ui/evidence';
import { useRead } from '../ui/use-read';
import { Link, NavigationContext, target, type Navigation } from './navigation';
import { environment } from './deployment';

const routes = [
  { path: '/', title: 'Resumen', View: Overview },
  { path: '/propiedades', title: 'Propiedades PMS', View: Properties },
  { path: '/canales', title: 'Canales', View: Channels },
  { path: '/publicaciones', title: 'Publicaciones', View: Publications },
  { path: '/sincronizaciones', title: 'Sincronizaciones', View: Synchronizations },
  { path: '/ota', title: 'Estado en OTA', View: OtaState },
  { path: '/experimentos', title: 'Experimentos', View: Experiments },
  { path: '/observabilidad', title: 'Observabilidad', View: Observability },
];

function PropertyContext({ id, version }: { id: string; version: number }) {
  const state = useRead(id, signal => pms.property(id, signal), version);
  const property = state.kind === 'success' ? state.value.data : undefined;
  return <div className="property-context">
    <div><span className="context-label">Propiedad seleccionada</span>
      <Link href={target('/propiedades', { property: id })}>{property?.name ?? (state.kind === 'error' ? 'Nombre sin verificar' : 'Consultando nombre…')}</Link>
    </div>
    <span>ID PMS <Copy key={id} value={id} /></span>
    {property && <span className="version-label">Versión PMS {property.version}</span>}
  </div>;
}

export function App() {
  const [url, setUrl] = useState(() => window.location.pathname + window.location.search);
  const [version, setVersion] = useState(0);
  const [evidence, setEvidence] = useState<Evidence | null>(null);
  const detail = useRef<HTMLElement>(null);
  const rowButton = useRef<HTMLElement | null>(null);
  const toolbar = useRef<HTMLElement>(null);
  const resetInspect = useCallback((fallback?: HTMLElement | null) => {
    if (detail.current?.contains(document.activeElement)) fallback?.focus({ preventScroll: true });
    setEvidence(null);
    rowButton.current = null;
  }, []);
  useEffect(() => {
    const element = toolbar.current;
    if (!element) return;
    const update = () => element.closest<HTMLElement>('.workspace')?.style.setProperty('--lab-toolbar-height', `${element.getBoundingClientRect().height}px`);
    update();
    const observer = new ResizeObserver(update);
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  useEffect(() => {
    const onBack = () => {
      setUrl(window.location.pathname + window.location.search);
      setEvidence(null);
    };
    window.addEventListener('popstate', onBack);
    return () => window.removeEventListener('popstate', onBack);
  }, []);
  useEffect(() => { if (evidence) detail.current?.focus(); }, [evidence]);
  const [path, search = ''] = url.split('?');
  const params = new URLSearchParams(search);
  const active = params.get('property') ?? '';
  const current = routes.find(route => route.path === path);
  const View = current?.View;
  const navigation: Navigation = {
    path, params, href: target,
    go(href) {
      if (url === href) return;
      window.history.pushState(null, '', href);
      setEvidence(null);
      setUrl(href);
    },
  };
  function refresh() {
    setEvidence(null);
    setVersion(value => value + 1);
  }
  function inspect(value: Evidence) {
    rowButton.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    setEvidence(value);
  }
  function closeDetail() {
    setEvidence(null);
    (rowButton.current?.isConnected ? rowButton.current : document.getElementById('contenido'))?.focus();
  }
  return <NavigationContext.Provider value={navigation}>
    <RefreshContext.Provider value={{ version, refresh }}>
      <InspectContext.Provider value={inspect}>
      <ResetInspectContext.Provider value={resetInspect}>
        <a className="skip" href="#contenido">Ir al contenido</a>
        <div className="app-shell">
          <aside className="sidebar">
            <Link className="brand" href="/"><span className="brand-mark" aria-hidden="true">↔</span><span>Consola del<br />laboratorio</span></Link>
            <nav aria-label="Navegación principal">
              {routes.map(({ path: item, title }) => {
                const useProperty = active && ['/', '/canales', '/ota'].includes(item);
                return <Link key={item} href={target(item, useProperty ? { property: active } : {})}
                  aria-current={item === path ? 'page' : undefined}>{title}</Link>;
              })}
            </nav>
          </aside>
          <div className="workspace">
            <header className="toolbar" ref={toolbar}>
              {active ? <PropertyContext key={active} id={active} version={version} /> : <span className="context-label">Distributed Sync Lab</span>}
              <div className="deployment-context"><strong>{environment}</strong><span>{window.location.origin}</span></div>
              <button className="secondary" onClick={refresh}>Actualizar</button>
            </header>
            <div className={`content-grid${evidence ? ' with-inspector' : ''}`}>
              <main id="contenido" tabIndex={-1}>
                {View ? <View /> : <Notice title="Página inexistente"><Link href="/">Volver al resumen</Link></Notice>}
              </main>
              {evidence && <aside className="inspector" aria-labelledby="evidence-title" ref={detail} tabIndex={-1}
                onKeyDown={event => { if (event.key === 'Escape') closeDetail(); }}>
                <div className="inspector-heading">
                  <h2 id="evidence-title">{evidence.title}</h2>
                  <button className="secondary" onClick={closeDetail}>Cerrar</button>
                </div>
                <SourceLine read={evidence} timeLabel={evidence.timeLabel} />
                {Object.entries(evidence.data && typeof evidence.data === 'object' ? evidence.data : {})
                  .filter(([key, value]) => /^(id|eventId|operationId|propertyId|entityId|resourceId)$/i.test(key) && value != null)
                  .map(([key, value]) => <div className="evidence-id" key={key}><span>{key}</span><Copy value={String(value)} /></div>)}
                {'event' in (evidence.data && typeof evidence.data === 'object' ? evidence.data : {}) &&
                  <NestedEvent data={evidence.data} />}
                <pre>{JSON.stringify(evidence.data, null, 2)}</pre>
              </aside>}
            </div>
          </div>
        </div>
      </ResetInspectContext.Provider>
      </InspectContext.Provider>
    </RefreshContext.Provider>
  </NavigationContext.Provider>;
}

function NestedEvent({ data }: { data: unknown }) {
  const { event } = data as { event?: { eventId?: string; propertyId?: string } };
  return <>
    {event?.eventId && <div className="evidence-id"><span>ID evento</span><Copy value={event.eventId} /></div>}
    {event?.propertyId && <div className="evidence-id"><span>ID PMS</span><Copy value={event.propertyId} /></div>}
  </>;
}
