import { useEffect } from 'preact/hooks';
import { openedOn, openSibling, showView } from '@asset-studio/plugin-kit';
import { useView } from './host/kit';
import { parseView, pluginOf, type PluginId, type Route } from './router';

/**
 * The page a plugin shows for its current view; an empty or unknown view shows `fallback`. A view another plugin owns
 * is handed to that plugin, replacing the history entry, when the page was opened on it (an old `#golden-towns/…` link
 * moved onto `world`, say). Reached by a tab switch, it is the previous tab's view, which Studio keeps: it is dropped.
 */
export function usePluginRoute(plugin: PluginId, fallback: Route): Route {
  const view = useView();
  const parsed = parseView(view);
  const owner = parsed ? pluginOf(parsed.page) : plugin;
  useEffect(() => {
    if (owner === plugin) return;
    if (openedOn(view)) openSibling(owner, view, true);
    else showView('', false, true);
  }, [owner, plugin, view]);
  return parsed && owner === plugin ? parsed : fallback;
}
