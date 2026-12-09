import { useEffect, useState } from 'preact/hooks';
import { apiRequest } from './api';
import { activeSection, atlasUrl, canyonStructuresUrl, globeUrl, influencesUrl, listingUrl, parseHash, reliefUrl, searchUrl, towersUrl, townBlocksUrl, townsUrl, traversalUrl, undergroundUrl, type Route } from './router';
import { useApp } from './state';
import { Empty } from './components/ui';
import { OverviewPage } from './pages/OverviewPage';
import { ListingPage } from './pages/ListingPage';
import { RecordPage } from './pages/RecordPage';
import { ProvenancePage } from './pages/ProvenancePage';
import { SearchPage } from './pages/SearchPage';
import { AtlasPage } from './pages/AtlasPage';
import { CavePage, CavesPage } from './pages/CavesPage';
import { SystemPage, UndergroundPage } from './pages/UndergroundPage';
import { TraversalPage, TraversalSpotPage } from './pages/TraversalPage';
import { InfluencesPage } from './pages/InfluencesPage';
import { ReliefPage } from './pages/ReliefPage';
import { TowerPage, TowersPage } from './pages/TowersPage';
import { TownBlocksPage } from './pages/TownBlocksPage';
import { TownsPage } from './pages/TownsPage';
import { CanyonStructurePage, CanyonStructuresPage } from './pages/CanyonStructuresPage';
import { GlobePage } from './pages/GlobePage';

interface GitStatus {
  gitAvailable: boolean;
  modified: Array<{ status: string; path: string }>;
}

function renderRoute(route: Route) {
  switch (route.page) {
    case 'overview':
      return <OverviewPage />;
    case 'listing':
      return <ListingPage category={route.category} />;
    case 'record':
      return <RecordPage id={route.id} />;
    case 'provenance':
      return <ProvenancePage />;
    case 'search':
      return <SearchPage term={route.term} />;
    case 'atlas':
      return <AtlasPage initialRef={route.ref} />;
    case 'caves':
      return <CavesPage />;
    case 'cave':
      return <CavePage id={route.id} />;
    case 'underground':
      return <UndergroundPage />;
    case 'influences':
      return <InfluencesPage />;
    case 'relief':
      return <ReliefPage initialView={route.view} />;
    case 'towers':
      return <TowersPage />;
    case 'tower':
      return <TowerPage index={route.index} />;
    case 'canyon-structures':
      return <CanyonStructuresPage />;
    case 'canyon-structure':
      return <CanyonStructurePage index={route.index} />;
    case 'system':
      return <SystemPage level={route.level} id={route.id} />;
    case 'traversal':
      return <TraversalPage />;
    case 'spot':
      return <TraversalSpotPage name={route.name} />;
    case 'town-blocks':
      return <TownBlocksPage blockKey={route.key} />;
    case 'golden-towns':
      return <TownsPage slug={route.slug} />;
    case 'globe':
      return <GlobePage folder={route.folder} />;
  }
}

export function App() {
  const { catalog, loading, error, refreshCatalog } = useApp();
  const [route, setRoute] = useState<Route>(() => parseHash(window.location.hash));
  const [query, setQuery] = useState('');
  const [git, setGit] = useState<GitStatus | null>(null);

  useEffect(() => {
    const onHashChange = () => {
      setRoute(parseHash(window.location.hash));
      window.scrollTo(0, 0);
    };
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);

  useEffect(() => {
    apiRequest<GitStatus>('/api/workspace/status').then(setGit).catch(() => setGit(null));
  }, [route.page]);

  const section = activeSection(route);
  const atlas = route.page === 'atlas' || route.page === 'cave' || route.page === 'underground' || route.page === 'system' || route.page === 'spot' || route.page === 'influences' || route.page === 'relief' || route.page === 'town-blocks' || route.page === 'golden-towns' || route.page === 'globe';
  return (
    <div class={`shell${atlas ? ' wide' : ''}`}>
      <aside class="sidebar">
        <a class="brand" href="#overview">
          <span class="monogram">RW</span>
          <span>
            Wandering
            <small>authoring</small>
          </span>
        </a>
        <nav class="navigation">
          <a href="#overview" aria-current={section === 'overview' ? 'page' : undefined}>
            Overview
          </a>
          <a href={globeUrl()} aria-current={section === 'globe' ? 'page' : undefined}>
            Globe sketch
          </a>
          <a href={atlasUrl()} aria-current={section === 'atlas' ? 'page' : undefined}>
            Golden-seed atlas
          </a>
          <a href={reliefUrl()} aria-current={section === 'relief' ? 'page' : undefined}>
            Relief (3D)
          </a>
          <a href={influencesUrl()} aria-current={section === 'influences' ? 'page' : undefined}>
            Terrain influences
          </a>
          <a href="#caves" aria-current={section === 'caves' ? 'page' : undefined}>
            Caves
          </a>
          <a href={undergroundUrl()} aria-current={section === 'underground' ? 'page' : undefined}>
            Underground plan
          </a>
          <a href={towersUrl()} aria-current={section === 'towers' ? 'page' : undefined}>
            Buried ancient towers
          </a>
          <a href={canyonStructuresUrl()} aria-current={section === 'canyon-structures' ? 'page' : undefined}>
            Ruin canyons' structures
          </a>
          <a href={townsUrl()} aria-current={section === 'golden-towns' ? 'page' : undefined}>
            Golden-seed towns
          </a>
          <a href={townBlocksUrl()} aria-current={section === 'town-blocks' ? 'page' : undefined}>
            Town blocks
          </a>
          <a href={traversalUrl()} aria-current={section === 'traversal' ? 'page' : undefined}>
            Traversal spots
          </a>
          {(catalog?.categories ?? []).map(category => (
            <a key={category.id} href={listingUrl(category.id)} aria-current={section === category.id ? 'page' : undefined}>
              {category.label}
            </a>
          ))}
          <a href="#provenance" aria-current={section === 'provenance' ? 'page' : undefined}>
            Provenance
          </a>
        </nav>
        {git?.modified.length ? (
          <details class="git-status">
            <summary>{git.modified.length} uncommitted under content and authoring</summary>
            <ul class="plain">
              {git.modified.slice(0, 40).map(row => (
                <li key={row.path}>
                  <code>{row.status}</code> {row.path}
                </li>
              ))}
            </ul>
          </details>
        ) : null}
      </aside>
      <main class="workspace">
        <div class="topbar">
          <form
            id="asset-search"
            onSubmit={event => {
              event.preventDefault();
              if (query.trim()) window.location.hash = searchUrl(query.trim());
            }}
          >
            <input type="search" placeholder="Search records" value={query} onInput={event => setQuery((event.currentTarget as HTMLInputElement).value)} />
            <button type="submit">Search</button>
            <button type="button" onClick={() => void refreshCatalog()}>
              Rescan
            </button>
          </form>
        </div>
        {loading ? <p class="muted">Loading catalog…</p> : error ? <Empty>{error}</Empty> : renderRoute(route)}
      </main>
    </div>
  );
}
