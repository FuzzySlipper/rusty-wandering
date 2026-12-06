import type { RustyApplicationUiIntentsPort, RustyApplicationUiPort, RustyApplicationUiProjectionView, RustyApplicationUiViewportPort } from '@rusty-engine/product-ui';
import { button, element, isolateEvents } from './dom.js';
import { number, projectionValues, text } from './hud.js';
import { layers, open as openLayer } from './layers.js';

export const TOWN_INTENT = 'craftsurvive.town';
export const TOWN_CONTRACT = 'craftsurvive.town.action.v1';

const STYLE = `
.town-ui { position:fixed;inset:0;z-index:12;pointer-events:none;color:#f3ead7;font:16px/1.5 Georgia,'Iowan Old Style',serif; }
.town-ui [hidden] { display:none !important; }
.town-ui * { box-sizing:border-box; }
.town-ui button { font:inherit;color:inherit;background:none;border:0;padding:0;cursor:pointer;pointer-events:auto; }
.town-ui :focus-visible { outline:2px solid #e9c98d;outline-offset:4px;border-radius:6px; }
.town-dialogue { position:absolute;left:0;right:0;bottom:0;padding:5rem 2rem 1.6rem;pointer-events:none; }
/* One boxed panel holds the portrait and the words. --portrait is the portrait's window; its frame adds --frame each side.
   The Engine draws the keeper's bust in the canvas under the window (#10027), so nothing here covers it: the panel's
   fill is the frame's outer shadow, clipped to the panel, which leaves the window clear. */
.town-dialogue-inner { --portrait:381px;--frame:5px;--fill:rgb(12 16 14 / 92%);margin:0 auto;max-width:72rem;display:grid;
  grid-template-columns:calc(var(--portrait) + 2 * var(--frame)) minmax(0,1fr);gap:2rem;align-items:start;pointer-events:auto;
  padding:1.4rem 1.8rem 1.2rem;overflow:hidden;border:1px solid #625840;
  box-shadow:0 0 0 4px var(--fill),0 0 0 5px #e3c48a33,0 14px 40px #000c; }
.town-dialogue-inner.no-portrait { grid-template-columns:minmax(0,1fr);background:var(--fill); }
/* Busts are pixel art 127 texels square, drawn at a whole number of screen pixels per texel. */
.town-portrait { position:relative;box-sizing:content-box;width:var(--portrait);height:var(--portrait);padding:3px;border:2px solid #e3c48a;
  box-shadow:inset 0 0 0 3px #0b0e0d,0 0 0 200vmax var(--fill); }
.town-portrait-window { position:absolute;inset:3px; }
/* Positioned, and after the frame, so the frame's fill paints under the words. */
.town-words { position:relative; }
.town-speaker { display:flex;align-items:baseline;gap:.9rem;flex-wrap:wrap; }
.town-speaker h2 { margin:0;font-size:1.35rem;font-weight:normal; }
.town-speaker span { font:600 .7rem/1.4 system-ui,sans-serif;letter-spacing:.14em;text-transform:uppercase;color:#e3c48a; }
.town-speaker .town-place { flex:1;text-align:right;font:italic .9rem/1.4 Georgia,serif;letter-spacing:0;text-transform:none;color:#cfc6b2; }
.town-speech { margin:.5rem 0 .8rem;font-size:1.12rem;line-height:1.55;max-width:46rem; }
.town-outcome { margin:-.3rem 0 .8rem;font:.88rem/1.45 system-ui,sans-serif;color:#e9d3a4; }
.town-outcome::before { content:'✦ ';color:#e3c48a; }
.town-choices { display:grid;gap:.15rem;margin:0;padding:0;list-style:none; }
.town-choice { width:100%;text-align:left;padding:.32rem .6rem !important;border-radius:6px !important;display:flex;gap:.6rem;align-items:baseline; }
.town-choice::before { content:'›';color:#e3c48a;font-weight:bold; }
.town-choice[data-kind=talk]::before { content:'“';font-weight:normal; }
.town-choice:hover:not(:disabled),.town-choice:focus-visible { background:rgb(227 196 138 / 12%) !important; }
.town-choice small { font:.8rem/1.4 system-ui,sans-serif;color:#bdb5a2; }
.town-choice:disabled { cursor:default;color:#a39c8c !important; }
.town-choice:disabled::before { color:#6f6a5f; }
.town-dialogue-foot { display:flex;justify-content:space-between;align-items:baseline;gap:1rem;margin-top:.9rem; }
.town-hint { margin:0;font:.72rem/1.45 system-ui,sans-serif;color:#9d978a;max-width:40rem; }
.town-back { font:.88rem/1.4 system-ui,sans-serif !important;color:#e6dcc6 !important;border-bottom:1px solid #e3c48a66 !important;white-space:nowrap; }
.town-talk { position:absolute;left:50%;bottom:7.5rem;transform:translateX(-50%);display:flex;align-items:center;gap:.7rem;padding:.45rem 1.2rem .45rem .5rem;
  border-radius:999px;background:rgb(14 19 17 / 78%);backdrop-filter:blur(6px);box-shadow:0 0 0 1px #e3c48a44,0 8px 26px #0008;white-space:nowrap; }
.town-talk kbd { font:600 .8rem/1 system-ui,sans-serif;padding:.3rem .5rem;border-radius:999px;background:#e3c48a;color:#1b1a15; }
.town-talk span { font-size:1.05rem; }
@media (max-height:900px), (max-width:1280px) { .town-dialogue-inner{--portrait:254px} }
@media (max-width:820px) { .town-dialogue-inner{--portrait:127px;gap:1rem;padding:1rem} }
`;

