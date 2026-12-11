import css from '../../style.css';
import { mountPlugin } from '../host/mount';
import { Shell } from '../host/Shell';
import { StudioPluginContext } from '@asset-studio/plugin-kit';
import { CulturePage } from '../pages/CulturePage';
import { PLUGINS, SIBLINGS } from '../router';
import { usePluginRoute } from '../views';

/** The culture catalog's placement on the golden seed (#11565); the catalog itself is Studio's Culture data entry. */
function Culture() {
  const route = usePluginRoute(PLUGINS.culture, { page: 'culture' });
  return (
    <Shell nav={[]} active="culture">
      <CulturePage tradition={route.page === 'culture' ? route.tradition : undefined} />
    </Shell>
  );
}

/** Studio's `tab` slot. */
export function mount(container: HTMLElement, ctx: StudioPluginContext) {
  return mountPlugin(container, ctx, { css, siblings: SIBLINGS }, () => <Culture />);
}
