import { useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react';

const MAX_VALUES = 20000;
const MAX_CHARACTERS = 500000;
const MAX_DEPTH = 64;
const MAX_HIGHLIGHT_CHARACTERS = 100000;
const MAX_TOKENS = 5000;
type FormattedEvidence = { text?: string; error?: string };

// Bound traversal before serializing, including arrays with many small values.
// Evidence is already parsed: this intentionally does not claim byte fidelity.
export function formatEvidence(data: unknown): FormattedEvidence {
  const stack = [{ value: data, depth: 0 }];
  let values = 0; let characters = 0;
  try {
    while (stack.length) {
      const { value, depth } = stack.pop()!;
      if (++values > MAX_VALUES || depth > MAX_DEPTH) return { error: 'Esta evidencia supera el límite del visor (20.000 valores o 64 niveles). Consultá la fuente o descargá el archivo original cuando esté disponible.' };
      if (typeof value === 'string') characters += value.length;
      else if (value !== null && typeof value === 'object') {
        const keys = Object.keys(value);
        if (keys.length + values + stack.length > MAX_VALUES) return { error: 'Esta evidencia supera los 20.000 valores admitidos por el visor. Consultá la fuente o descargá el archivo original cuando esté disponible.' };
        for (const key of keys) {
          characters += key.length;
          stack.push({ value: (value as Record<string, unknown>)[key], depth: depth + 1 });
        }
      }
      if (characters > MAX_CHARACTERS) return { error: 'Esta evidencia supera los 500.000 caracteres admitidos por el visor. Consultá la fuente o descargá el archivo original cuando esté disponible.' };
    }
    const text = JSON.stringify(data, null, 2);
    if (text === undefined) return { error: 'No hay un valor JSON disponible para mostrar.' };
    if (text.length > MAX_CHARACTERS) return { error: 'El JSON formateado supera los 500.000 caracteres admitidos por el visor. Consultá la fuente o descargá el archivo original cuando esté disponible.' };
    return { text };
  } catch {
    return { error: 'La evidencia no se puede representar como JSON. Consultá su fuente para revisar el contenido.' };
  }
}

function highlight(text: string): { content: ReactNode; highlighted: boolean } {
  if (text.length > MAX_HIGHLIGHT_CHARACTERS) return { content: text, highlighted: false };
  const tokens = /"(?:\\(?:["\\/bfnrt]|u[0-9a-fA-F]{4})|[^"\\])*"\s*(?=:)|"(?:\\(?:["\\/bfnrt]|u[0-9a-fA-F]{4})|[^"\\])*"|\b(?:true|false|null)\b|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?/g;
  const content: ReactNode[] = []; let end = 0; let count = 0;
  for (const match of text.matchAll(tokens)) {
    if (++count > MAX_TOKENS) return { content: text, highlighted: false };
    const start = match.index!; const token = match[0];
    if (start > end) content.push(text.slice(end, start));
    const kind = token.startsWith('"') ? text[start + token.length] === ':' ? 'key' : 'string' :
      token === 'null' ? 'null' : token === 'true' || token === 'false' ? 'boolean' : 'number';
    content.push(<span className={`json-token-${kind}`} key={start}>{token}</span>);
    end = start + token.length;
  }
  content.push(text.slice(end));
  return { content, highlighted: true };
}

export function JsonEvidenceViewer({ formatted, wrap, onWrap, position }: {
  formatted: FormattedEvidence; wrap: boolean; onWrap: (value: boolean) => void;
  position: { top: number; left: number };
}) {
  const code = useRef<HTMLPreElement>(null);
  const [feedback, setFeedback] = useState(''); const [copying, setCopying] = useState(false);
  const rendered = useMemo(() => formatted.text === undefined ? undefined : highlight(formatted.text), [formatted.text]);
  useLayoutEffect(() => {
    if (code.current) { code.current.scrollTop = position.top; code.current.scrollLeft = position.left; }
  }, [position]);
  return <div className="json-evidence-viewer">
    <div className="json-evidence-actions">
      <strong>JSON formateado</strong>
      <label><input type="checkbox" checked={wrap} onChange={e => onWrap(e.target.checked)} />Ajustar líneas</label>
      <button className="secondary" disabled={formatted.text === undefined || copying} onClick={async () => {
        setCopying(true); setFeedback('');
        try { await navigator.clipboard.writeText(formatted.text!); setFeedback('JSON formateado copiado.'); }
        catch { setFeedback('No se pudo copiar. Seleccioná el texto y copialo con el teclado.'); }
        finally { setCopying(false); }
      }}>{copying ? 'Copiando…' : 'Copiar JSON formateado'}</button>
    </div>
    <p className="json-evidence-caption">Representación de los datos interpretados; puede diferir del texto original. Los IDs grandes conservados como texto se muestran entre comillas.</p>
    {feedback && <p className="json-evidence-feedback" role="status">{feedback}</p>}
    {formatted.error ? <p className="json-evidence-error" role="status">{formatted.error}</p> : <>
      {rendered && !rendered.highlighted && <p className="json-evidence-caption">Resaltado desactivado por tamaño. Se conserva todo el JSON formateado.</p>}
      <pre ref={code} className={`json-evidence-code${wrap ? ' json-evidence-wrap' : ''}`} tabIndex={0} role="region" aria-label="Contenido JSON formateado"
        onScroll={event => { position.top = event.currentTarget.scrollTop; position.left = event.currentTarget.scrollLeft; }}><code>{rendered?.content}</code></pre>
    </>}
  </div>;
}
