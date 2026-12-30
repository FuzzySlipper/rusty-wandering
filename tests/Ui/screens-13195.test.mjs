/**
 * Mounted behavioral tests for Rusty Worlds v0.1.110-dev screen adoption (#13195 / #13150):
 * 1. Unified Escape / pointer-lock Escape / repeat-Escape suppression / controller Back (`worlds-escape.ts`)
 * 2. Interactive multi-offer Use menu (`UsePage` / `worlds-use.ts` / `use-menu.ts`: click, 1-9, arrows, controller,
 *    350 ms minded hold-to-confirm, rule-9 spoil guard, and crosshair prompt suppression)
 * 3. Portrait-preserving Town conversation over `TalkView` / `TalkPage` (`worlds.talk`) + incremental `WordsPage`
 *    (`worlds.words` `have`/`want` acks) with non-overwriting scrollable replies and reachable disabled choices.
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
    return nextResolve(specifier, context);
  },
});

function createMiniDom() {
  const docListeners = new Map();
  const winListeners = new Map();
  let activeElement = null;
  let nowMs = 1000;
  let nextTimerId = 1;
  const timers = new Map();

  class FakeEvent {
    constructor(type, init = {}) {
      this.type = type;
      this.bubbles = Boolean(init.bubbles);
      this.cancelable = init.cancelable !== false;
      this.defaultPrevented = false;
      this.propagationStopped = false;
      this.immediateStopped = false;
      this.target = init.target ?? null;
      this.key = init.key ?? '';
      this.code = init.code ?? '';
      this.repeat = Boolean(init.repeat);
      this.isComposing = Boolean(init.isComposing);
      this.ctrlKey = Boolean(init.ctrlKey);
      this.altKey = Boolean(init.altKey);
      this.metaKey = Boolean(init.metaKey);
      this.button = init.button ?? 0;
      this.deltaY = init.deltaY ?? 0;
    }
    preventDefault() { if (this.cancelable) this.defaultPrevented = true; }
    stopPropagation() { this.propagationStopped = true; }
    stopImmediatePropagation() { this.propagationStopped = true; this.immediateStopped = true; }
  }

  class FakeClassList {
    constructor(el) { this._el = el; this._set = new Set(); }
    _sync() { this._el._className = Array.from(this._set).join(' '); }
    add(...names) { for (const n of names) if (n) this._set.add(n); this._sync(); }
    remove(...names) { for (const n of names) this._set.delete(n); this._sync(); }
    toggle(name, force) {
      const next = force === undefined ? !this._set.has(name) : Boolean(force);
      if (next) this._set.add(name); else this._set.delete(name);
      this._sync();
      return next;
    }
    contains(name) { return this._set.has(name); }
    setFromString(str) { this._set = new Set(String(str || '').split(/\s+/).filter(Boolean)); this._sync(); }
  }

  class FakeElement {
    constructor(tag, doc) {
      this.tagName = tag.toUpperCase();
      this.ownerDocument = doc;
      this.parentElement = null;
      this.children = [];
      this.attrs = new Map();
      this.listeners = new Map();
      this.classList = new FakeClassList(this);
      this._className = '';
      this._textContent = '';
      this.style = { setProperty() {}, removeProperty() {} };
      this.hidden = false;
      this.disabled = false;
      this.tabIndex = ['button', 'select', 'input', 'textarea', 'a', 'summary'].includes(this.tagName.toLowerCase()) ? 0 : -1;
      this.scrollTop = 0;
      this.scrollHeight = 400;
      this.clientHeight = 120;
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
    }
    get className() { return this._className; }
    set className(v) { this.classList.setFromString(v); }
    get textContent() {
      if (this.children.length === 0) return this._textContent;
      return this.children.map((c) => (typeof c === 'string' ? c : c.textContent)).join('');
    }
    set textContent(v) { this.children = []; this._textContent = String(v ?? ''); }
    setAttribute(k, v) {
      const val = String(v);
      this.attrs.set(k, val);
      if (k === 'class') this.classList.setFromString(val);
      if (k === 'hidden') this.hidden = true;
      if (k === 'disabled') this.disabled = true;
    }
    getAttribute(k) {
      if (k === 'hidden') return this.hidden ? '' : null;
      if (k === 'disabled') return this.disabled ? '' : null;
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
    insertBefore(node, ref) {
      if (node.parentElement) node.remove();
      node.parentElement = this;
      const idx = ref ? this.children.indexOf(ref) : -1;
      if (idx < 0) this.children.push(node);
      else this.children.splice(idx, 0, node);
      return node;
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
    querySelectorAll(selector) {
      const cls = selector.startsWith('.') ? selector.slice(1) : null;
      const out = [];
      const walk = (node) => {
        for (const c of node.children) {
          if (typeof c === 'string') continue;
          if (cls && c.classList.contains(cls)) out.push(c);
          walk(c);
        }
      };
      walk(this);
      return out;
    }
    querySelector(selector) { return this.querySelectorAll(selector)[0] ?? null; }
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
    dispatchEvent(event) {
      event.target = event.target ?? this;
      for (const fn of [...(this.listeners.get(event.type) ?? [])]) {
        fn(event);
        if (event.immediateStopped) break;
      }
      return !event.defaultPrevented;
    }
    click() { this.dispatchEvent(new FakeEvent('click', { bubbles: true, cancelable: true })); }
    focus() { activeElement = this; }
  }

  const win = {
    HTMLElement: FakeElement,
    Element: FakeElement,
    HTMLButtonElement: FakeElement,
    performance: { now: () => nowMs },
    setTimeout(fn, ms) {
      const id = nextTimerId++;
      timers.set(id, { at: nowMs + (ms || 0), fn });
      return id;
    },
    clearTimeout(id) { timers.delete(id); },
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
      for (const fn of [...(winListeners.get(event.type) ?? [])]) {
        fn(event);
        if (event.immediateStopped) break;
      }
    },
  };

  const doc = {
    pointerLockElement: null,
    defaultView: win,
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
      for (const fn of [...(docListeners.get(event.type) ?? [])]) {
        fn(event);
        if (event.immediateStopped) break;
      }
      return !event.defaultPrevented;
    },
  };
  const body = doc.createElement('body');
  doc.body = body;
  doc.documentElement = body;

  const advanceMs = (ms) => {
    nowMs += ms;
    for (const [id, entry] of [...timers.entries()]) {
      if (entry.at <= nowMs) {
        timers.delete(id);
        entry.fn();
      }
    }
  };

  return { doc, body, win, FakeEvent, FakeElement, advanceMs };
}

function createFakePorts(initialValue = {}) {
  const claims = [];
  const projectionSubs = new Set();
  const inputSubs = new Set();
  let seq = 1;
  let current = { sequence: '1', update: '1', stream: 'craftsurvive.game', contract: 'craftsurvive.game.v1', value: initialValue };

  return {
    claims,
    intents: {
      claim(intent, payload) {
        claims.push({ intent, data: payload?.data });
      },
    },
    projection: {
      current: () => current,
      subscribe(fn) {
        projectionSubs.add(fn);
        return () => projectionSubs.delete(fn);
      },
    },
    input: {
      subscribe(fn) {
        inputSubs.add(fn);
        return () => inputSubs.delete(fn);
      },
    },
    pushProjection(value) {
      seq++;
      current = { sequence: String(seq), update: String(seq), stream: 'craftsurvive.game', contract: 'craftsurvive.game.v1', value };
      for (const fn of [...projectionSubs]) fn(current);
    },
    emitButton(button, edge = 'pressed') {
      for (const fn of [...inputSubs]) fn({ fact: { kind: 'controller-button', button, edge } });
    },
  };
}

test('Unified Escape/Back (`worlds-escape.ts`) suppresses repeat Escape, intercepts pointer-lock Escape ahead of Pause, and prevents double-close on controller Back (#13195)', async (t) => {
  const escapePath = join(compiledRoot, 'worlds/worlds-escape.js');
  const interactionPath = join(compiledRoot, 'interaction.js');
  const layersPath = join(compiledRoot, 'layers.js');
  if (!existsSync(escapePath) || !existsSync(interactionPath)) {
    t.skip('Run pnpm run check:ui before mounted Escape tests');
    return;
  }

  const { doc, body, win, FakeEvent, FakeElement } = createMiniDom();
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  const prevEl = globalThis.HTMLElement;
  globalThis.document = doc;
  globalThis.window = win;
  globalThis.HTMLElement = FakeElement;

  try {
    const { mountEscape } = await import(pathToFileURL(escapePath).href);
    const { mountInteraction } = await import(pathToFileURL(interactionPath).href);
    const { layers } = await import(pathToFileURL(layersPath).href);

    Object.assign(layers, {
      screen: false, ring: false, menu: false, options: false, title: false,
      town: false, use: false, developer: false, loading: false, scene: false,
    });

    const ports = createFakePorts();
    let mode = 'gameplay';
    let cursorMode = 'pointer-lock';
    let pausedCalls = 0;
    let devOpen = true;
    let useOpen = true;
    let isPaused = false;
    let lastBackConsumed = false;

    const fakeUi = {
      active: () => true,
      interactionMode: () => mode,
      cursorMode: () => cursorMode,
      setInteractionMode(next) { mode = next; },
      focusGameplay() {},
    };

    // Mount worlds-escape BEFORE mountInteraction and downstream keydown/controller listeners (matching main.ts).
    const escape = mountEscape(body, {
      layers: [
        { back: () => { if (!devOpen) return false; devOpen = false; lastBackConsumed = true; return true; } },
        { back: () => { if (!useOpen) return false; useOpen = false; lastBackConsumed = true; return true; } },
      ],
      paused: () => isPaused,
      ui: fakeUi,
      input: {
        subscribe: (obs) => ports.input.subscribe((ev) => {
          lastBackConsumed = false;
          obs(ev);
        }),
      },
    });

    let downstreamEscapes = 0;
    doc.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && !e.defaultPrevented) downstreamEscapes++;
    });

    let downstreamBCloses = 0;
    const unsubDownstream = ports.input.subscribe(({ fact }) => {
      if (fact.kind === 'controller-button' && fact.button === 'button-1' && fact.edge === 'pressed') {
        if (lastBackConsumed) { lastBackConsumed = false; return; }
        downstreamBCloses++;
      }
    });

    doc.pointerLockElement = body;
    const interaction = mountInteraction(fakeUi, { onLockLostInPlay: () => { pausedCalls++; } });

    // 1. Holding Escape closes ONLY the top layer (devOpen), suppressing repeat Escape so neither useOpen nor downstream Pause triggers!
    const esc1 = new FakeEvent('keydown', { key: 'Escape', code: 'Escape', repeat: false });
    doc.dispatchEvent(esc1);
    assert.equal(devOpen, false, 'first Escape closes top layer (developer)');
    assert.equal(useOpen, true, 'first Escape leaves lower layer (use menu) open');
    assert.equal(esc1.defaultPrevented, true, 'handled Escape prevents default');
    assert.equal(downstreamEscapes, 0, 'handled Escape does not fall through to downstream listeners');

    const escRepeat = new FakeEvent('keydown', { key: 'Escape', code: 'Escape', repeat: true });
    doc.dispatchEvent(escRepeat);
    assert.equal(useOpen, true, 'repeat Escape while held MUST NOT close a second layer');
    assert.equal(escRepeat.defaultPrevented, true, 'repeat Escape after handled press is suppressed');
    assert.equal(downstreamEscapes, 0, 'repeat Escape does not fall through to Pause/Options');

    // Releasing Escape re-arms; next fresh press closes useOpen only.
    doc.dispatchEvent(new FakeEvent('keyup', { key: 'Escape', code: 'Escape' }));
    doc.dispatchEvent(new FakeEvent('keydown', { key: 'Escape', code: 'Escape', repeat: false }));
    assert.equal(useOpen, false, 'fresh Escape after keyup closes next layer (use menu)');
    assert.equal(downstreamEscapes, 0, 'closing use menu still does not open Pause');

    // Releasing again with nothing open lets Escape fall through to Pause/navigation.
    doc.dispatchEvent(new FakeEvent('keyup', { key: 'Escape', code: 'Escape' }));
    doc.dispatchEvent(new FakeEvent('keydown', { key: 'Escape', code: 'Escape', repeat: false }));
    assert.equal(downstreamEscapes, 1, 'Escape with no overlay open reaches downstream Pause handler');

    // 2. Pointer-lock Escape when Developer Tools stays open beside gameplay closes Developer Tools without opening Pause!
    devOpen = true;
    mode = 'gameplay';
    cursorMode = 'pointer-lock';
    doc.pointerLockElement = null;
    doc.dispatchEvent(new FakeEvent('pointerlockchange'));
    assert.equal(devOpen, false, 'pointer-lock Escape closes open Developer Tools overlay');
    assert.equal(pausedCalls, 0, 'pointer-lock Escape handled by worlds-escape does NOT trigger Pause menu');

    // 3. Controller Back (button-1) closes Developer Tools and sets lastBackConsumed so downstream screen-navigation does not also close Pause/Pack!
    devOpen = true;
    ports.emitButton('button-1', 'pressed');
    assert.equal(devOpen, false, 'controller Back closes Developer Tools');
    assert.equal(downstreamBCloses, 0, 'coordinated controller Back does not double-close underlying screen');

    ports.emitButton('button-1', 'pressed');
    assert.equal(downstreamBCloses, 1, 'next controller Back reaches underlying screen cleanly');

    // 4. Paused guard (Options / Loading / Confirm open) pauses worlds-escape completely.
    devOpen = true;
    isPaused = true;
    const pausedEsc = new FakeEvent('keydown', { key: 'Escape', code: 'Escape', repeat: false });
    doc.dispatchEvent(pausedEsc);
    assert.equal(devOpen, true, 'worlds-escape does not fire while paused (e.g. Options/Loading/Confirm open)');
    assert.equal(pausedEsc.defaultPrevented, false);

    unsubDownstream();
    interaction.dispose();
    escape.dispose();
  } finally {
    globalThis.document = prevDoc;
    globalThis.window = prevWin;
    globalThis.HTMLElement = prevEl;
  }
});

test('Interactive Use menu (`use-menu.ts` + `worlds-use.ts`) supports click, 1–9, arrows, controller, 350 ms minded hold, and rule-9 spoil guard (#13195)', async (t) => {
  const useMenuPath = join(compiledRoot, 'use-menu.js');
  const layersPath = join(compiledRoot, 'layers.js');
  if (!existsSync(useMenuPath)) {
    t.skip('Run pnpm run check:ui before Use menu tests');
    return;
  }

  const { doc, body, win, FakeEvent, FakeElement, advanceMs } = createMiniDom();
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  const prevEl = globalThis.HTMLElement;
  globalThis.document = doc;
  globalThis.window = win;
  globalThis.HTMLElement = FakeElement;

  try {
    const { mountUseMenu } = await import(pathToFileURL(useMenuPath).href);
    const { layers } = await import(pathToFileURL(layersPath).href);
    layers.use = false;
    layers.changed = () => {};

    const sampleUse = {
      thing: 'bag:1',
      title: 'Ground bag',
      chosen: 0,
      lines: [
        { label: '1', verb: 'take', words: 'Take all', whyNot: '', minded: false },
        { label: '2', verb: 'inspect', words: 'Look inside', whyNot: '', minded: false },
        { label: '3', verb: 'steal', words: 'Take owned goods', whyNot: '', minded: true },
        { label: '4', verb: 'pry', words: 'Pry lock', whyNot: 'Needs a crowbar.', minded: false },
      ],
      said: '',
      keys: '1–9 or click: act',
    };

    const ports = createFakePorts({ worldsUse: null });
    const useMenu = mountUseMenu(body, ports.intents, ports.projection);
    assert.equal(useMenu.isOpen(), false);
    assert.equal(layers.use, false);

    // Push open worldsUse projection -> opens dialog and unlocks cursor via layers.use
    ports.pushProjection({ worldsUse: sampleUse });
    assert.equal(useMenu.isOpen(), true);
    assert.equal(layers.use, true, 'opening worldsUse sets layers.use so cursor unlocks');
    assert.equal(useMenu.element.querySelectorAll('.line').length, 4, 'renders all 4 offered use lines');
    assert.equal(useMenu.element.querySelectorAll('.line')[3].classList.contains('cannot'), true, 'disabled line stays rendered with .cannot');

    // Pressing ArrowDown steps selection via worlds.use { act: 'point' }
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: 'ArrowDown', code: 'ArrowDown' }));
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.use', data: { act: 'point', thing: 'bag:1', line: 1 } });

    // Pressing Digit2 picks line 1 directly with rule-9 verb + words
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '2', code: 'Digit2' }));
    assert.deepEqual(ports.claims.at(-1), {
      intent: 'worlds.use',
      data: { act: 'choose', thing: 'bag:1', line: 1, verb: 'inspect', words: 'Look inside', held: false },
    });

    // Minded action (Digit3): quick tap sends held: false; holding >= 350 ms sends held: true!
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '3', code: 'Digit3' }));
    assert.equal(ports.claims.length, 0, 'minded Digit3 waits for hold or release');
    advanceMs(100);
    doc.dispatchEvent(new FakeEvent('keyup', { key: '3', code: 'Digit3' }));
    assert.deepEqual(ports.claims.at(-1), {
      intent: 'worlds.use',
      data: { act: 'choose', thing: 'bag:1', line: 2, verb: 'steal', words: 'Take owned goods', held: false },
    });

    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '3', code: 'Digit3' }));
    advanceMs(360);
    assert.deepEqual(ports.claims.at(-1), {
      intent: 'worlds.use',
      data: { act: 'choose', thing: 'bag:1', line: 2, verb: 'steal', words: 'Take owned goods', held: true },
    });
    doc.dispatchEvent(new FakeEvent('keyup', { key: '3', code: 'Digit3' }));
    assert.equal(ports.claims.length, 1, 'releasing after fired minded hold does not double-send');

    // Rule-9 spoil guard: if the minded line changes while holding, timer does NOT fire!
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '3', code: 'Digit3' }));
    advanceMs(150);
    ports.pushProjection({
      worldsUse: {
        ...sampleUse,
        lines: sampleUse.lines.map((l, i) => (i === 2 ? { ...l, words: 'Something else now' } : l)),
      },
    });
    advanceMs(300);
    doc.dispatchEvent(new FakeEvent('keyup', { key: '3', code: 'Digit3' }));
    assert.equal(ports.claims.length, 0, 'rule-9 spoil guard cancels minded hold when the line changes underneath');

    // Controller D-pad Down + A choose & back() sends worlds.use { act: 'back' }
    ports.pushProjection({ worldsUse: sampleUse });
    ports.claims.length = 0;
    assert.equal(useMenu.handleButton('button-13'), true);
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.use', data: { act: 'point', thing: 'bag:1', line: 1 } });
    assert.equal(useMenu.handleButton('button-0'), true);
    assert.deepEqual(ports.claims.at(-1), {
      intent: 'worlds.use',
      data: { act: 'choose', thing: 'bag:1', line: 0, verb: 'take', words: 'Take all', held: false },
    });
    assert.equal(useMenu.back(), true);
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.use', data: { act: 'back' } });

    ports.pushProjection({ worldsUse: null });
    assert.equal(useMenu.isOpen(), false);
    assert.equal(layers.use, false, 'closing worldsUse clears layers.use');
    useMenu.dispose();
  } finally {
    globalThis.document = prevDoc;
    globalThis.window = prevWin;
    globalThis.HTMLElement = prevEl;
  }
});

test('Portrait-preserving Town adapts TalkPage (`worlds.talk`) + WordsPage (`worlds.words`) with non-overwriting replies and reachable disabled choices (#13195)', async (t) => {
  const townPath = join(compiledRoot, 'town.js');
  const wordsLogPath = join(compiledRoot, 'words-log.js');
  const layersPath = join(compiledRoot, 'layers.js');
  if (!existsSync(townPath) || !existsSync(wordsLogPath)) {
    t.skip('Run pnpm run check:ui before Town Talk/Words tests');
    return;
  }

  const { doc, body, win, FakeEvent, FakeElement } = createMiniDom();
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  const prevEl = globalThis.HTMLElement;
  globalThis.document = doc;
  globalThis.window = win;
  globalThis.HTMLElement = FakeElement;

  try {
    const { mountTown } = await import(pathToFileURL(townPath).href);
    const { mountWordsLog } = await import(pathToFileURL(wordsLogPath).href);
    const { layers } = await import(pathToFileURL(layersPath).href);
    layers.town = false;
    layers.menu = false;
    layers.changed = () => {};

    const anchors = [];
    const fakeViewport = {
      anchor(name, el) {
        anchors.push({ name, el });
        return () => { anchors.push({ unanchored: name }); };
      },
    };
    const fakeUi = { setCursorMode() {}, setInteractionMode() {}, focusGameplay() {} };
    const ports = createFakePorts({ townOpen: 0 });
    const wordsLog = mountWordsLog(ports.intents, ports.projection);
    const town = mountTown(body, fakeUi, ports.intents, ports.projection, fakeViewport, wordsLog);

    // Open conversation with 3D portrait + TalkPage topics + WordsPage greeting entry
    ports.pushProjection({
      townOpen: 1,
      townSelected: 'inn',
      townSelectedName: "The Gull's Rest",
      townVisit: '1',
      townSpeaker: 'Mara',
      townRole: 'Innkeeper',
      townPortrait: 'town-portrait',
      townSpeech: 'Welcome in from the wind.',
      townOutcome: '',
      townChoices: 'news|Ask for news|Local rumours|1||talk;meal|Take a warm meal|Restores food|0|Already fed today|service',
      worldsTalk: {
        who: '1:inn',
        title: 'Mara',
        chosen: 0,
        topics: [
          { id: 'news', label: '1', words: 'Ask for news', whyNot: '', asked: false },
          { id: 'meal', label: '2', words: 'Take a warm meal', whyNot: 'Already fed today', asked: true },
        ],
        said: '',
        keys: '1–9 or click: ask',
      },
      worldsWords: {
        generation: 1,
        last: 1,
        kept: 300,
        entries: [{ number: 1, kind: 'speech', text: 'Welcome in from the wind.', speaker: 'Mara', wrong: false }],
        open: false,
        atTheLine: false,
        waits: false,
        loads: false,
        doing: null,
        heldBy: null,
        script: null,
        offers: null,
        scroll: null,
      },
    });

    assert.equal(town.isOpen(), true);
    assert.equal(anchors[0]?.name, 'town-portrait', '3D parahuman portrait anchors via viewport.anchor');
    assert.deepEqual(
      ports.claims.find((c) => c.intent === 'worlds.words'),
      { intent: 'worlds.words', data: { act: 'have', generation: 1, last: 1, offerSeq: 0 } },
      'WordsLogReader acknowledges incremental WordsPage entries via worlds.words have',
    );

    const rows = body.querySelectorAll('.wy-choice-row');
    assert.equal(rows.length, 2, 'renders both TalkPage topics in stable order');
    assert.equal(rows[1].disabled, false, 'unavailable topic stays focusable (NOT HTML disabled)');
    assert.equal(rows[1].getAttribute('aria-disabled'), 'true', 'unavailable topic marks aria-disabled="true"');
    assert.equal(rows[1].classList.contains('is-asked'), true, 'asked topic gets .is-asked');
    assert.ok(rows[1].textContent.includes('✓'), 'asked topic shows non-colour ✓ mark');
    assert.ok(rows[1].textContent.includes('Already fed today'), 'unavailable topic states why');

    // Pressing Digit1 chooses topic 0 via worlds.talk (rule 9 id + words)
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '1', code: 'Digit1' }));
    assert.deepEqual(ports.claims.at(-1), {
      intent: 'worlds.talk',
      data: { act: 'choose', who: '1:inn', line: 0, id: 'news', words: 'Ask for news' },
    });

    // Second turn arrives: earlier greeting stays preserved in scrollable .wy-town-log instead of vanishing!
    ports.pushProjection({
      townOpen: 1,
      townSelected: 'inn',
      townSelectedName: "The Gull's Rest",
      townVisit: '1',
      townSpeaker: 'Mara',
      townRole: 'Innkeeper',
      townPortrait: 'town-portrait',
      townSpeech: 'The coast road has flooded near the old jetty.',
      townOutcome: '',
      townChoices: 'news|Ask for news|Local rumours|1||talk;meal|Take a warm meal|Restores food|0|Already fed today|service',
      worldsTalk: {
        who: '1:inn',
        title: 'Mara',
        chosen: 0,
        topics: [
          { id: 'news', label: '1', words: 'Ask for news', whyNot: '', asked: true },
          { id: 'meal', label: '2', words: 'Take a warm meal', whyNot: 'Already fed today', asked: true },
        ],
        said: '',
        keys: '1–9 or click: ask',
      },
      worldsWords: {
        generation: 1,
        last: 2,
        kept: 300,
        entries: [{ number: 2, kind: 'speech', text: 'The coast road has flooded near the old jetty.', speaker: 'Mara', wrong: false }],
        open: false,
        atTheLine: false,
        waits: false,
        loads: false,
        doing: null,
        heldBy: null,
        script: null,
        offers: null,
        scroll: null,
      },
    });

    const logEl = body.querySelector('.wy-town-log');
    assert.ok(logEl && !logEl.hidden, 'earlier greeting appears in non-overwriting scrollable .wy-town-log');
    assert.ok(logEl.textContent.includes('Welcome in from the wind.'), 'earlier answer is preserved after asking a new question');
    assert.ok(body.querySelector('.wy-town-speech')?.textContent.includes('coast road'), 'latest reply shows in primary speech line');

    // Back emits worlds.talk { act: 'back' }
    ports.claims.length = 0;
    town.back();
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.talk', data: { act: 'back' } });

    town.dispose();
    wordsLog.dispose();
  } finally {
    globalThis.document = prevDoc;
    globalThis.window = prevWin;
    globalThis.HTMLElement = prevEl;
  }
});
