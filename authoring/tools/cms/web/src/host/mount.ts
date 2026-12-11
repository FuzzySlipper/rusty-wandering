import { render, type ComponentChildren } from 'preact';
import { attachApiBase } from './api';
import { attachRouteHost, followPluginLink } from './route';
import type { StudioPluginContext } from './studio';

/** The stylesheet is scoped under this class, so it styles the plugin's tree and nothing of Studio's. */
export const ROOT_CLASS = 'wandering-cms';

export interface PluginMount {
  /** The plugins' stylesheet, as text. */
  css: string;
  /** The project's plugins whose links open in place. */
  siblings: readonly string[];
  /** An extra class on the root, for a slot's own layout. */
  className?: string;
}

/**
 * Mount a Preact tree as a Studio plugin: attach the API base and the route host, scope the stylesheet, and follow
 * links to sibling plugins in place. Returns the dispose function Studio calls on unmount.
 */
export async function mountPlugin(container: HTMLElement, ctx: StudioPluginContext, options: PluginMount, tree: () => ComponentChildren) {
  const stopRoutes = attachRouteHost(ctx, options.siblings);
  await attachApiBase(ctx.extBase, ctx.apiBase);
  const style = document.createElement('style');
  style.textContent = options.css;
  const root = document.createElement('div');
  root.className = [ROOT_CLASS, options.className].filter(Boolean).join(' ');
  root.addEventListener('click', followPluginLink);
  container.replaceChildren(style, root);
  render(tree(), root);
  return () => {
    stopRoutes();
    render(null, root);
    root.removeEventListener('click', followPluginLink);
  };
}
