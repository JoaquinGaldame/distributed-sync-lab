// Supplied at container startup, never inferred from a URL or an experiment.
declare global {
  interface Window { LAB_DEPLOYMENT?: { environmentId?: unknown } }
}

const configuredId = window.LAB_DEPLOYMENT?.environmentId;
export const environment = typeof configuredId === 'string' && /^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$/.test(configuredId)
  ? configuredId : 'Entorno sin identificar';
