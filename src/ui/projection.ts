import type { Values } from './hud.js';
import type { WordsFacts } from './worlds/words-console.js';
import type { HotbarFacts } from './worlds/worlds-hotbar.js';
import type { PackFacts } from './worlds/worlds-pack.js';
import type { TalkFacts } from './worlds/worlds-talk.js';
import type { CommandsFacts } from './worlds/worlds-commands.js';

export type StatusSeverity = 'positive' | 'neutral' | 'warn' | 'danger' | 'arcane' | 'cold' | 'wet';

export interface ProjectedStatusEffect {
  readonly id: string;
  readonly name: string;
  readonly icon: string;
  readonly severity: StatusSeverity;
  readonly secondsRemaining: number | null;
  readonly strength: number | null;
  readonly description: string;
}

export type ProjectedHotbarKind = 'item' | 'technique' | 'formula' | 'action' | 'empty';

export interface ProjectedHotbarEntry {
  readonly slot: number;
  readonly kind: ProjectedHotbarKind;
  readonly id: string;
  readonly label: string;
  readonly use: string;
  readonly count: number;
  readonly chargeShare: number | null;
  readonly usable: boolean;
  readonly refusal: string;
}

const VALID_SEVERITIES = new Set<string>(['positive', 'neutral', 'warn', 'danger', 'arcane', 'cold', 'wet']);
const VALID_HOTBAR_KINDS = new Set<string>(['item', 'technique', 'formula', 'action', 'empty']);

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/**
 * Validates the C#-owned `statuses[]` array (#11091). Returns null when the field is absent
 * (e.g. an older snapshot), or a validated array (possibly empty) when present.
 */
export function readProjectedStatuses(values: Values): readonly ProjectedStatusEffect[] | null {
  const raw = values['statuses'];
  if (!Array.isArray(raw)) return null;
  const out: ProjectedStatusEffect[] = [];
  for (const item of raw) {
    if (!isRecord(item)) continue;
    if (typeof item['id'] !== 'string' || typeof item['name'] !== 'string') continue;
    const sev = typeof item['severity'] === 'string' && VALID_SEVERITIES.has(item['severity'])
      ? (item['severity'] as StatusSeverity)
      : 'neutral';
    out.push({
      id: item['id'],
      name: item['name'],
      icon: typeof item['icon'] === 'string' ? item['icon'] : item['id'],
      severity: sev,
      secondsRemaining: typeof item['secondsRemaining'] === 'number' && Number.isFinite(item['secondsRemaining'])
        ? item['secondsRemaining']
        : null,
      strength: typeof item['strength'] === 'number' && Number.isFinite(item['strength'])
        ? Math.max(0, Math.min(1, item['strength']))
        : null,
      description: typeof item['description'] === 'string' ? item['description'] : item['name'],
    });
  }
  return out;
}

/**
 * Validates the C#-owned `hotbarEntries[]` array. Returns null when absent, or a typed list of
 * mixed-slot bindings (`item | technique | formula | action | empty`).
 */
export function readProjectedHotbar(values: Values): readonly ProjectedHotbarEntry[] | null {
  const raw = values['hotbarEntries'];
  if (!Array.isArray(raw) || raw.length === 0) return null;
  const out: ProjectedHotbarEntry[] = [];
  for (let i = 0; i < raw.length; i++) {
    const item = raw[i];
    if (!isRecord(item)) continue;
    const kind = typeof item['kind'] === 'string' && VALID_HOTBAR_KINDS.has(item['kind'])
      ? (item['kind'] as ProjectedHotbarKind)
      : 'empty';
    out.push({
      slot: typeof item['slot'] === 'number' ? item['slot'] : i,
      kind,
      id: typeof item['id'] === 'string' ? item['id'] : '',
      label: typeof item['label'] === 'string' ? item['label'] : '',
      use: typeof item['use'] === 'string' ? item['use'] : 'material',
      count: typeof item['count'] === 'number' ? item['count'] : 0,
      chargeShare: typeof item['chargeShare'] === 'number' && Number.isFinite(item['chargeShare'])
        ? Math.max(0, Math.min(1, item['chargeShare']))
        : null,
      usable: item['usable'] !== false,
      refusal: typeof item['refusal'] === 'string' ? item['refusal'] : '',
    });
  }
  return out;
}

