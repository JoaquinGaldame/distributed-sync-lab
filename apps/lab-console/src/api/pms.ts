import { query, read, record, rows, type Identifier } from './http';

export type Page<T> = { items: T[]; nextAfter: Identifier | null; hasMore: boolean };
export type PropertyItem = { id: string; name: string; neighbourhood: string | null; roomType: string | null };
export type CatalogPage<T> = { items: T[]; page: number; pageSize: number; totalItems: number; totalPages: number };
export type PropertyCatalogPage = CatalogPage<PropertyItem>;
export type Property = PropertyItem & {
  sourceListingId: string | null; price: number; minimumNights: number | null;
  version: Identifier; updatedAt: string;
  latitude: number | null; longitude: number | null;
};
export type OperationalSummary = {
  evaluationStatus: string; evaluationOutcome: string | null; evaluatedAt: string | null;
  ruleVersion: string; resourceCount: number; rateCount: number;
  reservationCount: number; maintenanceOrderCount: number;
};
export type ScenarioStatus = {
  ruleVersion: string; totalImportedProperties: number; evaluatedProperties: number;
  pendingProperties: number; propertiesNotEvaluated: number; propertiesPendingReevaluation: number;
};
export type Channel = { id: Identifier; code: string; name: string; isEnabled: boolean };
export type Publication = {
  propertyId: string; channelId: Identifier; externalPropertyId: string | null;
  published: boolean; createdAt: string; updatedAt: string;
};
export type Operation = {
  operationId: string; sequence: Identifier; operation: string; status: string;
  observedState: string | null; externalPropertyId: string | null; resultCode: string | null;
  resultMessage: string | null; requestedAt: string; completedAt: string | null;
};
export type PublicationCatalogItem = Publication & {
  propertyName: string; channelName: string; channelCode: string; channelIsEnabled: boolean;
};
export type OperationCatalogItem = Operation & {
  propertyId: string; propertyName: string; channelId: Identifier; channelName: string; channelCode: string;
};
export type Change = {
  sequence: Identifier; sourceListingId: string | null; desiredState: Record<string, unknown>;
  event: { eventId: string; propertyId: string; version: Identifier; occurredAt: string; eventType: string };
};
export type CalendarDay = {
  date: string; status: 'available' | 'unavailable' | 'unobserved';
  minimumNights: number | null; maximumNights: number | null;
};
export type Entity = Record<string, unknown>;

function object<T>(value: unknown) {
  return record(value) as T;
}

function page<T>(value: unknown): Page<T> {
  const { items, nextAfter, hasMore } = record(value);
  if (typeof hasMore !== 'boolean' ||
      (nextAfter !== null && typeof nextAfter !== 'string' && typeof nextAfter !== 'number') ||
      (hasMore && nextAfter === null)) {
    throw new Error('La API devolvió una página sin cursor válido.');
  }
  return { items: rows<T>(items), nextAfter, hasMore };
}

function catalogPage<T>(value: unknown): CatalogPage<T> {
  const { items, page, pageSize, totalItems, totalPages } = record(value);
  if (typeof page !== 'number' || !Number.isSafeInteger(page) || page < 1 ||
      typeof pageSize !== 'number' || !Number.isSafeInteger(pageSize) || pageSize < 1 ||
      typeof totalItems !== 'number' || !Number.isSafeInteger(totalItems) || totalItems < 0 ||
      typeof totalPages !== 'number' || totalPages !== Math.ceil(totalItems / pageSize) || page > Math.max(totalPages, 1)) {
    throw new Error('El PMS no devolvió los totales del catálogo. Reiniciá la API con el código actualizado.');
  }
  return { items: rows<T>(items), page, pageSize, totalItems, totalPages };
}

const propertyPath = (id: string) => `/properties/${encodeURIComponent(id)}`;

export const pms = {
  scenario: (signal: AbortSignal) => read('pms', '/experimental-scenarios/pms-v1/status', object<ScenarioStatus>, signal),
  properties: (search: string, page: string, limit: string, signal: AbortSignal) =>
    read('pms', `/properties${query({ search, page, limit })}`, catalogPage<PropertyItem>, signal),
  property: (id: string, signal: AbortSignal) => read('pms', propertyPath(id), object<Property>, signal),
  summary: (id: string, signal: AbortSignal) =>
    read('pms', `${propertyPath(id)}/operational-summary`, object<OperationalSummary>, signal),
  entityPage: (id: string, section: string, params: Record<string, string>, signal: AbortSignal) =>
    read('pms', `${propertyPath(id)}/${section}${query({ ...params, limit: '25' })}`, page<Entity>, signal),
  calendar: (id: string, from: string, until: string, signal: AbortSignal) =>
    read('pms', `${propertyPath(id)}/calendar${query({ from, until })}`, value => rows<CalendarDay>(record(value).items), signal),
  changes: (after: string, signal: AbortSignal) =>
    read('pms', `/changes${query({ after, limit: '25' })}`, page<Change>, signal),
  channels: (signal: AbortSignal) => read('pms', '/channels', rows<Channel>, signal),
  publications: (id: string, signal: AbortSignal) =>
    read('pms', `${propertyPath(id)}/publications`, rows<Publication>, signal),
  operations: (id: string, channel: string, signal: AbortSignal) =>
    read('pms', `${propertyPath(id)}/publications/${encodeURIComponent(channel)}/operations`, rows<Operation>, signal),
  publicationCatalog: (params: Record<string, string>, signal: AbortSignal) =>
    read('pms', `/publications${query(params)}`, catalogPage<PublicationCatalogItem>, signal),
  operationCatalog: (params: Record<string, string>, signal: AbortSignal) =>
    read('pms', `/publication-operations${query(params)}`, catalogPage<OperationCatalogItem>, signal),
};
