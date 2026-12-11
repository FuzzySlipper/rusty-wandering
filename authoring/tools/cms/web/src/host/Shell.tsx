import type { ComponentChildren } from 'preact';

export interface NavEntry {
  section: string;
  label: string;
  href: string;
}

/** A plugin's own pages as a row of links under Studio's toolbar, an optional status line, and the page. */
export function Shell({ nav, active, status, wide = true, children }: { nav: NavEntry[]; active: string; status?: ComponentChildren; wide?: boolean; children: ComponentChildren }) {
  return (
    <div class={`shell${wide ? ' wide' : ''}`}>
      {nav.length > 1 ? (
        <nav class="navigation">
          {nav.map(entry => (
            <a key={entry.section} href={entry.href} aria-current={entry.section === active ? 'page' : undefined}>
              {entry.label}
            </a>
          ))}
        </nav>
      ) : null}
      {status ?? null}
      <main class="workspace">{children}</main>
    </div>
  );
}
