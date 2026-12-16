import type { RustyApplicationUiIntentsPort, RustyApplicationUiPort, RustyApplicationUiProjectionView, RustyApplicationUiViewportPort } from '@rusty-engine/product-ui';
import { button, isolateEvents } from './dom.js';
import { number, projectionValues, text } from './hud.js';
import { layers, open as openLayer } from './layers.js';

export const TOWN_INTENT = 'craftsurvive.town';
export const TOWN_CONTRACT = 'craftsurvive.town.action.v1';

export interface TownSurface {
  readonly root: HTMLElement;
  isOpen(): boolean;
  back(): void;
  initialFocus(): HTMLElement | null;
  dispose(): void;
}

/**
 * Talking in a walked town (#9895, #11405). Preserves the Engine-anchored 3D `rusty-parahuman`
 * portrait window (`viewport.anchor`) while adopting the shared `tokens.css` / `layout.css` skin
 * and delegating all keyboard/controller navigation to `navigation.ts`. The walking talk prompt
 * now renders through the single unified `.wy-prompt` in `overlay.ts`.
 */
export function mountTown(
  host: HTMLElement,
  _ui: RustyApplicationUiPort,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  viewport: RustyApplicationUiViewportPort | undefined,
): TownSurface {
  const doc = host.ownerDocument;
  const facts = () => projectionValues(projection?.current() ?? null);
  const claim = (action: string, destination = ''): void => {
    const values = facts();
    intents?.claim(TOWN_INTENT, {
      kind: 'product-payload',
      contract: TOWN_CONTRACT,
      data: {
        action,
        destination,
        service: values === null ? '' : text(values, 'townSelected') ?? '',
        visit: values === null ? '0' : text(values, 'townVisit') ?? '0',
      },
    });
  };

  const root = doc.createElement('section');
  root.className = 'wy-town-ui';
  root.setAttribute('aria-label', 'Town conversation');
  root.hidden = true;

  const dialogue = doc.createElement('section');
  dialogue.className = 'wy-town-dialogue';
  dialogue.setAttribute('role', 'dialog');
  dialogue.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(dialogue);

  const inner = doc.createElement('div');
  inner.className = 'wy-town-inner';

  const portrait = doc.createElement('div');
  portrait.className = 'wy-town-portrait';
  portrait.setAttribute('role', 'img');
  const portraitWindow = doc.createElement('div');
  portraitWindow.className = 'wy-town-portrait-window';
  portrait.append(portraitWindow);

  let anchored = '';
  let unanchor = (): void => {};

  const words = doc.createElement('div');
  words.className = 'wy-town-words';

  const speaker = doc.createElement('div');
  speaker.className = 'wy-town-speaker';
  const speakerName = doc.createElement('h2');
  const speakerRole = doc.createElement('span');
  speakerRole.className = 'wy-town-role';
  const place = doc.createElement('span');
  place.className = 'wy-town-place';
  speaker.append(speakerName, speakerRole, place);

  const speech = doc.createElement('p');
  speech.className = 'wy-town-speech';
  speech.setAttribute('role', 'status');

  const outcome = doc.createElement('p');
  outcome.className = 'wy-town-outcome';
  outcome.setAttribute('role', 'status');

  const choices = doc.createElement('ul');
  choices.className = 'wy-town-choices';
  choices.setAttribute('aria-label', 'What to say or ask for');

  const foot = doc.createElement('div');
  foot.className = 'wy-town-foot';
  const hint = doc.createElement('p');
  hint.className = 'wy-town-hint';
  const backBtn = button('Goodbye');
  backBtn.addEventListener('click', () => claim('back'));
  foot.append(hint, backBtn);

  words.append(speaker, speech, outcome, choices, foot);
  inner.append(portrait, words);
  dialogue.append(inner);
  root.append(dialogue);
  host.append(root);

  const choiceControls = new Map<string, HTMLButtonElement>();
  let renderedView = '';
  let open = false;

  const firstChoice = (): HTMLElement | null =>
    Array.from(choiceControls.values()).find((c) => !c.disabled && !c.parentElement!.hidden) ?? backBtn;

  const render = (): void => {
    const values = facts();
    open = values !== null && number(values, 'townOpen') === 1;
    root.hidden = !open;
    openLayer('town', open);
    if (!open || values === null) {
      renderedView = '';
      return;
    }

    const selected = text(values, 'townSelected') ?? '';
    const view = `${text(values, 'townVisit')}/${selected}`;
    const changed = view !== renderedView;

    speakerName.textContent = text(values, 'townSpeaker') ?? '';
    speakerRole.textContent = text(values, 'townRole') ?? '';
    place.textContent = text(values, 'townSelectedName') ?? '';
    dialogue.setAttribute('aria-label', place.textContent || 'Conversation');

    const anchor = text(values, 'townPortrait') ?? '';
    portrait.hidden = anchor === '';
    inner.classList.toggle('no-portrait', anchor === '');
    if (anchor !== anchored) {
      unanchor();
      anchored = anchor;
      unanchor = anchor === '' || viewport === undefined ? () => {} : viewport.anchor(anchor, portraitWindow);
    }
    portrait.setAttribute('aria-label', speakerName.textContent);

    const said = text(values, 'townSpeech') ?? '';
    if (speech.textContent !== said) speech.textContent = said;
    const did = text(values, 'townOutcome') ?? '';
    outcome.hidden = did === '';
    if (outcome.textContent !== did) outcome.textContent = did;
    hint.textContent = text(values, 'townHint') ?? '';

    const shown = new Set<string>();
    for (const row of (text(values, 'townChoices') ?? '').split(';').filter(Boolean)) {
      const [key = '', label = '', detail = '', enabled = '', reason = '', kind = ''] = row.split('|');
      shown.add(key);
      let control = choiceControls.get(key);
      if (control === undefined) {
        control = button('');
        control.className = 'wy-choice-row';
        control.dataset.choice = key;
        control.addEventListener('click', () => claim('choose', key));
        const item = doc.createElement('li');
        item.append(control);
        choices.append(item);
        choiceControls.set(key, control);
      }
      control.parentElement!.hidden = false;
      control.disabled = enabled !== '1';
      control.dataset.kind = kind;
      if (control.dataset.row !== row) {
        control.dataset.row = row;
        const labelSpan = doc.createElement('span');
        labelSpan.textContent = label;
        const detailSmall = doc.createElement('small');
        detailSmall.textContent = reason !== '' ? `— ${reason}` : detail;
        control.replaceChildren(labelSpan, detailSmall);
      }
    }
    for (const [key, control] of choiceControls) {
      control.parentElement!.hidden = !shown.has(key);
    }

    renderedView = view;
    if (changed && !layers.menu) firstChoice()?.focus({ preventScroll: true });
    if (doc.activeElement instanceof HTMLButtonElement && doc.activeElement.disabled && dialogue.contains(doc.activeElement)) {
      backBtn.focus({ preventScroll: true });
    }
  };

  render();
  const unsubscribe = projection?.subscribe(render);

  return {
    root: inner,
    isOpen: () => open,
    back: () => claim('back'),
    initialFocus: firstChoice,
    dispose() {
      unsubscribe?.();
      unanchor();
      openLayer('town', false);
      root.remove();
    },
  };
}
