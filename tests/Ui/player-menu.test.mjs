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
      if (s.includes(' ')) {
        const parts = s.split(/\s+/).filter(Boolean);
        if (!matchesSimple(el, parts[parts.length - 1])) return false;
        let cur = el.parentElement;
        for (let i = parts.length - 2; i >= 0; i--) {
          while (cur && !matchesSimple(cur, parts[i])) cur = cur.parentElement;
          if (!cur) return false;
          cur = cur.parentElement;
        }
        return true;
      }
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
    toggleAttribute(k, force) {
      const has = this.attrs.has(k);
      const next = force === undefined ? !has : Boolean(force);
      if (next) this.setAttribute(k, '');
      else this.removeAttribute(k);
      return next;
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
    getBoundingClientRect() {
      if (this.classList.contains('wy-select-option') && this.parentElement) {
        const idx = this.parentElement.children.indexOf(this);
        return { left: 0, top: idx * 32, width: 220, height: 32, right: 220, bottom: (idx + 1) * 32 };
      }
      return { left: 0, top: 0, width: 0, height: 0, right: 0, bottom: 0 };
    }
    getClientRects() { return this.hidden ? [] : [this.getBoundingClientRect()]; }
    showModal() {
      this.open = true;
      // Match real browser/Servo <dialog>.showModal() focusing the first focusable control (e.g. Close).
      const first = this.querySelector('button:not(:disabled),select:not(:disabled),input:not(:disabled),textarea:not(:disabled),a[href],summary,[tabindex="0"]');
      if (first) first.focus();
    }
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
      this.dispatchEvent(new FakeEvent('click', { bubbles: true, cancelable: true, detail: 0 }));
    }
  }

  class FakeHTMLButtonElement extends FakeElement {}
  class FakeHTMLInputElement extends FakeElement {}
  class FakeHTMLOptionElement extends FakeElement {
    get index() {
      const select = this.closest('select');
      return select ? select.options.indexOf(this) : -1;
    }
    get label() { return this.textContent; }
  }
  class FakeHTMLSelectElement extends FakeElement {
    constructor(tag, doc) {
      super(tag, doc);
      this._selectedIndex = 0;
      this.multiple = false;
      this.size = 0;
      this.labels = [];
    }
    get options() { return this.querySelectorAll('option'); }
    get selectedIndex() { return this._selectedIndex; }
    set selectedIndex(idx) {
      this._selectedIndex = idx;
      const opt = this.options[idx];
      this._value = opt ? opt.value : '';
    }
    get value() {
      if (this._value !== undefined) return this._value;
      return this.options[this._selectedIndex]?.value ?? '';
    }
    set value(v) {
      const str = String(v ?? '');
      this._value = str;
      const idx = this.options.findIndex((o) => o.value === str);
      if (idx >= 0) this._selectedIndex = idx;
    }
  }

  const FakeMutationObserver = class { observe() {} disconnect() {} };
  const fakeGetComputedStyle = () => ({ fontSize: '16px', visibility: 'visible', overflowY: 'visible' });

  const win = {
    Event: FakeEvent,
    CustomEvent: FakeCustomEvent,
    Element: FakeElement,
    HTMLElement: FakeElement,
    MutationObserver: FakeMutationObserver,
    performance: { now: () => performance.now() },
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

  let pointTarget = null;
  const doc = {
    defaultView: win,
    get activeElement() { return activeElement; },
    setPointTarget(el) { pointTarget = el; },
    elementFromPoint() { return pointTarget; },
    createElement(tag) {
      const lower = tag.toLowerCase();
      if (lower === 'button') return new FakeHTMLButtonElement(tag, doc);
      if (lower === 'input') return new FakeHTMLInputElement(tag, doc);
      if (lower === 'select') return new FakeHTMLSelectElement(tag, doc);
      if (lower === 'option') return new FakeHTMLOptionElement(tag, doc);
      return new FakeElement(tag, doc);
    },
    createElementNS(_ns, tag) { return new FakeElement(tag, doc); },
    createTextNode(text) { return { nodeValue: String(text ?? ''), textContent: String(text ?? ''), remove() {} }; },
    getElementById(id) { return doc.documentElement.querySelector(`#${id}`); },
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
    emitControllerAxis(axis, value) {
      for (const fn of inputSubs) fn({ fact: { kind: 'controller-axis', axis, value } });
    },
    intents: {
      claim(intent, payload) { claims.push({ intent, data: payload.data }); },
    },
  };
}

