/**
 * Mounted behavioral tests for the unified RPG Player Menu (`screens.ts`), focus navigation
 * (`navigation.ts`), C#-owned `slotDropRules` drag/split placement (`drag.ts`), Item Action Bar,
 * confirmed Discard (`confirm.ts`), and two-pane Sled Cargo transfers (`transfer.ts`) (#11784 R11784-4, R11784-5, R11784-7, R11784-16).
 */
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { registerHooks } from 'node:module';
import { homedir } from 'node:os';
import { dirname, join } from 'node:path';
import test from 'node:test';
import { fileURLToPath, pathToFileURL } from 'node:url';

const repoRoot = dirname(dirname(dirname(fileURLToPath(import.meta.url))));
const compiledRoot = join(repoRoot, 'src/ui/generated/source');
const engineVersion = readFileSync(join(repoRoot, 'Directory.Build.props'), 'utf8')
  .match(/<RustyEnginePackageVersion>([^<]+)<\/RustyEnginePackageVersion>/)?.[1]?.trim() ?? '';
const engineBrowserRoot = join(homedir(), '.cache', 'rusty-engine', 'pairs', engineVersion, 'runtime-pack', 'share', 'browser', 'engine');

// Resolve Engine browser packages directly from the pinned Engine pair (and stub live-debug) so compiled UI modules mount natively in Node 24.
registerHooks({
  resolve(specifier, context, nextResolve) {
    if (specifier === '@rusty-engine/screen-navigation') {
      const target = join(engineBrowserRoot, 'screen-navigation', 'index.js');
      if (existsSync(target)) return { url: pathToFileURL(target).href, shortCircuit: true };
    }
    if (specifier === '@rusty-engine/options-menu') {
      const target = join(engineBrowserRoot, 'options-menu', 'index.js');
      if (existsSync(target)) return { url: pathToFileURL(target).href, shortCircuit: true };
    }
    if (specifier === '@rusty-engine/live-debug') {
      return { url: `stub:///${specifier}`, shortCircuit: true };
    }
    return nextResolve(specifier, context);
  },
  load(url, context, nextLoad) {
    if (url === 'stub:///@rusty-engine/live-debug') {
      return {
        format: 'module',
        shortCircuit: true,
        source: 'export function createLiveDebugHttpTransport() { return { execute: async () => ({ succeeded: true, message: "" }), catalog: async () => ({ available: false, commands: [] }) }; } export function mountDeveloperShell() { return { isOpen: false, open: async () => {}, close() {}, dispose() {} }; } export function mountLiveDebugPanel() { return { dispose() {} }; }',
      };
    }
    return nextLoad(url, context);
  },
});

