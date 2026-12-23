import { Tokenizer, TokenParser, TokenType } from '@streamparser/json';

export const MAX_RECORD_BYTES = 4 * 1024 * 1024;
export const MAX_RESPONSE_BYTES = 1024 * 1024;
export const LIMIT_MESSAGE = 'Un registro supera el presupuesto de lectura. Consultá o descargá el original.';

// Tokenization and JSON grammar belong to the library; this adapter only selects records.
export async function streamObject(file: File, paths: string[], accept: (path: (string | number)[], value: unknown) => void,
  flush: () => Promise<void>, signal: AbortSignal) {
  const tokenizer = new Tokenizer({ stringBufferSize: 64 * 1024, numberBufferSize: 1024 });
  const parser = new TokenParser({ paths, keepStack: false });
  let depth = 0; let first = true; let lastTokenEnd = 0;
  const selectors = paths.map(path => path.split('.').slice(1));
  const frames: { path: (string | number)[]; array: boolean; index: number; key?: string; property: boolean }[] = [];
  let capture: { offset: number; depth: number } | undefined;
  function checkCapture(position: number) { if (capture && position - capture.offset > MAX_RECORD_BYTES) throw new Error(LIMIT_MESSAGE); }
  // Preserve integers that cannot be represented by JavaScript numbers.
  Object.assign(tokenizer, { parseNumber: (raw: string) => {
    const value = Number(raw); return Number.isInteger(value) && !Number.isSafeInteger(value) ? raw : value;
  } });
  tokenizer.onToken = token => {
    if (first) { first = false; if (token.token !== TokenType.LEFT_BRACE) throw new Error('Se esperaba un objeto JSON.'); }
    const parent = frames.at(-1);
    if (token.token === TokenType.COMMA) {
      if (parent?.array) parent.index++; else if (parent) parent.property = true;
    } else if (token.token === TokenType.STRING && parent && !parent.array && parent.property) {
      parent.key = String(token.value); parent.property = false;
    } else if (![TokenType.COLON, TokenType.RIGHT_BRACE, TokenType.RIGHT_BRACKET].includes(token.token)) {
      const path = parent ? [...parent.path, parent.array ? parent.index : parent.key!] : [];
      if (!capture && selectors.some(selector => selector.length === path.length && selector.every((part, index) => part === '*' || part === String(path[index]))))
        capture = { offset: token.offset, depth };
      if (token.token === TokenType.LEFT_BRACE || token.token === TokenType.LEFT_BRACKET)
        frames.push({ path, array: token.token === TokenType.LEFT_BRACKET, index: 0, property: token.token === TokenType.LEFT_BRACE });
    }
    if (token.token === TokenType.LEFT_BRACE || token.token === TokenType.LEFT_BRACKET) depth++;
    if (depth > 64) throw new Error(LIMIT_MESSAGE);
    if (token.token === TokenType.RIGHT_BRACE || token.token === TokenType.RIGHT_BRACKET) { depth--; frames.pop(); }
    if (typeof token.value === 'string' && new TextEncoder().encode(token.value).length > 1024 * 1024) throw new Error(LIMIT_MESSAGE);
    lastTokenEnd = token.offset;
    if (capture && token.offset - capture.offset > MAX_RECORD_BYTES) throw new Error(LIMIT_MESSAGE);
    parser.write(token);
    if (capture && depth === capture.depth) capture = undefined;
  };
  parser.onValue = ({ value, key, stack }) => {
    const path = [...stack.map(frame => frame.key).filter((v): v is string | number => v !== undefined), key].filter((v): v is string | number => v !== undefined);
    if (new TextEncoder().encode(JSON.stringify(value)).length > MAX_RECORD_BYTES) throw new Error(LIMIT_MESSAGE);
    accept(path, value);
  };
  for (let offset = 0; offset < file.size; offset += 256 * 1024) {
    signal.throwIfAborted();
    tokenizer.write(new Uint8Array(await file.slice(offset, offset + 256 * 1024).arrayBuffer()));
    const consumed = Math.min(file.size, offset + 256 * 1024);
    if (consumed - lastTokenEnd > 1024 * 1024) throw new Error(LIMIT_MESSAGE);
    checkCapture(consumed);
    await flush();
  }
  if (!tokenizer.isEnded) tokenizer.end();
  if (!parser.isEnded) parser.end();
  if (first || depth !== 0) throw new Error('Documento JSON incompleto.');
  await flush(); signal.throwIfAborted();
}

export async function* sourceLines(file: File, signal: AbortSignal) {
  let pending = new Uint8Array(0); let position = 0; let number = 0;
  const decoder = new TextDecoder('utf-8', { fatal: true });
  for (let offset = 0; offset < file.size; offset += 256 * 1024) {
    signal.throwIfAborted();
    const chunk = new Uint8Array(await file.slice(offset, offset + 256 * 1024).arrayBuffer());
    const bytes = new Uint8Array(pending.length + chunk.length); bytes.set(pending); bytes.set(chunk, pending.length);
    let start = 0;
    for (let i = 0; i < bytes.length; i++) if (bytes[i] === 10) {
      if (i - start > MAX_RECORD_BYTES) throw new Error(LIMIT_MESSAGE);
      yield { line: ++number, offset: position, length: i - start, text: decoder.decode(bytes.subarray(start, i)).replace(/\r$/, '') };
      position += i - start + 1; start = i + 1;
    }
    pending = bytes.slice(start);
    if (pending.length > MAX_RECORD_BYTES) throw new Error(LIMIT_MESSAGE);
  }
  if (pending.length) yield { line: ++number, offset: position, length: pending.length, text: decoder.decode(pending).replace(/\r$/, '') };
}
