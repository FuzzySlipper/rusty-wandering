/**
 * What Asset Studio hands a plugin module (asset-studio `apps/studio-web/src/PluginTabView.tsx`): the parts these
 * plugins use. Studio owns the URL (`?p=…&wt=…&tab=plugin:ID&view=/…`), history and the project's API.
 */
export interface StudioPluginContext {
  projectId: string;
  pluginId: string;
  /** Studio's API for this project (or worktree instance): `/api/v1/p/<project>[@<worktree>]`. */
  apiBase: string;
  /** Where Studio proxies this plugin's service: `<apiBase>/ext/<plugin>`. */
  extBase: string;
  /** The view from `&view=` when the plugin mounts. */
  route: string;
  navigate: (path: string, opts?: { replace?: boolean }) => void;
  onRouteChange: (listener: (path: string) => void) => () => void;
  openPlugin: (pluginId: string, route?: string, opts?: { replace?: boolean }) => void;
  openAsset: (assetId: string) => void;
  toast: (message: string) => void;
}

export interface StudioAsset {
  id: string;
  name: string;
  category: string;
  kind: string;
  path: string;
  contentHash: string;
}

export interface StudioPluginInspectorContext extends StudioPluginContext {
  asset: StudioAsset;
}
