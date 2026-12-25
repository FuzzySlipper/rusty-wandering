import type { OptionValue, PageOptions } from '@rusty-engine/options-menu';

/** Shared Engine action ids for the Command Radial (#12646 R12646-5). */
export const RADIAL_ACTIONS: readonly string[] = ['radial', 'radial-select'];

/** Default Engine control tokens used only before the first `/player-options` catalogue answer arrives. */
const DEFAULT_BINDINGS: Readonly<Record<string, { readonly keys: readonly string[]; readonly button: string | null }>> = {
  radial: { keys: ['key-x', 'mouse-middle'], button: 'button-3' },
  'radial-select': { keys: [], button: 'button-8' },
  pack: { keys: ['key-i'], button: null },
  character: { keys: ['key-u'], button: null },
  fieldcraft: { keys: ['key-k'], button: null },
  journal: { keys: ['key-m'], button: null },
};

const MOUSE_CONTROLS: readonly string[] = [
  'mouse-primary',
  'mouse-middle',
  'mouse-secondary',
  'mouse-back',
  'mouse-forward',
];

/** Converts a DOM `KeyboardEvent.code` into the Engine's control token (`KeyX` -> `key-x`, `F1` -> `f1`). */
export function keyCodeToControl(code: string): string {
  return /^F\d+$/u.test(code) ? code.toLowerCase() : code.replace(/([a-z])([A-Z0-9])/gu, '$1-$2').toLowerCase();
}

/** Converts a DOM `PointerEvent.button` into the Engine's control token (`1` -> `mouse-middle`). */
export function mouseButtonToControl(button: number): string | null {
  return MOUSE_CONTROLS[button] ?? null;
}

export interface LiveBindings {
  /** Whether `code` (`KeyboardEvent.code`) is currently bound to any action in `actionIds`. */
  matchesKey(actionIds: string | readonly string[], code: string): boolean;
  /** Whether `button` (`PointerEvent.button`) is currently bound to any action in `actionIds`. */
  matchesMouse(actionIds: string | readonly string[], button: number): boolean;
  /** Whether controller `button` (e.g. `button-3`) is currently bound to any action in `actionIds`. */
  matchesButton(actionIds: string | readonly string[], button: string): boolean;
  /** Live control label for `actionId`, falling back only before the catalogue loads; returns `'Unbound'` when explicitly cleared. */
  label(actionId: string, device: 'keys' | 'controller', defaultFallback: string): string;
  /** Live option value from `PageOptions`. */
  value(optionId: string): OptionValue | undefined;
}

/**
 * Reads live action bindings from `PageOptions` so DOM-only triggers (Command Radial open/release,
 * Pack/Character/Fieldcraft/Journal shortcuts, and controls help) obey Engine rebinding and
 * conflict resolution immediately (#12646 R12646-3, R12646-4, R12646-5).
 */
export function createLiveBindings(options: Pick<PageOptions, 'catalogue' | 'label' | 'value'> | undefined): LiveBindings {
  const list = (ids: string | readonly string[]): readonly string[] => (typeof ids === 'string' ? [ids] : ids);

  const matchesControl = (actionIds: string | readonly string[], control: string | null, kind: 'keys' | 'button'): boolean => {
    if (control === null) return false;
    const catalogue = options?.catalogue() ?? null;
    for (const id of list(actionIds)) {
      if (catalogue !== null) {
        const entry = catalogue.actions.find((action) => action.id === id);
        if (entry !== undefined) {
          if (kind === 'keys') {
            if (entry.now.keys.some((slot) => slot?.control === control)) return true;
          } else if (entry.now.button?.control === control) {
            return true;
          }
          continue;
        }
      }
      const fallback = DEFAULT_BINDINGS[id];
      if (fallback !== undefined) {
        if (kind === 'keys' ? fallback.keys.includes(control) : fallback.button === control) return true;
      }
    }
    return false;
  };

  return {
    matchesKey: (actionIds, code) => matchesControl(actionIds, keyCodeToControl(code), 'keys'),
    matchesMouse: (actionIds, button) => matchesControl(actionIds, mouseButtonToControl(button), 'keys'),
    matchesButton: (actionIds, button) => matchesControl(actionIds, button, 'button'),
    label(actionId, device, defaultFallback) {
      const catalogue = options?.catalogue() ?? null;
      if (catalogue === null) return defaultFallback;
      const entry = catalogue.actions.find((action) => action.id === actionId);
      if (entry === undefined) return options?.label(actionId, device) || defaultFallback;
      const shown = options?.label(actionId, device) ?? '';
      return shown.length > 0 ? shown : 'Unbound';
    },
    value: (optionId) => options?.value(optionId),
  };
}
