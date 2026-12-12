import css from '../../style.css';
import { mountPlugin } from '../host/mount';
import { Shell } from '../host/Shell';
import { StudioPluginContext } from '@asset-studio/plugin-kit';
import { PeoplePage } from '../pages/PeoplePage';
import { PLUGINS, SIBLINGS } from '../router';
import { usePluginRoute } from '../views';

/** The deterministic human people census on the golden seed (#11637). */
function People() {
  const route = usePluginRoute(PLUGINS.people, { page: 'people' });
  return (
    <Shell nav={[]} active="people">
      <PeoplePage settlementKey={route.page === 'people' ? route.settlement : undefined} />
    </Shell>
  );
}

/** Studio's `tab` slot. */
export function mount(container: HTMLElement, ctx: StudioPluginContext) {
  return mountPlugin(container, ctx, { css, siblings: SIBLINGS }, () => <People />);
}