test('Mounted unified Player Menu embeds shared worlds-pack + worlds-hotbar inside 5-tab Player Menu with mouse, keyboard, and controller controls (#11784, #12826, #13110)', async (t) => {
  const screensPath = join(compiledRoot, 'screens.js');
  const navPath = join(compiledRoot, 'navigation.js');
  const confirmPath = join(compiledRoot, 'confirm.js');
  const selectListPath = join(compiledRoot, 'select-list.js');
  if (!existsSync(screensPath) || !existsSync(navPath) || !existsSync(confirmPath) || !existsSync(selectListPath)) {
    t.skip('Run UI build before running mounted Player Menu tests');
    return;
  }

  const env = createDomEnv();
  await withGlobals(env.globals, async () => {
    const { mountScreens } = await import(screensPath);
    const { mountNavigation } = await import(navPath);
    const { mountConfirm } = await import(confirmPath);
    const { mountSelectList } = await import(selectListPath);

    const makeWorldsPack = (overrides = {}) => ({
      revision: 1,
      sides: {
        open: null,
        own: {
          title: 'Your pack',
          holds: '9 / 120',
          load: { has: 9, most: 120 },
          columns: 9,
          hasPlaces: true,
          sort: 'Sort pack',
          places: [
            { key: 'slot.0:torch', text: 'Torch', picture: '', count: 4, about: 'Light · load 4', faded: false },
            { key: 'slot.1:ration', text: 'Ration', picture: '', count: 2, about: 'Food +40 · load 2', faded: false },
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            { key: 'slot.9:bandage', text: 'Bandage', picture: '', count: 3, about: 'Heals +8 · load 3', faded: false },
            { key: 'u10:coat', text: 'Oilskin Greatcoat', picture: '', count: 0, about: 'Armour +6 · Warmth +25%', faded: false },
          ],
          marks: ['1', '2', '3', '4', '5', '6', '7', '8', '9', '', ''],
          whyNot: [],
        },
        worn: {
          places: [
            { id: 'head', name: 'Head', column: 0, row: 0, holds: null },
            { id: 'body', name: 'Body', column: 1, row: 0, holds: null },
            { id: 'hands', name: 'Hands', column: 0, row: 1, holds: null },
            { id: 'feet', name: 'Feet', column: 1, row: 1, holds: null },
            { id: 'main-hand', name: 'Main hand', column: 0, row: 2, holds: { key: 'w4:blade', text: 'Frontier Blade', picture: '', count: 0, about: 'Weapon', faded: false } },
            { id: 'off-hand', name: 'Off hand', column: 1, row: 2, holds: null },
          ],
          lines: ['Armour 0', 'Warmth 0%', 'Waterproof 0%', 'Weapon Frontier Blade'],
          whyNot: [],
        },
      },
      onOwn: true,
      chosen: 9,
      chosenWorn: -1,
      many: 3,
      carried: null,
      uses: [
        { verb: 'bandage', words: 'Apply Bandage', whyNot: '', minded: false },
        { verb: 'drop', words: 'Drop 3', whyNot: '', minded: false },
      ],
      doing: 0,
      filters: ['Supplies', 'Light & Gear', 'Materials'],
      filter: -1,
      said: '',
      keys: 'Arrows / click: move · Space / drag: pick up',
      ...overrides,
    });

    const makeWorldsHotbar = (overrides = {}) => ({
      open: false,
      revision: 1,
      lies: {
        rows: [
          {
            name: 'Hotbar',
            places: [
              { label: '1', key: 'slot.0:torch', text: 'Torch ×4', picture: '', carried: false, whyNot: '', becomes: '' },
              { label: '2', key: 'slot.1:ration', text: 'Ration ×2', picture: '', carried: false, whyNot: '', becomes: '' },
              { label: '3', key: 'formula:composed', text: 'Composed', picture: '', carried: false, whyNot: '', becomes: '' },
              { label: '4', key: null, text: '', picture: '', carried: false, whyNot: '', becomes: '' },
            ],
          },
        ],
        carried: null,
      },
      row: 0,
      place: 1,
      said: '',
      keys: '',
      ...overrides,
    });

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
      bindableHotbarEntries: [
        { kind: 'formula', id: 'composed', label: 'Formula: Composed' },
        { kind: 'action', id: 'rest', label: 'Action: Rest' },
      ],
      sledNear: 1,
      sledLoad: 4,
      sledLimit: 400,
      sledCargo: 'torch|Torch|4',
      worldsPack: makeWorldsPack(),
      worldsHotbar: makeWorldsHotbar(),
    };

    const ports = createFakePorts(baseState);
    let nav;
    const confirm = mountConfirm(env.shell, () => nav?.refresh());
    const selectList = mountSelectList(env.shell, () => nav?.refresh());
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
      captureButton: (btn) => !confirm.open() && !selectList.isOpen() && screens.handlePackButton(btn),
      captureKey: (ev) => !confirm.open() && !selectList.isOpen() && screens.handlePackKey(ev),
    });
    nav.register({ name: 'select-list', root: selectList.dialog, layer: 105, isOpen: selectList.isOpen, back: selectList.close, showHints: false });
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
      initialFocus: screens.initialFocus,
    });

    try {
      // 1. Unified Pause & 5-Tab Cycle (R11784-4, R11784-16): menuPaused=1 opens unified dialog on System (narrow)
      ports.pushProjection({ ...baseState, menuPaused: 1 });
      assert.equal(screens.isOpen(), true, 'menuPaused=1 opens unified Player Menu dialog');
      assert.equal(screens.dialog.dataset.size, 'narrow', 'System main menu uses narrow size');
      assert.equal(screens.dialog.querySelector('#wy-screen-title').textContent, 'Paused');

      // Step forward with controller RB (button-5): System -> Pack & Gear (wide)
      ports.claims.length = 0;
      ports.emitControllerButton('button-5');
      assert.equal(screens.dialog.dataset.size, 'wide', 'Pack & Gear uses wide size');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="pack"]').getAttribute('aria-selected'), 'true');
      assert.ok(screens.dialog.querySelector('.worlds-pack.inside'), 'Pack tab embeds shared worlds-pack.inside (#13110)');
      assert.ok(screens.dialog.querySelector('.worlds-hotbar'), 'Pack tab mounts shared worlds-hotbar inside <dialog> top layer (#13110)');
      assert.ok(ports.claims.some((c) => c.intent === 'worlds.pack' && c.data.act === 'have' && c.data.revision === 1), 'worlds-pack acknowledges sides revision via KeptPart');

      // Subsequent update with sides: null keeps rendered places and worn gear intact (KeptPart delta contract)
      ports.pushProjection({ ...baseState, menuPaused: 1, worldsPack: makeWorldsPack({ sides: null, chosen: 10 }) });
      const packPlacesAfterDelta = screens.dialog.querySelectorAll('.worlds-pack .side.own .place');
      assert.equal(packPlacesAfterDelta.length, 11, 'KeptPart retains own pack places when sides is null');
      assert.equal(packPlacesAfterDelta[10].classList.contains('chosen'), true, 'chosen highlight moves without resending sides');
      const wornPlaces = screens.dialog.querySelectorAll('.worlds-pack .side.gear .place');
      assert.equal(wornPlaces.length, 6, '2x3 Worn Gear renders all 6 equipment places');
      assert.ok(screens.dialog.querySelector('.worlds-pack .beside').textContent.includes('Weapon Frontier Blade'), 'Worn Gear beside lines display live totals');

      // Controller navigation on Pack tab (while still paused) routes cleanly to pack-nav without leaving Pack
      ports.claims.length = 0;
      ports.emitControllerButton('button-15'); // D-pad Right
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'go', dx: 1, dy: 0 });
      ports.emitControllerButton('button-3'); // Y -> filter
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'filter', count: 1 });
      ports.emitControllerButton('button-10'); // L3 -> sort
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'sort' });
      ports.emitControllerButton('button-11'); // R3 -> send to hotbar
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'to-hotbar' });

      // Step through Character -> Fieldcraft -> Journal (full) -> System (narrow)
      ports.emitControllerButton('button-5');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="character"]').getAttribute('aria-selected'), 'true');
      assert.ok(ports.claims.some((c) => c.intent === 'worlds.pack' && c.data.act === 'close'), 'leaving Pack tab asks worlds-pack to close');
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

      ports.claims.length = 0;
      screens.close();
      assert.equal(screens.isOpen(), true, 'Start while menuPassing=1 keeps paused Pack dialog open (R12826-1)');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'menu-resume', stopOnly: true }, 'Start while passing emits stopOnly menu-resume claim (R12826-1)');

      ports.pushProjection({ ...baseState, menuPaused: 1, menuPassing: 0 });
      assert.equal(screens.isOpen(), true, 'Pack stays open after PlayTime.Stop publishes menuPassing=0');
      ports.claims.length = 0;

      // Controller Back (button-1) closes unified dialog and claims plain menu-resume
      ports.emitControllerButton('button-1');
      assert.equal(screens.isOpen(), false, 'controller B closes unified dialog once menuPassing=0');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'menu-resume' }, 'closing paused Player Menu once stopped claims plain menu-resume');
      ports.pushProjection({ ...baseState, menuPaused: 0, menuPassing: 0 });
      ports.claims.length = 0;

      // 2. Live Pack tab: filters, sort, Drop without permanent-discard confirm, and Rule 3 Back-releases-carried-first (#13110)
      screens.open('pack');
      ports.pushProjection(baseState);
      ports.claims.length = 0;

      // Filter button emits worlds.pack { act: 'filter', filter: 0 }
      const suppliesFilter = screens.dialog.querySelectorAll('.worlds-pack .filter').find((el) => el.textContent === 'Supplies');
      assert.ok(suppliesFilter, 'Supplies category filter button renders');
      suppliesFilter.click();
      assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.pack', data: { act: 'filter', filter: 0 } });

      // Sort pack button emits worlds.pack { act: 'sort', own: true }
      const sortBtn = screens.dialog.querySelector('.worlds-pack .side.own .sort');
      assert.equal(sortBtn.textContent, 'Sort pack');
      sortBtn.click();
      assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.pack', data: { act: 'sort', own: true } });

      // Drop use button emits worlds.pack { act: 'use', verb: 'drop', key: 'slot.9:bandage', ... } with NO confirm modal (#12779, #13108)
      ports.claims.length = 0;
      const dropUseBtn = screens.dialog.querySelectorAll('.worlds-pack .use').find((el) => el.textContent === 'Drop 3');
      assert.ok(dropUseBtn, 'Drop 3 button renders in worlds-pack uses');
      dropUseBtn.click();
      assert.equal(confirm.open(), false, 'Drop never opens a permanent-discard confirm dialog (#13108)');
      const dropClaim = ports.claims.at(-1);
      assert.equal(dropClaim?.intent, 'worlds.pack');
      assert.equal(dropClaim?.data.act, 'use');
      assert.equal(dropClaim?.data.verb, 'drop');
      assert.equal(dropClaim?.data.key, 'slot.9:bandage');

      // Rule 3 (#13195): while carrying a stack, Back/Escape delegates to worldsPack.back() -> worlds.pack { act: 'back' } and keeps Player Menu OPEN
      ports.pushProjection({
        ...baseState,
        worldsPack: makeWorldsPack({ carried: { own: true, key: 'slot.9:bandage', words: 'Bandage' } }),
      });
      ports.claims.length = 0;
      screens.close();
      assert.equal(screens.isOpen(), true, 'Back while carrying keeps Pack open (docs/screens.md Rule 3)');
      assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.pack', data: { act: 'back' } });

      // Rule 3 (#13195): while arranging hotbar, Back/Escape delegates to worldsHotbar.back() -> worlds.hotbar { act: 'back' } and keeps Player Menu OPEN
      ports.pushProjection({
        ...baseState,
        worldsHotbar: makeWorldsHotbar({ open: true }),
      });
      ports.claims.length = 0;
      screens.close();
      assert.equal(screens.isOpen(), true, 'Back while arranging hotbar keeps Player Menu open (docs/screens.md Rule 3)');
      assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.hotbar', data: { act: 'back' } });

      // 3. Dragging from worlds-pack onto worlds-hotbar drops via onto.drop -> worlds.hotbar { act: 'put', ... }
      ports.pushProjection(baseState);
      ports.claims.length = 0;
      const packBandage = screens.dialog.querySelectorAll('.worlds-pack .side.own .place')[9];
      const hotbarSlot4 = screens.dialog.querySelectorAll('.worlds-hotbar .place')[3];
      packBandage.dispatchEvent(new env.FakeEvent('pointerdown', { button: 0, pointerId: 1, clientX: 10, clientY: 10, bubbles: true, cancelable: true }));
      env.doc.setPointTarget(hotbarSlot4);
      packBandage.dispatchEvent(new env.FakeEvent('pointermove', { button: 0, buttons: 1, pointerId: 1, clientX: 40, clientY: 200, bubbles: true, cancelable: true }));
      packBandage.dispatchEvent(new env.FakeEvent('pointerup', { button: 0, buttons: 0, pointerId: 1, clientX: 40, clientY: 200, bubbles: true, cancelable: true }));
      assert.ok(ports.claims.some((c) => c.intent === 'worlds.pack' && c.data.act === 'pick' && c.data.place === 9), 'drag start asks worlds.pack to pick slot 9');
      assert.deepEqual(
        ports.claims.at(-1),
        { intent: 'worlds.hotbar', data: { act: 'put', row: 0, place: 4, key: null, carries: 'slot.9:bandage' } },
        'dropping onto worlds-hotbar emits worlds.hotbar put with carried key',
      );

      // 4. Bind dropdown & Sled Cargo two-sided toggle
      ports.claims.length = 0;
      const bindSelect = screens.dialog.querySelector('.wy-bind-select');
      assert.ok(bindSelect && !bindSelect.hidden, 'Bind formula/action select renders in Pack toolbar');
      bindSelect.value = 'formula:composed';
      bindSelect.dispatchEvent(new env.FakeEvent('change', { bubbles: true }));
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'arrange-bind', arg: 'formula:composed' });

      ports.claims.length = 0;
      const sledToggle = screens.dialog.querySelector('[data-pack-action="toggle-sled"]');
      assert.ok(sledToggle && !sledToggle.hidden, 'Sled Cargo toggle renders when sledNear=1');
      sledToggle.click();
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'open-sled' });

      // When C# publishes two-sided Sled view, worlds-pack renders the left-hand Sled side and load bar
      ports.pushProjection({
        ...baseState,
        worldsPack: makeWorldsPack({
          revision: 2,
          sides: {
            ...makeWorldsPack().sides,
            open: {
              title: 'On the sled',
              holds: '4 / 400',
              load: { has: 4, most: 400 },
              columns: 1,
              hasPlaces: false,
              sort: '',
              places: [{ key: 'sled.8:torch', text: 'Torch', picture: '', count: 4, about: 'Light · load 4', faded: false }],
              marks: [''],
              whyNot: [],
            },
          },
          said: 'The pack is full.',
        }),
      });
      const openSide = screens.dialog.querySelector('.worlds-pack .side.open');
      assert.equal(openSide.hidden, false, 'two-sided Sled view shows left open pane');
      assert.equal(openSide.querySelector('.title').textContent, 'On the sled');
      assert.equal(screens.dialog.querySelector('.worlds-pack .said').textContent, 'The pack is full.');

      // Keyboard navigation works cleanly on Pack tab
      ports.claims.length = 0;
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'ArrowLeft', bubbles: true, cancelable: true }));
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'go', dx: -1, dy: 0 });
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'KeyE', bubbles: true, cancelable: true }));
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'use' });

      // 5. R13110-1: Controller View (button-8) cycles secondary Pack verb (e.g. Eat -> Drop) and X (button-2) executes it
      ports.claims.length = 0;
      ports.emitControllerButton('button-8');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'another', count: 1 }, 'controller View cycles secondary Pack verb (R13110-1)');
      ports.emitControllerButton('button-2');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'use' }, 'controller X invokes the selected secondary Pack verb (R13110-1)');

      // 6. R13110-2: Item pictures from PackPage/HotbarPage render <img class="picture"> with .pictured and .drawn
      const origFetch = globalThis.fetch;
      const origCreateObjectURL = URL.createObjectURL;
      const origRevokeObjectURL = URL.revokeObjectURL;
      const loadedImgUrls = [];
      try {
        globalThis.fetch = async (addr) => {
          loadedImgUrls.push(String(addr));
          return { ok: true, status: 200, blob: async () => new Blob([new Uint8Array([137, 80, 78, 71])], { type: 'image/png' }) };
        };
        URL.createObjectURL = () => 'blob:test-picture';
        URL.revokeObjectURL = () => {};
        const origCreateElement = env.doc.createElement.bind(env.doc);
        env.doc.createElement = (tag) => {
          const el = origCreateElement(tag);
          if (tag.toLowerCase() === 'img') {
            Object.defineProperty(el, 'src', {
              get() { return this._src ?? ''; },
              set(v) {
                this._src = String(v);
                queueMicrotask(() => this.dispatchEvent(new env.FakeEvent('load', { bubbles: false })));
              },
              configurable: true,
            });
          }
          return el;
        };
        try {
          ports.pushProjection({
            ...baseState,
            worldsPack: makeWorldsPack({
              revision: 3,
              sides: {
                open: null,
                own: {
                  ...makeWorldsPack().sides.own,
                  places: [
                    { key: 'slot.0:torch', text: 'Torch', picture: 'content/pictures/torch.png', count: 4, about: 'Light · load 4', faded: false },
                    { key: 'slot.1:ration', text: 'Ration', picture: 'content/pictures/ration.png', count: 2, about: 'Food +40 · load 2', faded: false },
                  ],
                  marks: ['1', '2'],
                },
                worn: {
                  ...makeWorldsPack().sides.worn,
                  places: makeWorldsPack().sides.worn.places.map((p) =>
                    p.id === 'main-hand'
                      ? { ...p, holds: { ...p.holds, picture: 'content/pictures/blade.png' } }
                      : p),
                },
              },
            }),
            worldsHotbar: makeWorldsHotbar({
              revision: 2,
              lies: {
                rows: [
                  {
                    name: 'Hotbar',
                    places: [
                      { label: '1', key: 'slot.0:torch', text: 'Torch ×4', picture: 'content/pictures/torch.png', carried: false, whyNot: '', becomes: '' },
                      { label: '2', key: 'slot.1:ration', text: 'Ration ×2', picture: 'content/pictures/ration.png', carried: false, whyNot: '', becomes: '' },
                    ],
                  },
                ],
                carried: null,
              },
            }),
          });
          await new Promise((r) => setTimeout(r, 10));
          const rationCell = screens.dialog.querySelectorAll('.worlds-pack .side.own .place')[1];
          assert.equal(rationCell.classList.contains('pictured'), true, 'Pack item with picture gets .pictured (R13110-2)');
          assert.equal(rationCell.classList.contains('drawn'), true, 'Loaded Pack item picture gets .drawn (R13110-2)');
          assert.equal(rationCell.querySelector('img.picture')?.hidden, false, 'Pack item renders visible <img class="picture"> (R13110-2)');
          const wornMainHand = screens.dialog.querySelectorAll('.worlds-pack .side.gear .place')[4];
          assert.equal(wornMainHand.classList.contains('pictured'), true, 'Worn gear item gets .pictured (R13110-2)');
          const hotbarCell1 = screens.dialog.querySelectorAll('.worlds-hotbar .place')[0];
          assert.equal(hotbarCell1.classList.contains('pictured'), true, 'Hotbar item gets .pictured (R13110-2)');
          assert.ok(loadedImgUrls.includes('content/pictures/ration.png'), 'worlds-pictures fetched the projected ration picture URL');
        } finally {
          env.doc.createElement = origCreateElement;
        }
      } finally {
        globalThis.fetch = origFetch;
        URL.createObjectURL = origCreateObjectURL;
        URL.revokeObjectURL = origRevokeObjectURL;
      }

      // 7. R13110-3: Opening Pack directly & moving in the grid owns focus so Accept never clicks Close or toggles Arrange Hotbar off
      screens.close();
      assert.equal(screens.isOpen(), false);
      screens.open('pack');
      ports.pushProjection(baseState);
      const packGrid = screens.dialog.querySelector('[data-pack-grid]');
      const closeBtn = screens.dialog.querySelector('.wy-screen-head button');
      assert.ok(packGrid && closeBtn, 'Pack grid host and Close button exist');
      assert.equal(env.doc.activeElement, packGrid, 'Fresh Pack open moves initial focus off Close onto Pack grid (R13110-3)');

      // Even if DOM focus starts on Close (e.g. after showModal or Tab), ArrowRight moves focus back to Pack grid so Enter/Space pick instead of closing
      closeBtn.focus();
      assert.equal(env.doc.activeElement, closeBtn);
      ports.claims.length = 0;
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'ArrowRight', bubbles: true, cancelable: true }));
      assert.equal(env.doc.activeElement, packGrid, 'ArrowRight moves focus from Close to Pack grid (R13110-3)');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'go', dx: 1, dy: 0 });
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'Enter', bubbles: true, cancelable: true }));
      assert.equal(screens.isOpen(), true, 'Enter after ArrowRight does NOT activate Close (R13110-3)');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'pick' });
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { code: 'Space', bubbles: true, cancelable: true }));
      assert.equal(screens.isOpen(), true, 'Space after ArrowRight does NOT activate Close (R13110-3)');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'pick' });

      // Same check with controller: focus Close -> D-pad Right moves focus to Pack grid -> A sends pick without closing
      closeBtn.focus();
      ports.claims.length = 0;
      ports.emitControllerButton('button-15'); // D-pad Right
      assert.equal(env.doc.activeElement, packGrid, 'D-pad Right moves focus from Close to Pack grid (R13110-3)');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'go', dx: 1, dy: 0 });
      ports.emitControllerButton('button-0'); // A
      assert.equal(screens.isOpen(), true, 'Controller A after D-pad Right does NOT activate Close (R13110-3)');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'pick' });

      // Arrange Hotbar: activating Arrange Hotbar moves focus back to Pack grid so D-pad + A places onto hotbar instead of toggling Arrange off
      const arrangeBtn = screens.dialog.querySelector('[data-pack-action="arrange-hotbar"]');
      arrangeBtn.focus();
      ports.claims.length = 0;
      arrangeBtn.click();
      assert.equal(env.doc.activeElement, packGrid, 'Activating Arrange Hotbar hands focus back to Pack grid (R13110-3)');
      ports.pushProjection({ ...baseState, worldsHotbar: makeWorldsHotbar({ open: true }) });
      ports.claims.length = 0;
      ports.emitControllerButton('button-15');
      ports.emitControllerButton('button-0');
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'pick' }, 'Controller A places entry onto hotbar rather than toggling Arrange Hotbar off (R13110-3)');
      assert.equal(ports.claims.some((c) => c.intent === 'worlds.hotbar' && c.data.act === 'close'), false, 'Arrange Hotbar was NOT toggled closed');
      ports.pushProjection({ ...baseState, worldsHotbar: makeWorldsHotbar({ open: false }) });

      // Deliberate chrome navigation: focusing Close directly and pressing controller A still closes the dialog
      closeBtn.focus();
      ports.emitControllerButton('button-0');
      assert.equal(screens.isOpen(), false, 'Deliberate focus on Close + A still closes dialog (R13110-3)');

      // 8. R13110-4: Pure controller-only route from fresh Pack entry -> toolbar -> Bind formula/action picker -> select & place with A
      screens.open('pack');
      ports.pushProjection(baseState); // chosen: 9 (row 2 of 9-col pack)
      assert.equal(env.doc.activeElement, packGrid, 'Fresh Pack open focuses Pack grid before controller-only flow (R13110-4)');

      // Step up from row 2 (slot 9) to row 0 (slot 0) in grid: emits go(0, -1) and stays on grid
      ports.claims.length = 0;
      ports.emitControllerButton('button-12'); // D-pad Up
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'go', dx: 0, dy: -1 });
      assert.equal(env.doc.activeElement, packGrid, 'D-pad Up from row 2 keeps focus on Pack grid');

      // Update projection to top row (chosen: 0), then D-pad Up crosses into Pack toolbar!
      ports.pushProjection({ ...baseState, worldsPack: makeWorldsPack({ sides: null, chosen: 0 }) });
      ports.claims.length = 0;
      ports.emitControllerButton('button-12'); // D-pad Up at top row -> toolbar
      assert.equal(env.doc.activeElement, sledToggle, 'D-pad Up from top pack row moves focus to Pack toolbar (R13110-4)');
      assert.equal(ports.claims.length, 0, 'Crossing to toolbar does not send a dead-end go');

      // Step right across toolbar with D-pad Right: Sled Cargo -> Arrange Hotbar -> Bind select
      ports.emitControllerButton('button-15'); // D-pad Right -> Arrange Hotbar
      assert.equal(env.doc.activeElement, arrangeBtn, 'D-pad Right steps to Arrange Hotbar on toolbar (R13110-4)');
      ports.emitControllerButton('button-15'); // D-pad Right -> Bind formula/action select
      assert.equal(env.doc.activeElement, bindSelect, 'D-pad Right steps to Bind formula/action select (R13110-4)');

      // Press A on Bind select -> opens real select-list picker dialog on layer 105
      ports.emitControllerButton('button-0'); // A
      assert.equal(selectList.isOpen(), true, 'Controller A on Bind select opens skinned select-list picker (R13110-4)');

      // Choose Formula: Composed with D-pad Down + A -> emits arrange-bind and returns focus to Pack grid
      ports.claims.length = 0;
      ports.emitControllerButton('button-13'); // D-pad Down to Formula: Composed
      ports.emitControllerButton('button-0'); // A to select Formula: Composed
      assert.equal(selectList.isOpen(), false, 'Selecting formula closes select-list picker');
      assert.deepEqual(
        ports.claims.at(-1)?.data,
        { action: 'pack-nav', op: 'arrange-bind', arg: 'formula:composed' },
        'Pure controller flow emits arrange-bind for Formula: Composed (R13110-4)',
      );
      assert.equal(env.doc.activeElement, packGrid, 'After selecting binding, focus returns automatically to Pack grid for hotbar placement (R13110-4)');

      // Hotbar arranging opens with Formula: Composed in hand -> D-pad Right + A places it onto hotbar!
      ports.pushProjection({
        ...baseState,
        worldsHotbar: makeWorldsHotbar({
          open: true,
          lies: {
            ...makeWorldsHotbar().lies,
            carried: { key: 'formula:composed', words: 'Composed', picture: '' },
          },
        }),
      });
      ports.claims.length = 0;
      ports.emitControllerButton('button-15'); // D-pad Right on hotbar
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'go', dx: 1, dy: 0 });
      ports.emitControllerButton('button-0'); // A places Formula: Composed on hotbar
      assert.deepEqual(ports.claims.at(-1)?.data, { action: 'pack-nav', op: 'pick' }, 'Controller A places chosen non-item binding onto hotbar (R13110-4)');

      // While arranging hotbar with empty hands on row 0, D-pad Up ALSO crosses into Pack toolbar (to reach Bind or Finish Hotbar)
      ports.pushProjection({ ...baseState, worldsHotbar: makeWorldsHotbar({ open: true }) });
      ports.claims.length = 0;
      ports.emitControllerButton('button-12'); // D-pad Up from hotbar row 0 (not carrying) -> toolbar
      assert.equal(env.doc.activeElement, sledToggle, 'D-pad Up from hotbar arrange mode (empty hand) reaches Pack toolbar (R13110-4)');
      ports.emitControllerButton('button-13'); // D-pad Down -> returns to grid
      assert.equal(env.doc.activeElement, packGrid, 'D-pad Down returns focus from toolbar to hotbar arrange grid');
      ports.pushProjection({ ...baseState, worldsPack: makeWorldsPack({ sides: null, chosen: 0 }), worldsHotbar: makeWorldsHotbar({ open: false }) });

      // Left stick also reaches toolbar at top edge, steps across toolbar, and returns to Pack grid on Down!
      ports.emitControllerAxis('axis-1', -1.0); // Stick Up at top edge -> toolbar
      ports.emitControllerAxis('axis-1', 0.0);
      assert.equal(env.doc.activeElement, sledToggle, 'Left stick Up at top edge moves focus to Pack toolbar (R13110-4)');
      ports.emitControllerAxis('axis-0', 1.0); // Stick Right -> Arrange Hotbar
      ports.emitControllerAxis('axis-0', 0.0);
      assert.equal(env.doc.activeElement, arrangeBtn, 'Left stick Right steps across Pack toolbar (R13110-4)');
      ports.emitControllerAxis('axis-1', 1.0); // Stick Down -> returns to Pack grid
      ports.emitControllerAxis('axis-1', 0.0);
      assert.equal(env.doc.activeElement, packGrid, 'Left stick Down from toolbar returns focus to Pack grid (R13110-4)');
    } finally {
      nav.dispose();
      selectList.dispose();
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

test('Choosing Look inside from Use list opens two-sided container Pack once while U shortcut stays blocked during Use (#13195 R13195-5)', async (t) => {
  const screensPath = join(compiledRoot, 'screens.js');
  const useMenuPath = join(compiledRoot, 'use-menu.js');
  const confirmPath = join(compiledRoot, 'confirm.js');
  const layersPath = join(compiledRoot, 'layers.js');
  if (!existsSync(screensPath) || !existsSync(useMenuPath) || !existsSync(confirmPath) || !existsSync(layersPath)) {
    t.skip('Run pnpm run check:ui first to emit compiled JS');
    return;
  }

  const env = createDomEnv();
  await withGlobals(env.globals, async () => {
    const { mountScreens } = await import(screensPath);
    const { mountUseMenu } = await import(useMenuPath);
    const { mountConfirm } = await import(confirmPath);
    const { layers } = await import(layersPath);

    Object.assign(layers, {
      screen: false, ring: false, menu: false, options: false, title: false,
      town: false, use: false, developer: false, loading: false, scene: false,
    });

    const sampleCommands = {
      title: 'Ground bag',
      hasBack: false,
      pointed: 1,
      lines: [
        null,
        { label: '2', words: 'Look inside', whyNot: '', opens: false, key: null, minded: false, holding: false },
        null,
        { label: '4', words: 'Take all', whyNot: '', opens: false, key: null, minded: false, holding: false },
      ],
      said: '',
      keys: '1–8 or click: act',
      buttons: [],
      number: null,
    };

    const twoSidedBagPack = {
      revision: 2,
      sides: {
        open: {
          title: 'Ground bag',
          holds: '2 / 20',
          load: { has: 2, most: 20 },
          columns: 1,
          hasPlaces: false,
          sort: '',
          places: [{ key: 'bag.1:ration', text: 'Ration', picture: '', count: 2, about: 'Food', faded: false }],
          marks: [''],
          whyNot: [],
        },
        own: {
          title: 'Your pack',
          holds: '4 / 40',
          load: { has: 4, most: 40 },
          columns: 9,
          hasPlaces: true,
          sort: 'Name',
          places: [{ key: 'slot.0:bandage', text: 'Bandage', picture: '', count: 1, about: 'Heals', faded: false }],
          marks: ['1'],
          whyNot: [],
        },
        worn: null,
      },
      onOwn: true,
      chosen: 0,
      chosenWorn: -1,
      many: 1,
      carried: null,
      uses: [],
      doing: 0,
      filters: ['Supplies'],
      filter: -1,
      said: '',
      keys: '',
    };

    const baseState = {
      menuPaused: 0,
      menuTitle: 0,
      worldMapOpen: 0,
      hotbarSlots: 9,
      packSlots: 27,
      hotbarSelected: 0,
      packItems: '',
      screenOpenSequence: 0,
      screenOpenTarget: '',
      worldsCommands: null,
      worldsPack: null,
      worldsHotbar: null,
    };

    const ports = createFakePorts(baseState);
    const confirm = mountConfirm(env.shell);
    let openTransitions = 0;
    let wasScreenOpen = false;

    // Mount in exact src/ui/main.ts product order: mountScreens (line 212) BEFORE mountUseMenu (line 243).
    let screens;
    screens = mountScreens(env.shell, ports.intents, ports.projection, {
      confirm,
      onStateChange: () => {
        if (!screens) return;
        const nowOpen = screens.isOpen();
        if (nowOpen && !wasScreenOpen) openTransitions += 1;
        wasScreenOpen = nowOpen;
      },
    });
    const useMenu = mountUseMenu(env.shell, ports.intents, ports.projection, {
      busy: () => screens.isOpen(),
    });

    try {
      // 1. Hold E on ground bag -> Use radial opens and sets layers.use = true.
      ports.pushProjection({ ...baseState, worldsCommands: sampleCommands });
      assert.equal(useMenu.isOpen(), true);
      assert.equal(layers.use, true);

      // Manual shortcut U (Character) remains blocked while Use radial is open.
      env.doc.dispatchEvent(new env.FakeEvent('keydown', { key: 'u', code: 'KeyU', bubbles: true, cancelable: true }));
      assert.equal(screens.isOpen(), false, 'U shortcut must not open Character while Use radial is open');
      assert.equal(openTransitions, 0);

      // 2. Choose "Look inside" -> C# closes Use (worldsCommands: null) and increments screenOpenSequence for 'pack' in the same projection.
      // Because mountScreens subscribed before mountUseMenu, layers.use is still true when screens runs!
      ports.pushProjection({
        ...baseState,
        worldsCommands: null,
        worldsPack: twoSidedBagPack,
        screenOpenSequence: 1,
        screenOpenTarget: 'pack',
      });
      assert.equal(screens.isOpen(), true, 'container Pack must open when Look inside increments screenOpenSequence');
      assert.equal(openTransitions, 1, 'container Pack opens exactly once');
      assert.equal(screens.dialog.querySelector('[data-screen-tab="pack"]').getAttribute('aria-selected'), 'true');
      const openSide = screens.dialog.querySelector('.worlds-pack .side.open');
      assert.equal(openSide.hidden, false, 'two-sided container Pack pane is visible');
      assert.equal(openSide.querySelector('.title').textContent, 'Ground bag');
      assert.equal(useMenu.isOpen(), false);
      assert.equal(layers.use, false);

      // 3. Also cover the mid-UseKey.Choose two-projection sequence: screenOpenSequence arrives while worldsCommands is still non-null, then worldsCommands clears.
      screens.close();
      wasScreenOpen = false;
      ports.pushProjection({ ...baseState, worldsCommands: sampleCommands, screenOpenSequence: 1, screenOpenTarget: 'pack' });
      assert.equal(useMenu.isOpen(), true);
      assert.equal(layers.use, true);
      ports.pushProjection({
        ...baseState,
        worldsCommands: sampleCommands,
        worldsPack: twoSidedBagPack,
        screenOpenSequence: 2,
        screenOpenTarget: 'pack',
      });
      assert.equal(screens.isOpen(), true, 'Pack opens even if RequestScreenOpen publishes before UseKey.Close');
      assert.equal(openTransitions, 2, 'second transition opens Pack exactly once');
      ports.pushProjection({
        ...baseState,
        worldsCommands: null,
        worldsPack: twoSidedBagPack,
        screenOpenSequence: 2,
        screenOpenTarget: 'pack',
      });
      assert.equal(screens.isOpen(), true, 'Pack stays open after UseKey.Close clears worldsCommands');
      assert.equal(useMenu.isOpen(), false);
      assert.equal(layers.use, false);
    } finally {
      useMenu.dispose();
      screens.dispose();
      confirm.dispose();
    }
  });
});

test('Latched ScreenStick projection drives Command Radial & Journal navigation while suppressing raw held walking stick (#13264 R13264-1)', async (t) => {
  const radialPath = join(compiledRoot, 'command-radial.js');
  const screensPath = join(compiledRoot, 'screens.js');
  const navPath = join(compiledRoot, 'navigation.js');
  if (!existsSync(radialPath) || !existsSync(screensPath) || !existsSync(navPath)) {
    t.skip('Run UI build before running latched ScreenStick navigation tests');
    return;
  }

  const env = createDomEnv();
  await withGlobals(env.globals, async () => {
    const { mountCommandRadial } = await import(radialPath);
    const { mountScreens } = await import(screensPath);
    const { mountNavigation, DIRECTION_EVENT } = await import(navPath);

    const baseState = {
      menuPaused: 0,
      menuTitle: 0,
      worldMapOpen: 0,
      hotbarSlots: 9,
      packSlots: 27,
      hotbarSelected: 0,
      packItems: '',
      radialOpenSequence: 0,
      screenOpenSequence: 0,
      screenOpenTarget: '',
      screenStickOwned: 1,
      screenStickX: 0,
      screenStickY: 0,
      screenFocusOwner: '',
    };

    const ports = createFakePorts(baseState);
    let packOpened = 0;
    const screens = mountScreens(env.shell, ports.intents, ports.projection, {});
    const radial = mountCommandRadial(env.shell, ports.intents, ports.projection, {
      openPack: () => { packOpened++; screens.open('pack'); },
      openCharacter: () => screens.open('character'),
      openFieldcraft: () => screens.open('fieldcraft'),
      openJournal: () => screens.open('journal'),
      openWorldMap: () => {},
      openMenu: () => {},
      openCastingRing: () => {},
      isWorldMapOpen: () => false,
    });
    const fakeUi = { active: () => true, interactionMode: () => 'interface', setInteractionMode() {}, focusGameplay() {} };
    const nav = mountNavigation(env.shell, { input: ports.input, ui: fakeUi, projection: ports.projection }, {
      onButtonRelease: (btn) => { if (btn === 'button-3' && radial.isOpen()) radial.releaseToggleButton(); },
    });
    const unregScreens = nav.register({ name: 'screens', root: screens.dialog, layer: 90, isOpen: screens.isOpen, back: screens.close, panel: screens.stepTab });
    const unregRadial = nav.register({ name: 'command-radial', root: radial.dialog, layer: 85, isOpen: radial.isOpen, back: radial.back, showHints: false });

    const radialDirections = [];
    radial.dialog.addEventListener(DIRECTION_EVENT, (ev) => radialDirections.push(ev.detail));
    const screenDirections = [];
    screens.dialog.addEventListener(DIRECTION_EVENT, (ev) => screenDirections.push(ev.detail));

    try {
      // 1. Open Command Radial via C# radialOpenSequence while raw Left Stick is held forward (-0.85)
      //    and C# StickControl projects latched ScreenStick = (0, 0).
      ports.pushProjection({ ...baseState, radialOpenSequence: 1, screenFocusOwner: 'radial' });
      nav.refresh();
      assert.equal(radial.isOpen(), true, 'radial opens on C# radialOpenSequence');
      const initialFocus = env.doc.activeElement;

      ports.emitControllerAxis('axis-1', -0.85);
      ports.emitControllerAxis('axis-1', -0.95);
      assert.equal(radialDirections.length, 0, 'raw held forward stick must NOT steer a radial slice while screenStickOwned=1');
      assert.equal(env.doc.activeElement, initialFocus, 'radial focus stays on initial slice while latched');

      // Releasing Pad Y without a fresh unlatched push keeps radial open and does NOT auto-select Pack!
      ports.emitControllerButton('button-3', 'released');
      assert.equal(radial.isOpen(), true, 'releasing Y after latched hold does not auto-select top slice');
      assert.equal(packOpened, 0, 'Pack was not auto-selected while stick stayed latched');

      // 2. Fresh push after C# unlatches projects screenStickY = +0.85 -> drives screen-navigation UP once!
      ports.pushProjection({ ...baseState, radialOpenSequence: 1, screenFocusOwner: 'radial', screenStickX: 0, screenStickY: 0.85 });
      assert.deepEqual(radialDirections, ['up'], 'fresh projected ScreenStick +Y fires DIRECTION_EVENT up on radial');
      assert.equal(nav.engine.device(), 'controller', 'projected ScreenStick switches screen-navigation device to controller');

      // Diagonal push fires at most once in the dominant direction (no spurious double-fire).
      radialDirections.length = 0;
      ports.pushProjection({ ...baseState, radialOpenSequence: 1, screenFocusOwner: 'radial', screenStickX: 0, screenStickY: 0 });
      ports.pushProjection({ ...baseState, radialOpenSequence: 1, screenFocusOwner: 'radial', screenStickX: 0.72, screenStickY: 0.8 });
      assert.deepEqual(radialDirections, ['up'], 'diagonal projected ScreenStick fires once in dominant direction');

      // 3. Re-open radial via hold-Y, steer via projected ScreenStick, release Y -> executes steered slice!
      radial.close();
      ports.pushProjection({ ...baseState, radialOpenSequence: 1, screenFocusOwner: '', screenStickX: 0, screenStickY: 0 });
      ports.pushProjection({ ...baseState, radialOpenSequence: 2, screenFocusOwner: 'radial', screenStickX: 0, screenStickY: 0 });
      nav.refresh();
      assert.equal(radial.isOpen(), true);
      ports.pushProjection({ ...baseState, radialOpenSequence: 2, screenFocusOwner: 'radial', screenStickX: 0, screenStickY: 0.85 });
      radial.dialog.querySelector('[data-command="pack"]').focus();
      ports.emitControllerButton('button-3', 'released');
      assert.equal(radial.isOpen(), false, 'releasing Y after fresh projected ScreenStick steer closes radial');
      assert.equal(packOpened, 1, 'releasing Y after fresh projected ScreenStick steer executes steered command');
      screens.close();

      // 4. Open Journal via C# screenOpenSequence: raw held stick suppressed while latched; fresh projected ScreenStick navigates!
      ports.pushProjection({ ...baseState, radialOpenSequence: 2, screenOpenSequence: 1, screenOpenTarget: 'journal', screenFocusOwner: 'journal', screenStickX: 0, screenStickY: 0 });
      nav.refresh();
      assert.equal(screens.isOpen(), true, 'Journal opens on C# screenOpenSequence');
      assert.equal(screens.activeTab(), 'journal', 'screens.activeTab reports journal');
      screenDirections.length = 0;
      ports.emitControllerAxis('axis-1', -0.85);
      assert.equal(screenDirections.length, 0, 'raw held stick cannot scroll Journal while latched');
      ports.pushProjection({ ...baseState, radialOpenSequence: 2, screenOpenSequence: 1, screenOpenTarget: 'journal', screenFocusOwner: 'journal', screenStickX: 0, screenStickY: -0.85 });
      assert.deepEqual(screenDirections, ['down'], 'fresh projected ScreenStick -Y steers Journal downward');
    } finally {
      unregRadial();
      unregScreens();
      nav.dispose();
      radial.dispose();
      screens.dispose();
    }
  });
});

test('mountProductUi reports real menu-screen-focus lifecycle (radial -> journal -> close) and routes radial navigation through latched ScreenStick (#13264 R13264-1)', async (t) => {
  const mainPath = join(compiledRoot, 'main.js');
  const navPath = join(compiledRoot, 'navigation.js');
  if (!existsSync(mainPath) || !existsSync(navPath)) {
    t.skip('Run UI build before running full mountProductUi focus lifecycle test');
    return;
  }

  const env = createDomEnv();
  await withGlobals(env.globals, async () => {
    const { mountProductUi } = await import(mainPath);
    const { DIRECTION_EVENT } = await import(navPath);

    const baseState = {
      menuPaused: 0,
      menuTitle: 0,
      menuHasWorld: 1,
      worldMapOpen: 0,
      hotbarSlots: 9,
      packSlots: 27,
      hotbarSelected: 0,
      packItems: '',
      radialOpenSequence: 0,
      screenOpenSequence: 0,
      screenOpenTarget: '',
      screenStickOwned: 1,
      screenStickX: 0,
      screenStickY: 0,
      screenFocusOwner: '',
    };

    const ports = createFakePorts(baseState);
    let interactionMode = 'gameplay';
    env.doc.head = env.doc.createElement('head');
    env.doc.documentElement.append(env.doc.head);
    const root = env.doc.createElement('div');
    env.shell.append(root);
    const mounted = mountProductUi(root, {
      ui: {
        active: () => true,
        interactionMode: () => interactionMode,
        setInteractionMode(next) { interactionMode = next; },
        setCursorMode() {},
        focusGameplay() {},
      },
      input: {
        subscribe: ports.input.subscribe,
        onMenuButton: () => () => {},
      },
      intents: ports.intents,
      projection: ports.projection,
      viewport: {
        anchor: () => ({ dispose() {} }),
      },
      debug: { available: false },
    });

    const focusClaims = () => ports.claims
      .filter((c) => c.intent === 'craftsurvive.world' && c.data?.action === 'menu-screen-focus')
      .map((c) => c.data.owner);

    const radialDialog = root.querySelector('.wy-cmd-radial-dialog');
    const screenDialog = root.querySelector('.wy-screen-dialog');
    const radialDirs = [];
    radialDialog.addEventListener(DIRECTION_EVENT, (ev) => radialDirs.push(ev.detail));

    try {
      assert.deepEqual(focusClaims(), [], 'no menu-screen-focus claim emitted in idle gameplay');

      // 1. C# bumps radialOpenSequence while Left Stick is held forward -> UI opens radial and reports owner "radial".
      ports.pushProjection({ ...baseState, radialOpenSequence: 1, screenFocusOwner: 'radial' });
      assert.equal(radialDialog.open, true, 'mountProductUi opens Command Radial on radialOpenSequence');
      assert.deepEqual(focusClaims(), ['radial'], 'mountProductUi reports menu-screen-focus owner="radial"');

      // Raw held axis-1 while C# projects ScreenStick=(0,0) cannot steer a slice,
      // and forwards live interface stick axes to C# via menu-screen-stick so C# StickControl stays live in interface mode!
      ports.claims.length = 0;
      ports.emitControllerAxis('axis-1', -0.85);
      assert.equal(radialDirs.length, 0, 'raw held forward stick does not steer radial slice in mountProductUi');
      assert.deepEqual(
        ports.claims.filter((c) => c.intent === 'craftsurvive.world' && c.data?.action === 'menu-screen-stick').map((c) => c.data),
        [{ action: 'menu-screen-stick', axis: 'axis-1', value: -0.85 }],
        'mountProductUi forwards interface-mode controller axes to C# via menu-screen-stick',
      );

      // Fresh projected push steers radial cleanly.
      ports.pushProjection({ ...baseState, radialOpenSequence: 1, screenFocusOwner: 'radial', screenStickY: 0.85 });
      assert.deepEqual(radialDirs, ['up'], 'fresh projected ScreenStick steers radial in mountProductUi');

      // 2. Clicking "Journal & Map" on radial hands over cleanly from "radial" -> "journal" with no empty gap!
      ports.claims.length = 0;
      radialDialog.querySelector('[data-command="journal"]').click();
      assert.equal(radialDialog.open, false, 'radial closes on Journal handover');
      assert.equal(screenDialog.open, true, 'Journal screen opens from radial');
      assert.deepEqual(focusClaims(), ['journal'], 'radial-to-journal handover claims owner="journal" directly');

      // 3. Closing Journal via controller Back (button-1) claims owner="" so C# restores ControlFocus.World with latches!
      ports.claims.length = 0;
      ports.emitControllerButton('button-1', 'pressed');
      assert.equal(screenDialog.open, false, 'controller Back closes Journal');
      assert.deepEqual(focusClaims(), [''], 'closing Journal reports menu-screen-focus owner="" to C#');
    } finally {
      mounted.dispose();
    }
  });
});
