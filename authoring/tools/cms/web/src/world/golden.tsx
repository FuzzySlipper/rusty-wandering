import { createContext, type ComponentChildren } from 'preact';
import { useContext, useEffect, useState } from 'preact/hooks';
import { apiRequest, fetchFreshness, type FreshnessReport } from '@asset-studio/plugin-kit';
import type { GoldenOverview } from '../types';

interface GitStatus {
  gitAvailable: boolean;
  modified: Array<{ status: string; path: string }>;
}

interface GoldenState {
  overview: GoldenOverview | null;
  git: GitStatus | null;
  /** Studio's freshness check of the export (#11517), `golden-seed` in asset-studio.json. */
  freshness: FreshnessReport | null;
}

/** The freshness check asset-studio.json declares for the golden-seed export. */
const FRESHNESS_CHECK = 'golden-seed';

const GoldenContext = createContext<GoldenState>({ overview: null, git: null, freshness: null });

/** The golden-seed export the world pages read, and how far the checkout has moved since: loaded once per mount. */
export function GoldenProvider({ children }: { children: ComponentChildren }) {
  const [state, setState] = useState<GoldenState>({ overview: null, git: null, freshness: null });
  useEffect(() => {
    Promise.all([
      apiRequest<GoldenOverview>('/api/golden').catch(() => null),
      apiRequest<GitStatus>('/api/workspace/status').catch(() => null),
      fetchFreshness()
        .then(response => response.checks.find(check => check.id === FRESHNESS_CHECK) ?? null)
        .catch(() => null),
    ]).then(([overview, git, freshness]) => setState({ overview, git, freshness }));
  }, []);
  return <GoldenContext.Provider value={state}>{children}</GoldenContext.Provider>;
}

export const useGolden = (): GoldenState => useContext(GoldenContext);

/** Notes on a golden-seed element (a grid reference, a cave's `poi:`), held against the export's fingerprint. */
export function GoldenNotes({ id, heading }: { id: string; heading: string }) {
  const { overview } = useGolden();
  return (
    <section class="panel record-review">
      <as-review-bar scope="golden" asset-id={id} heading={heading} revision={overview?.manifest?.world.fingerprint ?? ''} />
    </section>
  );
}

/**
 * Which export the world pages show and whether it is stale: commits since it was made, those touching the generator,
 * uncommitted generator changes, a changed golden-seed.json, and what is uncommitted under content and authoring.
 *
 * Studio's freshness banner says how stale it is when Studio measured this same export (the fingerprints match). A worktree
 * without an export of its own reads main's, which Studio does not follow (it looks for the worktree's own), so there the
 * service's drift says it instead.
 */
export function GoldenStatus() {
  const { overview, git, freshness } = useGolden();
  if (!overview) return null;
  const world = overview.manifest?.world;
  if (world && freshness?.manifestFound && freshness.fingerprint === world.fingerprint) {
    return (
      <section class="golden-status">
        <span>
          Golden seed {world.seed} · {(world.size / 1000).toFixed(0)} km · v{world.generatorVersion} · exported{' '}
          {overview.manifest?.exportedAt?.slice(0, 16).replace('T', ' ')}
          {overview.exporterBuilt === false ? ' · cave views need the exporter built' : ''}
        </span>
        <as-drift-banner data={freshness} />
        <ModifiedFiles git={git} />
      </section>
    );
  }
  const drift = overview.drift;
  const stale = Boolean(drift?.generatorCommitsSince || drift?.dirtyNow || overview.configChanged);
  return (
    <section class={`golden-status${stale ? ' stale' : ''}`}>
      {world ? (
        <span>
          Golden seed {world.seed} · {(world.size / 1000).toFixed(0)} km · v{world.generatorVersion} · fingerprint <code>{world.fingerprint}</code> · exported{' '}
          {overview.manifest?.exportedAt?.slice(0, 16).replace('T', ' ')}
          {drift ? (
            <>
              {' '}
              · <strong>{drift.generatorCommitsSince ?? '?'}</strong> generator commits since ({drift.commitsSince ?? '?'} in all)
              {drift.dirtyNow ? ' · generator files uncommitted' : ''}
              {drift.dirtyAtExport ? ' · exported from a dirty tree' : ''}
            </>
          ) : null}
          {overview.exporterBuilt === false ? ' · exporter not built (cave views need it)' : ''}
        </span>
      ) : (
        <span>
          No golden-seed export yet: run <code>{overview.command}</code>.
        </span>
      )}
      {overview.configChanged ? (
        <span class="warning">
          golden-seed.json has changed since this export: run <code>{overview.command}</code>.
        </span>
      ) : null}
      <ModifiedFiles git={git} />
    </section>
  );
}

function ModifiedFiles({ git }: { git: GitStatus | null }) {
  return git?.modified.length ? (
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
  ) : null;
}
