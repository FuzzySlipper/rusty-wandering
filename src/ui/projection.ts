import type { Values } from './hud.js';
import { DEFAULT_SCALE_RANGE, type UiScaleRange } from './scale.js';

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

/**
 * Validates the persisted UI scale preference (`uiScale`: number or null for Automatic) and its
 * published bounds (`uiScaleRange`). Returns null if neither field is present.
 */
export function readProjectedUiScale(values: Values): { readonly chosen: number | null; readonly range: UiScaleRange } | null {
  if (!('uiScale' in values) && !('uiScaleRange' in values)) return null;
  const rawScale = values['uiScale'];
  const chosen = typeof rawScale === 'number' && Number.isFinite(rawScale) && rawScale > 0 ? rawScale : null;
  const rawRange = values['uiScaleRange'];
  const range: UiScaleRange = isRecord(rawRange)
    && typeof rawRange['minimum'] === 'number'
    && typeof rawRange['maximum'] === 'number'
    && typeof rawRange['step'] === 'number'
    ? { minimum: rawRange['minimum'], maximum: rawRange['maximum'], step: rawRange['step'] }
    : DEFAULT_SCALE_RANGE;
  return { chosen, range };
}