export interface ProjectedPromptChoice {
  readonly verbId: string;
  readonly label: string;
  readonly refusal: string;
}

export interface ProjectedPrompt {
  readonly action: string;
  readonly label: string;
  readonly verb: string;
  readonly target: string;
  readonly detail: string;
  readonly refusal?: string;
  readonly keyboardKey: string;
  readonly controllerButton: string;
  readonly activeKey?: string;
  readonly device?: 'keyboard' | 'controller';
  readonly showingList?: boolean;
  readonly chosenIndex?: number;
  readonly choices?: readonly ProjectedPromptChoice[];
}

export interface ProjectedBindOption {
  readonly kind: string;
  readonly id: string;
  readonly label: string;
}

export interface ProjectedCalendar {
  readonly year: number;
  readonly season: string;
  readonly day: number;
  readonly time: string;
  readonly night: boolean;
}

export interface ProjectedAttribute {
  readonly name: string;
  readonly value: string;
}

export interface ProjectedCharacter {
  readonly level: number | null;
  readonly experience: number | null;
  readonly nextLevelExperience: number | null;
  readonly defeats: number | null;
  readonly itemsCollected: number | null;
  readonly calendar: ProjectedCalendar | null;
  readonly weather: string | null;
  readonly sheltered: boolean | null;
  readonly packLoad: number | null;
  readonly packLimit: number | null;
  readonly placesCharted: number | null;
  readonly placesVisited: number | null;
  readonly attributes: readonly ProjectedAttribute[] | null;
  readonly proficiencies: readonly ProjectedAttribute[] | null;
}

export type OutcomeTone = 'ok' | 'warn' | 'danger' | 'info';

export interface ProjectedOutcomeEntry {
  readonly id: number;
  readonly text: string;
  readonly tone: OutcomeTone;
}

const VALID_OUTCOME_TONES = new Set<string>(['ok', 'warn', 'danger', 'info']);

const numOrNull = (value: unknown): number | null =>
  typeof value === 'number' && Number.isFinite(value) ? value : null;

const strOrNull = (value: unknown): string | null =>
  typeof value === 'string' ? value : null;

const readNamedValues = (raw: unknown): readonly ProjectedAttribute[] | null => {
  if (!Array.isArray(raw)) return null;
  const out: ProjectedAttribute[] = [];
  for (const item of raw) {
    if (!isRecord(item) || typeof item['name'] !== 'string') continue;
    out.push({ name: item['name'], value: String(item['value'] ?? '—') });
  }
  return out;
};

/**
 * Validates the unified C#-owned contextual prompt (`prompt`). Returns null when absent or inactive.
 */
export function readProjectedPrompt(values: Values): ProjectedPrompt | null {
  const raw = values['prompt'];
  if (!isRecord(raw)) return null;
  const label = typeof raw['label'] === 'string' ? raw['label'] : '';
  const target = typeof raw['target'] === 'string' ? raw['target'] : '';
  const verb = typeof raw['verb'] === 'string' ? raw['verb'] : '';
  if (label === '' && target === '' && verb === '') return null;
  const rawDevice = raw['device'];
  const device = rawDevice === 'controller' || rawDevice === 'keyboard' ? rawDevice : undefined;
  const activeKey = typeof raw['activeKey'] === 'string' ? raw['activeKey'] : undefined;
  const refusal = typeof raw['refusal'] === 'string' && raw['refusal'] !== '' ? raw['refusal'] : undefined;
  const showingList = raw['showingList'] === true ? true : undefined;
  const chosenIndex = typeof raw['chosenIndex'] === 'number' && Number.isFinite(raw['chosenIndex']) ? raw['chosenIndex'] : undefined;
  let choices: ProjectedPromptChoice[] | undefined;
  if (Array.isArray(raw['choices']) && raw['choices'].length > 0) {
    choices = [];
    for (const c of raw['choices']) {
      if (!isRecord(c) || typeof c['label'] !== 'string') continue;
      choices.push({
        verbId: typeof c['verbId'] === 'string' ? c['verbId'] : '',
        label: c['label'],
        refusal: typeof c['refusal'] === 'string' ? c['refusal'] : '',
      });
    }
  }
  return {
    action: typeof raw['action'] === 'string' ? raw['action'] : '',
    label,
    verb,
    target,
    detail: typeof raw['detail'] === 'string' ? raw['detail'] : '',
    ...(refusal !== undefined ? { refusal } : {}),
    keyboardKey: typeof raw['keyboardKey'] === 'string' ? raw['keyboardKey'] : '',
    controllerButton: typeof raw['controllerButton'] === 'string' ? raw['controllerButton'] : '',
    ...(activeKey !== undefined ? { activeKey } : {}),
    ...(device !== undefined ? { device } : {}),
    ...(showingList !== undefined ? { showingList } : {}),
    ...(chosenIndex !== undefined ? { chosenIndex } : {}),
    ...(choices !== undefined && choices.length > 0 ? { choices } : {}),
  };
}

