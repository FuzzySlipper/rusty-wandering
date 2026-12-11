import {
  bindMasterDetailKeys,
  createSessionStore,
  getCurrentView,
  go as goKit,
  studioUrl,
  subscribeView,
  syncView,
  targetOfHref,
  type StudioJobRecord,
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

/** The arrow keys (← and → or ↑ and ↓, or j and k) flick through `order`, wrapping, by following the link each key leads to. */
export function useFlick(order: readonly string[], active: string | undefined, href: (key: string) => string): void {
  useEffect(() => {
    if (!active) return;
    return bindMasterDetailKeys({ getItems: () => order, getActiveId: () => active, onSelect: key => go(href(key)), wrap: true });
  }, [active, order.join('\n')]);
}

/** How a Studio tool job ended (#11517): `done`, `failed` or `canceled`, with Studio's error and the job's last log lines. */
export interface StudioJobEnd {
  status: StudioJobRecord['status'];
  error?: string;
  tail: string[];
}

const JOB_TAIL_LINES = 12;

/** Follow a Studio job's events (`/jobs/<id>/events`) to its end, passing each log line on as it comes. */
export function followStudioJob(jobId: string, onLine?: (line: string) => void): Promise<StudioJobEnd> {
  return new Promise((resolve, reject) => {
    const tail: string[] = [];
    const events = new EventSource(studioUrl(`/jobs/${encodeURIComponent(jobId)}/events`));
    const read = (event: Event) => JSON.parse((event as MessageEvent<string>).data) as { line?: string; status?: StudioJobRecord['status']; error?: string };
    events.addEventListener('log', event => {
      const line = read(event).line ?? '';
      tail.push(line);
      if (tail.length > JOB_TAIL_LINES) tail.shift();
      onLine?.(line);
    });
    events.addEventListener('done', event => {
      events.close();
      const end = read(event);
      resolve({ status: end.status ?? 'failed', error: end.error, tail });
    });
    // EventSource reconnects by itself (Studio replays the log); only a closed stream is an end.
    events.onerror = () => {
      if (events.readyState === EventSource.CLOSED) reject(new Error(`Lost the events of Studio job ${jobId}.`));
    };
  });
}
