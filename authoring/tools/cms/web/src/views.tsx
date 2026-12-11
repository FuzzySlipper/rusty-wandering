import { useEffect } from 'preact/hooks';
import { openSibling, useView } from './host/route';
import { parseView, pluginOf, type PluginId, type Route } from './router';

/**
 * The page a plugin shows for its current view. A view another plugin owns (an old `#golden-towns/…` link moved onto
 * `world`, say) is handed to that plugin, replacing the history entry; an empty or unknown view shows `fallback`.
 */
export function usePluginRoute(plugin: PluginId, fallback: Route): Route {
  const view = useView();
  const parsed = parseView(view);
  const owner = parsed ? pluginOf(parsed.page) : plugin;
  useEffect(() => {
    if (owner !== plugin) openSibling(owner, view, true);
  }, [owner, plugin, view]);
  return parsed && owner === plugin ? parsed : fallback;
}
