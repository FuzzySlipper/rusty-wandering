import { link } from '@asset-studio/plugin-kit';

/**
 * Rusty Wandering's pages and the Studio plugin each lives in. A page's view is the path the standalone CMS had as its
 * hash (`#atlas/5,2-19,32` is `&view=/atlas/5,2-19,32`), so an old link maps to its plugin's view by moving the hash.
 */
export type Route =
  | { page: 'atlas'; ref?: string }
  | { page: 'relief'; view?: { x: number; z: number; km: number } }
  | { page: 'caves' }
  | { page: 'cave'; id: string }
  | { page: 'underground' }
  | { page: 'influences' }
  | { page: 'system'; level: string; id: string }
  | { page: 'traversal' }
  | { page: 'towers' }
  | { page: 'tower'; index: number }
  | { page: 'canyon-structures' }
  | { page: 'canyon-structure'; index: number }
  | { page: 'spot'; name: string }
  | { page: 'town-blocks'; key?: string }
  | { page: 'golden-towns'; slug?: string }
  | { page: 'globe'; folder?: string }
  | { page: 'culture'; tradition?: string }
  | { page: 'people'; settlement?: string }
  | { page: 'wildlife'; kind?: string }
  | { page: 'music'; bucket?: string };

/** The project's plugins (asset-studio.json). */
export const PLUGINS = { world: 'world', towns: 'towns', globe: 'globe', culture: 'culture-map', people: 'people-census', music: 'music', inspector: 'wandering-inspector' } as const;
export type PluginId = (typeof PLUGINS)[keyof typeof PLUGINS];
export const SIBLINGS: readonly string[] = Object.values(PLUGINS);

/** The plugin that shows a page. */
export function pluginOf(page: Route['page']): PluginId {
  switch (page) {
    case 'town-blocks':
    case 'golden-towns':
      return PLUGINS.towns;
    case 'globe':
      return PLUGINS.globe;
    case 'culture':
      return PLUGINS.culture;
    case 'people':
      return PLUGINS.people;
    case 'music':
      return PLUGINS.music;
    default:
      return PLUGINS.world;
  }
}

const encode = (value: string): string => encodeURIComponent(value);
const world = (path: string): string => link(PLUGINS.world, path);

export const caveUrl = (id: string): string => world(`/cave/${encode(id)}`);
export const cavesUrl = (): string => world('/caves');
export const atlasUrl = (ref?: string): string => world(ref ? `/atlas/${encode(ref)}` : '/atlas');
export const undergroundUrl = (): string => world('/underground');
export const traversalUrl = (name?: string): string => world(name ? `/traversal/${encode(name)}` : '/traversal');
export const towersUrl = (index?: number): string => world(index === undefined ? '/towers' : `/towers/${index}`);
/** The ruin canyons' structures (#11286, #11287), or one of them by its index. */
export const canyonStructuresUrl = (index?: number): string => world(index === undefined ? '/canyon-structures' : `/canyon-structures/${index}`);
/** The town blocks (#11401), or one of them by its key. */
export const townBlocksUrl = (key?: string): string => link(PLUGINS.towns, key ? `/town-blocks/${encode(key)}` : '/town-blocks');
/** The towns on the golden seed (#11404), or one of them by its slug. */
export const townsUrl = (slug?: string): string => link(PLUGINS.towns, slug ? `/golden-towns/${encode(slug)}` : '/golden-towns');
export const influencesUrl = (): string => world('/influences');
/** The globe sketch (WorldSketch, #11503), showing one of its runs by folder name. */
export const globeUrl = (folder?: string): string => link(PLUGINS.globe, folder ? `/globe/${encode(folder)}` : '/globe');
/** The culture catalog on the golden seed (#11565), with one tradition picked. */
export const cultureUrl = (tradition?: string): string => link(PLUGINS.culture, tradition ? `/culture/${encode(tradition)}` : '/culture');
/** The deterministic people census on the golden seed (#11637), optionally focused on one settlement key. */
export const peopleUrl = (settlement?: string): string => link(PLUGINS.people, settlement ? `/people/${encode(settlement)}` : '/people');
/** The wildlife chart on the golden seed (#10616), optionally focused on one kind. */
export const wildlifeUrl = (kind?: string): string => world(kind ? `/wildlife/${encode(kind)}` : '/wildlife');
export const musicUrl = (bucket?: string): string => link(PLUGINS.music, bucket ? `/music/${encode(bucket)}` : '/music');
/** The relief view (#11263), looking at x, z (world metres) from km away. */
export const reliefUrl = (view?: { x: number; z: number; km: number }): string =>
  world(view ? `/relief/${Math.round(view.x)},${Math.round(view.z)},${Math.round(view.km)}` : '/relief');
export const systemUrl = (level: string, id: string): string => world(`/system/${encode(level)}/${encode(id)}`);

/** The page a view shows, or null for an empty or unknown view (the plugin shows its first page). */
export function parseView(view: string): Route | null {
  const [head, ...rest] = view.replace(/^[#/]+/, '').split('/');
  const tail = decodeURIComponent(rest.join('/'));
  switch (head) {
    case 'atlas':
      return { page: 'atlas', ref: tail || undefined };
    case 'caves':
      return { page: 'caves' };
    case 'cave':
      return { page: 'cave', id: tail };
    case 'underground':
      return { page: 'underground' };
    case 'traversal':
      return tail ? { page: 'spot', name: tail } : { page: 'traversal' };
    case 'influences':
      return { page: 'influences' };
    case 'relief': {
      const [x, z, km] = tail.split(',').map(Number);
      return { page: 'relief', view: [x, z, km].every(Number.isFinite) && km > 0 ? { x, z, km } : undefined };
    }
    case 'towers':
      return tail ? { page: 'tower', index: Number(tail) } : { page: 'towers' };
    case 'canyon-structures':
      return tail ? { page: 'canyon-structure', index: Number(tail) } : { page: 'canyon-structures' };
    case 'town-blocks':
      return { page: 'town-blocks', key: tail || undefined };
    case 'golden-towns':
      return { page: 'golden-towns', slug: tail || undefined };
    case 'globe':
      return { page: 'globe', folder: tail || undefined };
    case 'culture':
      return { page: 'culture', tradition: tail || undefined };
    case 'people':
      return { page: 'people', settlement: tail || undefined };
    case 'wildlife':
      return { page: 'wildlife', kind: tail || undefined };
    case 'music':
      return { page: 'music', bucket: tail || undefined };
    case 'system': {
      const level = decodeURIComponent(rest[0] ?? 'fine');
      const id = decodeURIComponent(rest.slice(1).join('/'));
      return { page: 'system', level, id };
    }
    default:
      return null;
  }
}

/** The navigation entry a route belongs to: a detail page highlights its index. */
export function activeSection(route: Route): string {
  switch (route.page) {
    case 'cave':
      return 'caves';
    case 'system':
      return 'underground';
    case 'spot':
      return 'traversal';
    case 'tower':
      return 'towers';
    case 'canyon-structure':
      return 'canyon-structures';
    default:
      return route.page;
  }
}
