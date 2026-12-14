import css from '../../style.css';
import { attachApiBase, attachRouteHost, followPluginLink, registerPluginKitElements, type StudioPluginContext } from '@asset-studio/plugin-kit';
import { render } from 'preact';
import { ROOT_CLASS } from '../host/mount';
import { Shell } from '../host/Shell';
import { PLUGINS, SIBLINGS } from '../router';
import { usePluginRoute } from '../views';
import { MusicPage } from './MusicPage';

function Music({ onToast }: { onToast: (msg: string) => void }) {
  const route = usePluginRoute(PLUGINS.music, { page: 'music' });
  return (
    <Shell nav={[]} active="music">
      <MusicPage initialBucket={route.page === 'music' ? route.bucket : undefined} onToast={onToast} />
    </Shell>
  );
}

/** Studio's `tab` slot: talks directly to Asset Studio's Go API with zero `wandering-api` sidecar. */
export async function mount(container: HTMLElement, ctx: StudioPluginContext) {
  const routes = attachRouteHost(ctx, SIBLINGS);
  await attachApiBase(ctx.extBase, ctx.apiBase, { probeMounts: false });
  registerPluginKitElements();
  const style = document.createElement('style');
  style.textContent = css;
  const root = document.createElement('div');
  root.className = ROOT_CLASS;
  root.addEventListener('click', followPluginLink);
  container.replaceChildren(style, root);
  render(<Music onToast={ctx.toast} />, root);
  return () => {
    routes.dispose();
    render(null, root);
    root.removeEventListener('click', followPluginLink);
  };
}
