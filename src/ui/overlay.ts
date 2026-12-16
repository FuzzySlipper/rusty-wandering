import type { RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { mountCompass } from './compass.js';
import { number, projectionValues, text, type Values } from './hud.js';
import { readProjectedStatuses } from './projection.js';
import { redraw } from './redraw.js';

const FLASH_MS = 420;
const LOW_HEALTH_SHARE = 0.3;
const SPORE_MOTES = 16;
const SPORE_DRIFT_MS = 5200;

/** Fixed reading-pace outcome feed limits (after rusty-dagger's `dagger-outcome`). */
const MAXIMUM_FEED_LINES = 8;
const MESSAGE_HOLD_MS = 1200;
const MESSAGE_LINE_MS = 900;
const FEED_IDLE_MS = 6500;

export type StatusTone = 'positive' | 'neutral' | 'warn' | 'danger' | 'arcane' | 'cold' | 'wet';

/** One player status badge on the HUD status row (#11091-ready). */
export interface StatusBadge {
  readonly id: string;
  readonly label: string;
  readonly glyph: string;
  readonly detail: string;
  readonly tone: StatusTone;
}

const share = (value: number | null, maximum: number | null): number | null =>
  value === null || maximum === null || maximum <= 0 ? null : Math.max(0, Math.min(1, value / maximum));

/**
 * Reads active player status effects for the HUD icon row.
 * Prefers structured `statuses[]` when C#'s dedicated status owner (#11091 / Phase 4) publishes it;
 * otherwise derives concise badges cleanly from current projection facts (spore mark, weather/wet,
 * cold, hunger, slippery footing, active guideline) so the HUD never stacks 7 segmented bars.
 */
export function readStatusBadges(values: Values): StatusBadge[] {
  const projected = readProjectedStatuses(values);
  if (projected !== null) {
    return projected.map((entry) => {
      const detail = entry.secondsRemaining !== null && entry.secondsRemaining > 0
        ? `${Math.ceil(entry.secondsRemaining)}s`
        : entry.strength !== null && entry.strength > 0
          ? `${Math.round(entry.strength * 100)}%`
          : '';
      return {
        id: entry.id,
        label: entry.name,
        glyph: entry.name.slice(0, 2).toUpperCase(),
        detail,
        tone: entry.severity,
      };
    });
  }

  const badges: StatusBadge[] = [];
  const spore = number(values, 'sporeMark') ?? 0;
  if (spore > 0) {
    badges.push({ id: 'spore-mark', label: 'Marked', glyph: 'SP', detail: `${Math.ceil(spore)}s`, tone: 'arcane' });
  }

  const chill = number(values, 'chill') ?? 0;
  if (chill > 0) {
    const freezing = chill >= 60;
    badges.push({
      id: 'chill',
      label: freezing ? 'Freezing' : 'Chilled',
      glyph: 'CL',
      detail: `${Math.round(chill)}%`,
      tone: freezing ? 'danger' : 'cold',
    });
  }

  const wet = number(values, 'wetness') ?? 0;
  const sky = text(values, 'weather') ?? '';
  const sheltered = number(values, 'sheltered') === 1;
  if (wet > 0 || sky !== '') {
    const label = sky !== '' ? sky : 'Drying';
    const detail = wet > 0 ? `${Math.round(wet)}%${sheltered && sky !== '' ? ' · Cover' : ''}` : (sheltered ? 'Cover' : '');
    badges.push({ id: 'weather', label, glyph: 'WT', detail, tone: 'wet' });
  }

  const satiety = number(values, 'satiety');
  if (satiety !== null && satiety < 25) {
    const starving = satiety <= 0;
    badges.push({
      id: 'hunger',
      label: starving ? 'Starving' : 'Hungry',
      glyph: 'FD',
      detail: starving ? '' : `${Math.round(satiety)}%`,
      tone: starving ? 'danger' : 'warn',
    });
  }

  const footing = text(values, 'footing') ?? '';
  if (footing !== '' && footing !== 'normal') {
    badges.push({ id: 'footing', label: footing, glyph: 'FT', detail: '', tone: 'warn' });
  }

  return badges;
}

const FEED_SOURCES: readonly { readonly key: string; readonly show: (value: string) => string | null }[] = [
  { key: 'discoveryLastFound', show: (value) => (value === '' ? null : `Charted ${value}`) },
  { key: 'lastInventory', show: (value) => (value === '' || value === 'none' ? null : value) },
  { key: 'lastAction', show: (value) => (value === '' || value === 'none' ? null : value) },
];

/**
 * In-play RPG HUD overlay:
 * - Top-center Compass Strip (no minimap)
 * - Subtle center reticle
 * - Single unified contextual interaction prompt (key glyph + verb/target + optional detail)
 * - Bottom-left Status Effect Icon Row (#11091-ready) + compact smooth Health/Stamina/Breath meters
 * - Bottom-right fixed-height reading-pace Outcome Feed (replaces top-center toast spam)
 * - Low-health, damage-flash, and spore-mark edge cues
 */
export function mountOverlay(host: HTMLElement, projection: RustyApplicationUiProjectionView | undefined): () => void {
  const doc = host.ownerDocument;
  const layer = doc.createElement('div');
  layer.className = 'wy-overlay';

  const compass = mountCompass(layer);

  const reticle = doc.createElement('div');
  reticle.className = 'wy-reticle';
  reticle.setAttribute('aria-hidden', 'true');

  // Bottom-left stack: expedition reminder, active status badges, compact vitals.
  const corner = doc.createElement('div');
  corner.className = 'wy-hud-corner';

  const expedition = doc.createElement('div');
  expedition.className = 'wy-expedition-note';
  expedition.hidden = true;

  const statusRow = doc.createElement('div');
  statusRow.className = 'wy-status-row';
  statusRow.setAttribute('aria-label', 'Active conditions');
  statusRow.hidden = true;

  const vitals = doc.createElement('div');
  vitals.className = 'wy-vitals';
  vitals.setAttribute('aria-label', 'Vitals');

  const makeVitalRow = (labelText: string, token: string): {
    label: HTMLElement;
    bar: HTMLElement;
    fill: HTMLElement;
    note: HTMLElement;
  } => {
    const label = doc.createElement('span');
    label.className = 'wy-vital-label';
    label.textContent = labelText;

    const bar = doc.createElement('span');
    bar.className = 'wy-bar';
    bar.setAttribute('role', 'meter');
    bar.setAttribute('aria-label', labelText);
    bar.setAttribute('aria-valuemin', '0');
    bar.setAttribute('aria-valuemax', '100');
    bar.style.setProperty('--bar-fill', token);

    const fill = doc.createElement('span');
    bar.append(fill);

    const note = doc.createElement('span');
    note.className = 'wy-vital-note';

    vitals.append(label, bar, note);
    return { label, bar, fill, note };
  };

  const healthRow = makeVitalRow('Health', 'var(--vital-health)');
  const staminaRow = makeVitalRow('Stamina', 'var(--vital-stamina)');

  // Conditional breath bar (shown only when submerged or below full breath).
  const breath = doc.createElement('div');
  breath.className = 'wy-breath';
  breath.hidden = true;
  const breathLabel = doc.createElement('span');
  breathLabel.className = 'wy-vital-label';
  breathLabel.textContent = 'Breath';
  const breathBar = doc.createElement('span');
  breathBar.className = 'wy-bar';
  breathBar.setAttribute('role', 'meter');
  breathBar.setAttribute('aria-label', 'Breath');
  breathBar.setAttribute('aria-valuemin', '0');
  breathBar.setAttribute('aria-valuemax', '100');
  breathBar.style.setProperty('--bar-fill', 'var(--vital-breath)');
  const breathFill = doc.createElement('span');
  breathBar.append(breathFill);
  const breathNote = doc.createElement('span');
  breathNote.className = 'wy-vital-note';
  breath.append(breathLabel, breathBar, breathNote);

  corner.append(expedition, statusRow, vitals);

  // Unified contextual interaction prompt (town keepers + world/dungeon targets).
  const prompt = doc.createElement('div');
  prompt.className = 'wy-prompt';
  prompt.setAttribute('role', 'status');
  prompt.hidden = true;
  const promptKey = doc.createElement('kbd');
  const promptBody = doc.createElement('span');
  promptBody.className = 'wy-prompt-body';
  const promptText = doc.createElement('span');
  const promptDetail = doc.createElement('small');
  promptDetail.className = 'wy-prompt-detail';
  promptDetail.hidden = true;
  promptBody.append(promptText, promptDetail);
  prompt.append(promptKey, promptBody);

  // Quiet reading-pace outcome feed (bottom-right).
  const outcome = doc.createElement('ol');
  outcome.className = 'wy-outcome is-idle';
  outcome.setAttribute('role', 'status');
  outcome.setAttribute('aria-label', 'Recent messages');
  outcome.hidden = true;

  let readingRaf = 0;
  let idleTimer: ReturnType<typeof setTimeout> | undefined;
  const stopReading = (): void => { if (readingRaf !== 0) cancelAnimationFrame(readingRaf); readingRaf = 0; };
  const revealNewest = (): void => {
    stopReading();
    outcome.classList.remove('is-idle');
    clearTimeout(idleTimer);
    idleTimer = setTimeout(() => { outcome.classList.add('is-idle'); }, FEED_IDLE_MS);
    const newest = outcome.lastElementChild as HTMLElement | null;
    const room = outcome.clientHeight;
    if (newest === null || newest.offsetHeight <= room || room <= 0) {
      outcome.scrollTop = outcome.scrollHeight;
      return;
    }
    const from = newest.offsetTop;
    const to = outcome.scrollHeight - room;
    const line = parseFloat(doc.defaultView?.getComputedStyle(outcome).lineHeight ?? '') || 20;
    const start = performance.now() + MESSAGE_HOLD_MS;
    const duration = Math.max(400, ((to - from) / line) * MESSAGE_LINE_MS);
    outcome.scrollTop = from;
    const step = (now: number): void => {
      outcome.scrollTop = from + (to - from) * Math.max(0, Math.min(1, (now - start) / duration));
      if (now < start + duration) readingRaf = requestAnimationFrame(step);
      else readingRaf = 0;
    };
    readingRaf = requestAnimationFrame(step);
  };

  const feedLines: string[] = [];
  const pushFeed = (message: string): void => {
    if (message.trim() === '') return;
    feedLines.push(message);
    while (feedLines.length > MAXIMUM_FEED_LINES) feedLines.shift();
    outcome.hidden = false;
    outcome.replaceChildren(...feedLines.map((line) => {
      const li = doc.createElement('li');
      li.textContent = line;
      return li;
    }));
    revealNewest();
  };

  const flash = doc.createElement('div');
  flash.className = 'wy-flash';
  flash.setAttribute('aria-hidden', 'true');

  const lowHealth = doc.createElement('div');
  lowHealth.className = 'wy-low-health';
  lowHealth.setAttribute('aria-hidden', 'true');
  lowHealth.hidden = true;

  const spores = doc.createElement('div');
  spores.className = 'wy-spores';
  spores.setAttribute('aria-hidden', 'true');
  spores.hidden = true;
  for (let index = 0; index < SPORE_MOTES; index++) {
    const mote = doc.createElement('div');
    mote.className = 'wy-spore-mote';
    const left = index % 2 === 0;
    const inset = 1.5 + ((index * 7) % 9);
    const from = 45 + ((index * 13) % 50);
    const size = 0.25 + (index % 3) * 0.125;
    mote.style.setProperty(left ? 'left' : 'right', `${inset}vw`);
    mote.style.top = `${from}vh`;
    mote.style.width = `${size}rem`;
    mote.style.height = `${size}rem`;
    mote.style.animation = `wy-spore-drift ${SPORE_DRIFT_MS}ms linear ${-(index * SPORE_DRIFT_MS) / SPORE_MOTES}ms infinite`;
    spores.append(mote);
  }

  layer.append(lowHealth, spores, flash, compass.element, reticle, corner, breath, prompt, outcome);
  host.append(layer);
  if (projection === undefined) return () => { compass.dispose(); layer.remove(); };

  let drawn: { hits: number; editSeq: number; feed: Map<string, string> } | null = null;

  const setVital = (
    row: { label: HTMLElement; bar: HTMLElement; fill: HTMLElement; note: HTMLElement },
    reading: { share: number; note: string } | null,
  ): boolean => {
    const hidden = reading === null;
    row.label.hidden = hidden;
    row.bar.hidden = hidden;
    row.note.hidden = hidden;
    if (reading === null) return false;
    const pct = Math.round(reading.share * 100);
    row.fill.style.width = `${pct}%`;
    row.bar.setAttribute('aria-valuenow', String(pct));
    row.note.textContent = reading.note;
    return true;
  };

  const draw = (values: Values | null): void => {
    layer.hidden = values === null;
    if (values === null) return;

    compass.update(values);

    const hpShare = share(number(values, 'health'), number(values, 'maximumHealth'));
    const hpCurrent = number(values, 'health');
    const hpMax = number(values, 'maximumHealth');
    const hasHp = setVital(
      healthRow,
      hpShare === null ? null : { share: hpShare, note: hpMax !== null ? `${hpCurrent} / ${hpMax}` : `${hpCurrent}` },
    );

    const staShare = share(number(values, 'stamina'), number(values, 'maximumStamina'));
    const climbing = number(values, 'climbing') === 1;
    const hasSta = setVital(
      staminaRow,
      staShare === null || (staShare >= 1 && !climbing) ? null : { share: staShare, note: climbing ? 'Climbing' : '' },
    );
    vitals.hidden = !hasHp && !hasSta;

    const airShare = share(number(values, 'breath'), number(values, 'maximumBreath'));
    const submerged = number(values, 'submerged') === 1;
    const showBreath = airShare !== null && (airShare < 1 || submerged);
    breath.hidden = !showBreath;
    if (showBreath && airShare !== null) {
      const pct = Math.round(airShare * 100);
      breathFill.style.width = `${pct}%`;
      breathBar.setAttribute('aria-valuenow', String(pct));
      breathNote.textContent = airShare <= 0 ? 'Drowning' : `${pct}%`;
      breath.classList.toggle('is-low', airShare <= 0.25);
    }

    // Status Effect Icon Row (#11091-ready)
    const badges = readStatusBadges(values);
    statusRow.hidden = badges.length === 0;
    redraw(statusRow, JSON.stringify(badges), () => {
      statusRow.replaceChildren(...badges.map((badge) => {
        const chip = doc.createElement('span');
        chip.className = 'wy-status-chip';
        chip.dataset.statusIcon = badge.id;
        chip.dataset.tone = badge.tone;

        const icon = doc.createElement('span');
        icon.className = 'wy-status-glyph';
        icon.textContent = badge.glyph;

        const name = doc.createElement('span');
        name.className = 'wy-status-name';
        name.textContent = badge.label;

        chip.append(icon, name);
        if (badge.detail !== '') {
          const detail = doc.createElement('span');
          detail.className = 'wy-status-detail';
          detail.textContent = badge.detail;
          chip.append(detail);
        }
        return chip;
      }));
    });

    lowHealth.hidden = !(hpShare !== null && hpShare > 0 && hpShare <= LOW_HEALTH_SHARE);
    spores.hidden = (number(values, 'sporeMark') ?? 0) <= 0;

    // Unified contextual prompt: supports structured prompt fields when present, else town/dungeon facts.
    const townOpen = number(values, 'townOpen') === 1;
    const facedKeeper = !townOpen ? (text(values, 'townPrompt') ?? '') : '';
    const worldPrompt = !townOpen ? (text(values, 'dungeonPrompt') ?? '') : '';
    if (facedKeeper !== '') {
      const atIndex = facedKeeper.indexOf(' at ');
      const who = atIndex > 0 ? facedKeeper.slice(0, atIndex) : facedKeeper;
      const where = atIndex > 0 ? facedKeeper.slice(atIndex + 4) : '';
      promptKey.hidden = false;
      promptKey.textContent = 'R';
      promptText.textContent = `Talk to ${who}`;
      promptDetail.textContent = where;
      promptDetail.hidden = where === '';
      prompt.hidden = false;
    } else if (worldPrompt !== '') {
      promptKey.hidden = true;
      promptText.textContent = worldPrompt;
      promptDetail.hidden = true;
      prompt.hidden = false;
    } else {
      prompt.hidden = true;
    }

    const reminder = text(values, 'expeditionPrompt') ?? '';
    expedition.hidden = reminder === '';
    expedition.textContent = reminder;

    const hits = number(values, 'hitsTaken') ?? 0;
    const editSeq = number(values, 'editNoticeSeq') ?? 0;
    const editNotice = text(values, 'lastEditNotice') ?? '';
    const now = new Map(FEED_SOURCES.map((source) => [source.key, text(values, source.key) ?? '']));
    if (drawn !== null) {
      if (hits > drawn.hits) {
        flash.style.transition = 'none';
        flash.style.opacity = '1';
        void flash.offsetWidth;
        flash.style.transition = `opacity ${FLASH_MS}ms ease-out`;
        flash.style.opacity = '0';
      }
      if (editSeq > drawn.editSeq && editNotice !== '') {
        pushFeed(editNotice);
      }
      for (const source of FEED_SOURCES) {
        const value = now.get(source.key) ?? '';
        const message = value !== drawn.feed.get(source.key) ? source.show(value) : null;
        if (message !== null) pushFeed(message);
      }
    }
    drawn = { hits, editSeq, feed: now };
  };

  draw(projectionValues(projection.current()));
  const unsubscribe = projection.subscribe((envelope) => draw(projectionValues(envelope)));
  return () => {
    unsubscribe();
    stopReading();
    clearTimeout(idleTimer);
    compass.dispose();
    layer.remove();
  };
}
