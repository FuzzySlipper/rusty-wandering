/**
 * Mounted behavioral tests for Developer Tools (`developer.ts` + `worlds/worlds-developer.ts`, #11782, #13098 R13098-1):
 * verifies modal suspension stays tied to actual shell visibility across outside pointerdown clicks
 * and gates async catalog resolution before Worlds can mount, focus, or disturb a blocking dialog.
 */
import assert from 'node:assert/strict';
import { existsSync } from 'node:fs';
import { registerHooks } from 'node:module';
import { dirname, join } from 'node:path';
import test from 'node:test';
import { fileURLToPath, pathToFileURL } from 'node:url';

const repoRoot = dirname(dirname(dirname(fileURLToPath(import.meta.url))));
const compiledRoot = join(repoRoot, 'src/ui/generated/source');

// Controllable live-debug stub hooks stored on globalThis for deterministic async catalog & shell assertions.
const debugHarness = {
  catalogImpl: async () => ({ available: true, commands: [{ name: 'menu.data', description: '', parameters: [{ name: 'page', type: 'string' }] }] }),
  executeImpl: async () => ({ succeeded: true, message: '{"pages":[],"page":null,"lines":[]}' }),
  shellMounts: 0,
  shellOpens: 0,
  shellCloses: 0,
  lastShell: null,
};
globalThis.__devToolsTestHarness = debugHarness;

registerHooks({
  resolve(specifier, context, nextResolve) {
    if (specifier === '@rusty-engine/live-debug') {
      return { url: 'stub:///@rusty-engine/live-debug-dev-test', shortCircuit: true };
    }
    return nextResolve(specifier, context);
  },
  load(url, context, nextLoad) {
    if (url === 'stub:///@rusty-engine/live-debug-dev-test') {
      return {
        format: 'module',
        shortCircuit: true,
        source: `
          export function createLiveDebugHttpTransport() {
            return {
              catalog: (signal) => globalThis.__devToolsTestHarness.catalogImpl(signal),
              execute: (cmd, signal) => globalThis.__devToolsTestHarness.executeImpl(cmd, signal),
            };
          }
          export function mountDeveloperShell(_host, options) {
            const h = globalThis.__devToolsTestHarness;
            h.shellMounts++;
            let openState = false;
            const shell = {
              get isOpen() { return openState; },
              async open() { h.shellOpens++; openState = true; },
              close() {
                if (!openState) return;
                openState = false;
                h.shellCloses++;
                options.onClose?.();
              },
              dispose() { openState = false; },
            };
            h.lastShell = shell;
            return shell;
          }
          export function mountLiveDebugPanel() {
            return { dispose() {}, focus() {} };
          }
        `,
      };
    }
    return nextLoad(url, context);
  },
});

