import { useContext, useState } from 'react';
import { pms, type Channel } from '../api/pms';
import { ota } from '../api/ota';
import { HttpError, read, record, type Source } from '../api/http';
import { Link, useNavigation } from '../app/navigation';
import {
  Badge, Details, Heading, InspectButton, Notice, RefreshContext, Result, SourceLine, count, timestamp,
} from '../ui/evidence';
import { useRead } from '../ui/use-read';
import { PropertySearch } from './properties';
import { PropertyPublications } from './publications';

export function Overview() {
  const { params, href } = useNavigation();
  const { version } = useContext(RefreshContext);
  const scenario = useRead('pms-v1', pms.scenario, version);
  const catalog = useRead('catalog-total', signal => pms.properties('', '1', '10', signal), version);
  const channels = useRead('channels', pms.channels, version);
  const a = useRead('ota-a-total', signal => ota.catalog('ota-a', '1', signal), version);
  const b = useRead('ota-b-total', signal => ota.catalog('ota-b', '1', signal), version);
  const id = params.get('property') ?? '';
  return <>
    <Heading title="Resumen del laboratorio" description="Buscá una propiedad y seguí la evidencia disponible en el PMS y los simuladores." />
    <section className="sheet"><h2>Encontrar una propiedad</h2><PropertySearch /></section>
    <section className="sheet"><h2>Catálogo y canales</h2>
      <Result state={catalog}>{read => <>
        <dl className="metrics"><div><dt>Propiedades PMS</dt><dd>{count.format(read.data.totalItems)}</dd></div></dl>
        <SourceLine read={read} />
      </>}</Result>
      <Result state={channels}>{read => <>
        <dl className="metrics"><div><dt>Canales registrados</dt><dd>{read.data.length}</dd></div>
          <div><dt>Canales habilitados</dt><dd>{read.data.filter(channel => channel.isEnabled).length}</dd></div></dl>
        <SourceLine read={read} /><Link href={href('/canales', { property: id })}>Consultar canales</Link>
      </>}</Result>
    </section>
    <section className="sheet"><h2>Registros en los simuladores</h2>
      <Result state={a}>{read => <><p>OTA A · {count.format(read.data.total)} propiedades</p><SourceLine read={read} /></>}</Result>
      <Result state={b}>{read => <><p>OTA B · {count.format(read.data.total)} anuncios</p><SourceLine read={read} /></>}</Result>
      <Link href={href('/ota')}>Inspeccionar catálogos externos</Link>
    </section>
    {id ? <>
      <PropertyPublications key={id} id={id} />
      <Result state={channels}>{read => <PropertyOperationSummary key={id} id={id} channels={read.data} />}</Result>
      <Link href={href('/sincronizaciones', { property: id })}>Ver estados y resultados de operaciones de la propiedad activa</Link>
    </> : <Notice title="Publicaciones y operaciones por propiedad">Seleccioná un alojamiento del PMS para consultar sus publicaciones e historial. Las APIs actuales exponen estas lecturas por propiedad y canal.</Notice>}
    <section className="sheet"><h2>Preparación de datos del PMS</h2>
      <Result state={scenario}>{value => {
        const data = value.data;
        const metrics = [
          ['Importadas', data.totalImportedProperties], ['Evaluadas', data.evaluatedProperties], ['Pendientes', data.pendingProperties],
        ] as const;
        return <>
          <dl className="metrics">{metrics.map(([label, total]) =>
            <div key={label}><dt>{label}</dt><dd>{count.format(total)}</dd></div>)}</dl>
          {data.totalImportedProperties > 0 &&
            <progress aria-label="Propiedades evaluadas" max={data.totalImportedProperties} value={data.evaluatedProperties} />}
          {data.totalImportedProperties === 0 && <Notice title="Sin propiedades importadas" />}
          <p className="muted">{count.format(data.propertiesNotEvaluated)} sin evaluar · {count.format(data.propertiesPendingReevaluation)} para reevaluar</p>
          <SourceLine read={value} /><InspectButton value={value} title="Estado de preparación del PMS" />
        </>;
      }}</Result>
    </section>
  </>;
}