function createDomEnv() {
  const winListeners = new Map();
  const docListeners = new Map();
  let activeElement = null;

  class FakeEvent {
    constructor(type, init = {}) {
      this.type = type;
      this.bubbles = Boolean(init.bubbles);
      this.cancelable = Boolean(init.cancelable);
      this.defaultPrevented = false;
      this.propagationStopped = false;
      this.target = null;
      this.currentTarget = null;
      Object.assign(this, init);
    }
    preventDefault() { if (this.cancelable !== false) this.defaultPrevented = true; }
    stopPropagation() { this.propagationStopped = true; }
    stopImmediatePropagation() { this.propagationStopped = true; }
  }

  class FakeCustomEvent extends FakeEvent {
    constructor(type, init = {}) {
      super(type, init);
      this.detail = init.detail;
    }
  }

  class FakeClassList {
    constructor(el) { this._el = el; this._set = new Set(); }
    _sync() { this._el._className = Array.from(this._set).join(' '); }
    add(...names) { for (const n of names) if (n) this._set.add(n); this._sync(); }
    remove(...names) { for (const n of names) this._set.delete(n); this._sync(); }
    toggle(name, force) {
      const has = this._set.has(name);
      const next = force === undefined ? !has : Boolean(force);
      if (next) this._set.add(name);
      else this._set.delete(name);
      this._sync();
      return next;
    }
    contains(name) { return this._set.has(name); }
    setFromString(str) {
      this._set = new Set(String(str || '').split(/\s+/).filter(Boolean));
      this._sync();
    }
  }

  function matchesSimple(el, selector) {
    return selector.split(',').some((part) => {
      const s = part.trim();
      if (!s) return false;
      if (s.includes(':not(')) {
        const idx = s.indexOf(':not(');
        const end = s.indexOf(')', idx);
        const base = s.slice(0, idx) + s.slice(end + 1);
        const inner = s.slice(idx + 5, end);
        if (matchesSimple(el, inner)) return false;
        return base.trim() ? matchesSimple(el, base.trim()) : true;
      }
      if (s.includes(' ')) return false;
      let rest = s;
      const tagMatch = rest.match(/^[a-zA-Z0-9_-]+/);
      if (tagMatch) {
        if (el.tagName.toLowerCase() !== tagMatch[0].toLowerCase()) return false;
        rest = rest.slice(tagMatch[0].length);
      }
      for (const m of rest.matchAll(/#([a-zA-Z0-9_-]+)/g)) {
        if (el.id !== m[1]) return false;
      }
      for (const m of rest.matchAll(/\.([a-zA-Z0-9_-]+)/g)) {
        if (!el.classList.contains(m[1])) return false;
      }
      for (const m of rest.matchAll(/\[([^\]=]+)(?:="([^"]*)")?\]/g)) {
        const attr = m[1];
        const expected = m[2];
        const actual = el.getAttribute(attr);
        if (actual === null) return false;
        if (expected !== undefined && actual !== expected) return false;
      }
      if (rest.includes(':disabled') && !el.disabled) return false;
      return true;
    });
  }

  class FakeElement {
    constructor(tag, doc) {
      this.tagName = tag.toUpperCase();
      this.ownerDocument = doc;
      this.parentElement = null;
      this.children = [];
      this.attrs = new Map();
      this.listeners = new Map();
      this.dataset = new Proxy({}, {
        get: (_, prop) => {
          const attr = 'data-' + String(prop).replace(/[A-Z]/g, (c) => '-' + c.toLowerCase());
          return this.attrs.has(attr) ? this.attrs.get(attr) : undefined;
        },
        set: (_, prop, val) => {
          const attr = 'data-' + String(prop).replace(/[A-Z]/g, (c) => '-' + c.toLowerCase());
          this.attrs.set(attr, String(val));
          return true;
        },
        deleteProperty: (_, prop) => {
          const attr = 'data-' + String(prop).replace(/[A-Z]/g, (c) => '-' + c.toLowerCase());
          this.attrs.delete(attr);
          return true;
        },
      });
      this.classList = new FakeClassList(this);
      this._className = '';
      this.style = { setProperty() {}, removeProperty() {} };
      this._textContent = '';
      this.hidden = false;
      this.disabled = false;
      this.open = false;
      this.value = '';
      this.type = '';
      this.name = '';
      this.min = '';
      this.max = '';
      this.step = '';
      this.tabIndex = ['button', 'select', 'input', 'textarea', 'a', 'summary'].includes(this.tagName.toLowerCase()) ? 0 : -1;
      this.scrollTop = 0;
      this.scrollHeight = 400;
      this.clientHeight = 400;
    }
    get isConnected() {
      let cur = this;
      while (cur) {
        if (cur === doc.documentElement) return true;
        cur = cur.parentElement;
      }
      return false;
    }
    get className() { return this._className; }
    set className(v) { this.classList.setFromString(v); }
    get textContent() {
      if (this.children.length === 0) return this._textContent;
      return this.children.map((c) => (typeof c === 'string' ? c : c.textContent)).join('');
    }
    set textContent(v) {
      this.children = [];
      this._textContent = String(v ?? '');
    }
    setAttribute(k, v) {
      const val = String(v);
      this.attrs.set(k, val);
      if (k === 'class') this.classList.setFromString(val);
      if (k === 'hidden') this.hidden = true;
      if (k === 'disabled') this.disabled = true;
      if (k === 'tabindex') this.tabIndex = Number(val);
    }
    getAttribute(k) {
      if (k === 'hidden') return this.hidden ? '' : null;
      if (k === 'disabled') return this.disabled ? '' : null;
      if (k === 'tabindex') return this.tabIndex >= 0 ? String(this.tabIndex) : this.attrs.get(k) ?? null;
      return this.attrs.has(k) ? this.attrs.get(k) : null;
    }
    removeAttribute(k) {
      this.attrs.delete(k);
      if (k === 'hidden') this.hidden = false;
      if (k === 'disabled') this.disabled = false;
    }
    append(...items) {
      for (const item of items) {
        if (item == null) continue;
        if (typeof item === 'string') { this.children.push(item); continue; }
        if (item.parentElement) item.remove();
        item.parentElement = this;
        this.children.push(item);
      }
    }
    replaceChildren(...items) {
      for (const c of this.children) if (c && typeof c === 'object') c.parentElement = null;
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
    matches(selector) { return matchesSimple(this, selector); }
    closest(selector) {
      let cur = this;
      while (cur) {
        if (cur.matches && cur.matches(selector)) return cur;
        cur = cur.parentElement;
      }
      return null;
    }
    querySelectorAll(selector) {
      const out = [];
      const walk = (node) => {
        for (const c of node.children) {
          if (!c || typeof c !== 'object') continue;
          if (c.matches(selector)) out.push(c);
          walk(c);
        }
      };
      walk(this);
      return out;
    }
    querySelector(selector) { return this.querySelectorAll(selector)[0] ?? null; }
    getBoundingClientRect() { return { left: 0, top: 0, width: 0, height: 0, right: 0, bottom: 0 }; }
    getClientRects() { return this.hidden ? [] : [this.getBoundingClientRect()]; }
    showModal() { this.open = true; }
    close() {
      if (!this.open) return;
      this.open = false;
      this.dispatchEvent(new FakeEvent('close', { bubbles: false }));
    }
    focus() {
      activeElement = this;
      this.dispatchEvent(new FakeEvent('focus', { bubbles: false }));
      this.dispatchEvent(new FakeEvent('focusin', { bubbles: true }));
    }
    blur() { if (activeElement === this) activeElement = null; }
    addEventListener(type, fn, capture = false) {
      const key = `${type}:${Boolean(capture)}`;
      const list = this.listeners.get(key) ?? [];
      list.push(fn);
      this.listeners.set(key, list);
    }
    removeEventListener(type, fn, capture = false) {
      const key = `${type}:${Boolean(capture)}`;
      const list = this.listeners.get(key);
      if (!list) return;
      const idx = list.indexOf(fn);
      if (idx >= 0) list.splice(idx, 1);
    }
    dispatchEvent(event) {
      event.target = this;
      const path = [];
      for (let cur = this; cur; cur = cur.parentElement) path.push(cur);
      const run = (target, capture) => {
        const key = `${event.type}:${capture}`;
        const map = target === win ? winListeners : target === doc ? docListeners : target.listeners;
        for (const fn of [...(map.get(key) ?? [])]) {
          if (event.propagationStopped) break;
          event.currentTarget = target;
          fn(event);
        }
      };
      run(win, true);
      run(doc, true);
      for (let i = path.length - 1; i >= 0; i--) {
        if (event.propagationStopped) break;
        run(path[i], true);
      }
      for (let i = 0; i < path.length; i++) {
        if (event.propagationStopped) break;
        run(path[i], false);
        if (!event.bubbles) break;
      }
      if (event.bubbles && !event.propagationStopped) {
        run(doc, false);
        run(win, false);
      }
      return !event.defaultPrevented;
    }
    click() {
      if (this.disabled) return;
      this.dispatchEvent(new FakeEvent('click', { bubbles: true, cancelable: true }));
    }
  }

  class FakeHTMLButtonElement extends FakeElement {}
  class FakeHTMLInputElement extends FakeElement {}
  class FakeHTMLSelectElement extends FakeElement { constructor(tag, doc) { super(tag, doc); this.options = []; this.selectedIndex = 0; } }

  const FakeMutationObserver = class { observe() {} disconnect() {} };
  const fakeGetComputedStyle = () => ({ fontSize: '16px', visibility: 'visible', overflowY: 'visible' });

  const win = {
    Event: FakeEvent,
    CustomEvent: FakeCustomEvent,
    Element: FakeElement,
    HTMLElement: FakeElement,
    MutationObserver: FakeMutationObserver,
    setTimeout: (fn, ms) => globalThis.setTimeout(fn, ms),
    clearTimeout: (id) => globalThis.clearTimeout(id),
    getComputedStyle: fakeGetComputedStyle,
    addEventListener(type, fn, capture = false) {
      const key = `${type}:${Boolean(capture)}`;
      const list = winListeners.get(key) ?? [];
      list.push(fn);
      winListeners.set(key, list);
    },
    removeEventListener(type, fn, capture = false) {
      const key = `${type}:${Boolean(capture)}`;
      const list = winListeners.get(key);
      if (!list) return;
      const idx = list.indexOf(fn);
      if (idx >= 0) list.splice(idx, 1);
    },
  };

  const doc = {
    defaultView: win,
    get activeElement() { return activeElement; },
    createElement(tag) {
      const lower = tag.toLowerCase();
      if (lower === 'button') return new FakeHTMLButtonElement(tag, doc);
      if (lower === 'input') return new FakeHTMLInputElement(tag, doc);
      if (lower === 'select') return new FakeHTMLSelectElement(tag, doc);
      return new FakeElement(tag, doc);
    },
    createElementNS(_ns, tag) { return new FakeElement(tag, doc); },
    addEventListener(type, fn, capture = false) {
      const key = `${type}:${Boolean(capture)}`;
      const list = docListeners.get(key) ?? [];
      list.push(fn);
      docListeners.set(key, list);
    },
    removeEventListener(type, fn, capture = false) {
      const key = `${type}:${Boolean(capture)}`;
      const list = docListeners.get(key);
      if (!list) return;
      const idx = list.indexOf(fn);
      if (idx >= 0) list.splice(idx, 1);
    },
    dispatchEvent(event) {
      const target = activeElement ?? doc.documentElement;
      return target.dispatchEvent(event);
    },
  };
  doc.documentElement = new FakeElement('html', doc);
  const shell = doc.createElement('div');
  shell.className = 'wy-hud';
  doc.documentElement.append(shell);

  return {
    win, doc, shell, FakeEvent, FakeCustomEvent,
    globals: {
      window: win,
      document: doc,
      Element: FakeElement,
      HTMLElement: FakeElement,
      HTMLButtonElement: FakeHTMLButtonElement,
      HTMLInputElement: FakeHTMLInputElement,
      HTMLSelectElement: FakeHTMLSelectElement,
      Event: FakeEvent,
      CustomEvent: FakeCustomEvent,
      MutationObserver: FakeMutationObserver,
      getComputedStyle: fakeGetComputedStyle,
    },
  };
}

function withGlobals(overrides, fn) {
  const saved = new Map();
  for (const [k, v] of Object.entries(overrides)) {
    saved.set(k, Object.getOwnPropertyDescriptor(globalThis, k));
    Object.defineProperty(globalThis, k, { value: v, configurable: true, writable: true });
  }
  return Promise.resolve().then(fn).finally(() => {
    for (const [k, desc] of saved.entries()) {
      if (desc === undefined) delete globalThis[k];
      else Object.defineProperty(globalThis, k, desc);
    }
  });
}

function createFakePorts(initialValue) {
  let sequence = 1;
  let update = 1;
  let current = { sequence: String(sequence), update: String(update), stream: 'craftsurvive.game', contract: 'craftsurvive.game.v1', value: initialValue };
  const projSubs = new Set();
  const inputSubs = new Set();
  const claims = [];
  return {
    claims,
    projection: {
      current: () => current,
      subscribe: (fn) => { projSubs.add(fn); return () => projSubs.delete(fn); },
      shown: async () => {},
    },
    pushProjection(nextValue) {
      sequence++;
      update++;
      current = { sequence: String(sequence), update: String(update), stream: 'craftsurvive.game', contract: 'craftsurvive.game.v1', value: nextValue };
      for (const fn of projSubs) fn(current);
    },
    input: {
      subscribe: (fn) => { inputSubs.add(fn); return () => inputSubs.delete(fn); },
    },
    emitControllerButton(button, edge = 'pressed') {
      for (const fn of inputSubs) fn({ fact: { kind: 'controller-button', button, edge } });
    },
    intents: {
      claim(intent, payload) { claims.push({ intent, data: payload.data }); },
    },
  };
}

test('Mounted unified Player Menu drives Pause/System tab cycle, C# slotDropRules split/move, Action Bar, and Sled partial transfer (#11784 R11784-4, R11784-5, R11784-7, R11784-16)', async (t) => {
  const screensPath = join(compiledRoot, 'screens.js');
  const navPath = join(compiledRoot, 'navigation.js');
  const confirmPath = join(compiledRoot, 'confirm.js');
  if (!existsSync(screensPath) || !existsSync(navPath) || !existsSync(confirmPath)) {
    t.skip('Run UI build before running mounted Player Menu tests');
    return;
  }

  const env = createDomEnv();
  await withGlobals(env.globals, async () => {
    const { mountScreens } = await import(screensPath);
    const { mountNavigation } = await import(navPath);
    const { mountConfirm } = await import(confirmPath);

    const baseState = {
      menuPaused: 0,
      menuQuit: 1,
      menuTitle: 0,
      worldMapOpen: 0,
      hotbarSlots: 9,
      packSlots: 27,
      hotbarSelected: 0,
      packLoad: 9,
      packLimit: 120,
      packItems: '0|torch|Torch|4|light;1|ration|Ration|2|food;9|bandage|Bandage|3|healing;10|coat|Oilskin Greatcoat|1|equipment',
      hotbarEntries: [
        { slot: 0, kind: 'item', id: 'torch', label: 'Torch', count: 4, use: 'light', usable: true },
        { slot: 1, kind: 'item', id: 'ration', label: 'Ration', count: 2, use: 'food', usable: true },
        { slot: 2, kind: 'formula', id: 'composed', label: 'Composed', count: 0, use: 'formula', usable: true },
      ],
      slotDropRules: {
        '0': { move: [1, 2, 3, 4], split: [2, 3, 4], equipSlot: '' },
        '1': { move: [0, 2, 3, 4], split: [2, 3, 4], equipSlot: '' },
        '9': { move: [0, 1, 2, 3], split: [2, 3], equipSlot: '' },
        '10': { move: [0, 1, 2, 3, 11], split: [], equipSlot: 'body' },
      },
      equipment: [
        { slotId: 'head', label: 'Head', equipped: false, itemId: '', itemName: '', armour: 0, guardBonus: 0, warmth: 0, waterproof: 0, weaponId: '', summary: '', unequipTargets: [] },
        { slotId: 'body', label: 'Body', equipped: false, itemId: '', itemName: '', armour: 0, guardBonus: 0, warmth: 0, waterproof: 0, weaponId: '', summary: '', unequipTargets: [] },
        { slotId: 'hands', label: 'Hands', equipped: false, itemId: '', itemName: '', armour: 0, guardBonus: 0, warmth: 0, waterproof: 0, weaponId: '', summary: '', unequipTargets: [] },
        { slotId: 'feet', label: 'Feet', equipped: false, itemId: '', itemName: '', armour: 0, guardBonus: 0, warmth: 0, waterproof: 0, weaponId: '', summary: '', unequipTargets: [] },
        { slotId: 'main-hand', label: 'Main hand', equipped: true, itemId: 'blade', itemName: 'Frontier Blade', armour: 0, guardBonus: 0, warmth: 0, waterproof: 0, weaponId: 'blade', summary: 'Balanced cutting steel.', unequipTargets: [2, 3, 11] },
        { slotId: 'off-hand', label: 'Off hand', equipped: false, itemId: '', itemName: '', armour: 0, guardBonus: 0, warmth: 0, waterproof: 0, weaponId: '', summary: '', unequipTargets: [] },
      ],
      equipmentSummary: { armour: 6, guardBonus: 2, warmth: 25, waterproof: 30, weapon: 'Frontier Blade' },
      sledNear: 1,
      sledLoad: 4,
      sledLimit: 40,
      sledCargo: 'torch|Torch|4',
      sledNotice: '',
      sledNoticeSeq: 0,
    };

    const ports = createFakePorts(baseState);
    let nav;
    const confirm = mountConfirm(env.shell, () => nav?.refresh());
    const screens = mountScreens(env.shell, ports.intents, ports.projection, {
      confirm,
      onStateChange: () => nav?.refresh(),
    });
    nav = mountNavigation(env.shell, {
      input: ports.input,
      ui: {
        active: () => true,
        interactionMode: () => 'interface',
        setInteractionMode() {},
        focusGameplay() {},
      },
    }, {
      onPlayEscape: () => screens.pause(),
    });
    nav.register({ name: 'confirm', root: confirm.dialog, layer: 100, isOpen: confirm.open, back: confirm.cancel });
    nav.register({
      name: 'screens',
      root: screens.dialog,
      layer: 90,
      isOpen: screens.isOpen,
      back: screens.close,
      panel: screens.stepTab,
      page: screens.pageScroll,
      pageHint: screens.pageHint,
    });

    try {
      // 1. Unified Pause & Tab Cycle (R11784-4, R11784-16): menuPaused=1 opens the SAME dialog on System (narrow)
      ports.pushProjection({ ...baseState, menuPaused: 1 });
      assert.equal(screens.isOpen(), true, 'menuPaused=1 opens unified Player Menu dialog');
      assert.equal(screens.dialog.dataset.size, 'narrow', 'System main menu uses narrow size');
      assert.equal(screens.dialog.querySelector('#wy-screen-title').textContent, 'Paused');

      // Step forward with controller RB (button-5): System -> Pack & Gear (wide) -> Character (wide) -> Fieldcraft (wide) -> Journal & Map (full) -> System (narrow)
      ports.emitControllerButton('button-5');
      assert.equal(screens.dialog.dataset.size, 'wide', 'Pack & Gear uses wide size');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="pack"]').getAttribute('aria-selected'), 'true');

      // While STILL paused (menuPaused=1), Pack actions (e.g. Assign Hotbar) stay interactive and emit C# move intents (#11784 R11784-22)
      screens.dialog.querySelector('[data-slot="9"]').click();
      const pausedAssignBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Assign Hotbar');
      assert.ok(pausedAssignBtn, 'Assign Hotbar is available while paused');
      pausedAssignBtn.click();
      const pausedMove = ports.claims.find((c) => c.data.action === 'move');
      assert.deepEqual(pausedMove?.data, { action: 'move', from: 9, to: 3, item: 'bandage' }, 'Assign Hotbar emits move intent naming item while paused');
      ports.claims.length = 0;

      // Bound non-item hotbar slots (formula/action/technique) disable Activate while paused so world actions stay gated (#11784 R11784-23)
      screens.dialog.querySelector('[data-slot="2"]').click();
      const pausedActivateBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Activate');
      assert.ok(pausedActivateBtn, 'Activate button renders for bound formula slot');
      assert.equal(pausedActivateBtn.disabled, true, 'Activate is disabled while paused');
      assert.match(pausedActivateBtn.dataset.tooltip ?? '', /Resume play/i, 'Disabled Activate explains why');

      ports.emitControllerButton('button-5');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="character"]').getAttribute('aria-selected'), 'true');
      ports.emitControllerButton('button-5');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="fieldcraft"]').getAttribute('aria-selected'), 'true');
      ports.emitControllerButton('button-5');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="journal"]').getAttribute('aria-selected'), 'true');
      assert.equal(screens.dialog.dataset.size, 'full', 'Journal & Map uses full-screen size');
      assert.equal(env.shell.classList.contains('is-fullscreen-dialog'), true, 'Full-screen Journal & Map marks host to hide overlapping play HUD');

      // Keyboard BracketRight steps back to System (narrow)
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'BracketRight', bubbles: true, cancelable: true }));
      assert.equal(screens.dialog.querySelector('[data-screen-tab="system"]').getAttribute('aria-selected'), 'true');
      assert.equal(screens.dialog.dataset.size, 'narrow');
      assert.equal(env.shell.classList.contains('is-fullscreen-dialog'), false, 'Leaving full-screen tab clears fullscreen HUD mask');

      // R12826-1: While paused with a pack deed actively passing time (menuPassing=1), pressing Escape or Start
      // stops time passing (stopOnly: true) and keeps the Pack dialog OPEN; once menuPassing=0, a second press closes & resumes!
      screens.open('pack');
      ports.pushProjection({ ...baseState, menuPaused: 1, menuPassing: 1 });
      ports.claims.length = 0;
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { key: 'Escape', code: 'Escape', bubbles: true, cancelable: true }));
      assert.equal(screens.isOpen(), true, 'first Escape while menuPassing=1 keeps paused Pack dialog open (R12826-1)');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="pack"]').getAttribute('aria-selected'), 'true', 'Pack tab stays active while frozen');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'menu-resume', stopOnly: true }, 'first Escape while passing emits stopOnly menu-resume claim (R12826-1)');

      // Start (button-9 / screens.close() from main.ts) while menuPassing=1 also freezes without closing
      ports.claims.length = 0;
      screens.close();
      assert.equal(screens.isOpen(), true, 'Start while menuPassing=1 keeps paused Pack dialog open (R12826-1)');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'menu-resume', stopOnly: true }, 'Start while passing emits stopOnly menu-resume claim (R12826-1)');

      // Product publishes menuPassing=0 (frozen in pause) -> Pack stays open, and next Back/Escape closes and resumes!
      ports.pushProjection({ ...baseState, menuPaused: 1, menuPassing: 0 });
      assert.equal(screens.isOpen(), true, 'Pack stays open after PlayTime.Stop publishes menuPassing=0');
      ports.claims.length = 0;

      // Controller Back (button-1) closes unified dialog and claims plain menu-resume
      ports.emitControllerButton('button-1');
      assert.equal(screens.isOpen(), false, 'controller B closes unified dialog once menuPassing=0');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'menu-resume' }, 'closing paused Player Menu once stopped claims plain menu-resume');
      ports.pushProjection({ ...baseState, menuPaused: 0, menuPassing: 0 });
      ports.claims.length = 0;

      // 2. Pack Split-half driven by C# slotDropRules (R11784-5): invalid drop refused without ending placement; valid drop emits move
      screens.open('pack');
      const slotBtn = (idx) => screens.dialog.querySelector(`[data-slot="${idx}"]`);
      // Once unpaused (menuPaused=0), bound formula slot Activate is enabled and claims use (#11784 R11784-23)
      slotBtn(2).click();
      const unpausedActivateBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Activate');
      assert.equal(unpausedActivateBtn?.disabled, false, 'Activate is enabled when unpaused');
      unpausedActivateBtn.click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'use', slot: 2 }, 'Unpaused Activate emits itemless slot use');
      slotBtn(0).click();
      ports.claims.length = 0;
      const splitBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent.includes('Split half'));
      assert.ok(splitBtn, 'Split half action is shown for multi-count Torch stack');
      splitBtn.click();

      assert.equal(slotBtn(0).classList.contains('is-drop-invalid'), true, 'source slot 0 is invalid');
      assert.equal(slotBtn(1).classList.contains('is-drop-invalid'), true, 'different-item slot 1 is invalid per C# slotDropRules.split');
      assert.equal(slotBtn(2).classList.contains('is-drop-valid'), true, 'empty slot 2 is valid per C# slotDropRules.split');

      // Clicking invalid slot 1 must NOT send a move intent and must keep placement active
      slotBtn(1).click();
      assert.equal(ports.claims.length, 0, 'refused split target emits no move intent');
      assert.equal(slotBtn(2).classList.contains('is-drop-valid'), true, 'placement stays active after invalid target');

      // Clicking valid slot 2 completes the split move with exact count=2 and expected item id
      slotBtn(2).click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'move', from: 0, to: 2, count: 2, item: 'torch' });
      ports.claims.length = 0;

      // 3. Action Bar: Assign Hotbar skips occupied slots 0/1 and formula-bound slot 2 -> picks slot 3
      slotBtn(9).click();
      const assignBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Assign Hotbar');
      assert.ok(assignBtn, 'Assign Hotbar action appears for pack slot 9');
      assignBtn.click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'move', from: 9, to: 3, item: 'bandage' });
      ports.claims.length = 0;

      // Equipment sockets, C# slotDropRules.equipSlot pick-up-and-place, Action Bar Equip & Unequip (#11804)
      const bodySocket = () => screens.dialog.querySelector('[data-equip-slot="body"]');
      const headSocket = () => screens.dialog.querySelector('[data-equip-slot="head"]');
      const mainHandSocket = () => screens.dialog.querySelector('[data-equip-slot="main-hand"]');
      assert.equal(mainHandSocket().dataset.itemId, 'blade', 'Main hand socket renders equipped Frontier Blade');
      assert.equal(bodySocket().dataset.itemId, undefined, 'Body socket starts empty');

      // Select wearable Oilskin Greatcoat (slot 10) -> Action Bar Equip emits equip intent
      slotBtn(10).click();
      const equipBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Equip');
      assert.ok(equipBtn, 'Equip button appears for wearable Oilskin Greatcoat');
      equipBtn.click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'equip', slot: 10 });
      ports.claims.length = 0;

      // Pick-up-and-place coat -> ONLY body socket is valid per C# slotDropRules.equipSlot; dropping sends target:'body'
      slotBtn(10).click();
      const moveCoatBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Move');
      moveCoatBtn.click();
      assert.equal(bodySocket().classList.contains('is-drop-valid'), true, 'Body socket is valid drop target for Oilskin Greatcoat');
      assert.equal(headSocket().classList.contains('is-drop-invalid'), true, 'Head socket is invalid drop target for Oilskin Greatcoat');
      bodySocket().click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'equip', slot: 10, target: 'body' });
      ports.claims.length = 0;

      // Click occupied Main hand socket -> Action Bar shows Unequip & Move to slot
      mainHandSocket().click();
      const unequipBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Unequip');
      assert.ok(unequipBtn, 'Unequip button appears when selecting occupied Main hand socket');
      unequipBtn.click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'unequip', equipSlot: 'main-hand' });
      ports.claims.length = 0;

      // Pick-up-and-place from Main hand socket to empty pack slot 11 -> sends targeted unequip
      mainHandSocket().click();
      const moveOutBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Move to slot');
      assert.ok(moveOutBtn, 'Move to slot button appears for equipped gear');
      moveOutBtn.click();
      assert.equal(slotBtn(11).classList.contains('is-drop-valid'), true, 'Empty pack slot 11 in C# unequipTargets accepts unequipped gear');
      assert.equal(slotBtn(9).classList.contains('is-drop-invalid'), true, 'Incompatible occupied slot 9 refuses unequipped Main hand');
      slotBtn(11).click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'unequip', equipSlot: 'main-hand', slot: 11 });
      ports.claims.length = 0;

      // At carry limit (C# projects unequipTargets: []), empty pack slots are NOT highlighted as valid (#11804 R11804-1)
      ports.pushProjection({
        ...baseState,
        packLoad: 120,
        equipment: baseState.equipment.map((e) => e.slotId === 'main-hand' ? { ...e, unequipTargets: [] } : e),
      });
      mainHandSocket().click();
      screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Move to slot').click();
      assert.equal(slotBtn(11).classList.contains('is-drop-valid'), false, 'Empty pack slot 11 is NOT marked valid when C# unequipTargets is empty at carry limit');
      assert.equal(slotBtn(11).classList.contains('is-drop-invalid'), true, 'Empty pack slot 11 is marked invalid at carry limit');
      screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Cancel move').click();
      ports.pushProjection(baseState);
      ports.claims.length = 0;

      // Action Bar: Drop lays items into a ground bag without permanent-discard confirmation while naming expected item (#12779, #13108)
      slotBtn(9).click();
      const dropOneBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Drop 1');
      assert.ok(dropOneBtn, 'Drop 1 button is present for stack > 1 (#13108)');
      dropOneBtn.click();
      assert.equal(confirm.open(), false, 'Drop does not open a permanent-discard confirmation modal (#13108)');
      assert.deepEqual(
        ports.claims.at(-1)?.data,
        { action: 'drop', slot: 9, count: 1, item: 'bandage' },
        'Drop 1 sends the expected item id so stale-slot drops refuse cleanly (#12779)',
      );
      ports.claims.length = 0;

      const dropBtn = screens.dialog.querySelectorAll('button').find((b) => b.textContent.startsWith('Drop all'));
      assert.ok(dropBtn, 'Drop all button is present for stack > 1 (#13108)');
      dropBtn.click();
      assert.equal(confirm.open(), false, 'Drop all does not open a permanent-discard confirmation modal (#13108)');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'drop', slot: 9, count: 3, item: 'bandage' });
      ports.claims.length = 0;
      ports.pushProjection(baseState);

      // Stale move protection (#12779): picking up Bandage in slot 9, mutating slot 9 to Ration in flight,
      // and placing onto slot 3 still names the originally held item id ('bandage') so C# refuses it cleanly.
      slotBtn(9).click();
      screens.dialog.querySelectorAll('button').find((b) => b.textContent === 'Move').click();
      ports.pushProjection({
        ...baseState,
        packItems: '0|torch|Torch|4|light;1|ration|Ration|2|food;9|ration|Ration|5|food;10|coat|Oilskin Greatcoat|1|equipment',
      });
      slotBtn(3).click();
      assert.deepEqual(
        ports.claims.at(-1)?.data,
        { action: 'move', from: 9, to: 3, item: 'bandage' },
        'completing move after slot mutation sends the originally picked-up item id (#12779)',
      );
      ports.claims.length = 0;
      ports.pushProjection(baseState);

      // 4. Two-pane Sled Cargo partial transfer + refusal quantity persistence
      const sledTab = screens.dialog.querySelectorAll('button').find((b) => b.textContent.startsWith('Sled Cargo'));
      assert.ok(sledTab, 'Sled Cargo sub-view tab is present when near sled');
      sledTab.click();
      const takeSteppers = screens.dialog.querySelectorAll('[data-stepper="down"]');
      assert.ok(takeSteppers.length > 0, 'Sled Cargo renders quantity steppers');
      // Step Torch count on Sled down from 4 -> 1 and click Take
      takeSteppers[0].click(); takeSteppers[0].click(); takeSteppers[0].click();
      screens.dialog.querySelector('[data-sled-op="take"]').click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'sled', op: 'take', item: 'torch', count: 1 });

      // Refusal redraw preserves chosen count 1
      ports.claims.length = 0;
      ports.pushProjection({ ...baseState, sledNotice: 'The pack is full.', sledNoticeSeq: 2 });
      screens.dialog.querySelector('[data-sled-op="take"]').click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'sled', op: 'take', item: 'torch', count: 1 });
    } finally {
      nav.dispose();
      screens.dispose();
      confirm.dispose();
    }
  });
});

