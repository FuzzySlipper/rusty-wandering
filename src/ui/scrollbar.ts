/**
 * Drawn scrollbar for overflowing game surfaces in Servo (after rusty-dagger's `scrollbar.ts`).
 * Servo draws no native scrollbar, so long surfaces (Settings, Debug Starts, Lists) stay legible
 * and draggable by pointer while remaining non-focusable for keyboard/controller navigation.
 */
export interface Scrollbar {
  update(): void;
  dispose(): void;
}

const MIN_THUMB_REM = 2;
const PAGE_SHARE = 0.9;

export function mountScrollbar(scroller: HTMLElement): Scrollbar {
  const doc = scroller.ownerDocument;
  scroller.classList.add('wy-scrollable');
  const track = doc.createElement('div');
  track.className = 'wy-scrollbar';
  track.setAttribute('aria-hidden', 'true');
  const thumb = doc.createElement('div');
  thumb.className = 'wy-scrollbar-thumb';
  track.append(thumb);
  scroller.append(track);

  const rem = (): number => parseFloat(doc.defaultView?.getComputedStyle(doc.documentElement).fontSize ?? '') || 16;
  const range = (): number => Math.max(0, scroller.scrollHeight - scroller.clientHeight);
  let thumbHeight = 0;

  const update = (): void => {
    const view = scroller.clientHeight;
    const content = scroller.scrollHeight;
    const travel = range();
    track.hidden = travel <= 1 || view <= 0;
    if (track.hidden) return;
    thumbHeight = Math.min(view, Math.max(MIN_THUMB_REM * rem(), view * view / content));
    track.style.transform = `translateY(${scroller.scrollTop}px)`;
    track.style.height = `${view}px`;
    thumb.style.height = `${thumbHeight}px`;
    thumb.style.transform = `translateY(${(view - thumbHeight) * scroller.scrollTop / travel}px)`;
  };

  let grab: { pointer: number; startY: number; startScroll: number } | null = null;
  const onDown = (event: PointerEvent): void => {
    if (event.button !== 0 || track.hidden) return;
    event.preventDefault();
    event.stopPropagation();
    if (event.target === thumb) {
      grab = { pointer: event.pointerId, startY: event.clientY, startScroll: scroller.scrollTop };
      thumb.setPointerCapture?.(event.pointerId);
      thumb.classList.add('is-dragging');
      return;
    }
    const at = thumb.getBoundingClientRect();
    const direction = event.clientY < at.top ? -1 : event.clientY > at.bottom ? 1 : 0;
    scroller.scrollTop += direction * scroller.clientHeight * PAGE_SHARE;
    update();
  };
  const onMove = (event: PointerEvent): void => {
    if (grab === null || event.pointerId !== grab.pointer) return;
    const free = scroller.clientHeight - thumbHeight;
    if (free <= 0) return;
    scroller.scrollTop = grab.startScroll + (event.clientY - grab.startY) * range() / free;
    update();
  };
  const onUp = (event: PointerEvent): void => {
    if (grab === null || event.pointerId !== grab.pointer) return;
    grab = null;
    thumb.classList.remove('is-dragging');
  };

  track.addEventListener('pointerdown', onDown);
  thumb.addEventListener('pointermove', onMove);
  thumb.addEventListener('pointerup', onUp);
  thumb.addEventListener('pointercancel', onUp);
  thumb.addEventListener('lostpointercapture', onUp);
  scroller.addEventListener('scroll', update, { passive: true });
  const Observer = doc.defaultView?.ResizeObserver;
  const resized = Observer ? new Observer(update) : null;
  resized?.observe(scroller);
  update();

  return {
    update,
    dispose() {
      scroller.removeEventListener('scroll', update);
      resized?.disconnect();
      track.remove();
    },
  };
}
