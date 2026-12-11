import { UndoStack } from '@asset-studio/viewer-block';
import type { TownBlock } from './townBlocks';
import { authored } from './viewer/townBlockAdapter';

/** A block as its file holds it: what the editor drafts and saves (#11517). */
export type BlockDraft = ReturnType<typeof authored>;

/**
 * A block's undo stack whose clean state is what its file holds. Unlike `UndoStack.markSaved`, `savedAs` moves that
 * baseline without touching the draft or its history, for a save that answers after the draft has moved on.
 */
export class BlockDraftStack extends UndoStack<BlockDraft> {
  private savedJson: string;

  constructor(initial: BlockDraft) {
    super(initial);
    this.savedJson = JSON.stringify(initial);
  }

  override get dirty(): boolean {
    return JSON.stringify(this.current) !== this.savedJson;
  }

  /** The file now holds `file`: the draft is unsaved exactly while it differs from that. */
  savedAs(file: BlockDraft): void {
    this.savedJson = JSON.stringify(file);
  }

  override markSaved(saved: BlockDraft = this.current): void {
    super.markSaved(saved);
    this.savedAs(saved);
  }

  override reset(next: BlockDraft): void {
    super.reset(next);
    this.savedAs(next);
  }
}

/** Each edited block's undo stack, kept while the page is open so flicking away and back keeps a draft. */
export class BlockDrafts {
  private readonly stacks = new Map<string, BlockDraftStack>();

  for(block: TownBlock): BlockDraftStack {
    let stack = this.stacks.get(block.key);
    if (!stack) this.stacks.set(block.key, (stack = new BlockDraftStack(authored(block))));
    return stack;
  }

  dirty(key: string): boolean {
    return Boolean(this.stacks.get(key)?.dirty);
  }

  /**
   * After a save of `submitted`, the block as the file now holds it: always the new saved baseline. When the draft is
   * still what was sent, it becomes the file, with no history. When it was edited (or undone) while the save was in
   * flight, the draft and its history stay as they are, and it is unsaved exactly while it differs from the file.
   */
  saved(block: TownBlock, submitted: BlockDraft): void {
    const stack = this.stacks.get(block.key);
    if (!stack) return;
    if (JSON.stringify(stack.current) === JSON.stringify(submitted)) stack.reset(authored(block));
    else stack.savedAs(authored(block));
  }
}

/** The block being edited: the draft over its listing, so its file, missing pieces and error stay as listed. */
export function drafted(block: TownBlock, stack: UndoStack<BlockDraft> | null): TownBlock {
  return stack ? { ...block, ...structuredClone(stack.current) } : block;
}