test('Rebinding Radial & screen shortcuts, dynamic Controls Help, and shared Engine screen navigation across Title/Screens/Town (#12646 R12646-2..R12646-5)', async (t) => {
  const bindingsPath = join(compiledRoot, 'bindings.js');
  const radialPath = join(compiledRoot, 'command-radial.js');
  const screensPath = join(compiledRoot, 'screens.js');
  const navPath = join(compiledRoot, 'navigation.js');
  const mainPath = join(compiledRoot, 'main.js');
  if (!existsSync(bindingsPath) || !existsSync(radialPath) || !existsSync(mainPath)) {
    t.skip('Run UI build before running live-bindings tests');
    return;
  }

  const env = createDomEnv();
  await withGlobals(env.globals, async () => {
    const { createLiveBindings, RADIAL_ACTIONS } = await import(bindingsPath);
    const { mountCommandRadial } = await import(radialPath);
    const { mountScreens } = await import(screensPath);
    const { mountNavigation } = await import(navPath);
    const { buildControlsHelp } = await import(mainPath);

    let catalogue = {
      stored: true,
      presets: null,
      options: [
        { id: 'sticksSwapped', label: 'Swap sticks', description: '', tab: 'controls', group: 'Controller', kind: 'toggle', value: false, gameDefault: false, chosen: false },
      ],
      actions: [
        { id: 'radial', label: 'Command radial', group: 'Menus', now: { keys: [{ control: 'key-b', label: 'B' }, null], button: { control: 'button-2', label: 'X' } }, gameDefault: { keys: [{ control: 'key-x', label: 'X' }, { control: 'mouse-middle', label: 'Middle-Click' }], button: { control: 'button-3', label: 'Y' } }, chosen: true, missing: false, fixed: null, switched: null },
        { id: 'radial-select', label: 'Command radial (Select)', group: 'Menus', now: { keys: [null, null], button: null }, gameDefault: { keys: [null, null], button: { control: 'button-8', label: 'Select' } }, chosen: true, missing: true, fixed: null, switched: null },
        { id: 'pack', label: 'Pack & Gear', group: 'Menus', now: { keys: [null, null], button: null }, gameDefault: { keys: [{ control: 'key-i', label: 'I' }, null], button: null }, chosen: true, missing: true, fixed: null, switched: null },
        { id: 'character', label: 'Character & Status', group: 'Menus', now: { keys: [{ control: 'key-p', label: 'P' }, null], button: null }, gameDefault: { keys: [{ control: 'key-u', label: 'U' }, null], button: null }, chosen: true, missing: false, fixed: null, switched: null },
        { id: 'fieldcraft', label: 'Fieldcraft', group: 'Menus', now: { keys: [{ control: 'key-k', label: 'K' }, null], button: null }, gameDefault: { keys: [{ control: 'key-k', label: 'K' }, null], button: null }, chosen: false, missing: false, fixed: null, switched: null },
        { id: 'journal', label: 'Journal & Map', group: 'Menus', now: { keys: [{ control: 'key-m', label: 'M' }, null], button: null }, gameDefault: { keys: [{ control: 'key-m', label: 'M' }, null], button: null }, chosen: false, missing: false, fixed: null, switched: null },
        { id: 'use', label: 'Use', group: 'World', now: { keys: [{ control: 'key-i', label: 'I' }, null], button: { control: 'button-2', label: 'X' } }, gameDefault: { keys: [{ control: 'key-e', label: 'E' }, null], button: { control: 'button-2', label: 'X' } }, chosen: true, missing: false, fixed: null, switched: null },
        { id: 'jump', label: 'Jump', group: 'Movement', now: { keys: [{ control: 'space', label: 'Space' }, null], button: { control: 'button-4', label: 'LB' } }, gameDefault: { keys: [{ control: 'space', label: 'Space' }, null], button: { control: 'button-0', label: 'A' } }, chosen: true, missing: false, fixed: null, switched: null },
        { id: 'crouch', label: 'Crouch / Dive', group: 'Movement', now: { keys: [{ control: 'control-left', label: 'Left Ctrl' }, null], button: { control: 'button-5', label: 'RB' } }, gameDefault: { keys: [{ control: 'control-left', label: 'Left Ctrl' }, null], button: { control: 'button-1', label: 'B' } }, chosen: true, missing: false, fixed: null, switched: null },
        { id: 'hotbar-1', label: 'Hotbar 1', group: 'Hotbar', now: { keys: [{ control: 'f1', label: 'F1' }, null], button: null }, gameDefault: { keys: [{ control: 'digit-1', label: '1' }, null], button: null }, chosen: true, missing: false, fixed: null, switched: null },
        ...[2, 3, 4, 5, 6, 7, 8, 9].map((n) => ({ id: `hotbar-${n}`, label: `Hotbar ${n}`, group: 'Hotbar', now: { keys: [{ control: `digit-${n}`, label: String(n) }, null], button: null }, gameDefault: { keys: [{ control: `digit-${n}`, label: String(n) }, null], button: null }, chosen: false, missing: false, fixed: null, switched: null })),
      ],
    };

    const fakePageOptions = {
      catalogue: () => catalogue,
      value: (id) => catalogue.options.find((o) => o.id === id)?.value,
      label: (id, dev = 'keys') => {
        const entry = catalogue.actions.find((a) => a.id === id)?.now;
        return (dev === 'controller' ? entry?.button : entry?.keys.find((k) => k !== null))?.label ?? '';
      },
    };
    const liveBindings = createLiveBindings(fakePageOptions);
    const ports = createFakePorts({ menuPaused: 0, menuTitle: 0, worldMapOpen: 0, hotbarSlots: 9, packSlots: 27, hotbarSelected: 0, packItems: '' });

    let packOpened = 0;
    const screens = mountScreens(env.shell, ports.intents, ports.projection, { bindings: liveBindings });
    const radial = mountCommandRadial(env.shell, ports.intents, ports.projection, {
      openPack: () => { packOpened++; },
      openCharacter: () => {},
      openFieldcraft: () => {},
      openJournal: () => {},
      openWorldMap: () => {},
      openMenu: () => {},
      openCastingRing: () => {},
      isWorldMapOpen: () => false,
      bindings: liveBindings,
    });
    const fakeUi = { active: () => true, interactionMode: () => 'interface', setInteractionMode() {}, focusGameplay() {} };
    const nav = mountNavigation(env.shell, { input: ports.input, ui: fakeUi }, {
      captureButton: (btn) => liveBindings.matchesButton(RADIAL_ACTIONS, btn) && radial.isOpen() ? radial.consumeToggleButton() : false,
      onButton: (btn) => {
        if (liveBindings.matchesButton(RADIAL_ACTIONS, btn) && !screens.isOpen()) {
          radial.open('button');
          return;
        }
        screens.handleShortcutButton(btn);
      },
      onButtonRelease: (btn) => { if (liveBindings.matchesButton(RADIAL_ACTIONS, btn) && radial.isOpen()) radial.releaseToggleButton(); },
    });

    const titleRoot = env.doc.createElement('section');
    const townRoot = env.doc.createElement('section');
    env.shell.append(titleRoot, townRoot);
    let titleOpen = true;
    const unregTitle = nav.register({ name: 'title', root: titleRoot, layer: 55, isOpen: () => titleOpen });
    const unregScreens = nav.register({ name: 'screens', root: screens.dialog, layer: 90, isOpen: screens.isOpen, back: screens.close, panel: screens.stepTab });
    const unregTown = nav.register({ name: 'town', root: townRoot, layer: 50, isOpen: () => false });
    const unregRadial = nav.register({ name: 'command-radial', root: radial.dialog, layer: 85, isOpen: radial.isOpen, back: radial.back, showHints: false });

    try {
      // R12646-2: Title, Screens, Town, and Radial all live on the shared @rusty-engine/screen-navigation owner!
      assert.equal(titleRoot.dataset.rustyScreen, 'title', 'Title registers on @rusty-engine/screen-navigation');
      assert.equal(screens.dialog.dataset.rustyScreen, 'screens', 'Player Menu registers on @rusty-engine/screen-navigation');
      assert.equal(townRoot.dataset.rustyScreen, 'town', 'Town registers on @rusty-engine/screen-navigation');
      assert.equal(nav.engine.top()?.name, 'title', 'Engine navigation reports Title as topmost when open');
      titleOpen = false;
      nav.refresh();
      assert.equal(nav.engine.top(), null, 'Engine navigation reports null in gameplay');

      // R12646-5: Rebound Radial (X -> B, middle-click unbound, button-3 -> button-2) ignores old controls and opens/hold-releases on new controls!
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'KeyX', bubbles: true, cancelable: true }));
      assert.equal(radial.isOpen(), false, 'Old KeyX must NOT open Command Radial after rebinding to KeyB');
      env.doc.dispatchEvent(new env.FakeEvent('pointerdown', { button: 1, bubbles: true, cancelable: true }));
      assert.equal(radial.isOpen(), false, 'Unbound middle-click must NOT open Command Radial');
      ports.emitControllerButton('button-3', 'pressed');
      assert.equal(radial.isOpen(), false, 'Old button-3 must NOT open Command Radial after rebinding to button-2');

      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'KeyB', bubbles: true, cancelable: true }));
      assert.equal(radial.isOpen(), true, 'Rebound KeyB opens Command Radial');
      // Steer via Engine DIRECTION_EVENT ('rusty-direction') and release KeyB -> executes Pack command!
      radial.dialog.querySelector('[data-command="pack"]').focus();
      radial.dialog.dispatchEvent(new env.FakeCustomEvent('rusty-direction', { detail: 'right', bubbles: true, cancelable: true }));
      env.doc.dispatchEvent(new env.FakeEvent('keyup', { code: 'KeyB', bubbles: true, cancelable: true }));
      assert.equal(radial.isOpen(), false, 'Releasing rebound KeyB after steering closes Command Radial');
      assert.equal(packOpened, 1, 'Hold-steer-release on rebound KeyB executes the steered command');

      // Rebound controller button-2 opens and closes Command Radial cleanly.
      ports.emitControllerButton('button-2', 'pressed');
      assert.equal(radial.isOpen(), true, 'Rebound controller button-2 opens Command Radial');
      ports.emitControllerButton('button-2', 'released');
      ports.emitControllerButton('button-2', 'pressed');
      assert.equal(radial.isOpen(), false, 'Second press of rebound button-2 toggles Command Radial closed');

      // R12646-4: Pack unbound (Use took KeyI) -> KeyI does NOT open Pack; Character rebound to KeyP -> KeyU ignored, KeyP opens Character!
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'KeyI', bubbles: true, cancelable: true }));
      assert.equal(screens.isOpen(), false, 'KeyI must NOT open Pack once Use takes KeyI');
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'KeyU', bubbles: true, cancelable: true }));
      assert.equal(screens.isOpen(), false, 'Old KeyU must NOT open Character after rebinding to KeyP');
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'KeyP', bubbles: true, cancelable: true }));
      assert.equal(screens.isOpen(), true, 'Rebound KeyP opens Character screen');
      screens.close();

      // R12646-7: Mouse button, controller button, and C# screenOpenSequence open/toggle Pack/Journal; remapping & clearing obey live bindings!
      catalogue = {
        ...catalogue,
        actions: catalogue.actions.map((a) => a.id === 'pack'
          ? { ...a, now: { keys: [{ control: 'mouse-back', label: 'Mouse back' }, null], button: { control: 'button-11', label: 'Right stick click' } } }
          : a.id === 'journal'
            ? { ...a, now: { keys: [{ control: 'key-m', label: 'M' }, null], button: { control: 'button-8', label: 'View' } } }
            : a),
      };
      // Mouse back (button 3) opens and toggles Pack.
      env.doc.dispatchEvent(new env.FakeEvent('pointerdown', { button: 3, bubbles: true, cancelable: true }));
      assert.equal(screens.isOpen(), true, 'Assigned mouse-back opens Pack & Gear');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="pack"]').getAttribute('aria-selected'), 'true');
      env.doc.dispatchEvent(new env.FakeEvent('pointerdown', { button: 3, bubbles: true, cancelable: true }));
      assert.equal(screens.isOpen(), false, 'Second mouse-back press closes Pack & Gear');

      // Controller button-11 opens Pack, controller button-8 switches to Journal, second button-8 closes.
      ports.emitControllerButton('button-11', 'pressed');
      assert.equal(screens.isOpen(), true, 'Assigned controller button-11 opens Pack & Gear');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="pack"]').getAttribute('aria-selected'), 'true');
      ports.emitControllerButton('button-8', 'pressed');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="journal"]').getAttribute('aria-selected'), 'true', 'Assigned controller button-8 switches to Journal');
      ports.emitControllerButton('button-8', 'pressed');
      assert.equal(screens.isOpen(), false, 'Second controller button-8 closes Journal');

      // C# locked-gameplay screenOpenSequence opens Fieldcraft cleanly.
      ports.pushProjection({ menuPaused: 0, menuTitle: 0, worldMapOpen: 0, hotbarSlots: 9, packSlots: 27, hotbarSelected: 0, packItems: '', screenOpenSequence: 1, screenOpenTarget: 'fieldcraft' });
      assert.equal(screens.isOpen(), true, 'C# screenOpenSequence opens requested Fieldcraft screen');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="fieldcraft"]').getAttribute('aria-selected'), 'true');
      screens.close();

      // C# unified E-on-sled screenOpenTarget='sled' opens Pack directly onto Sled Cargo (#13108).
      ports.pushProjection({ menuPaused: 0, menuTitle: 0, worldMapOpen: 0, hotbarSlots: 9, packSlots: 27, hotbarSelected: 0, packItems: '', sledNear: 1, sledLoad: 4, sledLimit: 120, sledCargo: 'ration|Ration|2', screenOpenSequence: 2, screenOpenTarget: 'sled' });
      assert.equal(screens.isOpen(), true, 'C# screenOpenTarget="sled" opens Player Menu');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="pack"]').getAttribute('aria-selected'), 'true', 'screenOpenTarget="sled" selects Pack tab');
      assert.ok(screens.dialog.textContent.includes('Sled Cargo'), 'screenOpenTarget="sled" switches directly to Sled Cargo sub-view');
      screens.close();

      // Clearing Pack's mouse & controller bindings stops both from opening Pack.
      catalogue = {
        ...catalogue,
        actions: catalogue.actions.map((a) => a.id === 'pack'
          ? { ...a, now: { keys: [null, null], button: null } }
          : a),
      };
      env.doc.dispatchEvent(new env.FakeEvent('pointerdown', { button: 3, bubbles: true, cancelable: true }));
      ports.emitControllerButton('button-11', 'pressed');
      assert.equal(screens.isOpen(), false, 'Cleared mouse & controller bindings no longer open Pack & Gear');

      // R12646-3: buildControlsHelp reflects rebound hotbar slots, unbound/rebound screen keys, stick swap, and fixed menu controls!
      catalogue = {
        ...catalogue,
        options: [{ ...catalogue.options[0], value: true }],
      };
      const help = buildControlsHelp(fakePageOptions);
      assert.match(help, /F1\/2\/3\/4\/5\/6\/7\/8\/9 or wheel select a hotbar slot/, 'Help lists rebound hotbar slot labels');
      assert.match(help, /Unbound opens Pack & Gear, P opens Character & Status/, 'Help reflects unbound/rebound screen shortcuts');
      assert.match(help, /Controller: right stick moves, left stick looks/, 'Help reflects sticksSwapped=true');
      assert.match(help, /LB jumps, RB crouches/, 'Help uses rebound gameplay controller Jump/Crouch labels');
      assert.match(help, /Menus \(fixed\): Enter\/A selects, Esc\/B closes or pauses/, 'Help separates fixed menu Accept/Back from gameplay Jump/Crouch');
    } finally {
      unregTitle();
      unregScreens();
      unregTown();
      unregRadial();
      nav.dispose();
      radial.dispose();
      screens.dispose();
    }
  });
});
