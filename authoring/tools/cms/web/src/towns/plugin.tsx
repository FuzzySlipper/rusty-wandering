import css from '../../style.css';
import { mountPlugin } from '../host/mount';
import { Shell, type NavEntry } from '../host/Shell';
import { StudioPluginContext } from '@asset-studio/plugin-kit';
import { TownBlocksPage } from '../pages/TownBlocksPage';
import { TownsPage } from '../pages/TownsPage';
import { PLUGINS, SIBLINGS, activeSection, townBlocksUrl, townsUrl } from '../router';
import { usePluginRoute } from '../views';

const NAV = (): NavEntry[] => [
  { section: 'golden-towns', label: 'Golden-seed towns', href: townsUrl() },
  { section: 'town-blocks', label: 'Town blocks', href: townBlocksUrl() },
];

/** The town blocks and the towns the golden seed lays from them: one kit, flicked between. */
function Towns() {
  const route = usePluginRoute(PLUGINS.towns, { page: 'golden-towns' });
  return (
    <Shell nav={NAV()} active={activeSection(route)}>
      {route.page === 'town-blocks' ? <TownBlocksPage blockKey={route.key} /> : <TownsPage slug={route.page === 'golden-towns' ? route.slug : undefined} />}
    </Shell>
  );
}

/** Studio's `tab` slot. */
export function mount(container: HTMLElement, ctx: StudioPluginContext) {
  return mountPlugin(container, ctx, { css, siblings: SIBLINGS }, () => <Towns />);
}
