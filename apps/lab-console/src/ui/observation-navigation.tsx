import { Link, useNavigation } from '../app/navigation';

export function ObservationNavigation({ property }: { property: string }) {
  const { path, params, href } = useNavigation();
  return <nav className="observation-navigation" aria-label="Inspección de la propiedad">
    {[
      ['/publicaciones', 'Publicaciones', 'Intención e identidad externa en PMS'],
      ['/sincronizaciones', 'Sincronizaciones', 'Operaciones y resultados reportados'],
      ['/ota', 'Estado en OTA', 'Contenido y calendario del destino'],
    ].map(([route, title, description]) => <Link key={route}
      href={href(route, { property, channel: route === '/sincronizaciones' ? params.get('channel') : null })}
      aria-current={path === route ? 'page' : undefined}>
      <strong>{title}</strong><span>{description}</span>
    </Link>)}
  </nav>;
}

export function PublicationStateGuide() {
  return <div className="state-guide" aria-label="Significado de los estados">
    <p><strong>Deseado en PMS</strong><span>La intención de publicación registrada para el canal.</span></p>
    <p><strong>Procesamiento</strong><span>La situación de una operación solicitada.</span></p>
    <p><strong>Observado reportado</strong><span>El estado comunicado como resultado de esa operación, en su fecha de registro.</span></p>
  </div>;
}
