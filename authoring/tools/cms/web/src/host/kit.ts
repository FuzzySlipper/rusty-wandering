import {
  bindMasterDetailKeys,
  createSessionStore,
  getCurrentView,
  go as goKit,
  subscribeView,
  syncView,
  targetOfHref,
} from '@asset-studio/plugin-kit';
import { useEffect, useState } from 'preact/hooks';

/**
 * The Preact side of @asset-studio/plugin-kit (#11517): the kit keeps the route, the session store and the review store;
 * these hooks let a page re-render when they change. What a view, a session key or a review subject means stays in the
 * pages.
 */

/** The current view (`&view=`), re-rendering when it changes. */
export function useView(): string {
  const [shown, setShown] = useState(getCurrentView());
  useEffect(() => {
    setShown(getCurrentView());
    return subscribeView(setShown);
  }, []);
  return shown;
}

const session = createSessionStore('wandering-cms');

/** State that survives a page change within the browser tab, keyed per view. */
export function useSessionState<T>(key: string, initial: T): [T, (value: T) => void] {
  const [value, setValue] = useState<T>(() => session.get(key, initial));
  useEffect(() => setValue(session.get(key, initial)), [key]);
  return [value, next => setValue(session.set(key, next, initial))];
}

/** Follow a link from code (a key that flicks to the next block, a run that finished): in place for a sibling plugin. */
export function go(href: string, replace = false): void {
  if (!goKit(href, replace)) location.href = href;
}

/** Record in Studio's URL the view a page already shows (a picked element, a camera come to rest), without showing it again. */
export function syncHref(href: string): void {
  const target = targetOfHref(href);
  if (target) syncView(target.view);
}

/** ← and → (or j and k) flick through `order`, wrapping, by following the link each key leads to. */
export function useFlick(order: readonly string[], active: string | undefined, href: (key: string) => string): void {
  useEffect(() => {
    if (!active) return;
    return bindMasterDetailKeys({ getItems: () => order, getActiveId: () => active, onSelect: key => go(href(key)), wrap: true });
  }, [active, order.join('\n')]);
}