/**
 * Talking in a walked town (#9895, #11405). The projection supplies every fact - the keeper the traveller faces, who speaks
 * and what can be chosen; this keeps DOM identity and focus only, and claims the player's choices for C# to decide. The
 * use key that opens a conversation is gameplay input, read by C#; this only shows it.
 */
export function mountTown(host: Element, _ui: RustyApplicationUiPort, intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined, viewport: RustyApplicationUiViewportPort | undefined): () => void {
  const facts = () => projectionValues(projection?.current() ?? null);
  const claim = (action: string, destination = ''): void => {
    const values = facts();
    intents?.claim(TOWN_INTENT, { kind: 'product-payload', contract: TOWN_CONTRACT, data: {
      action, destination, service: values === null ? '' : text(values, 'townSelected') ?? '',
      visit: values === null ? '0' : text(values, 'townVisit') ?? '0',
    } });
  };
  const interactive = <K extends keyof HTMLElementTagNameMap>(tag: K, className: string): HTMLElementTagNameMap[K] => {
    const node = element(tag); node.className = className;
    node.setAttribute('data-rusty-ui-interactive', ''); isolateEvents(node); return node;
  };

  const root = element('section'); root.className = 'town-ui'; root.setAttribute('aria-label', 'Town');
  root.append(element('style', '', STYLE));
  const scene = element('div'); scene.hidden = true;
  const dialogue = interactive('section', 'town-dialogue'); dialogue.setAttribute('role', 'dialog');
  const inner = element('div'); inner.className = 'town-dialogue-inner';
  // The keeper's bust is the Engine's, drawn in the window, which is anchored under the name the projection gives.
  const portrait = element('div'); portrait.className = 'town-portrait'; portrait.setAttribute('role', 'img');
  const portraitWindow = element('div'); portraitWindow.className = 'town-portrait-window'; portrait.append(portraitWindow);
  let anchored = '', unanchor = (): void => {};
  const words = element('div'); words.className = 'town-words';
  const speaker = element('div'); speaker.className = 'town-speaker';
  const speakerName = element('h2'), speakerRole = element('span'), place = element('span'); place.className = 'town-place';
  speaker.append(speakerName, speakerRole, place);
  const speech = element('p'); speech.className = 'town-speech'; speech.setAttribute('role', 'status');
  const outcome = element('p'); outcome.className = 'town-outcome'; outcome.setAttribute('role', 'status');
  const choices = element('ul'); choices.className = 'town-choices'; choices.setAttribute('aria-label', 'What to say or ask for');
  const foot = element('div'); foot.className = 'town-dialogue-foot';
  const hint = element('p'); hint.className = 'town-hint';
  const back = button('Goodbye · Esc'); back.className = 'town-back'; back.addEventListener('click', () => claim('back'));
  foot.append(hint, back);
  words.append(speaker, speech, outcome, choices, foot);
  inner.append(portrait, words); dialogue.append(inner);
  scene.append(dialogue);

  // The keeper faced within reach, and the key that talks to them: shown, not clicked (the pointer is the view's while walking).
  const talk = element('div'); talk.className = 'town-talk'; talk.hidden = true; talk.setAttribute('role', 'status');
  const talkTo = element('span');
  talk.append(element('kbd', '', 'R'), talkTo);
  root.append(scene, talk);
  host.append(root);

  const choiceControls = new Map<string, HTMLButtonElement>();
  // Remembered only to move focus on a presentation transition, never as game state.
  let renderedView = '';

  const render = (): void => {
    const values = facts();
    const open = values !== null && number(values, 'townOpen') === 1;
    const faced = values === null ? '' : text(values, 'townPrompt') ?? '';
    openLayer('town', open);
    scene.hidden = !open;
    talk.hidden = open || faced === '';
    talkTo.textContent = `Talk to ${faced}`;
    if (!open || values === null) { renderedView = ''; return; }

    const selected = text(values, 'townSelected') ?? '';
    const view = `${text(values, 'townVisit')}/${selected}`, changed = view !== renderedView;

    speakerName.textContent = text(values, 'townSpeaker') ?? '';
    speakerRole.textContent = text(values, 'townRole') ?? '';
    place.textContent = text(values, 'townSelectedName') ?? '';
    dialogue.setAttribute('aria-label', place.textContent);
    const anchor = text(values, 'townPortrait') ?? '';
    portrait.hidden = anchor === ''; inner.classList.toggle('no-portrait', anchor === '');
    if (anchor !== anchored) {
      unanchor(); anchored = anchor;
      unanchor = anchor === '' || viewport === undefined ? () => {} : viewport.anchor(anchor, portraitWindow);
    }
    portrait.setAttribute('aria-label', speakerName.textContent);
    const said = text(values, 'townSpeech') ?? '';
    if (speech.textContent !== said) speech.textContent = said;
    const did = text(values, 'townOutcome') ?? '';
    outcome.hidden = did === ''; if (outcome.textContent !== did) outcome.textContent = did;
    hint.textContent = text(values, 'townHint') ?? '';

    const shown = new Set<string>();
    for (const row of (text(values, 'townChoices') ?? '').split(';').filter(Boolean)) {
      const [key = '', label = '', detail = '', enabled = '', reason = '', kind = ''] = row.split('|');
      shown.add(key);
      let control = choiceControls.get(key);
      if (control === undefined) {
        control = button(''); control.className = 'town-choice'; control.dataset.choice = key;
        control.addEventListener('click', () => claim('choose', key));
        const item = element('li'); item.append(control); choices.append(item);
        choiceControls.set(key, control);
      }
      control.parentElement!.hidden = false; control.disabled = enabled !== '1'; control.dataset.kind = kind;
      if (control.dataset.row !== row) {
        control.dataset.row = row;
        control.replaceChildren(element('span', '', label), element('small', '', reason !== '' ? `— ${reason}` : detail));
      }
    }
    for (const [key, control] of choiceControls) control.parentElement!.hidden = !shown.has(key);

    renderedView = view;
    if (changed && !layers.menu) (Array.from(choiceControls.values()).find(c => !c.disabled && !c.parentElement!.hidden) ?? back).focus({ preventScroll: true });
    if (document.activeElement instanceof HTMLButtonElement && document.activeElement.disabled && dialogue.contains(document.activeElement)) back.focus({ preventScroll: true });
  };

  const visible = (scope: Element): HTMLElement[] => Array.from(scope.querySelectorAll<HTMLElement>('button:not(:disabled)'))
    .filter(node => node.getClientRects().length > 0);
  const onKey = (event: KeyboardEvent): void => {
    if (layers.menu || layers.developer || event.repeat) return;
    if (!layers.town) return;
    // Escape ends the conversation; the traveller walks on from where they stand.
    if (event.code === 'Escape') { event.preventDefault(); event.stopImmediatePropagation(); claim('back'); }
    else if (event.code === 'Tab') {
      const controls = visible(dialogue);
      const at = controls.indexOf(document.activeElement as HTMLElement);
      if (controls.length > 0) { event.preventDefault(); controls[(at + (event.shiftKey ? -1 : 1) + controls.length) % controls.length]!.focus(); }
    } else if (['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'].includes(event.code)) {
      if (!choices.contains(document.activeElement)) return;
      const controls = visible(choices), at = controls.indexOf(document.activeElement as HTMLElement);
      event.preventDefault();
      controls[(at + (event.code === 'ArrowLeft' || event.code === 'ArrowUp' ? -1 : 1) + controls.length) % controls.length]!.focus();
    }
  };
  window.addEventListener('keydown', onKey, true);
  render();
  const unsubscribe = projection?.subscribe(render);
  return () => { unsubscribe?.(); unanchor(); window.removeEventListener('keydown', onKey, true); openLayer('town', false); root.remove(); };
}
