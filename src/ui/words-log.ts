import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { projectionValues } from './hud.js';
import { readProjectedWorldsWords } from './projection.js';
import {
  mountWordsConsole,
  WORDS_CONTRACT,
  WORDS_INTENT,
  type WordsConsole,
  type WordsFacts,
  type WordsPanelEntry,
  type WordsRequest,
} from './worlds/words-console.js';
import type { EscapeInputPort } from './worlds/worlds-escape.js';

export interface WordsLogOptions {
  /** Mounts the shared resting `mountWordsConsole` panel inside this host when provided (#13243). */
  readonly host?: HTMLElement;
  /** Returns focus to gameplay when closing an expanded typing line. */
  readonly focusGame?: (clicked: boolean) => void;
  /** Releases gameplay keys while the typing line has keyboard focus. */
  readonly leaveGame?: () => void;
  /** Optional Engine input stream for controller scrolling of the resting log. */
  readonly input?: EscapeInputPort;
  /** Milliseconds of quiet before the resting log fades and shrinks (default 8000). */
  readonly quietMs?: number;
}

/**
 * Shared resting text log (`mountWordsConsole`) + read-only transcript mirror (`WordsPage`, #13195, #13243).
 * Sends at most one `worlds.words` `have`/`want` acknowledgement per update while exposing `setCovered` /
 * `setUnlocked` for screen and menu coverage and preserving Town conversation visibility.
 */
export interface WordsLogReader {
  /** Mounted `.worlds-words` resting log element, or null in headless buffer-only mode. */
  readonly element: HTMLElement | null;
  entries(): readonly WordsPanelEntry[];
  generation(): number;
  lastNumber(): number;
  /** Hides the resting log behind covering screens/menus and wakes it cleanly when uncovered. */
  setCovered(covered: boolean): void;
  /** Allows mouse scrolling on the resting log while the pointer is unlocked (e.g. during Town talk). */
  setUnlocked(unlocked: boolean): void;
  scroll(lines: number): void;
  hasKeys(): boolean;
  back(): boolean;
  subscribe(listener: () => void): () => void;
  dispose(): void;
}

/**
 * Wraps Rusty Worlds' `mountWordsConsole` (`WordsPage`, `worlds.words` / `payload:worlds.words.v1`) as
 * the single owner of `have`/`want` incremental acknowledgements, resting log visibility (`setCovered` /
 * `setUnlocked`), and a bounded client entry mirror consumed by `town.ts` so Town keeps its 3D portrait
 * transcript without duplicating `worlds.words` claims (#13195, #13243).
 */
export function mountWordsLog(
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  options: WordsLogOptions = {},
): WordsLogReader {
  const ask = (data: WordsRequest): void => {
    intents?.claim(WORDS_INTENT, { kind: 'product-payload', contract: WORDS_CONTRACT, data });
  };

  let wordsConsole: WordsConsole | null = null;
  let element: HTMLElement | null = null;

  if (options.host !== undefined) {
    const beforeCount = options.host.children.length;
    wordsConsole = mountWordsConsole(options.host, {
      ask,
      focusGame: options.focusGame ?? (() => {}),
      leaveGame: options.leaveGame,
      input: options.input,
      quietMs: options.quietMs,
      time: {
        runs: 'world runs',
        waits: 'world waits',
        pass: [],
      },
    });
    for (let i = beforeCount; i < options.host.children.length; i++) {
      const child = options.host.children[i] as HTMLElement | undefined;
      if (child?.classList.contains('worlds-words')) {
        element = child;
        break;
      }
    }
  }

  let generation = -1;
  let lastSeen = 0;
  let kept = 300;
  let buffer: WordsPanelEntry[] = [];
  const listeners = new Set<() => void>();

  const notify = (): void => {
    for (const listener of [...listeners]) listener();
  };

  const apply = (facts: WordsFacts | null): void => {
    if (facts === null) {
      wordsConsole?.show(null);
      return;
    }

    // When the shared resting console is mounted, it is the sole sender of `worlds.words` have/want acks
    // so there are never duplicate acknowledgements (#13243 R13243-2).
    wordsConsole?.show(facts);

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
      if (wordsConsole === null) {
        ask({ act: 'have', generation, last: lastSeen, offerSeq: 0 });
      }
    } else if (wordsConsole === null && facts.last > lastSeen && facts.entries.length === 0) {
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
    apply(values === null ? null : readProjectedWorldsWords(values));
  });

  return {
    element,
    entries: () => buffer,
    generation: () => generation,
    lastNumber: () => lastSeen,
    setCovered(covered) {
      wordsConsole?.setCovered(covered);
    },
    setUnlocked(unlocked) {
      wordsConsole?.setUnlocked(unlocked);
    },
    scroll(lines) {
      wordsConsole?.scroll(lines);
    },
    hasKeys: () => wordsConsole?.hasKeys() ?? false,
    back: () => wordsConsole?.back() ?? false,
    subscribe(listener) {
      listeners.add(listener);
      return () => { listeners.delete(listener); };
    },
    dispose() {
      unsubscribe?.();
      listeners.clear();
      buffer = [];
      wordsConsole?.dispose();
    },
  };
}
