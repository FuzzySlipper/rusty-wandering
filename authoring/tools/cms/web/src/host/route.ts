import { useEffect, useState } from 'preact/hooks';
import type { StudioPluginContext } from './studio';

/**
 * A plugin's view lives in Studio's URL as `&view=/atlas/5,2-19,32`. Studio owns history: `navigate` pushes the view,
 * Back/Forward come back through `onRouteChange`, and `openPlugin` moves to a sibling plugin of the same project.
 */
interface RouteHost {
  pluginId: string;
  siblings: ReadonlySet<string>;
  navigate: StudioPluginContext['navigate'];
  openPlugin: StudioPluginContext['openPlugin'];
}

let host: RouteHost | null = null;
let view = '';
/** The view the page was opened on, if this plugin is the first of the project's to mount in it; else null. */
let landing: string | null = null;
/** Marks the page once any of the project's plugins has mounted (each plugin is its own module, so a global). */
const PAGE_MARK = '__wanderingCmsMounted';
const listeners = new Set<(view: string) => void>();

/** Attach to Studio; `siblings` are the project's plugins whose links open in place rather than reload the page. */
export function attachRouteHost(ctx: StudioPluginContext, siblings: readonly string[]): () => void {
  host = { pluginId: ctx.pluginId, siblings: new Set([ctx.pluginId, ...siblings]), navigate: ctx.navigate, openPlugin: ctx.openPlugin };
  view = ctx.route;
  const page = window as unknown as Record<string, unknown>;
  landing = page[PAGE_MARK] ? null : ctx.route;
  page[PAGE_MARK] = true;
  return ctx.onRouteChange(next => showView(next, true));
}

export const currentView = (): string => view;

/**
 * Whether the page was opened on `path` (a link), rather than reached by switching tabs. Studio's sidebar keeps the
 * previous tab's view when it switches plugins, so a view another plugin owns is only followed when it came by a link.
 */
export const openedOn = (path: string): boolean => landing === path;

export function onViewChange(listener: (view: string) => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/** Show a view of this plugin; `fromHost` is a change Studio already made to its URL (Back/Forward). */
export function showView(next: string, fromHost = false, replace = false): void {
  view = next;
  if (!fromHost) host?.navigate(next, { replace });
  for (const listener of listeners) listener(next);
}

/** Hand a view to the sibling plugin that owns it, in place of this one (an old link, or a link across plugins). */
export function openSibling(pluginId: string, path: string, replace = false): void {
  if (!host || pluginId === host.pluginId) showView(path, false, replace);
  else host.openPlugin(pluginId, path, { replace });
}

/** The current view, re-rendering when it changes. */
export function useView(): string {
  const [shown, setShown] = useState(view);
  useEffect(() => {
    setShown(view);
    return onViewChange(setShown);
  }, []);
  return shown;
}

/**
 * The Studio URL of a plugin's view, so a link opens in a new tab and survives a reload. It keeps the page's project
 * and worktree (`p`, `wt`).
 */
export function link(pluginId: string, path: string): string {
  const current = new URLSearchParams(location.search);
  const params = new URLSearchParams();
  for (const key of ['p', 'wt']) {
    const value = current.get(key);
    if (value) params.set(key, value);
  }
  params.set('tab', `plugin:${pluginId}`);
  if (path) params.set('view', path);
  return `?${params}`;
}

/** The sibling plugin and view an href leads to, or null when it leads anywhere else. */
export function targetOfHref(href: string): { pluginId: string; view: string } | null {
  if (!host) return null;
  const url = new URL(href, location.href);
  if (url.origin !== location.origin || url.pathname !== location.pathname) return null;
  const here = new URLSearchParams(location.search);
  const params = url.searchParams;
  if ((params.get('p') ?? '') !== (here.get('p') ?? '') || (params.get('wt') ?? '') !== (here.get('wt') ?? '')) return null;
  const tab = params.get('tab') ?? '';
  const pluginId = tab.startsWith('plugin:') ? tab.slice('plugin:'.length) : '';
  if (!host.siblings.has(pluginId)) return null;
  return { pluginId, view: params.get('view') ?? '' };
}

/**
 * Record in Studio's URL the view a page already shows (a picked element, a camera come to rest), replacing the history
 * entry; the page is not shown again.
 */
export function syncView(href: string): void {
  const target = targetOfHref(href);
  if (!host || !target || target.pluginId !== host.pluginId || target.view === view) return;
  view = target.view;
  host.navigate(view, { replace: true });
}

/** Follow a link from code (a key that flicks to the next block, a run that finished). */
export function go(href: string, replace = false): void {
  const target = targetOfHref(href);
  if (target) openSibling(target.pluginId, target.view, replace);
  else location.href = href;
}

/** A plain click on a link to a sibling plugin's view changes the view in place; any other click is the browser's. */
export function followPluginLink(event: MouseEvent): void {
  if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
  const anchor = (event.target as Element | null)?.closest?.('a[href]') as HTMLAnchorElement | null;
  if (!anchor || (anchor.target && anchor.target !== '_self') || anchor.hasAttribute('download')) return;
  const target = targetOfHref(anchor.href);
  if (!target) return;
  event.preventDefault();
  openSibling(target.pluginId, target.view);
}