function createMiniDom() {
  const winListeners = new Map();
  const docListeners = new Map();
  let activeElement = null;

  class FakeEvent {
    constructor(type, init = {}) {
      this.type = type;
      this.defaultPrevented = false;
      this.target = init.target ?? null;
      this.code = init.code ?? '';
      this.key = init.key ?? '';
      this.repeat = Boolean(init.repeat);
    }
    preventDefault() { this.defaultPrevented = true; }
    stopPropagation() {}
    stopImmediatePropagation() {}
  }

  class FakeElement {
    constructor(tag, doc) {
      this.tagName = tag.toUpperCase();
      this.ownerDocument = doc;
      this.parentElement = null;
      this.children = [];
      this.attrs = new Map();
      this.listeners = new Map();
      this.style = { cssText: '' };
      this.className = '';
      this.textContent = '';
      this.hidden = false;
      this.tabIndex = -1;
    }
    setAttribute(k, v) { this.attrs.set(k, String(v)); }
    getAttribute(k) { return this.attrs.has(k) ? this.attrs.get(k) : null; }
    append(...items) {
      for (const item of items) {
        if (typeof item === 'string' || item == null) continue;
        if (item.parentElement) item.remove();
        item.parentElement = this;
        this.children.push(item);
      }
    }
    replaceChildren(...items) {
      for (const c of this.children) c.parentElement = null;
      this.children = [];
      this.append(...items);
    }
    remove() {
      if (!this.parentElement) return;
      const idx = this.parentElement.children.indexOf(this);
      if (idx >= 0) this.parentElement.children.splice(idx, 1);
      this.parentElement = null;
    }
    contains(other) {
      let cur = other;
      while (cur) {
        if (cur === this) return true;
        cur = cur.parentElement;
      }
      return false;
    }
    closest(selector) {
      let cur = this;
      while (cur) {
        if (selector === '[data-rusty-ui-interactive]' && cur.attrs.has('data-rusty-ui-interactive')) return cur;
        cur = cur.parentElement;
      }
      return null;
    }
    querySelector(selector) {
      const cls = selector.startsWith('.') ? selector.slice(1) : null;
      for (const child of this.children) {
        if (cls && child.className.split(/\s+/).includes(cls)) return child;
        const nested = child.querySelector(selector);
        if (nested) return nested;
      }
      return null;
    }
    addEventListener(type, fn) {
      const list = this.listeners.get(type) ?? [];
      list.push(fn);
      this.listeners.set(type, list);
    }
    removeEventListener(type, fn) {
      const list = this.listeners.get(type);
      if (!list) return;
      const idx = list.indexOf(fn);
      if (idx >= 0) list.splice(idx, 1);
    }
    focus() { activeElement = this; }
  }

  const doc = {
    pointerLockElement: null,
    get activeElement() { return activeElement; },
    createElement(tag) { return new FakeElement(tag, doc); },
    addEventListener(type, fn) {
      const list = docListeners.get(type) ?? [];
      list.push(fn);
      docListeners.set(type, list);
    },
    removeEventListener(type, fn) {
      const list = docListeners.get(type);
      if (!list) return;
      const idx = list.indexOf(fn);
      if (idx >= 0) list.splice(idx, 1);
    },
    dispatchEvent(event) {
      for (const fn of [...(docListeners.get(event.type) ?? [])]) fn(event);
    },
  };
  const body = doc.createElement('body');
  doc.body = body;
  const win = {
    addEventListener(type, fn) {
      const list = winListeners.get(type) ?? [];
      list.push(fn);
      winListeners.set(type, list);
    },
    removeEventListener(type, fn) {
      const list = winListeners.get(type);
      if (!list) return;
      const idx = list.indexOf(fn);
      if (idx >= 0) list.splice(idx, 1);
    },
    dispatchEvent(event) {
      for (const fn of [...(winListeners.get(event.type) ?? [])]) fn(event);
    },
  };

  return { doc, body, win, FakeEvent, FakeElement };
}