/**
 * Validates the structured C#-owned `character` object (progression, calendar, weather, pack, and
 * optional attributes/proficiencies when their owners supply them).
 */
export function readProjectedCharacter(values: Values): ProjectedCharacter | null {
  const raw = values['character'];
  if (!isRecord(raw)) return null;
  const rawCal = raw['calendar'];
  const calendar: ProjectedCalendar | null = isRecord(rawCal)
    ? {
        year: numOrNull(rawCal['year']) ?? 1,
        season: typeof rawCal['season'] === 'string' ? rawCal['season'] : '',
        day: numOrNull(rawCal['day']) ?? 1,
        time: typeof rawCal['time'] === 'string' ? rawCal['time'] : '',
        night: rawCal['night'] === true,
      }
    : null;
  return {
    level: numOrNull(raw['level']),
    experience: numOrNull(raw['experience']),
    nextLevelExperience: numOrNull(raw['nextLevelExperience']),
    defeats: numOrNull(raw['defeats']),
    itemsCollected: numOrNull(raw['itemsCollected']),
    calendar,
    weather: strOrNull(raw['weather']),
    sheltered: typeof raw['sheltered'] === 'boolean' ? raw['sheltered'] : null,
    packLoad: numOrNull(raw['packLoad']),
    packLimit: numOrNull(raw['packLimit']),
    placesCharted: numOrNull(raw['placesCharted']),
    placesVisited: numOrNull(raw['placesVisited']),
    attributes: readNamedValues(raw['attributes']),
    proficiencies: readNamedValues(raw['proficiencies']),
  };
}

/**
 * Validates the C#-owned monotonic `outcomeLog[]` array. Returns null when absent, or a validated
 * array (possibly empty) preserving distinct entry IDs even when consecutive messages share wording.
 */
export function readProjectedOutcomeLog(values: Values): readonly ProjectedOutcomeEntry[] | null {
  const raw = values['outcomeLog'];
  if (!Array.isArray(raw)) return null;
  const out: ProjectedOutcomeEntry[] = [];
  for (const item of raw) {
    if (!isRecord(item)) continue;
    const id = numOrNull(item['id']);
    const text = strOrNull(item['text']);
    if (id === null || text === null || text.trim() === '') continue;
    const tone = typeof item['tone'] === 'string' && VALID_OUTCOME_TONES.has(item['tone'])
      ? (item['tone'] as OutcomeTone)
      : 'info';
    out.push({ id, text, tone });
  }
  return out;
}

export interface ProjectedCompassMarker {
  readonly id: string;
  readonly label: string;
  readonly kind: string;
  readonly x: number;
  readonly z: number;
  readonly visited: boolean;
}

export interface ProjectedRadialContext {
  readonly place: string;
  readonly restAllowed: boolean;
  readonly restReason: string;
  readonly enterAllowed: boolean;
  readonly leaveAllowed: boolean;
  readonly caveReason: string;
  readonly undoAllowed: boolean;
  readonly undoReason: string;
}

/**
 * Validates the C#-owned `compassMarkers[]` array (sled, camp/home, waypoint, towns, and charted
 * landmarks, #11783 R11783-3). Returns null when absent.
 */