function PropertyOperationSummary({ id, channels }: { id: string; channels: Channel[] }) {
  const { version } = useContext(RefreshContext);
  const { href } = useNavigation();
  const [selection, setSelection] = useState('');
  const channel = channels.find(item => String(item.id) === selection) ?? channels[0];
  const channelId = channel ? String(channel.id) : '';
  const state = useRead(channelId ? JSON.stringify([id, channelId]) : null,
    signal => pms.operations(id, channelId, signal), version);
  return <section className="sheet">
    <h2>Operaciones de la propiedad activa</h2>
    {channel ? <label>Canal<select value={channelId} onChange={event => setSelection(event.target.value)}>
      {channels.map(item => <option key={item.id} value={String(item.id)}>{item.name}</option>)}
    </select></label> : <Notice title="Sin canales registrados" />}
    <Result state={state}>{read => <>
      <Details items={[
        ['Total en este canal', read.data.length],
        ['Solicitadas (Requested)', read.data.filter(item => item.status === 'Requested').length],
        ['Exitosas (Succeeded)', read.data.filter(item => item.status === 'Succeeded').length],
        ['Fallidas (Failed)', read.data.filter(item => item.status === 'Failed').length],
        ['Resultado desconocido (OutcomeUnknown)', read.data.filter(item => item.status === 'OutcomeUnknown').length],
      ]} />
      <SourceLine read={read} />
      <Link href={href('/sincronizaciones', { property: id, channel: channelId })}>Abrir historial de este canal</Link>
    </>}</Result>
  </section>;
}

export function Experiments() {
  const { href } = useNavigation();
  return <>
    <Heading title="Experimentos" description="Escenarios, ejecuciones y resultados de las estrategias del laboratorio." />
    <Notice title="Registro de ejecuciones aún no disponible">
      <p>Las corridas aparecerán cuando el Experiment Runner registre sus condiciones y resultados.</p>
      <Link href={href('/')}>Consultar la preparación de datos del PMS</Link>
    </Notice>
  </>;
}

const probes: { service: Source; name: string; path: string; label: string }[] = [
  { service: 'pms', name: 'Academic PMS', path: '/health', label: 'Respuesta HTTP' },
  { service: 'ota-a', name: 'OTA A', path: '/health', label: 'Respuesta HTTP' },
  { service: 'ota-a', name: 'OTA A', path: '/health/ready', label: 'Conectividad con PostgreSQL' },
  { service: 'ota-b', name: 'OTA B', path: '/health', label: 'Respuesta HTTP' },
  { service: 'ota-b', name: 'OTA B', path: '/health/ready', label: 'Conectividad con PostgreSQL' },
];

function Probe({ service, name, path, label }: typeof probes[number]) {
  const { version } = useContext(RefreshContext);
  const state = useRead(`${service}${path}`, async signal => {
    try {
      return await read(service, path, value => {
        const { status } = record(value);
        if (typeof status !== 'string') throw new Error('Sonda sin estado');
        return status;
      }, signal);
    } catch (error) {
      if (signal.aborted) throw error;
      const code = error instanceof HttpError ? error.code : undefined;
      return {
        data: code === 'database_unavailable' || code === 'offline_preview' || code === 'local_pms_only' ? code : 'unreachable',
        observedAt: new Date().toISOString(),
        source: `GET /api/${service}${path}`,
      };
    }
  }, version);
  const result = state.kind === 'success' ? state.value : null;
  const healthy = result?.data === 'healthy' || result?.data === 'ok';
  const labelText = healthy ? 'Disponible' : result?.data === 'database_unavailable' ?
    'Base no disponible' : result?.data === 'unreachable' ? 'Sin respuesta válida' :
    result?.data === 'offline_preview' ? 'Vista local sin conexión' :
    result?.data === 'local_pms_only' ? 'Sin configurar en el modo local' : result?.data ?? 'Consultando…';
  return <tr>
    <th scope="row">{name}</th><td>{label}</td>
    <td><Badge tone={healthy ? 'good' : result ? 'attention' : 'neutral'}>{labelText}</Badge></td>
    <td><code>GET /api/{service}{path}</code></td>
    <td>{result ? timestamp(result.observedAt) : '—'}</td>
  </tr>;
}

export function Observability() {
  return <>
    <Heading title="Observabilidad" description="Sondas HTTP disponibles en el laboratorio. Usá Actualizar para volver a consultarlas." />
    <div className="table-wrap" tabIndex={0} role="region" aria-label="Sondas por componente">
      <table aria-label="Sondas por componente">
        <thead><tr><th>Componente</th><th>Sonda</th><th>Estado</th><th>Fuente</th><th>Consulta (UTC)</th></tr></thead>
        <tbody>{probes.map(probe => <Probe key={`${probe.service}${probe.path}`} {...probe} />)}</tbody>
      </table>
    </div>
  </>;
}
