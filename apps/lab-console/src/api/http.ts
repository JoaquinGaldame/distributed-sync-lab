import { parse } from 'lossless-json';

export type Source = 'pms' | 'ota-a' | 'ota-b';
export type Identifier = string | number;
export type Read<T> = { data: T; source: string; observedAt: string };

export class HttpError extends Error {
  constructor(
    readonly status: number,
    message: string,
    readonly source: string,
    readonly observedAt: string,
    readonly code?: string,
  ) {
    super(message);
  }
}

export function record(value: unknown): Record<string, unknown> {
  if (value === null || typeof value !== 'object' || Array.isArray(value)) {
    throw new Error('La API devolvió un objeto inesperado.');
  }
  return value as Record<string, unknown>;
}

export function rows<T>(value: unknown): T[] {
  if (!Array.isArray(value)) throw new Error('La API devolvió una colección inesperada.');
  return value as T[];
}

function parseNumber(value: string): string | number {
  const number = Number(value);
  return Number.isInteger(number) && !Number.isSafeInteger(number) ? value : number;
}

async function readOnce<T>(
  service: Source,
  path: string,
  decode: (value: unknown) => T,
  signal: AbortSignal,
  body?: string,
): Promise<Read<T>> {
  const source = `${body ? 'POST' : 'GET'} /api/${service}${path}`;
  // Bound local reads so a stalled service does not leave the view loading indefinitely.
  const requestSignal = AbortSignal.any([signal, AbortSignal.timeout(12000)]);
  let response: Response;
  let text: string;
  try {
    response = await fetch(`/api/${service}${path}`, {
      signal: requestSignal,
      cache: 'no-store',
      redirect: 'error',
      ...(body ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body } : {}),
    });
    text = await response.text();
  } catch (error) {
    if (signal.aborted) throw error;
    const timeout = requestSignal.aborted;
    throw new HttpError(0, timeout ? 'La consulta agotó el tiempo de espera.' : 'La consulta no devolvió una respuesta HTTP completa.',
      source, new Date().toISOString(), timeout ? 'request_timeout' : 'network_error');
  }
  const observedAt = new Date().toISOString();
  let value: unknown;
  try {
    value = response.headers.get('content-type')?.includes('json') ? parse(text, null, { parseNumber }) : text;
  } catch {
    throw new HttpError(response.status, 'La respuesta JSON es inválida.', source, observedAt, 'invalid_response');
  }
  if (!response.ok) {
    const error = value && typeof value === 'object' && !Array.isArray(value) ? record(value) : {};
    const primaryError = error.error ?? (Array.isArray(error.errors) ? error.errors[0] : undefined);
    const details = primaryError && typeof primaryError === 'object' && !Array.isArray(primaryError) ? record(primaryError) : {};
    const message = [details.detail, error.detail, error.message, error.title, value]
      .find((entry): entry is string => typeof entry === 'string' && entry.length > 0);
    throw new HttpError(
      response.status,
      response.status >= 500 ? `HTTP ${response.status}` : (message ?? `HTTP ${response.status}`),
      source,
      observedAt,
      typeof details.code === 'string' ? details.code : typeof error.code === 'string' ? error.code : undefined,
    );
  }
  try {
    return { data: decode(service === 'pms' ? value : record(value).data), source, observedAt };
  } catch (error) {
    throw new HttpError(response.status, (error as Error).message, source, observedAt, 'invalid_response');
  }
}

export function query(params: Record<string, string | undefined>): string {
  const values = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value) values.set(key, value);
  }
  return values.size ? `?${values}` : '';
}

// Index builds run in the server background; each HTTP request stays short.
export async function read<T>(service: Source, path: string, decode: (value: unknown) => T, signal: AbortSignal, body?: string): Promise<Read<T>> {
  for (;;) {
    try { return await readOnce(service, path, decode, signal, body); }
    catch (error) {
      if (!(error instanceof HttpError) || error.code !== 'experiment_index_building') throw error;
      await new Promise<void>((resolve, reject) => {
        signal.throwIfAborted();
        const abort = () => { clearTimeout(timer); reject(signal.reason); };
        const timer = setTimeout(() => { signal.removeEventListener('abort', abort); resolve(); }, 500);
        signal.addEventListener('abort', abort, { once: true });
      });
    }
  }
}
