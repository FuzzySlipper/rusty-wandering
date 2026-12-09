export type Route =
  | { page: 'overview' }
  | { page: 'listing'; category: string }
  | { page: 'record'; id: string }
  | { page: 'provenance' }
  | { page: 'search'; term: string }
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
  | { page: 'globe'; folder?: string };

const encode = (value: string): string => encodeURIComponent(value);

export const listingUrl = (category: string): string => `#${encode(category)}`;
export const recordUrl = (id: string): string => `#record/${encode(id)}`;
export const searchUrl = (term: string): string => `#search/${encode(term)}`;
export const caveUrl = (id: string): string => `#cave/${encode(id)}`;
export const atlasUrl = (ref?: string): string => (ref ? `#atlas/${encode(ref)}` : '#atlas');
export const undergroundUrl = (): string => '#underground';
export const traversalUrl = (name?: string): string => (name ? `#traversal/${encode(name)}` : '#traversal');
export const towersUrl = (index?: number): string => (index === undefined ? '#towers' : `#towers/${index}`);
/** The ruin canyons' structures (#11286, #11287), or one of them by its index. */
export const canyonStructuresUrl = (index?: number): string => (index === undefined ? '#canyon-structures' : `#canyon-structures/${index}`);
/** The town blocks (#11401), or one of them by its key. */
export const townBlocksUrl = (key?: string): string => (key ? `#town-blocks/${encode(key)}` : '#town-blocks');
/** The towns on the golden seed (#11404), or one of them by its slug. */
export const townsUrl = (slug?: string): string => (slug ? `#golden-towns/${encode(slug)}` : '#golden-towns');
export const influencesUrl = (): string => '#influences';
/** The globe sketch (WorldSketch, #11503), showing one of its runs by folder name. */
export const globeUrl = (folder?: string): string => (folder ? `#globe/${encode(folder)}` : '#globe');
/** The relief view (#11263), looking at x, z (world metres) from km away. */
export const reliefUrl = (view?: { x: number; z: number; km: number }): string =>
  view ? `#relief/${Math.round(view.x)},${Math.round(view.z)},${Math.round(view.km)}` : '#relief';
export const systemUrl = (level: string, id: string): string => `#system/${encode(level)}/${encode(id)}`;

export function parseHash(hash: string): Route {
  const [head, ...rest] = hash.replace(/^#/, '').split('/');
  const tail = decodeURIComponent(rest.join('/'));
  switch (head) {
    case '':
    case 'overview':
      return { page: 'overview' };
    case 'record':
      return { page: 'record', id: tail };
    case 'provenance':
      return { page: 'provenance' };
    case 'search':
      return { page: 'search', term: tail };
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
    case 'system': {
      const level = decodeURIComponent(rest[0] ?? 'fine');
      const id = decodeURIComponent(rest.slice(1).join('/'));
      return { page: 'system', level, id };
    }
    default:
      return { page: 'listing', category: decodeURIComponent(head) };
  }
}

/** The navigation entry a route belongs to: a record page highlights its category. */
export function activeSection(route: Route): string {
  switch (route.page) {
    case 'listing':
      return route.category;
    case 'record':
      return route.id.split('-')[0];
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
