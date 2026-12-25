import type { ConfirmPrompt } from './confirm.js';
import { createCycler, type CyclerOption } from './cycler.js';
import { button } from './dom.js';

export const WORLD_SIZE_OPTIONS: readonly CyclerOption[] = Object.freeze([
  { id: '4096', label: '4 km' },
  { id: '8192', label: '8 km' },
  { id: '16384', label: '16 km' },
  { id: '551000', label: '551 km continent (experimental)' },
]);
export const DEFAULT_SEED = '12345';
export const DEFAULT_SIZE = '8192';

/**
 * Shared New Expedition form (reused by both the Player Menu System tab and Title Screen).
 * Uses `createCycler` for world width (no native `<select>` popup) and asks through `confirm`
 * when replacing an active world.
 */
export function buildNewWorldForm(
  doc: Document,
  claim: (data: Readonly<Record<string, string | number | boolean>>) => void,
  backButton: HTMLButtonElement,
  options: { readonly confirm?: ConfirmPrompt; readonly hasActiveWorld?: () => boolean } = {},
): { form: HTMLFormElement; seedInput: HTMLInputElement } {
  const form = doc.createElement('form');
  form.className = 'wy-menu-form';

  const seedField = doc.createElement('label');
  seedField.className = 'wy-field';
  const seedLabel = doc.createElement('span');
  seedLabel.className = 'wy-field-label';
  seedLabel.textContent = 'World seed';
  const seedInput = doc.createElement('input');
  seedInput.name = 'seed';
  seedInput.inputMode = 'numeric';
  seedInput.pattern = '[0-9]+';
  seedInput.required = true;
  seedInput.maxLength = 20;
  seedInput.value = DEFAULT_SEED;
  seedField.append(seedLabel, seedInput);

  const sizeField = doc.createElement('div');
  sizeField.className = 'wy-field';
  const sizeLabel = doc.createElement('span');
  sizeLabel.className = 'wy-field-label';
  sizeLabel.textContent = 'World width';
  let chosenSize = DEFAULT_SIZE;
  const sizeCycler = createCycler('World width', WORLD_SIZE_OPTIONS, DEFAULT_SIZE, (id) => { chosenSize = id; });
  sizeField.append(sizeLabel, sizeCycler.element);

  const note = doc.createElement('p');
  note.className = 'wy-form-note';
  note.textContent = 'Starts a fresh expedition and replaces your active world.';

  const createBtn = button('Begin new expedition');
  createBtn.type = 'submit';
  form.append(seedField, sizeField, note, createBtn, backButton);

  form.addEventListener('submit', (event) => {
    event.preventDefault();
    const run = (): void => claim({ action: 'create', seed: seedInput.value, size: Number(chosenSize) });
    if (options.confirm && options.hasActiveWorld?.()) {
      options.confirm.ask({
        message: 'Begin a new expedition? Your active world will be replaced.',
        accept: 'Begin new expedition',
        onAccept: run,
      });
    } else {
      run();
    }
  });

  return { form, seedInput };
}

/**
 * Shared collapsed diagnostic disclosure for Developer Tools & Debug Starts (plainly styled,
 * closed by default, keeping diagnostic entry points out of primary player menu rows).
 */
export function buildDiagnosticDisclosure(
  doc: Document,
  openDeveloper: () => void,
  openDebugStarts: () => void,
): HTMLDetailsElement {
  const details = doc.createElement('details');
  details.className = 'wy-menu-developer';
  const summary = doc.createElement('summary');
  summary.textContent = 'Developer & diagnostics';
  const note = doc.createElement('p');
  note.textContent = 'Diagnostic tools and debug start rooms, not part of the game.';
  const actions = doc.createElement('div');
  actions.className = 'wy-dev-actions';

  const debugBtn = button('Debug starts');
  debugBtn.className = 'wy-dev-btn';
  debugBtn.addEventListener('click', openDebugStarts);

  const toolsBtn = button('Developer tools (`)');
  toolsBtn.className = 'wy-dev-btn';
  toolsBtn.addEventListener('click', openDeveloper);

  actions.append(debugBtn, toolsBtn);
  details.append(summary, note, actions);
  return details;
}
