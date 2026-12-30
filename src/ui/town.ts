import type { RustyApplicationUiIntentsPort, RustyApplicationUiPort, RustyApplicationUiProjectionView, RustyApplicationUiViewportPort } from '@rusty-engine/product-ui';
import { button, isolateEvents } from './dom.js';
import { number, projectionValues, text } from './hud.js';
import { layers, open as openLayer } from './layers.js';
import { readProjectedWorldsTalk } from './projection.js';
import type { WordsLogReader } from './words-log.js';
import { TALK_CONTRACT, TALK_INTENT, type TalkFacts, type TalkRequest } from './worlds/worlds-talk.js';

export const TOWN_INTENT = 'craftsurvive.town';
export const TOWN_CONTRACT = 'craftsurvive.town.action.v1';

const LOG_SCROLL_STEP_PX = 96;

export interface TownSurface {
  readonly root: HTMLElement;
  isOpen(): boolean;
  back(): void;
  pageScroll(direction: -1 | 1): void;
  pageHint(): string | null;
  initialFocus(): HTMLElement | null;
  dispose(): void;
}

interface TownLogLine {
  readonly kind: 'speech' | 'outcome';
  readonly speaker: string;
  readonly text: string;
}

/**
 * Talking in a walked town (#9895, #11405, #13195).
 *
 * Keeps Wandering's bespoke Frontier Ledger portrait shell (anchoring the live 3D `rusty-parahuman`
 * portrait cutout via `viewport.anchor` + `.wy-town-inner` spread-shadow mask) while adapting Rusty
 * Worlds' `TalkView` / `TalkPage` (`worlds.talk` / `worldsTalk`) and `TextLog` (`WordsLogReader`):
 * - Questions stay in stable authored order across answers so nothing jumps under the player's hand.
 * - Asked questions show a non-colour `✓` indicator (`topic.asked`).
 * - Disabled follow-ups stay keyboard/controller-reachable (`aria-disabled="true"`) and state why.
 * - Clicks and `1`–`9` number keys validate topic id + label via `worlds.talk` (rule 9).
 * - Earlier replies & service outcomes remain visible in a scrollable `.wy-town-log` (scrolled via
 *   mouse wheel, `PageUp`/`PageDown`, or controller `LT`/`RT`) instead of being overwritten.
 */