export function readProjectedCompassMarkers(values: Values): readonly ProjectedCompassMarker[] | null {
  const raw = values['compassMarkers'];
  if (!Array.isArray(raw)) return null;
  const out: ProjectedCompassMarker[] = [];
  for (const item of raw) {
    if (!isRecord(item)) continue;
    const x = numOrNull(item['x']);
    const z = numOrNull(item['z']);
    const label = strOrNull(item['label']);
    if (x === null || z === null || label === null) continue;
    out.push({
      id: strOrNull(item['id']) ?? `${label}:${x}:${z}`,
      label,
      kind: strOrNull(item['kind']) ?? 'landmark',
      x,
      z,
      visited: item['visited'] === true,
    });
  }
  return out;
}

/**
 * Validates the C#-owned `radialContext` object (current place + product-owned command availability
 * and refusal reasons, #11783 R11783-5). Returns null when absent.
 */
export function readProjectedRadialContext(values: Values): ProjectedRadialContext | null {
  const raw = values['radialContext'];
  if (!isRecord(raw)) return null;
  return {
    place: strOrNull(raw['place']) ?? '',
    restAllowed: raw['restAllowed'] === true,
    restReason: strOrNull(raw['restReason']) ?? '',
    enterAllowed: raw['enterAllowed'] === true,
    leaveAllowed: raw['leaveAllowed'] === true,
    caveReason: strOrNull(raw['caveReason']) ?? '',
    undoAllowed: raw['undoAllowed'] === true,
    undoReason: strOrNull(raw['undoReason']) ?? (raw['undoAllowed'] === true ? '' : 'Nothing to undo.'),
  };
}

/** C#-owned valid move, half-split, and equipment drop targets for one occupied inventory slot (#11784 R11784-5, #11804). */
export interface ProjectedSlotDropRule {
  readonly move: ReadonlySet<number>;
  readonly split: ReadonlySet<number>;
  readonly equipSlot: string;
}

/** Validates C#-owned `slotDropRules` computed by `InventorySlots.PlanMove` (#11784 R11784-5, #11804). */
export function readProjectedSlotDropRules(values: Values): ReadonlyMap<number, ProjectedSlotDropRule> | null {
  const raw = values['slotDropRules'];
  if (!isRecord(raw)) return null;
  const out = new Map<number, ProjectedSlotDropRule>();
  for (const [key, entry] of Object.entries(raw)) {
    const slot = Number(key);
    if (!Number.isInteger(slot) || slot < 0 || !isRecord(entry)) continue;
    const toSet = (arr: unknown): ReadonlySet<number> => {
      const set = new Set<number>();
      if (Array.isArray(arr)) {
        for (const n of arr) {
          if (typeof n === 'number' && Number.isInteger(n) && n >= 0) set.add(n);
        }
      }
      return set;
    };
    const equipSlot = typeof entry['equipSlot'] === 'string' ? entry['equipSlot'] : '';
    out.set(slot, { move: toSet(entry['move']), split: toSet(entry['split']), equipSlot });
  }
  return out;
}

/** One C#-projected equipment slot (empty or occupied, with C#-owned valid unequip slots, #11804). */
export interface ProjectedEquipmentSlot {
  readonly slotId: string;
  readonly label: string;
  readonly equipped: boolean;
  readonly itemId: string;
  readonly itemName: string;
  readonly armour: number;
  readonly guardBonus: number;
  readonly warmth: number;
  readonly waterproof: number;
  readonly weaponId: string;
  readonly summary: string;
  readonly unequipTargets: ReadonlySet<number>;
}

/** Aggregate combat and weather stats from all worn gear (#11804). */
export interface ProjectedEquipmentSummary {
  readonly armour: number;
  readonly guardBonus: number;
  readonly warmth: number;
  readonly waterproof: number;
  readonly weapon: string;
}

