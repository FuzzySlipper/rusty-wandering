/**
 * Unified pointer-capture drag-and-drop AND keyboard/controller pick-up-and-place
 * (after rusty-dagger's `drag.ts`).
 *
 * Native HTML5 drag is never used (unsupported in the Servo window). A press on a source captures
 * the pointer and turns into a drag after traveling `DRAG_START_PIXELS`, showing a ghost inside
 * the open `<dialog>` and highlighting valid/invalid targets via `.is-drop-valid`,
 * `.is-drop-invalid`, and `.is-drop-target`. Without a pointer, `hold(source)` enters pick-up-and-
 * place mode: focus moves normally via `navigation.ts`, accepting a target places it, and Escape
 * or controller Back (`wy-back`) cancels the hold before closing the owning dialog.
 */
import { BACK_EVENT } from './navigation.js';

export const DRAG_START_PIXELS = 6;

export interface DragOptions<S> {
  readonly root: HTMLElement;
  readonly sourceSelector: string;
  readonly targetSelector: string;
  /** Extracts a source descriptor from a source element, or null if not draggable. */
  source(element: HTMLElement, event?: PointerEvent): S | null;
  /** Whether `target` accepts `source`. */
  accepts(source: S, target: HTMLElement): boolean;
  /** Performs the semantic move claim on drop or placement. */
  drop(source: S, target: HTMLElement): void;
  /** Builds visual ghost contents for `source`. */
  renderGhost(source: S, sourceEl: HTMLElement): Node[];
  onHold?(source: S): void;
  onRefused?(source: S, target: HTMLElement): void;
  onEnd?(): void;
}

export interface DragController<S> {
  held(): S | null;
  dragging(): boolean;
  /** Enters keyboard/controller pick-up-and-place mode for `source`. */
  hold(source: S): void;
  /** Cancels any active drag or hold; returns true if one was active. */
  release(): boolean;
  /** Re-applies valid/invalid target highlights after a DOM redraw. */
  remark(): void;
  dispose(): void;
}

