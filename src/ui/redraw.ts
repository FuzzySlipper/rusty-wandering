/**
 * Redraws that preserve keyboard and controller focus across per-update projection snapshots.
 * Rebuilds `root` only when `signature` changes; when it does rebuild, restores focus to the
 * matching control (`data-redraw-key` or tag/data/accessible name) or the nearest enabled sibling.
 */
const signatures = new WeakMap<Element, string>();

function identity(element: Element): string {
  if (element instanceof HTMLElement && element.dataset.redrawKey) {
    return `${element.tagName}|key=${element.dataset.redrawKey}`;
  }
  const data = element instanceof HTMLElement
    ? Object.entries(element.dataset).sort().map(([key, value]) => `${key}=${value}`).join('&')
    : '';
  return `${element.tagName}|${data}|${element.getAttribute('aria-label') ?? element.textContent?.trim() ?? ''}`;
}

/** Rebuild `root` with `build` unless `signature` matches the last drawn signature. */
export function redraw(root: Element, signature: string, build: () => void): boolean {
  if (signatures.get(root) === signature) return false;
  signatures.set(root, signature);
  const doc = root.ownerDocument;
  const focused = doc.activeElement instanceof HTMLElement && root.contains(doc.activeElement) ? doc.activeElement : null;
  const key = focused ? identity(focused) : null;
  const index = focused ? Array.from(root.querySelectorAll(focused.tagName)).indexOf(focused) : -1;
  build();
  if (key === null || focused === null) return true;
  const candidates = Array.from(root.querySelectorAll<HTMLElement>(focused.tagName));
  const usable = (candidate: HTMLElement): boolean => !(candidate as HTMLButtonElement).disabled;
  const same = candidates.find((candidate) => identity(candidate) === key && usable(candidate));
  const at = Math.min(index, candidates.length - 1);
  let target = same ?? null;
  for (let distance = 0; target === null && distance < candidates.length; distance++) {
    target = [candidates[at - distance], candidates[at + distance]].find((candidate) => candidate !== undefined && usable(candidate)) ?? null;
  }
  target?.focus({ preventScroll: true });
  return true;
}

/** Clears the cached signature so the next `redraw` rebuilds unconditionally. */
export function invalidate(root: Element): void {
  signatures.delete(root);
}
