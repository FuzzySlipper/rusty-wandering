import css from '../../style.css';
import { mountPlugin } from '../host/mount';
import { Shell, type NavEntry } from '../host/Shell';
import { StudioPluginContext } from '@asset-studio/plugin-kit';
import { CanyonStructurePage, CanyonStructuresPage } from '../pages/CanyonStructuresPage';
import { AtlasPage } from '../pages/AtlasPage';
import { CavePage, CavesPage } from '../pages/CavesPage';
import { InfluencesPage } from '../pages/InfluencesPage';
import { ReliefPage } from '../pages/ReliefPage';
import { TowerPage, TowersPage } from '../pages/TowersPage';
import { TraversalPage, TraversalSpotPage } from '../pages/TraversalPage';
import { SystemPage, UndergroundPage } from '../pages/UndergroundPage';
import { WildlifePage } from '../pages/WildlifePage';
import {
  PLUGINS,
  SIBLINGS,
  activeSection,
  atlasUrl,
  canyonStructuresUrl,
  cavesUrl,
  influencesUrl,
  reliefUrl,
  towersUrl,
  traversalUrl,
  undergroundUrl,
  wildlifeUrl,
  type Route,
} from '../router';
import { usePluginRoute } from '../views';
import { GoldenProvider, GoldenStatus } from './golden';

/** The golden-seed export's pages, over one export and one service (one cave lock). */
const NAV = (): NavEntry[] => [
  { section: 'atlas', label: 'Atlas', href: atlasUrl() },
  { section: 'relief', label: 'Relief (3D)', href: reliefUrl() },
  { section: 'influences', label: 'Terrain influences', href: influencesUrl() },
  { section: 'caves', label: 'Caves', href: cavesUrl() },
  { section: 'underground', label: 'Underground plan', href: undergroundUrl() },
  { section: 'towers', label: 'Buried ancient towers', href: towersUrl() },
  { section: 'canyon-structures', label: "Ruin canyons' structures", href: canyonStructuresUrl() },
  { section: 'traversal', label: 'Traversal spots', href: traversalUrl() },
  { section: 'wildlife', label: 'Wildlife', href: wildlifeUrl() },
];

function renderPage(route: Route) {
  switch (route.page) {
    case 'relief':
      return <ReliefPage initialView={route.view} />;
    case 'influences':
      return <InfluencesPage />;
    case 'caves':
      return <CavesPage />;
    case 'cave':
      return <CavePage id={route.id} />;
    case 'underground':
      return <UndergroundPage />;
    case 'system':
      return <SystemPage level={route.level} id={route.id} />;
    case 'towers':
      return <TowersPage />;
    case 'tower':
      return <TowerPage index={route.index} />;
    case 'canyon-structures':
      return <CanyonStructuresPage />;
    case 'canyon-structure':
      return <CanyonStructurePage index={route.index} />;
    case 'traversal':
      return <TraversalPage />;
    case 'spot':
      return <TraversalSpotPage name={route.name} />;
    case 'wildlife':
      return <WildlifePage initialKind={route.kind} />;
    case 'atlas':
    default:
      return <AtlasPage initialRef={route.page === 'atlas' ? route.ref : undefined} />;
  }
}

function World() {
  const route = usePluginRoute(PLUGINS.world, { page: 'atlas' });
  return (
    <GoldenProvider>
      <Shell nav={NAV()} active={activeSection(route)} status={<GoldenStatus />}>
        {renderPage(route)}
      </Shell>
    </GoldenProvider>
  );
}

/** Studio's `tab` slot. */
export function mount(container: HTMLElement, ctx: StudioPluginContext) {
  return mountPlugin(container, ctx, { css, siblings: SIBLINGS }, () => <World />);
}
