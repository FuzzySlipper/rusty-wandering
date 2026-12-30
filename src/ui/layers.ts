/**
 * Which UI surfaces are currently open so `interaction.ts` can decide interface vs. gameplay mode
 * and `navigation.ts` can keep focus synced with the topmost active surface. `scene` marks a
 * free-cursor gameplay scene (the 3D world map or a town conversation) before it unlocks the
 * pointer so pointer-lock loss is not mistaken for Escape. Nothing here is game state.
 */
export const layers = {
  screen: false,
  ring: false,
  menu: false,
  options: false,
  title: false,
  town: false,
  use: false,
  developer: false,
  loading: false,
  scene: false,
  /** Re-decides interface/gameplay mode and refreshes navigation focus; wired by main.ts. */
  changed: (_focus?: boolean): void => {},
};

type Surface = 'screen' | 'ring' | 'menu' | 'options' | 'title' | 'town' | 'use' | 'developer' | 'loading' | 'scene';

/** Marks a surface open or closed and syncs the interaction & navigation owners. */
export function open(surface: Surface, value: boolean): void {
  if (layers[surface] === value) return;
  layers[surface] = value;
  layers.changed();
}
