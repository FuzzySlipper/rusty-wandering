import { useEffect, useState } from 'preact/hooks';
import { ApiError, apiRequest } from '@asset-studio/plugin-kit';
import { UndoStack } from '@asset-studio/viewer-block';
import { BLOCK_METRES, MARKER_KINDS, TILE_LETTERS, TILE_NAMES, type BlockEdge, type BlockSide, type TownBlock, type TownBlocksDocument } from '../townBlocks';
import { SNAP_METRES, YAW_STEP, authored, elementOf, generatedBy, moved, placementOf } from '../viewer/townBlockAdapter';

/** A block as its file holds it: what the editor drafts and saves. */
export type BlockDraft = ReturnType<typeof authored>;

const SIDES: BlockSide[] = ['north', 'east', 'south', 'west'];
const EDGES: BlockEdge[] = ['street', 'open', 'water', 'rim'];

/** Each edited block's undo stack, kept while the page is open so flicking away and back keeps a draft. */
export class BlockDrafts {
  private readonly stacks = new Map<string, UndoStack<BlockDraft>>();

  for(block: TownBlock): UndoStack<BlockDraft> {
    let stack = this.stacks.get(block.key);
    if (!stack) this.stacks.set(block.key, (stack = new UndoStack<BlockDraft>(authored(block))));
    return stack;
  }

  dirty(key: string): boolean {
    return Boolean(this.stacks.get(key)?.dirty);
  }

  /** After a save, the block as the file now holds it is the new baseline, with no history. */
  saved(block: TownBlock): void {
    this.stacks.get(block.key)?.reset(authored(block));
  }
}

/** The block being edited: the draft over its listing, so its file, missing pieces and error stay as listed. */
export function drafted(block: TownBlock, stack: UndoStack<BlockDraft> | null): TownBlock {
  return stack ? { ...block, ...structuredClone(stack.current) } : block;
}

const snap = (value: number, step: number) => Math.round(value / step) * step;

interface EditProps {
  /** The block as listed: what Revert returns to. */
  block: TownBlock;
  doc: TownBlocksDocument;
  stack: UndoStack<BlockDraft>;
  changed: () => void;
  selected: string | null;
  select: (id: string | null) => void;
  brush: string;
  setBrush: (letter: string) => void;
  allowMain: boolean;
  onSaved: () => Promise<void>;
}

/**
 * The block editor (#11517): undo and redo, the selected element's place and yaw, adding and removing pieces and markers, the
 * edges and the ground brush, and Check and Save. Save goes through wandering-api, which runs the product's validator on the
 * draft (authoring/tools/towns/BlockCheck) and writes nothing unless it passes.
 */