/** Validates the structured C#-owned `equipment[]` array (#11804). */
export function readProjectedEquipment(values: Values): readonly ProjectedEquipmentSlot[] | null {
  const raw = values['equipment'];
  if (!Array.isArray(raw)) return null;
  const out: ProjectedEquipmentSlot[] = [];
  for (const item of raw) {
    if (!isRecord(item)) continue;
    const slotId = strOrNull(item['slotId']);
    const label = strOrNull(item['label']);
    if (!slotId || !label) continue;
    const unequipTargets = new Set<number>();
    if (Array.isArray(item['unequipTargets'])) {
      for (const n of item['unequipTargets']) {
        if (typeof n === 'number' && Number.isInteger(n) && n >= 0) unequipTargets.add(n);
      }
    }
    out.push({
      slotId,
      label,
      equipped: item['equipped'] === true,
      itemId: strOrNull(item['itemId']) ?? '',
      itemName: strOrNull(item['itemName']) ?? '',
      armour: numOrNull(item['armour']) ?? 0,
      guardBonus: numOrNull(item['guardBonus']) ?? 0,
      warmth: numOrNull(item['warmth']) ?? 0,
      waterproof: numOrNull(item['waterproof']) ?? 0,
      weaponId: strOrNull(item['weaponId']) ?? '',
      summary: strOrNull(item['summary']) ?? '',
      unequipTargets,
    });
  }
  return out;
}

/** Validates the structured C#-owned `equipmentSummary` object (#11804). */
export function readProjectedEquipmentSummary(values: Values): ProjectedEquipmentSummary | null {
  const raw = values['equipmentSummary'];
  if (!isRecord(raw)) return null;
  return {
    armour: numOrNull(raw['armour']) ?? 0,
    guardBonus: numOrNull(raw['guardBonus']) ?? 0,
    warmth: numOrNull(raw['warmth']) ?? 0,
    waterproof: numOrNull(raw['waterproof']) ?? 0,
    weapon: strOrNull(raw['weapon']) ?? 'Unarmed',
  };
}

/** Validates C#-owned bindable hotbar catalog entries (`bindableHotbarEntries`, #11785 R11785-9). */
export function readProjectedBindableEntries(values: Values): readonly ProjectedBindOption[] {
  const raw = values['bindableHotbarEntries'];
  if (!Array.isArray(raw)) return [];
  const out: ProjectedBindOption[] = [];
  for (const item of raw) {
    if (!isRecord(item)) continue;
    const kind = strOrNull(item['kind']);
    const id = strOrNull(item['id']);
    const label = strOrNull(item['label']);
    if (!kind || !id || !label) continue;
    out.push({ kind, id, label });
  }
  return out;
}

/** Validates the shared Rusty Worlds `worldsPack` projection (`RustyWorlds.Presentation.PackPage`, #13110). */
export function readProjectedWorldsPack(values: Values): PackFacts | null {
  const raw = values['worldsPack'];
  if (!isRecord(raw) || typeof raw['revision'] !== 'number') return null;
  return raw as unknown as PackFacts;
}

/** Validates the shared Rusty Worlds `worldsHotbar` projection (`RustyWorlds.Presentation.HotbarPage`, #13110). */
export function readProjectedWorldsHotbar(values: Values): HotbarFacts | null {
  const raw = values['worldsHotbar'];
  if (!isRecord(raw) || typeof raw['revision'] !== 'number') return null;
  return raw as unknown as HotbarFacts;
}

/** Validates the shared Rusty Worlds `worldsCommands` projection (`RustyWorlds.Presentation.CommandsPage`, #13195, #13243). */
export function readProjectedWorldsCommands(values: Values): CommandsFacts | null {
  const raw = values['worldsCommands'];
  if (!isRecord(raw) || typeof raw['title'] !== 'string' || !Array.isArray(raw['lines'])) return null;
  return raw as unknown as CommandsFacts;
}

/** Validates the shared Rusty Worlds `worldsTalk` projection (`RustyWorlds.Presentation.TalkPage`, #13195). */
export function readProjectedWorldsTalk(values: Values): TalkFacts | null {
  const raw = values['worldsTalk'];
  if (!isRecord(raw) || typeof raw['who'] !== 'string' || !Array.isArray(raw['topics'])) return null;
  return raw as unknown as TalkFacts;
}

/** Validates the shared Rusty Worlds `worldsWords` projection (`RustyWorlds.Presentation.WordsPage`, #13195). */
export function readProjectedWorldsWords(values: Values): WordsFacts | null {
  const raw = values['worldsWords'];
  if (!isRecord(raw) || typeof raw['generation'] !== 'number' || !Array.isArray(raw['entries'])) return null;
  return raw as unknown as WordsFacts;
}
