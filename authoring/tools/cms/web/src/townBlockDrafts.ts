import { UndoStack } from '@asset-studio/viewer-block';
import type { TownBlock } from './townBlocks';
import { authored } from './viewer/townBlockAdapter';

/** A block as its file holds it: what the editor drafts and saves (#11517). */
export type BlockDraft = ReturnType<typeof authored>;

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

  /**
   * After a save of `submitted`, the block as the file now holds it. When the draft is still what was sent, the file is
   * the new baseline, with no history. When it was edited while the save was in flight, those edits and their history
   * stay, unsaved: nothing the editor holds is dropped for a save it did not include.
   */
  saved(block: TownBlock, submitted: BlockDraft): void {
    const stack = this.stacks.get(block.key);
    if (stack && JSON.stringify(stack.current) === JSON.stringify(submitted)) stack.reset(authored(block));
  }
}

/** The block being edited: the draft over its listing, so its file, missing pieces and error stay as listed. */
export function drafted(block: TownBlock, stack: UndoStack<BlockDraft> | null): TownBlock {
  return stack ? { ...block, ...structuredClone(stack.current) } : block;
}
