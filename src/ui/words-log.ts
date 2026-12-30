import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { projectionValues } from './hud.js';
import { readProjectedWorldsWords } from './projection.js';
import {
  WORDS_CONTRACT,
  WORDS_INTENT,
  type WordsFacts,
  type WordsPanelEntry,
  type WordsRequest,
} from './worlds/words-console.js';

/** Read-only view of the player's incremental `RustyWorlds.Playing.TextLog` (`WordsPage`, #13195). */
export interface WordsLogReader {
  entries(): readonly WordsPanelEntry[];
  generation(): number;
  lastNumber(): number;
  subscribe(listener: () => void): () => void;
  dispose(): void;
}

/**
 * Pure projection follower for Rusty Worlds' `WordsPage` (`worlds.words` / `payload:worlds.words.v1`, #13195).
 * Maintains a bounded client mirror of `TextLog` entries using `have`/`want` acknowledgements so C# sends
 * incremental deltas only, while keeping Wandering's Frontier Ledger HUD free of Crossroads' hardcoded
 * lower-left dark-slate console overlay (which would collide with `.wy-hud-corner` vitals and Servo font rules).
 */
export function mountWordsLog(
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
): WordsLogReader {
  const ask = (data: WordsRequest): void => {
    intents?.claim(WORDS_INTENT, { kind: 'product-payload', contract: WORDS_CONTRACT, data });
  };

  let generation = -1;
  let lastSeen = 0;
  let kept = 300;
  let buffer: WordsPanelEntry[] = [];
  const listeners = new Set<() => void>();

  const notify = (): void => {
    for (const listener of [...listeners]) listener();
  };

  const apply = (facts: WordsFacts | null): void => {
    if (facts === null) return;
    kept = Math.max(1, facts.kept);
    let changed = false;
    if (facts.generation !== generation || facts.last < lastSeen) {
      generation = facts.generation;
      lastSeen = 0;
      buffer = [];
      changed = true;
    }

    let newest = lastSeen;
    for (const entry of facts.entries) {
      if (entry.number <= lastSeen) continue;
      if (entry.text.length > 0) {
        buffer.push(entry);
        while (buffer.length > kept) buffer.shift();
        changed = true;
      }
      if (entry.number > newest) newest = entry.number;
    }

    if (newest > lastSeen) {
      lastSeen = newest;
      ask({ act: 'have', generation, last: lastSeen, offerSeq: 0 });
    } else if (facts.last > lastSeen && facts.entries.length === 0) {
      ask({ act: 'want' });
    }

    if (changed) notify();
  };

  const readCurrent = (): void => {
    const values = projectionValues(projection?.current() ?? null);
    if (values !== null) apply(readProjectedWorldsWords(values));
  };

  readCurrent();
  const unsubscribe = projection?.subscribe((envelope) => {
    const values = projectionValues(envelope);
    if (values !== null) apply(readProjectedWorldsWords(values));
  });

  return {
    entries: () => buffer,
    generation: () => generation,
    lastNumber: () => lastSeen,
    subscribe(listener) {
      listeners.add(listener);
      return () => { listeners.delete(listener); };
    },
    dispose() {
      unsubscribe?.();
      listeners.clear();
      buffer = [];
    },
  };
}
