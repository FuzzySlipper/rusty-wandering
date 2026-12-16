/**
 * The game UI's single shell: loads the centralized stylesheets (`tokens.css`, `layout.css`,
 * `skin.css`) and creates the `.wy-hud` root container that holds every player-facing surface.
 * Diagnostic UI (`developer.ts`) mounts beside this shell, never inside it.
 */
const STYLESHEETS = ['tokens.css', 'layout.css', 'skin.css'] as const;

export interface GameShell {
  readonly shell: HTMLElement;
  dispose(): void;
}

export function mountShell(root: Element): GameShell {
  const doc = root.ownerDocument;
  const links = STYLESHEETS.map((name) => {
    const link = doc.createElement('link');
    link.rel = 'stylesheet';
    link.href = new URL(`./${name}`, import.meta.url).href;
    return link;
  });
  doc.head.append(...links);

  const shell = doc.createElement('section');
  shell.className = 'wy-hud';
  shell.setAttribute('aria-label', 'Wandering Years');
  root.append(shell);

  return {
    shell,
    dispose() {
      for (const link of links) link.remove();
      shell.remove();
    },
  };
}
