import { useEffect, useState } from 'preact/hooks';
import css from '../../style.css';
import { apiRequest } from '@asset-studio/plugin-kit';
import { mountPlugin } from '../host/mount';
import { link } from '@asset-studio/plugin-kit';
import { type StudioPluginAssetInfo as StudioAsset, StudioPluginInspectorContext } from '@asset-studio/plugin-kit';
import { Empty, JsonView } from '../host/ui';
import { SIBLINGS } from '../router';

interface Inspection {
  path: string;
  data: Array<{ label: string; source: string; value: unknown }>;
  links: Array<{ plugin: string; view: string; label: string }>;
  provenance: Array<{ source: string; pointer: string; field: string; entry: unknown }>;
}

/** What the game says about the asset Studio shows: its game data, the plugin page that shows it, its provenance. */
function AssetData({ asset }: { asset: StudioAsset }) {
  const [found, setFound] = useState<Inspection | null>(null);
  const [error, setError] = useState('');
  useEffect(() => {
    setFound(null);
    setError('');
    apiRequest<Inspection>(`/api/inspect?path=${encodeURIComponent(asset.path)}`).then(setFound).catch(err => setError(String(err)));
  }, [asset.path]);
  if (error) return <Empty>{error}</Empty>;
  if (!found) return <p class="muted">Reading the game data…</p>;
  return (
    <div class="inspector">
      {found.links.length ? (
        <p>
          {found.links.map(row => (
            <a key={row.view} class="button" href={link(row.plugin, row.view)}>
              {row.label}
            </a>
          ))}
        </p>
      ) : null}
      {found.data.map(row => (
        <details key={`${row.source}#${row.label}`} open={found.data.length === 1}>
          <summary>
            {row.label} <small class="muted">{row.source}</small>
          </summary>
          <JsonView value={row.value} />
        </details>
      ))}
      <h3>Provenance</h3>
      {found.provenance.length ? (
        found.provenance.map(entry => (
          <details key={`${entry.source}${entry.pointer}`}>
            <summary>
              <code>{entry.source}</code> {entry.pointer} <small class="muted">({entry.field})</small>
            </summary>
            <JsonView value={entry.entry} />
          </details>
        ))
      ) : (
        <p class="muted">No content/*.sources.json entry names this file or a folder it is in.</p>
      )}
    </div>
  );
}

/** Studio's `inspector` slot in its asset detail. */
export function mountInspector(container: HTMLElement, ctx: StudioPluginInspectorContext) {
  return mountPlugin(container, ctx, { css, siblings: SIBLINGS, className: 'inspector-slot' }, () => <AssetData asset={ctx.asset} />);
}
