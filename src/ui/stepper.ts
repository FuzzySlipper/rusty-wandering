/**
 * Bounded quantity stepper (`− [n] +`) for mouse, keyboard, and controller.
 * Limits always come from the product projection.
 */
export interface Stepper {
  readonly element: HTMLElement;
  readonly input: HTMLInputElement;
  value(): number;
  limit(minimum: number, maximum: number, initial?: number): void;
}

export function createStepper(label: string): Stepper {
  const element = document.createElement('div');
  element.className = 'wy-stepper';

  const down = document.createElement('button');
  down.type = 'button';
  down.className = 'wy-stepper-step';
  down.dataset.stepper = 'down';
  down.textContent = '−';
  down.setAttribute('aria-label', `Fewer: ${label}`);

  const input = document.createElement('input');
  input.type = 'number';
  input.step = '1';
  input.inputMode = 'numeric';
  input.setAttribute('aria-label', label);

  const up = document.createElement('button');
  up.type = 'button';
  up.className = 'wy-stepper-step';
  up.dataset.stepper = 'up';
  up.textContent = '+';
  up.setAttribute('aria-label', `More: ${label}`);
  element.append(down, input, up);

  let minimum = 1;
  let maximum = 1;
  const clamp = (amount: number): number => Math.min(maximum, Math.max(minimum, Number.isFinite(amount) ? Math.round(amount) : minimum));
  const set = (amount: number): void => {
    const next = String(clamp(amount));
    if (input.value !== next) {
      input.value = next;
      input.dispatchEvent(new Event('input', { bubbles: true }));
    }
    down.disabled = input.disabled || clamp(amount) <= minimum;
    up.disabled = input.disabled || clamp(amount) >= maximum;
  };

  down.addEventListener('click', () => set(Number(input.value) - 1));
  up.addEventListener('click', () => set(Number(input.value) + 1));
  input.addEventListener('change', () => set(Number(input.value)));
  input.addEventListener('keydown', (event) => {
    if (event.code !== 'ArrowLeft' && event.code !== 'ArrowRight') return;
    event.preventDefault();
    set(Number(input.value) + (event.code === 'ArrowLeft' ? -1 : 1));
  });

  return {
    element,
    input,
    value: () => clamp(Number(input.value)),
    limit(low, high, initial) {
      minimum = Math.min(low, high);
      maximum = Math.max(low, high);
      input.min = String(minimum);
      input.max = String(maximum);
      input.disabled = minimum === maximum;
      const current = Number(input.value);
      set(input.value !== '' && current >= minimum && current <= maximum ? current : initial ?? minimum);
    },
  };
}
