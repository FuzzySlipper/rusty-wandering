/**
 * Single drawn confirmation modal (`<dialog>`). Native `window.confirm` is never used (the desktop
 * window rejects it). Focus starts on Cancel; Escape, Back, or the owning surface closing answers no.
 */
export interface ConfirmQuestion {
  readonly message: string;
  readonly accept: string;
  readonly onAccept: () => void;
  readonly onCancel?: () => void;
}

export interface ConfirmPrompt {
  readonly dialog: HTMLDialogElement;
  ask(question: ConfirmQuestion): void;
  cancel(): void;
  dropIfOwnerClosed(): void;
  readonly open: () => boolean;
  dispose(): void;
}

export function mountConfirm(host: HTMLElement, onStateChange?: () => void): ConfirmPrompt {
  const doc = host.ownerDocument;
  const dialog = doc.createElement('dialog');
  dialog.className = 'wy-confirm wy-frame';
  dialog.setAttribute('aria-labelledby', 'wy-confirm-message');
  dialog.setAttribute('data-rusty-ui-interactive', '');

  const message = doc.createElement('p');
  message.id = 'wy-confirm-message';

  const accept = doc.createElement('button');
  accept.type = 'button';
  accept.className = 'wy-confirm-accept';

  const cancelButton = doc.createElement('button');
  cancelButton.type = 'button';
  cancelButton.className = 'wy-confirm-cancel';
  cancelButton.textContent = 'Cancel';

  const choices = doc.createElement('div');
  choices.className = 'wy-confirm-choices';
  choices.append(accept, cancelButton);
  dialog.append(message, choices);
  host.append(dialog);

  let pending: (() => void) | null = null;
  let declined: (() => void) | null = null;
  let owner: HTMLDialogElement | null = null;
  let returnFocus: HTMLElement | null = null;

  const finish = (accepted: boolean): void => {
    const run = accepted ? pending : declined;
    pending = null;
    declined = null;
    owner = null;
    if (dialog.open) dialog.close();
    if (returnFocus?.isConnected) returnFocus.focus({ preventScroll: true });
    returnFocus = null;
    onStateChange?.();
    run?.();
  };

  accept.addEventListener('click', () => finish(true));
  cancelButton.addEventListener('click', () => finish(false));
  dialog.addEventListener('cancel', (event) => {
    event.preventDefault();
    finish(false);
  });

  return {
    dialog,
    ask(question) {
      returnFocus = doc.activeElement instanceof HTMLElement ? doc.activeElement : null;
      owner = returnFocus?.closest('dialog') ?? null;
      pending = question.onAccept;
      declined = question.onCancel ?? null;
      message.textContent = question.message;
      accept.textContent = question.accept;
      if (!dialog.open) dialog.showModal();
      cancelButton.focus();
      onStateChange?.();
    },
    cancel: () => finish(false),
    dropIfOwnerClosed() {
      if (dialog.open && owner !== null && !owner.open) finish(false);
    },
    open: () => dialog.open,
    dispose() {
      if (dialog.open) dialog.close();
      dialog.remove();
    },
  };
}
