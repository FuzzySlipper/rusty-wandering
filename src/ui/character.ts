import { number, text, type Values } from './hud.js';
import type { StatusTone } from './overlay.js';
import { readProjectedCharacter, readProjectedEquipmentSummary, readProjectedStatuses } from './projection.js';

/** Detailed player status entry for the Character & Status sheet (#11091-ready). */
export interface DetailedStatus {
  readonly id: string;
  readonly name: string;
  readonly glyph: string;
  readonly tone: StatusTone;
  readonly remaining: string;
  readonly summary: string;
  readonly tooltip: string;
}

/**
 * Reads detailed active status effects for the Character Sheet (#11091).
 * Uses structured `statuses[]` from C# when present; otherwise synthesizes accurate player-facing
 * explanations from current survival/hazard projections so every status is legible and focusable.
 */
const STATUS_GLYPHS: Readonly<Record<string, string>> = {
  seized: 'SZ',
  numbed: 'NM',
  exhausted: 'EX',
  'spore-mark': 'SP',
  footing: 'FT',
  'lantern-dark': 'LN',
  chill: 'CL',
  wet: 'WT',
  sheltered: 'SH',
  hunger: 'FD',
  drowning: 'BR',
};

export function readDetailedStatuses(values: Values): DetailedStatus[] {
  const projected = readProjectedStatuses(values);
  if (projected !== null) {
    return projected.map((entry) => {
      const remaining = entry.secondsRemaining !== null && entry.secondsRemaining > 0
        ? `${Math.ceil(entry.secondsRemaining)}s remaining`
        : entry.strength !== null && entry.strength > 0
          ? `${Math.round(entry.strength * 100)}%`
          : 'Ongoing';
      return {
        id: entry.id,
        name: entry.name,
        glyph: STATUS_GLYPHS[entry.icon] ?? STATUS_GLYPHS[entry.id] ?? entry.name.slice(0, 2).toUpperCase(),
        tone: entry.severity,
        remaining,
        summary: entry.description,
        tooltip: `${entry.name} (${remaining})\n${entry.description}`,
      };
    });
  }

  const list: DetailedStatus[] = [];

  const spore = number(values, 'sporeMark') ?? 0;
  if (spore > 0) {
    const left = `${Math.ceil(spore)}s remaining`;
    const desc = 'Ruin hunters sense the scent and close in. Fades with time, or wash it off in water.';
    list.push({
      id: 'spore-mark',
      name: 'Spore Mark',
      glyph: 'SP',
      tone: 'arcane',
      remaining: left,
      summary: 'Attracts nearby ruin hunters.',
      tooltip: `Spore Mark (${left})\n${desc}`,
    });
  }

  const chill = number(values, 'chill') ?? 0;
  if (chill > 0) {
    const freezing = chill >= 60;
    const name = freezing ? 'Freezing' : 'Chilled';
    const desc = freezing
      ? 'Severe cold saps warmth and threatens health. Seek shelter, dry off, or warm by fire.'
      : 'Cold exposure is building up. Take shelter from wind and rain to recover warmth.';
    list.push({
      id: 'chill',
      name,
      glyph: 'CL',
      tone: freezing ? 'danger' : 'cold',
      remaining: `${Math.round(chill)}%`,
      summary: freezing ? 'Severe cold exposure.' : 'Growing cold from weather.',
      tooltip: `${name} (${Math.round(chill)}%)\n${desc}`,
    });
  }

  const wet = number(values, 'wetness') ?? 0;
  const sky = text(values, 'weather') ?? '';
  const sheltered = number(values, 'sheltered') === 1;
  if (wet > 0) {
    const desc = sheltered
      ? 'Under cover and drying out slowly. Wetness accelerates chill in cold air.'
      : 'Soaked by rain or water. Find cover or a roof to dry and slow chilling.';
    list.push({
      id: 'wet',
      name: sheltered ? 'Wet (Drying)' : 'Wet',
      glyph: 'WT',
      tone: 'wet',
      remaining: `${Math.round(wet)}%`,
      summary: sheltered ? 'Drying under cover.' : 'Accelerates chill in cool air.',
      tooltip: `Wet (${Math.round(wet)}%)\n${desc}`,
    });
  } else if (sky !== '' && sheltered) {
    list.push({
      id: 'sheltered',
      name: 'Sheltered',
      glyph: 'SH',
      tone: 'positive',
      remaining: sky,
      summary: `Protected from ${sky.toLowerCase()}.`,
      tooltip: `Sheltered (${sky})\nRoof, overhang, cave, or canopy keeps rain and exposure off you.`,
    });
  }

  const satiety = number(values, 'satiety');
  if (satiety !== null && satiety < 25) {
    const starving = satiety <= 0;
    const name = starving ? 'Starving' : 'Hungry';
    const desc = starving
      ? 'Rations are exhausted and health will suffer. Eat food from your pack or resupply in town.'
      : 'Getting hungry on the road. Eat rations or forage before strength drops.';
    list.push({
      id: 'hunger',
      name,
      glyph: 'FD',
      tone: starving ? 'danger' : 'warn',
      remaining: starving ? 'Critical' : `${Math.round(satiety)}%`,
      summary: starving ? 'Health threatened by hunger.' : 'Eat rations soon.',
      tooltip: `${name}\n${desc}`,
    });
  }

  const footing = text(values, 'footing') ?? '';
  if (footing !== '' && footing !== 'normal') {
    list.push({
      id: 'footing',
      name: `Slippery (${footing})`,
      glyph: 'FT',
      tone: 'warn',
      remaining: 'Underfoot',
      summary: 'Reduced traction on slopes and turns.',
      tooltip: `Slippery footing (${footing})\nMomentum carries farther on ice or slick stone; crouch or move carefully near drops.`,
    });
  }

  return list;
}