export function mountTown(
  host: HTMLElement,
  _ui: RustyApplicationUiPort,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  viewport: RustyApplicationUiViewportPort | undefined,
  wordsLog?: WordsLogReader,
): TownSurface {
  const doc = host.ownerDocument;
  const facts = () => projectionValues(projection?.current() ?? null);
  const askTalk = (data: TalkRequest): void => {
    intents?.claim(TALK_INTENT, { kind: 'product-payload', contract: TALK_CONTRACT, data });
  };
  const claimLegacy = (action: string, destination = ''): void => {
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

  // Scrollable conversation transcript preserving greeting and all earlier replies in order (#13195).
  const transcript = doc.createElement('ol');
  transcript.className = 'wy-town-log';
  transcript.setAttribute('role', 'log');
  transcript.setAttribute('aria-live', 'polite');
  transcript.setAttribute('aria-label', 'Conversation replies');
  transcript.dataset.rustyScrolls = '';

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
  backBtn.dataset.rustyBack = '';
  backBtn.addEventListener('click', () => triggerBack());
  foot.append(hint, backBtn);

  words.append(speaker, transcript, speech, outcome, choices, foot);
  inner.append(portrait, words);
  dialogue.append(inner);
  root.append(dialogue);
  host.append(root);

  const choiceControls = new Map<string, HTMLButtonElement>();
  let latestTalk: TalkFacts | null = null;
  let renderedView = '';
  let open = false;
  let visitLogStart = 0;
  let visitLogGeneration = -1;
  let fallbackLog: TownLogLine[] = [];
  let drawnTranscriptSig = '';

  const triggerBack = (): void => {
    if (latestTalk !== null) askTalk({ act: 'back' });
    else claimLegacy('back');
  };

  const chooseTopic = (index: number): void => {
    if (latestTalk !== null) {
      const topic = latestTalk.topics[index];
      if (!topic) return;
      askTalk({ act: 'choose', who: latestTalk.who, line: index, id: topic.id, words: topic.words });
      return;
    }
    const visible = Array.from(choiceControls.values()).filter((c) => !c.parentElement!.hidden);
    const chosen = visible[index];
    if (chosen && chosen.getAttribute('aria-disabled') !== 'true' && chosen.dataset.choice) {
      claimLegacy('choose', chosen.dataset.choice);
    }
  };

  const firstChoice = (): HTMLElement | null =>
    Array.from(choiceControls.values()).find((c) => !c.parentElement!.hidden && c.getAttribute('aria-disabled') !== 'true')
    ?? Array.from(choiceControls.values()).find((c) => !c.parentElement!.hidden)
    ?? backBtn;

  const isTopmostModalBlocked = (): boolean =>
    layers.loading || layers.options || layers.menu || layers.screen || layers.ring || layers.developer;

  const onKeyDown = (event: KeyboardEvent): void => {
    if (!open || event.defaultPrevented || event.repeat || isTopmostModalBlocked()) return;
    if (event.ctrlKey || event.altKey || event.metaKey) return;
    const tag = (event.target as { readonly tagName?: string } | null)?.tagName?.toUpperCase();
    if (tag === 'INPUT' || tag === 'TEXTAREA') return;
    let index = -1;
    if (event.code.startsWith('Digit') && event.code.length === 6) {
      const d = Number(event.code.slice(5));
      if (d >= 1 && d <= 9) index = d - 1;
    } else if (event.key.length === 1 && event.key >= '1' && event.key <= '9') {
      index = Number(event.key) - 1;
    }
    if (index < 0) return;
    const count = latestTalk !== null
      ? latestTalk.topics.length
      : Array.from(choiceControls.values()).filter((c) => !c.parentElement!.hidden).length;
    if (index >= count) return;
    event.preventDefault();
    event.stopPropagation();
    chooseTopic(index);
  };
  doc.addEventListener('keydown', onKeyDown, true);

  const renderTranscript = (speakerText: string, said: string, did: string): void => {
    let lines: TownLogLine[] = [];
    if (wordsLog !== undefined && wordsLog.generation() === visitLogGeneration) {
      lines = wordsLog
        .entries()
        .filter((entry) => entry.number > visitLogStart && (entry.kind === 'speech' || entry.kind === 'deed' || entry.kind === 'refusal'))
        .map((entry): TownLogLine => ({
          kind: entry.kind === 'speech' ? 'speech' : 'outcome',
          speaker: entry.speaker ?? '',
          text: entry.text,
        }));
    }

    if (lines.length === 0) {
      if (said !== '' && fallbackLog[fallbackLog.length - 1]?.text !== said) {
        fallbackLog.push({ kind: 'speech', speaker: speakerText, text: said });
      }
      if (did !== '' && fallbackLog[fallbackLog.length - 1]?.text !== did) {
        fallbackLog.push({ kind: 'outcome', speaker: '', text: did });
      }
      lines = fallbackLog;
    }

    // Show the full scrollable transcript once more than one turn has occurred; keep the primary
    // `.wy-town-speech` / `.wy-town-outcome` lines in sync for single-turn clarity and accessibility.
    const earlier = lines.length > 1 ? lines.slice(0, -1) : [];
    transcript.hidden = earlier.length === 0;
    const sig = JSON.stringify(earlier);
    if (sig !== drawnTranscriptSig) {
      drawnTranscriptSig = sig;
      transcript.replaceChildren(...earlier.map((entry) => {
        const li = doc.createElement('li');
        li.className = entry.kind === 'outcome' ? 'wy-town-log-entry is-outcome' : 'wy-town-log-entry';
        if (entry.speaker !== '') {
          const who = doc.createElement('span');
          who.className = 'wy-town-log-speaker';
          who.textContent = `${entry.speaker}: `;
          li.append(who);
        }
        const body = doc.createElement('span');
        body.textContent = entry.text;
        li.append(body);
        return li;
      }));
      transcript.scrollTop = transcript.scrollHeight;
    }
  };

  const render = (): void => {
    const values = facts();
    open = values !== null && number(values, 'townOpen') === 1;
    latestTalk = open && values !== null ? readProjectedWorldsTalk(values) : null;
    root.hidden = !open;
    openLayer('town', open);
    if (!open || values === null) {
      renderedView = '';
      fallbackLog = [];
      drawnTranscriptSig = '';
      transcript.hidden = true;
      transcript.replaceChildren();
      return;
    }

    const selected = text(values, 'townSelected') ?? '';
    const view = `${text(values, 'townVisit')}/${selected}`;
    const changed = view !== renderedView;
    if (changed) {
      visitLogGeneration = wordsLog?.generation() ?? -1;
      // Include the greeting that may have just arrived in the same projection update as townOpen=1.
      const entries = wordsLog?.entries() ?? [];
      const currentSpeech = text(values, 'townSpeech') ?? '';
      const lastEntry = entries[entries.length - 1];
      visitLogStart = lastEntry && lastEntry.kind === 'speech' && lastEntry.text === currentSpeech
        ? Math.max(0, lastEntry.number - 1)
        : (wordsLog?.lastNumber() ?? 0);
      fallbackLog = [];
      drawnTranscriptSig = '';
    }

    const speakerText = latestTalk?.title || text(values, 'townSpeaker') || '';
    speakerName.textContent = speakerText;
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
    const talkSaid = latestTalk?.said ?? '';
    const did = text(values, 'townOutcome') || talkSaid;
    outcome.hidden = did === '';
    if (outcome.textContent !== did) outcome.textContent = did;
    hint.textContent = (latestTalk?.keys && latestTalk.keys.length > 0) ? latestTalk.keys : (text(values, 'townHint') ?? '');

    renderTranscript(speakerText, said, text(values, 'townOutcome') ?? '');

    // Preserve detail & kind metadata from legacy townChoices alongside TalkPage topics.
    const metaByKey = new Map<string, { detail: string; kind: string }>();
    const legacyRows = (text(values, 'townChoices') ?? '').split(';').filter(Boolean);
    for (const row of legacyRows) {
      const [key = '', _label = '', detail = '', _enabled = '', _reason = '', kind = ''] = row.split('|');
      if (key !== '') metaByKey.set(key, { detail, kind });
    }

    const shown = new Set<string>();
    const orderedKeys: string[] = [];

    if (latestTalk !== null) {
      latestTalk.topics.forEach((topic, index) => {
        const key = topic.id;
        shown.add(key);
        orderedKeys.push(key);
        const meta = metaByKey.get(key);
        const detail = meta?.detail ?? '';
        const kind = meta?.kind ?? 'talk';
        const unavailable = topic.whyNot !== '';
        const rowSig = `${topic.label}|${topic.words}|${detail}|${topic.whyNot}|${topic.asked ? '1' : '0'}|${kind}`;
        let control = choiceControls.get(key);
        if (control === undefined) {
          control = button('');
          control.className = 'wy-choice-row';
          control.dataset.choice = key;
          control.addEventListener('click', () => {
            const idx = latestTalk?.topics.findIndex((t) => t.id === key) ?? -1;
            if (idx >= 0) chooseTopic(idx);
          });
          const item = doc.createElement('li');
          item.append(control);
          choices.append(item);
          choiceControls.set(key, control);
        }
        control.parentElement!.hidden = false;
        control.disabled = false;
        if (unavailable) control.setAttribute('aria-disabled', 'true');
        else control.removeAttribute('aria-disabled');
        control.classList.toggle('is-asked', topic.asked);
        control.classList.toggle('is-chosen', index === latestTalk!.chosen);
        control.dataset.kind = kind;
        if (control.dataset.row !== rowSig) {
          control.dataset.row = rowSig;
          const parts: HTMLElement[] = [];
          if (topic.label !== '') {
            const badge = doc.createElement('span');
            badge.className = 'wy-choice-num';
            badge.textContent = topic.label;
            parts.push(badge);
          }
          const labelSpan = doc.createElement('span');
          labelSpan.textContent = topic.words;
          parts.push(labelSpan);
          if (topic.asked) {
            const mark = doc.createElement('span');
            mark.className = 'wy-choice-asked';
            mark.textContent = '✓';
            mark.setAttribute('aria-label', 'Asked');
            parts.push(mark);
          }
          const detailSmall = doc.createElement('small');
          detailSmall.textContent = topic.whyNot !== '' ? `— ${topic.whyNot}` : detail;
          parts.push(detailSmall);
          control.replaceChildren(...parts);
        }
      });
    } else {
      legacyRows.forEach((row, index) => {
        const [key = '', label = '', detail = '', enabled = '', reason = '', kind = ''] = row.split('|');
        shown.add(key);
        orderedKeys.push(key);
        const unavailable = enabled !== '1';
        let control = choiceControls.get(key);
        if (control === undefined) {
          control = button('');
          control.className = 'wy-choice-row';
          control.dataset.choice = key;
          control.addEventListener('click', () => {
            if (control!.getAttribute('aria-disabled') === 'true') return;
            claimLegacy('choose', key);
          });
          const item = doc.createElement('li');
          item.append(control);
          choices.append(item);
          choiceControls.set(key, control);
        }
        control.parentElement!.hidden = false;
        control.disabled = false;
        if (unavailable) control.setAttribute('aria-disabled', 'true');
        else control.removeAttribute('aria-disabled');
        control.classList.remove('is-asked', 'is-chosen');
        control.dataset.kind = kind;
        const rowSig = `${index + 1}|${row}`;
        if (control.dataset.row !== rowSig) {
          control.dataset.row = rowSig;
          const badge = doc.createElement('span');
          badge.className = 'wy-choice-num';
          badge.textContent = index < 9 ? String(index + 1) : '';
          const labelSpan = doc.createElement('span');
          labelSpan.textContent = label;
          const detailSmall = doc.createElement('small');
          detailSmall.textContent = reason !== '' ? `— ${reason}` : detail;
          control.replaceChildren(...(badge.textContent !== '' ? [badge, labelSpan, detailSmall] : [labelSpan, detailSmall]));
        }
      });
    }

    for (const [key, control] of choiceControls) {
      control.parentElement!.hidden = !shown.has(key);
    }

    // Preserve stable authored order in DOM without moving focused elements unnecessarily.
    let at = 0;
    for (const key of orderedKeys) {
      const li = choiceControls.get(key)?.parentElement;
      if (!li) continue;
      const there = choices.children[at++] ?? null;
      if (there !== li) choices.insertBefore(li, there);
    }

    renderedView = view;
    if (changed && !layers.menu) firstChoice()?.focus({ preventScroll: true });
  };

  render();
  const unsubscribe = projection?.subscribe(render);
  const unsubscribeLog = wordsLog?.subscribe(() => { if (open) render(); });

  const pageScroll = (direction: -1 | 1): void => {
    if (!open || transcript.hidden) return;
    const maxScroll = Math.max(0, transcript.scrollHeight - transcript.clientHeight);
    if (maxScroll <= 0) return;
    transcript.scrollTop = Math.max(0, Math.min(maxScroll, transcript.scrollTop + direction * LOG_SCROLL_STEP_PX));
  };

  const pageHint = (): string | null =>
    open && !transcript.hidden && transcript.scrollHeight > transcript.clientHeight + 2 ? 'Replies' : null;

  return {
    root: inner,
    isOpen: () => open,
    back: triggerBack,
    pageScroll,
    pageHint,
    initialFocus: firstChoice,
    dispose() {
      doc.removeEventListener('keydown', onKeyDown, true);
      unsubscribeLog?.();
      unsubscribe?.();
      unanchor();
      openLayer('town', false);
      root.remove();
    },
  };
}
