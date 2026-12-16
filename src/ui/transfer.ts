import { button } from './dom.js';
import { createStepper } from './stepper.js';

export interface TransferRow {
  readonly id: string;
  readonly name: string;
  readonly count: number;
  readonly initialAmount?: number;
  readonly detail?: string;
  readonly disabled?: boolean;
  readonly refusal?: string;
}

export interface TransferPaneSpec {
  readonly title: string;
  readonly load: number;
  readonly limit: number;
  readonly emptyMessage: string;
  readonly actionLabel: string;
  readonly rows: readonly TransferRow[];
  /** When true, displays a bounded quantity stepper beside each stack > 1. */
  readonly supportsAmount?: boolean;
  readonly onAmountChange?: (id: string, amount: number) => void;
  readonly onTransfer: (id: string, amount: number) => void;
  readonly dataOp?: string;
}

export interface TransferStatusNotice {
  readonly text: string;
  readonly tone?: 'info' | 'warn';
}

/**
 * Reusable two-pane container transfer view (after rusty-dagger's `transfer.ts`).
 * Used for Sled ↔ Pack today and ready for Outpost Depots (#9555), Tower Caches, and Loot.
 */
export function buildTransferView(
  doc: Document,
  left: TransferPaneSpec,
  right: TransferPaneSpec,
  status?: TransferStatusNotice | null,
): HTMLElement {
  const wrap = doc.createElement('div');
  wrap.className = 'wy-transfer-grid';

  if (status && status.text.trim().length > 0) {
    const banner = doc.createElement('p');
    banner.className = 'wy-transfer-status wy-panel';
    banner.setAttribute('role', 'status');
    banner.setAttribute('aria-live', 'polite');
    if (status.tone) banner.dataset.tone = status.tone;
    banner.textContent = status.text;
    wrap.append(banner);
  }

  const makePane = (spec: TransferPaneSpec, side: 'left' | 'right'): HTMLElement => {
    const pane = doc.createElement('section');
    pane.className = 'wy-transfer-pane wy-panel';
    pane.dataset.transferSide = side;

    const head = doc.createElement('div');
    head.className = 'wy-transfer-head';
    const heading = doc.createElement('h3');
    heading.className = 'wy-section-label';
    heading.textContent = spec.title;

    const meter = doc.createElement('div');
    meter.className = 'wy-transfer-load';
    const bar = doc.createElement('span');
    bar.className = 'wy-bar';
    bar.style.setProperty('--bar-fill', 'var(--vital-stamina)');
    const fill = doc.createElement('span');
    fill.style.width = `${spec.limit > 0 ? Math.min(100, (spec.load / spec.limit) * 100) : 0}%`;
    bar.append(fill);
    const loadText = doc.createElement('span');
    loadText.className = 'wy-vital-note';
    loadText.textContent = `${spec.load} / ${spec.limit}`;
    meter.append(bar, loadText);
    head.append(heading, meter);

    const list = doc.createElement('div');
    list.className = 'wy-transfer-rows';

    if (spec.rows.length === 0) {
      const empty = doc.createElement('p');
      empty.className = 'wy-form-note';
      empty.textContent = spec.emptyMessage;
      list.append(empty);
    } else {
      for (const row of spec.rows) {
        const line = doc.createElement('div');
        line.className = 'wy-row-card wy-panel';

        const info = doc.createElement('div');
        info.className = 'wy-transfer-item';
        const name = doc.createElement('strong');
        name.textContent = `${row.name} ×${row.count}`;
        info.append(name);
        if (row.detail) {
          const sub = doc.createElement('small');
          sub.className = 'wy-muted';
          sub.textContent = row.detail;
          info.append(sub);
        }

        const initial = row.initialAmount !== undefined && Number.isFinite(row.initialAmount)
          ? Math.max(1, Math.min(row.count, Math.trunc(row.initialAmount)))
          : row.count;
        let amount = initial;
        const controls = doc.createElement('div');
        controls.className = 'wy-transfer-controls';
        if (spec.supportsAmount && row.count > 1) {
          const stepper = createStepper(`Amount of ${row.name}`);
          stepper.limit(1, row.count, initial);
          stepper.input.addEventListener('input', () => {
            amount = stepper.value();
            spec.onAmountChange?.(row.id, amount);
          });
          controls.append(stepper.element);
        }

        const act = button(spec.actionLabel);
        if (spec.dataOp) act.dataset.sledOp = spec.dataOp;
        act.dataset.item = row.id;
        act.dataset.redrawKey = `transfer-${side}-${row.id}`;
        act.disabled = row.disabled === true;
        if (row.refusal) act.dataset.tooltip = row.refusal;
        act.addEventListener('click', () => spec.onTransfer(row.id, amount));
        controls.append(act);

        line.append(info, controls);
        list.append(line);
      }
    }

    pane.append(head, list);
    return pane;
  };

  wrap.append(makePane(left, 'left'), makePane(right, 'right'));
  return wrap;
}
