/**
 * Drawn tooltips (`data-tooltip`). The desktop window (Servo) never displays native HTML `title`
 * tooltips, so every game surface carries `data-tooltip` and this module renders a paper-skinned
 * tooltip on both pointer hover and keyboard/controller focus inside the active `<dialog>` or shell.
 */
export function mountTooltips(root: HTMLElement): { dispose(): void } {
  const doc = root.ownerDocument;
  const tip = doc.createElement('div');
  tip.className = 'wy-tooltip';
  tip.setAttribute('role', 'tooltip');
  tip.hidden = true;
  let shownFor: Element | null = null;

  const hide = (target: Element | null): void => {
    if (target !== null && target !== shownFor) return;
    shownFor = null;
    watch.disconnect();
    gone.disconnect();
    tip.hidden = true;
  };

  const watch = new MutationObserver(() => {
    if (shownFor === null) return;
    const text = shownFor.getAttribute('data-tooltip');
    if (!text || !shownFor.isConnected) hide(null);
    else tip.textContent = text;
  });

  const gone = new MutationObserver(() => {
    if (shownFor !== null && (!shownFor.isConnected || shownFor.closest('[hidden]') !== null || !root.contains(shownFor))) {
      hide(null);
    }
  });

  const show = (target: Element): void => {
    const text = target.getAttribute('data-tooltip');
    if (!text) return;
    shownFor = target;
    watch.disconnect();
    watch.observe(target, { attributes: true, attributeFilter: ['data-tooltip'] });
    gone.disconnect();
    gone.observe(root, { subtree: true, childList: true, attributes: true, attributeFilter: ['hidden'] });
    tip.textContent = text;
    (target.closest('dialog[open]') ?? root).append(tip);
    tip.hidden = false;
    const rect = target.getBoundingClientRect();
    const tipRect = tip.getBoundingClientRect();
    const view = doc.defaultView;
    const vw = view && view.innerWidth > 0 ? view.innerWidth : 1920;
    const vh = view && view.innerHeight > 0 ? view.innerHeight : 1080;
    const maxLeft = Math.max(4, vw - tipRect.width - 8);
    const left = Math.min(Math.max(4, rect.left), maxLeft);
    let top = rect.bottom + 6;
    if (tipRect.height > 0 && top + tipRect.height > vh - 8 && rect.top - tipRect.height - 6 >= 4) {
      top = rect.top - tipRect.height - 6;
    }
    tip.style.left = `${left}px`;
    tip.style.top = `${Math.max(4, top)}px`;
  };

  const owner = (event: Event): Element | null => {
    const target = event.target instanceof Element ? event.target.closest('[data-tooltip]') : null;
    return target !== null && root.contains(target) ? target : null;
  };

  const onOver = (event: Event): void => {
    const target = owner(event);
    if (target !== null && target !== shownFor) show(target);
  };
  const onOut = (event: Event): void => {
    const target = owner(event);
    const next = (event as PointerEvent | FocusEvent).relatedTarget as Node | null;
    if (target !== null && !target.contains(next)) hide(target);
  };
  const onLeave = (): void => hide(null);

  root.addEventListener('pointerover', onOver);
  root.addEventListener('pointerout', onOut);
  root.addEventListener('focusin', onOver);
  root.addEventListener('focusout', onOut);
  doc.defaultView?.addEventListener('blur', onLeave);

  return {
    dispose() {
      root.removeEventListener('pointerover', onOver);
      root.removeEventListener('pointerout', onOut);
      root.removeEventListener('focusin', onOver);
      root.removeEventListener('focusout', onOut);
      doc.defaultView?.removeEventListener('blur', onLeave);
      watch.disconnect();
      gone.disconnect();
      tip.remove();
    },
  };
}
