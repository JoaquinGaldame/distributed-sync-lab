import { useEffect, useLayoutEffect, useMemo, useRef, useState, type RefObject } from 'react';
import { Copy, type Evidence } from './evidence';
import { formatEvidence, JsonEvidenceViewer } from './json-evidence-viewer';

const compactQuery = '(max-width: 1120px)';
const row = (value: unknown): Record<string, unknown> => value !== null && typeof value === 'object' && !Array.isArray(value) ? value as Record<string, unknown> : {};

function EvidenceMetadata({ evidence }: { evidence: Evidence }) {
  const data = row(evidence.data); const nested = row(data.event);
  const identifiers = Object.entries(data).filter(([key, value]) => /^(id|requestId|eventId|operationId|propertyId|entityId|resourceId)$/i.test(key) &&
    (typeof value === 'string' || typeof value === 'number'));
  for (const key of ['eventId', 'propertyId']) if (typeof nested[key] === 'string') identifiers.push([`event.${key}`, nested[key]]);
  return <details className="inspector-metadata">
    <summary>Procedencia e identificadores</summary>
    <dl><div><dt>Fuente</dt><dd>{evidence.source}</dd></div>
      <div><dt>{evidence.timeLabel ?? 'Consultado'} · timestamp de lectura</dt><dd>{evidence.observedAt || 'Sin registrar'}</dd></div>
      {identifiers.map(([key, value]) => <div key={key}><dt>{key}</dt><dd><Copy value={String(value)} /></dd></div>)}
    </dl>
  </details>;
}

export function EvidenceInspector({ evidence, onClose, containerRef }: {
  evidence: Evidence;
  onClose: () => void; containerRef: RefObject<HTMLDivElement | null>;
}) {
  const [compact, setCompact] = useState(() => window.matchMedia(compactQuery).matches);
  const [expanded, setExpanded] = useState(() => window.matchMedia(compactQuery).matches);
  const [wrap, setWrap] = useState(false);
  const dialog = useRef<HTMLDialogElement>(null); const title = useRef<HTMLHeadingElement>(null);
  const expandButton = useRef<HTMLButtonElement>(null);
  const wasModal = useRef(false);
  const formatted = useMemo(() => formatEvidence(evidence.data), [evidence.data]);
  const position = useMemo(() => ({ top: 0, left: 0 }), [evidence]);
  const modal = expanded || compact;

  useEffect(() => {
    const media = window.matchMedia(compactQuery);
    const update = () => setCompact(media.matches);
    media.addEventListener('change', update);
    return () => media.removeEventListener('change', update);
  }, []);
  useLayoutEffect(() => {
    if (!modal) return;
    const element = dialog.current;
    if (!element) return;
    if (!element.open) element.showModal();
    const code = element.querySelector<HTMLPreElement>('.json-evidence-code');
    if (code) { code.scrollTop = position.top; code.scrollLeft = position.left; }
    const originalOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => { element.close(); document.body.style.overflow = originalOverflow; };
  }, [modal]);
  useEffect(() => {
    if (!modal) (wasModal.current ? expandButton.current : title.current)?.focus({ preventScroll: true });
    wasModal.current = modal;
  }, [evidence, modal]);

  function closeAll() {
    dialog.current?.close();
    onClose();
  }
  function returnToPanel() {
    dialog.current?.close();
    setExpanded(false);
    // The control remains mounted behind the modal; closing removes inertness.
    expandButton.current?.focus({ preventScroll: true });
  }
  const viewer = <JsonEvidenceViewer key={`${evidence.title}:${evidence.observedAt}`} formatted={formatted} wrap={wrap} onWrap={setWrap} position={position} />;
  return <div className="evidence-inspector-shell" ref={containerRef}>
    <aside className="inspector" aria-labelledby="evidence-title" onKeyDown={event => {
      if (event.key === 'Escape') { event.stopPropagation(); closeAll(); }
    }}>
      <div className="inspector-heading"><h2 id="evidence-title" ref={title} tabIndex={-1}>{evidence.title}</h2>
        <button className="secondary" onClick={closeAll}>Cerrar</button></div>
      <div className="inspector-layout-actions">
        <button className="secondary" ref={expandButton} onClick={() => setExpanded(true)}>Ampliar evidencia</button>
      </div>
      {!modal && <><EvidenceMetadata evidence={evidence} />{viewer}</>}
    </aside>
    <dialog className="evidence-dialog" ref={dialog} aria-labelledby="expanded-evidence-title" onCancel={event => {
      event.preventDefault(); if (compact) closeAll(); else returnToPanel();
    }}>
      {modal && <div className="evidence-dialog-content">
        <div className="inspector-heading"><h2 id="expanded-evidence-title">{evidence.title}</h2>
          <div className="inspector-dialog-actions">{!compact && <button className="secondary" onClick={returnToPanel}>Volver al panel</button>}
            <button className="secondary" autoFocus onClick={closeAll}>Cerrar evidencia</button></div>
        </div>
        <EvidenceMetadata evidence={evidence} />
        {viewer}
      </div>}
    </dialog>
  </div>;
}
