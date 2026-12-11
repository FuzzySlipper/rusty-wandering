import type { ComponentChildren } from 'preact';

export function PageHeading({ title, intro, action }: { title: string; intro?: ComponentChildren; action?: ComponentChildren }) {
  return (
    <header class="page-heading">
      <div>
        <h1>{title}</h1>
        {intro ? <p>{intro}</p> : null}
      </div>
      {action ?? null}
    </header>
  );
}

export function Breadcrumb({ href, label }: { href: string; label: string }) {
  return (
    <a class="breadcrumb" href={href}>
      {label}
    </a>
  );
}

export function Chip({ label, tone = '' }: { label: string; tone?: string }) {
  return <span class={`chip ${tone}`}>{label}</span>;
}

export function FactList({ facts }: { facts: Record<string, string | number | boolean | null | undefined> }) {
  const entries = Object.entries(facts).filter(([, value]) => value !== null && value !== undefined && value !== '');
  if (!entries.length) return null;
  return (
    <dl class="facts">
      {entries.map(([name, value]) => (
        <div key={name}>
          <dt>{name}</dt>
          <dd>{typeof value === 'boolean' ? (value ? 'Yes' : 'No') : String(value)}</dd>
        </div>
      ))}
    </dl>
  );
}

export function Empty({ children }: { children: ComponentChildren }) {
  return <p class="empty">{children}</p>;
}

export function JsonView({ value }: { value: unknown }) {
  return <pre class="json">{JSON.stringify(value, null, 2)}</pre>;
}
