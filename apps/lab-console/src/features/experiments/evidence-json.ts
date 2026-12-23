import { parse } from 'lossless-json';

export function parseEvidence(text: string): unknown {
  return parse(text.replace(/^\uFEFF/, ''), null, { parseNumber: value => {
    const parsed = Number(value);
    return Number.isInteger(parsed) && !Number.isSafeInteger(parsed) ? value : parsed;
  } });
}
