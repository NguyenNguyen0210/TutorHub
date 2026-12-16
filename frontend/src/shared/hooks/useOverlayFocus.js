import { useLayoutEffect, useRef } from 'react';

const overlays = [];
let previousOverflow;

function focusableElements(panel) {
  return Array.from(panel.querySelectorAll(
    'a[href], button, input, select, textarea, [tabindex], [contenteditable="true"]'
  )).filter(element => element.tabIndex >= 0 && !element.matches(':disabled') &&
    !element.closest('[inert], [hidden]') && element.getClientRects().length &&
    getComputedStyle(element).visibility === 'visible');
}

// A single listener dispatches each key to exactly one layer, even if it closes synchronously.
function onKeyDown(event) {
  const top = overlays[overlays.length - 1];
  if (!top || event.defaultPrevented || event.isComposing) return;
  if (event.key === 'Escape') {
    event.preventDefault();
    if (!event.repeat) top.close.current?.();
    return;
  }
  if (event.key !== 'Tab') return;
  const items = focusableElements(top.panel);
  const index = items.indexOf(document.activeElement);
  if (index === -1 || (event.shiftKey ? index === 0 : index === items.length - 1)) {
    event.preventDefault();
    const target = event.shiftKey ? items[items.length - 1] : items[0];
    (target ?? top.panel).focus();
  }
}

export function useOverlayFocus(open, onClose, initialFocus) {
  const panelRef = useRef(null);
  const close = useRef(onClose);
  useLayoutEffect(() => { close.current = onClose; }, [onClose]);

  useLayoutEffect(() => {
    const panel = panelRef.current;
    if (!open || !panel) return;
    const layer = { panel, close, previous: document.activeElement };
    if (!overlays.length) {
      previousOverflow = document.body.style.overflow;
      document.body.style.overflow = 'hidden';
      document.addEventListener('keydown', onKeyDown);
    }
    overlays.push(layer);
    (initialFocus?.current ?? focusableElements(panel)[0] ?? panel).focus();

    return () => {
      const index = overlays.indexOf(layer);
      const above = overlays[index + 1];
      overlays.splice(index, 1);
      if (!overlays.length) {
        document.removeEventListener('keydown', onKeyDown);
        document.body.style.overflow = previousOverflow;
      }
      if (above) {
        // A parent can unmount before the confirmation it opened.
        if (panel.contains(above.previous)) above.previous = layer.previous;
        return;
      }
      const parent = overlays[overlays.length - 1]?.panel;
      if (layer.previous?.isConnected) layer.previous.focus?.();
      if (parent && !parent.contains(document.activeElement)) {
        (focusableElements(parent)[0] ?? parent).focus();
      }
    };
  }, [open, initialFocus]);

  return panelRef;
}