export function mountDrag<S>(options: DragOptions<S>): DragController<S> {
  const { root } = options;
  const doc = root.ownerDocument;
  let held: S | null = null;
  let dragging = false;
  let ghost: HTMLElement | null = null;
  let suppressClick = false;
  let capturedPointerId: number | null = null;
  let activePress: {
    readonly pointerId: number;
    readonly element: HTMLElement;
    readonly source: S;
    readonly startX: number;
    readonly startY: number;
  } | null = null;

  const targets = (): HTMLElement[] => Array.from(root.querySelectorAll<HTMLElement>(options.targetSelector));

  const targetAt = (x: number, y: number): HTMLElement | null => {
    const hit = doc.elementFromPoint(x, y);
    const target = hit instanceof Element ? hit.closest<HTMLElement>(options.targetSelector) : null;
    return target !== null && root.contains(target) && !(target as HTMLButtonElement).disabled ? target : null;
  };

  const mark = (): void => {
    const source = held;
    for (const target of targets()) {
      target.classList.toggle('is-drop-valid', source !== null && options.accepts(source, target));
      target.classList.toggle('is-drop-invalid', source !== null && !options.accepts(source, target));
    }
    root.classList.toggle('is-holding', source !== null);
  };

  const hover = (target: HTMLElement | null): void => {
    for (const el of Array.from(root.querySelectorAll('.is-drop-target'))) {
      if (el !== target) el.classList.remove('is-drop-target');
    }
    target?.classList.add('is-drop-target');
  };

  const clearGhost = (): void => {
    ghost?.remove();
    ghost = null;
  };

  const hold = (source: S): void => {
    held = source;
    options.onHold?.(source);
    mark();
  };

  const endPress = (clearHold: boolean): void => {
    const captured = capturedPointerId;
    const wasDragging = dragging;
    activePress = null;
    dragging = false;
    capturedPointerId = null;
    if (captured !== null) {
      try { root.releasePointerCapture?.(captured); } catch { /* ignore if not captured */ }
    }
    clearGhost();
    root.classList.remove('is-dragging');
    hover(null);
    if (clearHold || wasDragging) {
      held = null;
      mark();
      options.onEnd?.();
    }
  };

  const release = (): boolean => {
    if (activePress !== null || dragging || held !== null) {
      endPress(true);
      return true;
    }
    return false;
  };

  const place = (target: HTMLElement): void => {
    const source = held;
    if (source === null) return;
    if (!options.accepts(source, target)) {
      options.onRefused?.(source, target);
      return;
    }
    held = null;
    mark();
    options.drop(source, target);
    options.onEnd?.();
  };

  const onPointerDown = (event: PointerEvent): void => {
    // Do not start a drag press while pick-up-and-place is active (allow click-to-place onto occupied slots),
    // and defer pointer capture until DRAG_START_PIXELS so ordinary stationary clicks reach the slot button (#11784 R11784-9).
    if ((event.button !== 0 && event.button !== 2) || activePress !== null || held !== null) return;
    const el = event.target instanceof Element ? event.target.closest<HTMLElement>(options.sourceSelector) : null;
    if (el === null || !root.contains(el)) return;
    const source = options.source(el, event);
    if (source === null) return;
    activePress = {
      pointerId: event.pointerId,
      element: el,
      source,
      startX: event.clientX,
      startY: event.clientY,
    };
  };

  const onPointerMove = (event: PointerEvent): void => {
    const press = activePress;
    if (press === null || event.pointerId !== press.pointerId) return;
    if (!dragging && Math.hypot(event.clientX - press.startX, event.clientY - press.startY) < DRAG_START_PIXELS) return;
    if (!dragging) {
      dragging = true;
      suppressClick = true;
      // Capture on the persistent root container once the drag actually starts so child redraws cannot detach it (#11784 R11784-6, R11784-9).
      try {
        root.setPointerCapture?.(press.pointerId);
        capturedPointerId = press.pointerId;
      } catch { /* synthetic events may not capture */ }
      hold(press.source);
      root.classList.add('is-dragging');
      ghost = doc.createElement('div');
      ghost.className = 'wy-drag-ghost wy-slot';
      ghost.append(...options.renderGhost(press.source, press.element));
      (root.closest('dialog[open]') ?? root).append(ghost);
    }
    event.preventDefault();
    if (ghost) {
      const half = ghost.offsetWidth / 2 || 24;
      ghost.style.left = `${event.clientX - half}px`;
      ghost.style.top = `${event.clientY - half}px`;
    }
    hover(targetAt(event.clientX, event.clientY));
  };

  const onPointerUp = (event: PointerEvent): void => {
    const press = activePress;
    if (press === null || event.pointerId !== press.pointerId) return;
    const wasDragging = dragging;
    const source = press.source;
    const dropTarget = wasDragging ? targetAt(event.clientX, event.clientY) : null;
    endPress(wasDragging);
    if (wasDragging) {
      setTimeout(() => { suppressClick = false; }, 0);
      if (dropTarget) {
        if (options.accepts(source, dropTarget)) options.drop(source, dropTarget);
        else options.onRefused?.(source, dropTarget);
      }
    }
  };

  const onPointerCancel = (event: PointerEvent): void => {
    if (activePress !== null && event.pointerId === activePress.pointerId) {
      endPress(true);
    }
  };

  const onLostPointerCapture = (event: PointerEvent): void => {
    if (event.target === root && capturedPointerId !== null && event.pointerId === capturedPointerId) {
      endPress(true);
    }
  };

  const onContextMenu = (event: MouseEvent): void => {
    if (suppressClick) {
      event.preventDefault();
      event.stopPropagation();
    }
  };

  const onClick = (event: MouseEvent): void => {
    if (suppressClick) {
      suppressClick = false;
      event.preventDefault();
      event.stopPropagation();
      return;
    }
    if (held === null) return;
    const target = event.target instanceof Element ? event.target.closest<HTMLElement>(options.targetSelector) : null;
    if (target === null || !root.contains(target)) return;
    event.preventDefault();
    event.stopPropagation();
    place(target);
  };

  const onBack = (event: Event): void => {
    if (release()) event.preventDefault();
  };

  const onKeyDown = (event: KeyboardEvent): void => {
    if (event.code === 'Escape' && release()) {
      event.preventDefault();
      event.stopImmediatePropagation();
    }
  };

  const onBlur = (): void => { release(); };

  root.addEventListener('pointerdown', onPointerDown);
  root.addEventListener('click', onClick, true);
  root.addEventListener('contextmenu', onContextMenu, true);
  root.addEventListener(BACK_EVENT, onBack);
  doc.addEventListener('pointermove', onPointerMove, true);
  doc.addEventListener('pointerup', onPointerUp, true);
  doc.addEventListener('pointercancel', onPointerCancel, true);
  root.addEventListener('lostpointercapture', onLostPointerCapture);
  doc.addEventListener('keydown', onKeyDown, true);
  doc.defaultView?.addEventListener('blur', onBlur);

  return {
    held: () => held,
    dragging: () => dragging,
    hold,
    release,
    remark: mark,
    dispose() {
      release();
      root.removeEventListener('pointerdown', onPointerDown);
      root.removeEventListener('click', onClick, true);
      root.removeEventListener('contextmenu', onContextMenu, true);
      root.removeEventListener(BACK_EVENT, onBack);
      doc.removeEventListener('pointermove', onPointerMove, true);
      doc.removeEventListener('pointerup', onPointerUp, true);
      doc.removeEventListener('pointercancel', onPointerCancel, true);
      root.removeEventListener('lostpointercapture', onLostPointerCapture);
      doc.removeEventListener('keydown', onKeyDown, true);
      doc.defaultView?.removeEventListener('blur', onBlur);
    },
  };
}
