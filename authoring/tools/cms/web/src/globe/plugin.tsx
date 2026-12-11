import css from '../../style.css';
import { mountPlugin } from '../host/mount';
import { Shell } from '../host/Shell';
import { StudioPluginContext } from '@asset-studio/plugin-kit';
import { GlobePage } from '../pages/GlobePage';
import { PLUGINS, SIBLINGS } from '../router';
import { usePluginRoute } from '../views';

/** WorldSketch: the globe's design, its runs and a new run. */
function Globe() {
  const route = usePluginRoute(PLUGINS.globe, { page: 'globe' });
  return (
    <Shell nav={[]} active="globe">
      <GlobePage folder={route.page === 'globe' ? route.folder : undefined} />
    </Shell>
  );
}

/** Studio's `tab` slot. */
export function mount(container: HTMLElement, ctx: StudioPluginContext) {
  return mountPlugin(container, ctx, { css, siblings: SIBLINGS }, () => <Globe />);
}