export function BlockEditPanel({ block, doc, stack, changed, selected, select, brush, setBrush, allowMain, onSaved }: EditProps) {
  const [problems, setProblems] = useState<string[] | null>(null);
  const [status, setStatus] = useState<string>('');
  const [busy, setBusy] = useState(false);
  const draft = stack.current;
  const push = (next: BlockDraft) => {
    stack.push(next);
    setProblems(null);
    setStatus('');
    changed();
  };
  const step = (move: 'undo' | 'redo') => {
    if (stack[move]()) {
      select(null);
      changed();
    }
  };

  useEffect(() => {
    setProblems(null);
    setStatus('');
  }, [block.key]);

  useEffect(() => {
    const keys = (event: KeyboardEvent) => {
      const tag = (event.target as HTMLElement | null)?.tagName;
      if (tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA') return;
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'z') {
        event.preventDefault();
        step(event.shiftKey ? 'redo' : 'undo');
      } else if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'y') {
        event.preventDefault();
        step('redo');
      } else if ((event.key === 'Delete' || event.key === 'Backspace') && selected) {
        event.preventDefault();
        remove(selected);
      }
    };
    window.addEventListener('keydown', keys);
    return () => window.removeEventListener('keydown', keys);
  });

  const lockedBy = (id: string) => {
    const ref = elementOf(id);
    return ref?.kind === 'piece' ? generatedBy(draft.pieces?.[ref.index]?.piece ?? '', doc.generated) : undefined;
  };

  const remove = (id: string) => {
    const ref = elementOf(id);
    if (!ref || ref.kind === 'building' || lockedBy(id)) return;
    const next = structuredClone(draft);
    if (ref.kind === 'piece') next.pieces?.splice(ref.index, 1);
    else next.markers?.splice(ref.index, 1);
    select(null);
    push(next);
  };

  const centre = (): [number, number] => [((draft.size?.[0] ?? 1) * BLOCK_METRES) / 2, ((draft.size?.[1] ?? 1) * BLOCK_METRES) / 2];
  const addPiece = (piece: string) => {
    if (!piece) return;
    const next = structuredClone(draft);
    next.pieces = [...(next.pieces ?? []), { piece, at: centre() }];
    push(next);
    select(`piece:${next.pieces.length - 1}`);
  };
  const addMarker = (kind: string) => {
    if (!kind) return;
    const next = structuredClone(draft);
    next.markers = [...(next.markers ?? []), { kind, at: centre() }];
    push(next);
    select(`marker:${next.markers.length - 1}`);
  };

  const request = (path: string) => apiRequest<{ problems?: string[] }>(path, { method: 'POST', body: { block: draft, allowMain } });
  const check = async () => {
    setBusy(true);
    setStatus('Checking…');
    try {
      const result = await request(`/api/towns/blocks/${encodeURIComponent(block.key)}/check`);
      setProblems(result.problems ?? []);
      setStatus(result.problems?.length ? '' : 'The block passes the check.');
    } catch (err) {
      setStatus(String(err instanceof Error ? err.message : err));
    } finally {
      setBusy(false);
    }
  };
  const save = async () => {
    setBusy(true);
    setStatus('Checking and saving…');
    try {
      await request(`/api/towns/blocks/${encodeURIComponent(block.key)}`);
      setProblems([]);
      await onSaved();
      setStatus(`Saved ${block.file}.`);
    } catch (err) {
      if (err instanceof ApiError && err.issues.length) setProblems(err.issues.map(issue => issue.message));
      setStatus(String(err instanceof Error ? err.message : err));
    } finally {
      setBusy(false);
    }
  };

  const at = selected ? placementOf(draft as TownBlock, selected) : null;
  const locked = selected ? lockedBy(selected) : undefined;
  const furnishing = selected?.startsWith('furnish:');
  const setPlace = (x: number, z: number, yaw: number) => {
    if (!selected || locked) return;
    push(moved(draft as TownBlock, selected, [snap(x, SNAP_METRES), snap(z, SNAP_METRES)], ((snap(yaw, YAW_STEP) % 360) + 360) % 360) as BlockDraft);
  };
  const dressing = Object.entries(doc.kit)
    .filter(([key, entry]) => entry.kind !== 'building' && !generatedBy(key, doc.generated))
    .map(([key]) => key)
    .sort();

  return (
    <section class="panel town-block-edit">
      <div class="cave-3d-controls">
        <button type="button" disabled={!stack.canUndo || busy} onClick={() => step('undo')} title="Ctrl+Z">
          Undo
        </button>
        <button type="button" disabled={!stack.canRedo || busy} onClick={() => step('redo')} title="Ctrl+Shift+Z">
          Redo
        </button>
        <button type="button" disabled={busy} onClick={check}>
          Check
        </button>
        <button type="button" class="primary" disabled={busy || !stack.dirty} onClick={save}>
          Save
        </button>
        <button
          type="button"
          disabled={busy || !stack.dirty}
          onClick={() => {
            stack.reset(authored(block));
            select(null);
            setProblems(null);
            changed();
          }}
        >
          Revert
        </button>
        <span class={stack.dirty ? 'warning-text' : 'muted'}>{stack.dirty ? 'unsaved changes' : 'as saved'}</span>
        {status ? <span class="muted">{status}</span> : null}
      </div>
      {problems?.length ? (
        <ul class="town-block-problems">
          {problems.map(problem => (
            <li key={problem} class="warning-text">
              {problem}
            </li>
          ))}
        </ul>
      ) : null}
      <div class="cave-3d-controls">
        <span class="muted">Selected:</span>
        {selected && at ? (
          <>
            <b>{selected}</b>
            {locked ? <span class="muted">laid by {locked}; it moves when that script reruns</span> : null}
            <label>
              x <input type="number" step={SNAP_METRES} value={at.at[0]} disabled={Boolean(locked)} onChange={e => setPlace(Number((e.target as HTMLInputElement).value), at.at[1], at.yaw)} />
            </label>
            <label>
              z <input type="number" step={SNAP_METRES} value={at.at[1]} disabled={Boolean(locked)} onChange={e => setPlace(at.at[0], Number((e.target as HTMLInputElement).value), at.yaw)} />
            </label>
            <label>
              yaw <input type="number" step={YAW_STEP} value={at.yaw} disabled={Boolean(locked)} onChange={e => setPlace(at.at[0], at.at[1], Number((e.target as HTMLInputElement).value))} />
            </label>
            {!selected.startsWith('building:') && !locked ? (
              <button type="button" onClick={() => remove(selected)} title="Delete">
                Remove
              </button>
            ) : null}
          </>
        ) : (
          <span class="muted">{furnishing ? 'a room\'s fitting: edit its interior file' : 'click a building, piece or marker; G moves it, R turns it'}</span>
        )}
      </div>
      <div class="cave-3d-controls">
        <label>
          Add piece{' '}
          <select value="" onChange={e => addPiece((e.target as HTMLSelectElement).value)}>
            <option value="">…</option>
            {dressing.map(key => (
              <option key={key} value={key}>
                {key}
              </option>
            ))}
          </select>
        </label>
        <label>
          Add marker{' '}
          <select value="" onChange={e => addMarker((e.target as HTMLSelectElement).value)}>
            <option value="">…</option>
            {MARKER_KINDS.map(kind => (
              <option key={kind} value={kind}>
                {kind}
              </option>
            ))}
          </select>
        </label>
        {SIDES.map(side => (
          <label key={side}>
            {side}{' '}
            <select
              value={draft.edges[side]}
              onChange={e => {
                const next = structuredClone(draft);
                next.edges[side] = (e.target as HTMLSelectElement).value as BlockEdge;
                push(next);
              }}
            >
              {EDGES.map(edge => (
                <option key={edge} value={edge}>
                  {edge}
                </option>
              ))}
            </select>
          </label>
        ))}
      </div>
      <div class="cave-3d-controls">
        <span class="muted">Ground brush (click the plan's tiles):</span>
        {TILE_LETTERS.map(letter => (
          <label key={letter} class="toggle">
            <input type="radio" name="ground-brush" checked={brush === letter} onChange={() => setBrush(letter)} />
            {letter} {TILE_NAMES[letter]}
          </label>
        ))}
      </div>
    </section>
  );
}

/** The draft with one ground tile painted. */
export function painted(draft: BlockDraft, row: number, column: number, letter: string): BlockDraft | null {
  const line = draft.ground[row];
  if (!line || line[column] === letter || column >= line.length) return null;
  const next = structuredClone(draft);
  next.ground[row] = line.slice(0, column) + letter + line.slice(column + 1);
  return next;
}