/**
 * Character & Status Sheet (`#11091`, `#8700`, and future Cultivation / Winter-Work hooks).
 * Every active status card is keyboard- and controller-focusable and shows its full explanation
 * through the drawn `data-tooltip` system on both hover and focus.
 */
export function buildCharacterView(doc: Document, values: Values): HTMLElement {
  const wrap = doc.createElement('div');
  wrap.className = 'wy-character-layout';

  // Left column: Active Conditions & Expedition Vitals
  const left = doc.createElement('div');
  left.className = 'wy-character-col';

  const statusPanel = doc.createElement('section');
  statusPanel.className = 'wy-panel wy-char-section';
  const statusHeading = doc.createElement('h3');
  statusHeading.className = 'wy-section-label';
  statusHeading.textContent = 'Active Conditions';
  statusPanel.append(statusHeading);

  const statuses = readDetailedStatuses(values);
  if (statuses.length === 0) {
    const clear = doc.createElement('p');
    clear.className = 'wy-form-note';
    clear.textContent = 'No active afflictions or weather conditions.';
    statusPanel.append(clear);
  } else {
    const grid = doc.createElement('div');
    grid.className = 'wy-status-cards';
    for (const status of statuses) {
      const card = doc.createElement('button');
      card.type = 'button';
      card.className = 'wy-choice-row wy-status-card';
      card.dataset.statusIcon = status.id;
      card.dataset.tone = status.tone;
      card.dataset.tooltip = status.tooltip;
      card.dataset.redrawKey = `status-${status.id}`;

      const glyph = doc.createElement('span');
      glyph.className = 'wy-status-glyph';
      glyph.textContent = status.glyph;

      const body = doc.createElement('div');
      body.className = 'wy-status-card-body';
      const head = doc.createElement('div');
      head.className = 'wy-status-card-head';
      const name = doc.createElement('strong');
      name.textContent = status.name;
      const rem = doc.createElement('span');
      rem.className = 'wy-status-detail';
      rem.textContent = status.remaining;
      head.append(name, rem);

      const summary = doc.createElement('small');
      summary.className = 'wy-muted';
      summary.textContent = status.summary;
      body.append(head, summary);

      card.append(glyph, body);
      grid.append(card);
    }
    statusPanel.append(grid);
  }

  // Condition breakdown meters
  const conditionPanel = doc.createElement('section');
  conditionPanel.className = 'wy-panel wy-char-section';
  const condHeading = doc.createElement('h3');
  condHeading.className = 'wy-section-label';
  condHeading.textContent = 'Body & Exposure';
  conditionPanel.append(condHeading);

  const meters = doc.createElement('div');
  meters.className = 'wy-char-meters';
  const addMeter = (labelText: string, current: number | null, max: number | null, token: string, suffix = ''): void => {
    if (current === null || max === null || max <= 0) return;
    const share = Math.max(0, Math.min(1, current / max));
    const label = doc.createElement('span');
    label.className = 'wy-vital-label';
    label.textContent = labelText;
    const bar = doc.createElement('span');
    bar.className = 'wy-bar';
    bar.setAttribute('role', 'meter');
    bar.setAttribute('aria-label', labelText);
    bar.setAttribute('aria-valuemin', '0');
    bar.setAttribute('aria-valuemax', String(Math.round(max)));
    bar.setAttribute('aria-valuenow', String(Math.round(current)));
    bar.style.setProperty('--bar-fill', token);
    const fill = doc.createElement('span');
    fill.style.width = `${Math.round(share * 100)}%`;
    bar.append(fill);
    const value = doc.createElement('span');
    value.className = 'wy-vital-note';
    value.textContent = suffix ? `${Math.round(current)}${suffix}` : `${Math.round(current)} / ${Math.round(max)}`;
    meters.append(label, bar, value);
  };

  addMeter('Health', number(values, 'health'), number(values, 'maximumHealth'), 'var(--vital-health)');
  addMeter('Stamina', number(values, 'stamina'), number(values, 'maximumStamina'), 'var(--vital-stamina)');
  addMeter('Satiety', number(values, 'satiety'), 100, 'var(--vital-food)', '%');
  addMeter('Wetness', number(values, 'wetness'), 100, 'var(--vital-wet)', '%');
  addMeter('Chill', number(values, 'chill'), 100, 'var(--vital-cold)', '%');
  addMeter('Breath', number(values, 'breath'), number(values, 'maximumBreath'), 'var(--vital-breath)');
  conditionPanel.append(meters);

  left.append(statusPanel, conditionPanel);

  // Right column: Progression, Expedition Ledger & Cultivation Hooks
  const right = doc.createElement('div');
  right.className = 'wy-character-col';

  const progressPanel = doc.createElement('section');
  progressPanel.className = 'wy-panel wy-char-section';
  const progHeading = doc.createElement('h3');
  progHeading.className = 'wy-section-label';
  progHeading.textContent = 'Traveller Record';
  progressPanel.append(progHeading);

  const facts = doc.createElement('dl');
  facts.className = 'wy-char-facts';
  const addFact = (term: string, val: string): void => {
    const dt = doc.createElement('dt');
    dt.textContent = term;
    const dd = doc.createElement('dd');
    dd.textContent = val;
    facts.append(dt, dd);
  };

  const character = readProjectedCharacter(values);

  const level = character?.level ?? number(values, 'level');
  const xp = character?.experience ?? number(values, 'experience');
  const nextXp = character?.nextLevelExperience ?? null;
  if (level !== null) {
    const xpText = xp !== null
      ? (nextXp !== null && nextXp > 0
          ? ` · ${xp} / ${nextXp} XP`
          : (character !== null ? ` · ${xp} XP (Max)` : ` · ${xp} XP`))
      : '';
    addFact('Standing', `Level ${level}${xpText}`);
  } else {
    addFact('Standing', 'Unranked');
  }

  if (character?.calendar) {
    const cal = character.calendar;
    const parts = [`Year ${cal.year}`];
    if (cal.season !== '') parts.push(cal.season);
    parts.push(`Day ${cal.day}`);
    addFact('Calendar', parts.join(' · '));
    if (cal.time !== '') addFact('Time of Day', `${cal.time}${cal.night ? ' (Night)' : ' (Day)'}`);
  } else {
    const time = text(values, 'worldTime') ?? '';
    const night = number(values, 'night') === 1;
    if (time) addFact('Time of Day', `${time}${night ? ' (Night)' : ' (Day)'}`);
  }

  const weather = character?.weather ?? text(values, 'weather') ?? '';
  const sheltered = character?.sheltered ?? (number(values, 'sheltered') === 1);
  addFact('Weather', weather !== '' ? `${weather}${sheltered ? ' · Sheltered' : ''}` : 'Clear');

  const load = character?.packLoad ?? number(values, 'packLoad');
  const limit = character?.packLimit ?? number(values, 'packLimit');
  if (load !== null && limit !== null) addFact('Pack Load', `${load} / ${limit}`);

  const gear = readProjectedEquipmentSummary(values);
  if (gear !== null) {
    addFact('Weapon', gear.weapon || 'Unarmed');
    addFact('Armour', gear.guardBonus > 0 ? `${gear.armour} (+${gear.guardBonus} guard)` : String(gear.armour));
    if (gear.warmth > 0 || gear.waterproof > 0) {
      addFact('Weather Gear', `Warmth ${Math.round(gear.warmth)}% · Waterproof ${Math.round(gear.waterproof)}%`);
    }
  }

  const placesFound = character?.placesCharted ?? number(values, 'discoveryPlaces');
  const placesVisited = character?.placesVisited ?? number(values, 'discoveryVisited');
  if (placesFound !== null && placesVisited !== null) {
    addFact('Places Charted', `${placesFound} found · ${placesVisited} visited`);
  }

  const defeats = character?.defeats ?? number(values, 'defeats');
  if (defeats !== null) addFact('Times Defeated', String(defeats));

  progressPanel.append(facts);

  // Structured Attributes / Winter-Work panel (conditional on C# owners supplying them)
  const growthPanel = doc.createElement('section');
  growthPanel.className = 'wy-panel wy-char-section';
  const growthHeading = doc.createElement('h3');
  growthHeading.className = 'wy-section-label';
  growthHeading.textContent = 'Attributes & Winter-Work';
  growthPanel.append(growthHeading);

  const attrs = [...(character?.attributes ?? []), ...(character?.proficiencies ?? [])];
  if (attrs.length > 0) {
    const attrList = doc.createElement('dl');
    attrList.className = 'wy-char-facts';
    for (const attr of attrs) {
      const dt = doc.createElement('dt');
      dt.textContent = attr.name;
      const dd = doc.createElement('dd');
      dd.textContent = attr.value;
      attrList.append(dt, dd);
    }
    growthPanel.append(attrList);
  } else {
    const note = doc.createElement('p');
    note.className = 'wy-form-note';
    note.textContent = 'Bodily attributes, practiced proficiencies, and Winter-Work degrees will display here as progression systems come online.';
    growthPanel.append(note);
  }

  right.append(progressPanel, growthPanel);
  wrap.append(left, right);
  return wrap;
}
