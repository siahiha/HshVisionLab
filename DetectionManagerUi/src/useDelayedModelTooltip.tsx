import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import type { PointerEvent } from 'react';
import { createPortal } from 'react-dom';
import { modelOriginalName } from './modelNames';
import './modelTooltip.css';

export const MODEL_TOOLTIP_DELAY_MS = 10_000;
type RevealedModel = { name: string; anchor: DOMRect };

function ModelTooltip({ model, id }: { model: RevealedModel; id: string }) {
  const ref = useRef<HTMLDivElement>(null);
  const [position, setPosition] = useState<{ left: number; top: number }>();
  useLayoutEffect(() => {
    const tip = ref.current;
    if (!tip) return;
    const margin = 8, gap = 6;
    const top = model.anchor.bottom + gap;
    setPosition({
      left: Math.max(margin, Math.min(model.anchor.left, innerWidth - tip.offsetWidth - margin)),
      top: Math.max(margin, top + tip.offsetHeight <= innerHeight - margin
        ? top : model.anchor.top - tip.offsetHeight - gap),
    });
  }, [model]);
  return createPortal(<div ref={ref} id={id} role="tooltip" className="model-original-tooltip" dir="ltr" translate="no"
    style={{ left: position?.left ?? 0, top: position?.top ?? 0, visibility: position ? 'visible' : 'hidden' }}>
    {model.name}
  </div>, document.body);
}

export function useDelayedModelTooltip(file: string) {
  const name = modelOriginalName(file);
  const id = useId();
  const timer = useRef<ReturnType<typeof setTimeout>>();
  const [revealed, setRevealed] = useState<RevealedModel>();
  const clearTimer = useCallback(() => {
    clearTimeout(timer.current);
    timer.current = undefined;
  }, []);
  const hide = useCallback(() => {
    clearTimer();
    setRevealed(undefined);
  }, [clearTimer]);

  useEffect(() => {
    hide();
    if (!name) return;
    window.addEventListener('blur', hide);
    window.addEventListener('resize', hide);
    window.addEventListener('scroll', hide, true);
    document.addEventListener('visibilitychange', hide);
    return () => {
      clearTimer();
      window.removeEventListener('blur', hide);
      window.removeEventListener('resize', hide);
      window.removeEventListener('scroll', hide, true);
      document.removeEventListener('visibilitychange', hide);
    };
  }, [name, hide, clearTimer]);

  const enter = (event: PointerEvent<HTMLSelectElement>) => {
    hide();
    if (!name || event.pointerType !== 'mouse') return;
    const target = event.currentTarget;
    timer.current = setTimeout(() => {
      timer.current = undefined;
      if (target.isConnected && document.visibilityState !== 'hidden')
        setRevealed({ name, anchor: target.getBoundingClientRect() });
    }, MODEL_TOOLTIP_DELAY_MS);
  };
  const visible = revealed?.name === name ? revealed : undefined;
  return {
    hide,
    triggerProps: {
      onPointerEnter: enter,
      onPointerLeave: hide,
      onPointerCancel: hide,
      onPointerDown: hide,
      onKeyDown: hide,
      onBlur: hide,
      'aria-describedby': visible ? id : undefined,
    },
    tooltip: visible ? <ModelTooltip model={visible} id={id} /> : null,
  };
}
