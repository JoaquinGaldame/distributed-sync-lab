import { useContext } from 'react';
import { pms } from '../api/pms';
import { HttpError, read, record, type Source } from '../api/http';
import { Link, useNavigation } from '../app/navigation';
import {
  Badge, Heading, InspectButton, Notice, RefreshContext, Result, SourceLine, count, timestamp,
} from '../ui/evidence';
import { useRead } from '../ui/use-read';
import { PropertySearch } from './properties';

export function Overview() {
  const { version } = useContext(RefreshContext);
  const scenario = useRead('pms-v1', pms.scenario, version);
  return <>
    <Heading title="Resumen del laboratorio" description="Buscá una propiedad y seguí la evidencia disponible en el PMS y los simuladores." />
    <section className="sheet"><h2>Encontrar una propiedad</h2><PropertySearch /></section>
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
