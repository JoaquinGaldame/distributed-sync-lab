import { LosslessNumber, stringify } from 'lossless-json';
import { query, read, record, rows, type Identifier, type Read } from './http';

export type OtaProperty = {
  id: Identifier; name: string; currencyId: number; status: string; updatedAt: string;
};
export type Listing = {
  id: string; title: string; currencyCode: string; statusCode: string; updatedAt: string;
};
export type RemoteResource = { id: Identifier; name: string; isActive: boolean };
export type ADay = {
  date: string; price: number | null; available_units: number | null;
  closed: number | null; status: string | null;
};
export type BDay = { date: string; amountMinor: Identifier | null; priceSource: string; stateCode: string };
export type ConsultedCalendar = { currencyCode: string; days: BDay[] };
export type RemotePage = { items: RemoteResource[]; totalCount: number };

function readResources(path: string, page: string, signal: AbortSignal): Promise<Read<RemotePage>> {
  return read('ota-a', `${path}${query({ page, pageSize: '50' })}`, value => {
    const result = record(value);
    if (typeof result.total !== 'number') throw new Error('OTA A devolvió una página inesperada.');
    return { items: rows<RemoteResource>(result.items), totalCount: result.total };
  }, signal);
}

export function validAId(value: string) {
  return /^[1-9][0-9]{0,18}$/.test(value) && BigInt(value) <= 9223372036854775807n;
}

export function validBId(value: string) {
  return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value);
}

export const ota = {
  aProperty: (id: string, signal: AbortSignal) =>
    read('ota-a', `/properties/${id}`, value => record(record(value).property) as OtaProperty, signal),
  aUnits: (id: string, page: string, signal: AbortSignal) => readResources(`/properties/${id}/units`, page, signal),
  aPlans: (id: string, unit: string, page: string, signal: AbortSignal) =>
    readResources(`/properties/${id}/units/${unit}/rate-plans`, page, signal),
  aCalendar: (id: string, unit: string, plan: string, from: string, days: number, signal: AbortSignal) => {
    const body = stringify({
      property_id: new LosslessNumber(id), unit_id: new LosslessNumber(unit),
      rate_plan_id: new LosslessNumber(plan), start_date: from, days,
    });
    return read('ota-a', '/availability/list', value => rows<ADay>(record(value).days), signal, body);
  },
  bProperty: (id: string, signal: AbortSignal) =>
    read('ota-b', `/listings/${id}`, value => record(record(value).listing) as Listing, signal),
  bCalendar: (id: string, from: string, until: string, signal: AbortSignal) =>
    read('ota-b', `/listings/${id}/calendar${query({ from, until })}`, value => {
      const result = record(value);
      if (typeof result.currencyCode !== 'string') throw new Error('OTA B devolvió un calendario inesperado.');
      return { currencyCode: result.currencyCode, days: rows<BDay>(result.days) } satisfies ConsultedCalendar;
    }, signal),
};
