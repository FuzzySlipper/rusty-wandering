import type { HTMLAttributes } from 'preact';

/** The @asset-studio/plugin-kit elements the pages use (registered at mount). */
declare module 'preact' {
  namespace JSX {
    interface IntrinsicElements {
      'as-review-bar': HTMLAttributes<HTMLElement> & { scope: string; 'asset-id': string; revision?: string; heading?: string; readonly?: boolean };
      'as-drift-banner': HTMLAttributes<HTMLElement> & { compact?: boolean; data?: import('@asset-studio/plugin-kit').FreshnessReport | null };
    }
  }
}
