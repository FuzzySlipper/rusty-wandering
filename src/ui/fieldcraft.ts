import { button } from './dom.js';
import { text, type Values } from './hud.js';
import { slotItems } from './slots.js';

export interface Recipe {
  readonly id: string;
  readonly makes: string;
  readonly count: number;
  readonly inputs: readonly { readonly name: string; readonly count: number }[];
  readonly ready: boolean;
}

export function parseRecipes(values: Values): Recipe[] {
  return (text(values, 'recipeBook') ?? '').split(';').filter((entry) => entry.length > 0)
    .map((entry) => {
      const [id = '', makes = '', count = '1', inputs = '', ready = '0'] = entry.split('|');
      return {
        id,
        makes,
        count: Number(count),
        ready: ready === '1',
        inputs: inputs.split('+').filter((input) => input.length > 0).map((input) => {
          const [name = '', needed = '0'] = input.split('*');
          return { name, count: Number(needed) };
        }),
      };
    });
}

export interface FieldcraftOptions {
  readonly selectedId: string | null;
  readonly onSelect: (id: string) => void;
  readonly onCraft: (id: string) => void;
  readonly canCraft: boolean;
}

/**
 * Split-pane Fieldcraft (crafting) panel: scrollable recipe list on the left with ready/short
 * indicators, selected recipe breakdown & ingredient checklist on the right.
 */
export function buildFieldcraftView(doc: Document, values: Values, options: FieldcraftOptions): HTMLElement {
  const wrap = doc.createElement('div');
  wrap.className = 'wy-fieldcraft-layout';

  const list = parseRecipes(values);
  const held = slotItems(values);
  const counts = new Map<string, number>();
  for (const item of held.values()) counts.set(item.name, (counts.get(item.name) ?? 0) + item.count);

  if (list.length === 0) {
    const empty = doc.createElement('p');
    empty.className = 'wy-form-note';
    empty.textContent = 'No fieldcraft recipes available yet.';
    wrap.append(empty);
    return wrap;
  }

  const chosen = list.find((r) => r.id === options.selectedId) ?? list[0]!;

  // Left pane: recipe directory
  const catalog = doc.createElement('section');
  catalog.className = 'wy-fieldcraft-list wy-panel';
  const listHead = doc.createElement('h3');
  listHead.className = 'wy-section-label';
  listHead.textContent = 'Known Recipes';
  catalog.append(listHead);

  const itemsWrap = doc.createElement('div');
  itemsWrap.className = 'wy-recipe-list';
  for (const recipe of list) {
    const btn = button('');
    btn.className = 'wy-choice-row wy-recipe-option';
    if (recipe.id === chosen.id) btn.classList.add('is-selected');
    btn.dataset.recipeSelect = recipe.id;
    btn.dataset.redrawKey = `recipe-select-${recipe.id}`;
    btn.setAttribute('aria-pressed', String(recipe.id === chosen.id));

    const name = doc.createElement('span');
    name.className = 'wy-place-name';
    name.textContent = `${recipe.makes}${recipe.count > 1 ? ` ×${recipe.count}` : ''}`;

    const badge = doc.createElement('small');
    badge.className = recipe.ready ? 'wy-need-ready' : 'wy-need-short';
    badge.textContent = recipe.ready ? 'Ready' : 'Short';

    btn.append(name, badge);
    btn.addEventListener('click', () => options.onSelect(recipe.id));
    itemsWrap.append(btn);
  }
  catalog.append(itemsWrap);

  // Right pane: recipe details + craft action
  const detail = doc.createElement('section');
  detail.className = 'wy-fieldcraft-detail wy-panel';
  const title = doc.createElement('h3');
  title.className = 'wy-fieldcraft-title';
  title.textContent = `${chosen.makes}${chosen.count > 1 ? ` ×${chosen.count}` : ''}`;

  const reqHeading = doc.createElement('h4');
  reqHeading.className = 'wy-section-label';
  reqHeading.textContent = 'Materials required';

  const reqList = doc.createElement('ul');
  reqList.className = 'wy-ingredient-list';
  for (const input of chosen.inputs) {
    const have = counts.get(input.name) ?? 0;
    const li = doc.createElement('li');
    li.className = have >= input.count ? 'wy-need-ready' : 'wy-need-short';
    const matName = doc.createElement('span');
    matName.textContent = input.name;
    const matCount = doc.createElement('strong');
    matCount.textContent = `${have} / ${input.count}`;
    li.append(matName, matCount);
    reqList.append(li);
  }

  const craftBtn = button(`Craft ${chosen.makes}`);
  craftBtn.dataset.recipe = chosen.id;
  craftBtn.dataset.redrawKey = `craft-${chosen.id}`;
  craftBtn.disabled = !options.canCraft || !chosen.ready;
  if (!chosen.ready) craftBtn.dataset.tooltip = 'Missing required materials in your pack.';
  craftBtn.addEventListener('click', () => options.onCraft(chosen.id));

  detail.append(title, reqHeading, reqList, craftBtn);

  const last = text(values, 'lastInventory');
  if (last !== null && last !== '' && last !== 'none') {
    const note = doc.createElement('p');
    note.className = 'wy-form-note';
    note.textContent = last;
    detail.append(note);
  }

  wrap.append(catalog, detail);
  return wrap;
}