test('Developer Tools keep modal suspension across outside clicks and gate delayed catalog against blocking dialogs (#13098 R13098-1)', async (t) => {
  const devPath = join(compiledRoot, 'developer.js');
  const layersPath = join(compiledRoot, 'layers.js');
  if (!existsSync(devPath) || !existsSync(layersPath)) {
    t.skip('Run pnpm run check:ui before behavioral Developer Tools tests');
    return;
  }

  const { doc, body, win, FakeEvent, FakeElement } = createMiniDom();
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  const prevInput = globalThis.HTMLInputElement;
  const prevTextarea = globalThis.HTMLTextAreaElement;
  globalThis.document = doc;
  globalThis.window = win;
  globalThis.HTMLInputElement = class extends FakeElement {};
  globalThis.HTMLTextAreaElement = class extends FakeElement {};

  const { mountDeveloperTools } = await import(pathToFileURL(devPath).href);
  const { layers, open: openLayer } = await import(pathToFileURL(layersPath).href);

  const resetHarness = () => {
    debugHarness.catalogImpl = async () => ({
      available: true,
      commands: [{ name: 'menu.data', description: '', parameters: [{ name: 'page', type: 'string' }] }],
    });
    debugHarness.shellMounts = 0;
    debugHarness.shellOpens = 0;
    debugHarness.shellCloses = 0;
    debugHarness.lastShell = null;
    layers.menu = false;
    layers.screen = false;
    layers.ring = false;
    layers.title = false;
    layers.developer = false;
    layers.changed = () => {};
  };

  try {
    // 1. Opening Developer Tools over Pause and clicking the background outside the panel keeps Pause suspended.
    resetHarness();
    const openEvents = [];
    const bgCanvas = doc.createElement('div');
    body.append(bgCanvas);
    openLayer('menu', true);
    const dev = mountDeveloperTools(body, {}, 'help', (open) => openEvents.push(open), () => false);

    await dev.toggle();
    assert.equal(dev.isOpen(), true, 'Developer Tools open over Pause');
    assert.deepEqual(openEvents, [true], 'onOpenChange(true) fires once when shell opens');
    assert.equal(layers.developer, true, 'layers.developer becomes true');

    // Simulate Worlds' document pointerdown on noninteractive game background while the shell remains open.
    doc.dispatchEvent(new FakeEvent('pointerdown', { target: bgCanvas }));
    assert.equal(dev.isOpen(), true, 'shell stays open after background click');
    assert.deepEqual(openEvents, [true], 'background click does NOT call onOpenChange(false) / unsuspend Pause');
    assert.equal(layers.developer, true, 'layers.developer stays true while Pause is suspended underneath');

    // Closing Developer Tools actually restores Pause suspension once.
    dev.close();
    assert.equal(dev.isOpen(), false, 'Developer Tools report closed after close()');
    assert.deepEqual(openEvents, [true, false], 'onOpenChange(false) fires once when shell actually closes');
    assert.equal(layers.developer, false, 'layers.developer clears on shell close');
    dev.dispose();

    // 2. Outside click in live gameplay (no modal suspended underneath) releases gameplay focus while keeping shell open.
    resetHarness();
    const liveEvents = [];
    const liveDev = mountDeveloperTools(body, {}, 'help', (open) => liveEvents.push(open), () => false);
    await liveDev.toggle();
    assert.equal(liveDev.isOpen(), true);
    assert.equal(layers.developer, true);

    doc.dispatchEvent(new FakeEvent('pointerdown', { target: bgCanvas }));
    assert.equal(liveDev.isOpen(), true, 'shell stays open after clicking gameplay canvas');
    assert.deepEqual(liveEvents, [true], 'modal suspension stays tied to shell visibility');
    assert.equal(layers.developer, false, 'gameplay regains input focus when no game modal is suspended');

    const panelHost = body.querySelector('.worlds-developer');
    assert.ok(panelHost, 'worlds-developer host exists');
    doc.dispatchEvent(new FakeEvent('pointerdown', { target: panelHost }));
    assert.equal(layers.developer, true, 'clicking back inside the developer panel retakes cursor focus');
    liveDev.dispose();

    // 3. Delayed catalog resolution with a blocking confirmation arriving mid-fetch NEVER mounts, opens, or disturbs focus.
    resetHarness();
    let blocked = false;
    let resolveCatalog;
    let catalogCalls = 0;
    debugHarness.catalogImpl = () => {
      catalogCalls++;
      // Let mountDeveloperMenu's background startup probe return immediately; hold toggle()'s lookup pending.
      if (catalogCalls === 1) return Promise.resolve({ available: false, commands: [] });
      return new Promise((resolve) => { resolveCatalog = resolve; });
    };
    const blockedEvents = [];
    const blockedDev = mountDeveloperTools(body, {}, 'help', (open) => blockedEvents.push(open), () => blocked);
    // Flush startup probe microtask before calling toggle().
    await Promise.resolve();
    const pendingToggle = blockedDev.toggle();
    assert.equal(typeof resolveCatalog, 'function', 'toggle() awaits catalog before mounting shell');

    // A blocking confirmation modal arrives while the catalog lookup is still in flight.
    blocked = true;
    resolveCatalog({
      available: true,
      commands: [{ name: 'menu.data', description: '', parameters: [{ name: 'page', type: 'string' }] }],
    });
    await pendingToggle;

    assert.equal(debugHarness.shellMounts, 0, 'mountDeveloperShell is never called when blocked mid-catalog');
    assert.equal(debugHarness.shellOpens, 0, 'shell.open is never called when blocked mid-catalog');
    assert.deepEqual(blockedEvents, [], 'onOpenChange is never called when blocked mid-catalog');
    assert.equal(layers.developer, false, 'layers.developer never flickers true when blocked mid-catalog');
    assert.equal(blockedDev.isOpen(), false, 'Developer Tools remain closed when blocked mid-catalog');
    blockedDev.dispose();
  } finally {
    globalThis.document = prevDoc;
    globalThis.window = prevWin;
    globalThis.HTMLInputElement = prevInput;
    globalThis.HTMLTextAreaElement = prevTextarea;
  }
});
