/**
 * Mounted behavioral tests for Rusty Worlds v0.1.110-dev screen adoption (#13195 / #13150):
 * 1. Unified Escape / pointer-lock Escape / repeat-Escape suppression / controller Back (`worlds-escape.ts`)
 * 2. Interactive multi-offer Use radial (`CommandsPage` / `worlds-commands.ts` / `use-menu.ts`: click, 1-8, arrows,
 *    controller, inline Number… picker, 350 ms minded hold-to-confirm, rule-9 spoil guard, and prompt suppression)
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
      this.value = '';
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
    get childElementCount() { return this.children.filter((c) => typeof c !== 'string').length; }
    get firstElementChild() { return this.children.find((c) => typeof c !== 'string') ?? null; }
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
    closest(selector) {
      const attr = selector.startsWith('[') && selector.endsWith(']') ? selector.slice(1, -1) : null;
      const cls = selector.startsWith('.') ? selector.slice(1) : null;
      let cur = this;
      while (cur) {
        if (attr && cur.attrs.has(attr)) return cur;
        if (cls && cur.classList.contains(cls)) return cur;
        cur = cur.parentElement;
      }
      return null;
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
    blur() { if (activeElement === this) activeElement = null; }
    getBoundingClientRect() { return { left: 0, top: 0, width: 0, height: 0, right: 0, bottom: 0 }; }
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
    createTextNode(text) { return String(text ?? ''); },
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

test('Interactive Use radial (`use-menu.ts` + `worlds-commands.ts`) supports click, 1–8, arrows skipping null slots, controller, inline Number…, 350 ms minded hold, and rule-9 spoil guard (#13195, #13243)', async (t) => {
  const useMenuPath = join(compiledRoot, 'use-menu.js');
  const layersPath = join(compiledRoot, 'layers.js');
  if (!existsSync(useMenuPath)) {
    t.skip('Run pnpm run check:ui before Use radial tests');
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

    const sampleCommands = {
      title: 'Ground bag',
      hasBack: false,
      pointed: 1,
      lines: [
        null,
        { label: '2', words: 'Look inside', whyNot: '', opens: false, key: null, minded: false, holding: false },
        null,
        { label: '4', words: 'Take all', whyNot: '', opens: false, key: null, minded: false, holding: false },
        { label: '5', words: 'Take owned goods', whyNot: '', opens: false, key: null, minded: true, holding: false },
        null,
        null,
        { label: '8', words: 'Pry lock', whyNot: 'Needs a crowbar.', opens: false, key: null, minded: false, holding: false },
      ],
      said: '',
      keys: '1–8 or click: act',
      buttons: [],
      number: null,
    };

    const ports = createFakePorts({ worldsCommands: null });
    const useMenu = mountUseMenu(body, ports.intents, ports.projection);
    assert.equal(useMenu.isOpen(), false);
    assert.equal(layers.use, false);

    // Push open worldsCommands projection -> opens radial and unlocks cursor via layers.use
    ports.pushProjection({ worldsCommands: sampleCommands });
    assert.equal(useMenu.isOpen(), true);
    assert.equal(layers.use, true, 'opening worldsCommands sets layers.use so cursor unlocks');
    assert.equal(useMenu.element.querySelectorAll('.line').length, 8, 'renders all 8 clock slots');
    assert.equal(useMenu.element.querySelectorAll('.line')[0].classList.contains('empty'), true, 'unused clock direction marks .empty');
    assert.equal(useMenu.element.querySelectorAll('.line')[7].classList.contains('cannot'), true, 'disabled slice stays rendered with .cannot');

    // Pressing ArrowDown steps past null slot 2 to next non-null slot 3 via worlds.commands { act: 'point' }
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: 'ArrowDown', code: 'ArrowDown' }));
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.commands', data: { act: 'point', line: 3, words: 'Take all' } });

    // Pressing Digit1 on an empty (null) slot does nothing; Digit4 picks slot 3 directly with rule-9 words
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '1', code: 'Digit1' }));
    assert.equal(ports.claims.length, 0, 'digit on empty null clock slot is ignored');
    doc.dispatchEvent(new FakeEvent('keydown', { key: '4', code: 'Digit4' }));
    assert.deepEqual(ports.claims.at(-1), {
      intent: 'worlds.commands',
      data: { act: 'choose', line: 3, words: 'Take all', held: false },
    });

    // Minded action (Digit5 -> slot 4): quick tap sends held: false; holding >= 350 ms sends held: true!
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '5', code: 'Digit5' }));
    assert.equal(ports.claims.length, 0, 'minded Digit5 waits for hold or release');
    advanceMs(100);
    doc.dispatchEvent(new FakeEvent('keyup', { key: '5', code: 'Digit5' }));
    assert.deepEqual(ports.claims.at(-1), {
      intent: 'worlds.commands',
      data: { act: 'choose', line: 4, words: 'Take owned goods', held: false },
    });

    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '5', code: 'Digit5' }));
    advanceMs(360);
    assert.deepEqual(ports.claims.at(-1), {
      intent: 'worlds.commands',
      data: { act: 'choose', line: 4, words: 'Take owned goods', held: true },
    });
    doc.dispatchEvent(new FakeEvent('keyup', { key: '5', code: 'Digit5' }));
    assert.equal(ports.claims.length, 1, 'releasing after fired minded hold does not double-send');

    // Rule-9 spoil guard: if the minded slice changes while holding, timer does NOT fire!
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '5', code: 'Digit5' }));
    advanceMs(150);
    ports.pushProjection({
      worldsCommands: {
        ...sampleCommands,
        lines: sampleCommands.lines.map((l, i) => (i === 4 && l ? { ...l, words: 'Something else now' } : l)),
      },
    });
    advanceMs(300);
    doc.dispatchEvent(new FakeEvent('keyup', { key: '5', code: 'Digit5' }));
    assert.equal(ports.claims.length, 0, 'rule-9 spoil guard cancels minded hold when the slice changes underneath');

    // Controller D-pad Down + A choose & back() sends worlds.commands { act: 'back' }
    ports.pushProjection({ worldsCommands: sampleCommands });
    ports.claims.length = 0;
    assert.equal(useMenu.handleButton('button-13'), true);
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.commands', data: { act: 'point', line: 3, words: 'Take all' } });
    assert.equal(useMenu.handleButton('button-0'), true);
    assert.deepEqual(ports.claims.at(-1), {
      intent: 'worlds.commands',
      data: { act: 'choose', line: 1, words: 'Look inside', held: false },
    });

    // Inline Number… picker controller step & confirm + back()
    ports.pushProjection({
      worldsCommands: {
        ...sampleCommands,
        hasBack: true,
        number: { title: 'Take rations', unit: 'how many', least: 1, most: 10, value: 5, whole: true, minded: false, typed: null, verb: 'Take', types: false },
      },
    });
    ports.claims.length = 0;
    assert.equal(useMenu.handleButton('button-12'), true);
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.commands', data: { act: 'number-step', step: 1 } });
    assert.equal(useMenu.handleButton('button-0'), true);
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.commands', data: { act: 'number-confirm', value: 5, typed: null, held: false } });
    assert.equal(useMenu.back(), true);
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.commands', data: { act: 'back' } });

    ports.pushProjection({ worldsCommands: null });
    assert.equal(useMenu.isOpen(), false);
    assert.equal(layers.use, false, 'closing worldsCommands clears layers.use');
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

test('Moving selection during a minded Use-key or controller hold cancels confirmation while direct digit holds survive (#13195 R13195-1)', async (t) => {
  if (!existsSync(join(compiledRoot, 'use-menu.js'))) {
    t.skip('Run pnpm run check:ui first to emit compiled JS');
    return;
  }
  const { doc, win, body, FakeElement, FakeEvent, advanceMs } = createMiniDom();
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  const prevEl = globalThis.HTMLElement;
  globalThis.document = doc;
  globalThis.window = win;
  globalThis.HTMLElement = FakeElement;

  try {
    const { mountUseMenu } = await import(pathToFileURL(join(compiledRoot, 'use-menu.js')).href);

    const sampleCommands = {
      title: 'Traveler pack',
      hasBack: false,
      pointed: 2,
      lines: [
        { label: '1', words: 'Take all', whyNot: '', opens: false, key: null, minded: false, holding: false },
        { label: '2', words: 'Look inside', whyNot: '', opens: false, key: null, minded: false, holding: false },
        { label: '3', words: 'Take owned goods', whyNot: '', opens: false, key: null, minded: true, holding: false },
        { label: '4', words: 'Pry lock', whyNot: 'Needs a crowbar.', opens: false, key: null, minded: false, holding: false },
      ],
      said: '',
      keys: '1–8 or click: act',
      buttons: [],
      number: null,
    };

    const ports = createFakePorts({ worldsCommands: sampleCommands });
    const useMenu = mountUseMenu(body, ports.intents, ports.projection);

    // 1. Controller A hold on minded pointed=2 -> move down & project pointed=3 (unchanged lines) before 350 ms -> cancels!
    ports.claims.length = 0;
    assert.equal(useMenu.handleButton('button-0'), true);
    advanceMs(100);
    assert.equal(useMenu.handleButton('button-13'), true);
    ports.pushProjection({ worldsCommands: { ...sampleCommands, pointed: 3 } });
    advanceMs(350);
    useMenu.handleButtonRelease('button-0');
    assert.equal(
      ports.claims.some((c) => c.intent === 'worlds.commands' && c.data?.act === 'choose'),
      false,
      'moving selection away during controller A hold must cancel minded confirmation through release',
    );

    // 2. Selection-based Use key (KeyE) hold on minded pointed=2 -> projected pointed=3 (unchanged lines) -> cancels!
    ports.pushProjection({ worldsCommands: sampleCommands });
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: 'e', code: 'KeyE' }));
    advanceMs(120);
    ports.pushProjection({ worldsCommands: { ...sampleCommands, pointed: 3 } });
    advanceMs(350);
    doc.dispatchEvent(new FakeEvent('keyup', { key: 'e', code: 'KeyE' }));
    assert.equal(
      ports.claims.some((c) => c.intent === 'worlds.commands' && c.data?.act === 'choose'),
      false,
      'moving selection away during Use-key hold must cancel minded confirmation through release',
    );

    // 3. Direct Digit3 hold on minded slice 2 -> projected pointed=3 (unchanged lines) -> still confirms slice 2!
    ports.pushProjection({ worldsCommands: sampleCommands });
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '3', code: 'Digit3' }));
    advanceMs(120);
    ports.pushProjection({ worldsCommands: { ...sampleCommands, pointed: 3 } });
    advanceMs(300);
    assert.deepEqual(
      ports.claims.at(-1),
      {
        intent: 'worlds.commands',
        data: { act: 'choose', line: 2, words: 'Take owned goods', held: true },
      },
      'direct digit hold must still confirm its addressed slice when pointed moves elsewhere',
    );
    doc.dispatchEvent(new FakeEvent('keyup', { key: '3', code: 'Digit3' }));

    useMenu.dispose();
  } finally {
    globalThis.document = prevDoc;
    globalThis.window = prevWin;
    globalThis.HTMLElement = prevEl;
  }
});

test('WordsLogReader accepts and acknowledges a second world transcript after a full 64+ entry batch (#13195 R13195-2)', async (t) => {
  if (!existsSync(join(compiledRoot, 'words-log.js'))) {
    t.skip('Run pnpm run check:ui first to emit compiled JS');
    return;
  }
  const { mountWordsLog } = await import(pathToFileURL(join(compiledRoot, 'words-log.js')).href);

  const makeWords = (generation, last, entries) => ({
    generation,
    last,
    kept: 300,
    entries,
    open: false,
    atTheLine: false,
    waits: false,
    loads: false,
    doing: null,
    heldBy: null,
    script: null,
    offers: null,
    scroll: null,
  });

  const ports = createFakePorts({ worldsWords: null });
  const wordsLog = mountWordsLog(ports.intents, ports.projection);

  // World 1: full 64-entry batch + overflow to 70 entries, all acknowledged.
  const firstBatch = Array.from({ length: 64 }, (_, i) => ({
    number: i + 1, kind: 'notice', text: `Old world line ${i + 1}`, speaker: null, wrong: false,
  }));
  ports.pushProjection({ worldsWords: makeWords(0, 70, firstBatch) });
  assert.deepEqual(ports.claims.at(-1), {
    intent: 'worlds.words',
    data: { act: 'have', generation: 0, last: 64, offerSeq: 0 },
  });

  const restBatch = Array.from({ length: 6 }, (_, i) => ({
    number: 65 + i, kind: 'notice', text: `Old world line ${65 + i}`, speaker: null, wrong: false,
  }));
  ports.pushProjection({ worldsWords: makeWords(0, 70, restBatch) });
  assert.equal(wordsLog.lastNumber(), 70);

  // World teardown / title publishes null worldsWords.
  ports.pushProjection({ worldsWords: null });

  // World 2: ResetForWorld increments TextLog.Generation (0 -> 1); first greeting starts at number 1.
  ports.claims.length = 0;
  ports.pushProjection({
    worldsWords: makeWords(1, 1, [
      { number: 1, kind: 'speech', text: 'Welcome to the new coast.', speaker: 'Sora', wrong: false },
    ]),
  });
  assert.equal(wordsLog.generation(), 1);
  assert.equal(wordsLog.lastNumber(), 1);
  assert.deepEqual(wordsLog.entries().map((e) => e.text), ['Welcome to the new coast.']);
  assert.deepEqual(ports.claims.at(-1), {
    intent: 'worlds.words',
    data: { act: 'have', generation: 1, last: 1, offerSeq: 0 },
  });

  // World 2 subsequent reply is accepted and acknowledged.
  ports.claims.length = 0;
  ports.pushProjection({
    worldsWords: makeWords(1, 2, [
      { number: 2, kind: 'speech', text: 'The ferry crosses at dawn.', speaker: 'Sora', wrong: false },
    ]),
  });
  assert.equal(wordsLog.lastNumber(), 2);
  assert.deepEqual(wordsLog.entries().map((e) => e.text), ['Welcome to the new coast.', 'The ferry crosses at dawn.']);
  assert.deepEqual(ports.claims.at(-1), {
    intent: 'worlds.words',
    data: { act: 'have', generation: 1, last: 2, offerSeq: 0 },
  });

  wordsLog.dispose();
});

test('Escape/Back closes only the visible top layer over Use menu and shortcuts cannot stack Player Menu over Use (#13195 R13195-3)', async (t) => {
  if (!existsSync(join(compiledRoot, 'use-menu.js')) || !existsSync(join(compiledRoot, 'worlds/worlds-escape.js'))) {
    t.skip('Run pnpm run check:ui first to emit compiled JS');
    return;
  }
  const { doc, win, body, FakeElement, FakeEvent } = createMiniDom();
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  const prevEl = globalThis.HTMLElement;
  globalThis.document = doc;
  globalThis.window = win;
  globalThis.HTMLElement = FakeElement;

  try {
    const { mountUseMenu } = await import(pathToFileURL(join(compiledRoot, 'use-menu.js')).href);
    const { mountEscape } = await import(pathToFileURL(join(compiledRoot, 'worlds/worlds-escape.js')).href);

    let playerMenuOpen = true;
    const ports = createFakePorts({
      worldsCommands: {
        title: 'Supply crate',
        hasBack: false,
        pointed: 0,
        lines: [{ label: '1', words: 'Open crate', whyNot: '', opens: false, key: null, minded: false, holding: false }],
        said: '',
        keys: '1–8 or click: act',
        buttons: [],
        number: null,
      },
    });
    const useMenu = mountUseMenu(body, ports.intents, ports.projection, {
      busy: () => playerMenuOpen,
    });

    const escape = mountEscape(body, {
      layers: [
        useMenu,
        {
          back() {
            if (!playerMenuOpen) return false;
            playerMenuOpen = false;
            return true;
          },
        },
      ],
    });

    // First Escape while Character/Player Menu is on top closes ONLY the visible top layer, NOT the Use radial underneath!
    ports.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: 'Escape', code: 'Escape' }));
    doc.dispatchEvent(new FakeEvent('keyup', { key: 'Escape', code: 'Escape' }));
    assert.equal(playerMenuOpen, false, 'first Escape closes the visible top Player Menu');
    assert.equal(ports.claims.length, 0, 'first Escape must NOT dismiss the underlying Use radial while busy');

    // Second Escape (now that Player Menu is closed and Use radial is topmost) dismisses the Use radial!
    doc.dispatchEvent(new FakeEvent('keydown', { key: 'Escape', code: 'Escape' }));
    doc.dispatchEvent(new FakeEvent('keyup', { key: 'Escape', code: 'Escape' }));
    assert.deepEqual(ports.claims.at(-1), { intent: 'worlds.commands', data: { act: 'back' } });

    // Source guardrail: Player Menu shortcuts also forbid stacking over an open Use menu (`!layers.use`).
    const screensSrc = readFileSync(join(repoRoot, 'src/ui/screens.ts'), 'utf8');
    assert.match(screensSrc, /canTriggerShortcut\s*=\s*\(\)\s*:\s*boolean\s*=>[\s\S]*?!layers\.use\b/);

    escape.dispose();
    useMenu.dispose();
  } finally {
    globalThis.document = prevDoc;
    globalThis.window = prevWin;
    globalThis.HTMLElement = prevEl;
  }
});

test('Use and Talk badges stay synchronized with fixed 1–9 handlers after swapping hotbar slots (#13195 R13195-4)', async (t) => {
  if (!existsSync(join(compiledRoot, 'use-menu.js')) || !existsSync(join(compiledRoot, 'town.js'))) {
    t.skip('Run pnpm run check:ui first to emit compiled JS');
    return;
  }
  const { doc, win, body, FakeElement, FakeEvent } = createMiniDom();
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  const prevEl = globalThis.HTMLElement;
  globalThis.document = doc;
  globalThis.window = win;
  globalThis.HTMLElement = FakeElement;

  try {
    const { createLiveBindings } = await import(pathToFileURL(join(compiledRoot, 'bindings.js')).href);
    const { mountUseMenu } = await import(pathToFileURL(join(compiledRoot, 'use-menu.js')).href);
    const { mountTown } = await import(pathToFileURL(join(compiledRoot, 'town.js')).href);

    // Simulate swapped Hotbar 1 <-> Hotbar 2 bindings on the live options port.
    const fakeOptions = {
      readControlScheme() {
        return {
          bindings: [
            { action: 'hotbar1', key: 'Digit2', button: '', mouse: -1 },
            { action: 'hotbar2', key: 'Digit1', button: '', mouse: -1 },
            { action: 'use', key: 'KeyE', button: 'button-0', mouse: -1 },
          ],
        };
      },
      subscribeControlScheme() { return () => {}; },
    };
    const bindings = createLiveBindings(fakeOptions);

    // 1. C# binds CommandsPage and TalkPage with shared default 1–8 / 1–9 labels, NOT HotbarNumberLabel.
    const productSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/CraftSurviveProduct.cs'), 'utf8');
    assert.doesNotMatch(productSrc, /HotbarNumberLabel/, 'Use radial and Talk must not relabel numbered choices from rebound Hotbar slots');
    assert.match(productSrc, /BindWorldsCommands\(values => worldThings\.WriteUseMenu\(values, keys: UseMenuKeysHelp\(\), types: !playerInput\.OnController\)\)/);
    assert.match(productSrc, /BindWorldsTalk\(values => townTalk\.Write\(values, keys: TalkKeysHelp\(\)\)\)/);

    // 2. Use radial badges "1" and "2" match Digit1 -> line 0 and Digit2 -> line 1 even with swapped hotbar bindings.
    const usePorts = createFakePorts({
      worldsCommands: {
        title: 'Supply crate',
        hasBack: false,
        pointed: 0,
        lines: [
          { label: '1', words: 'Open crate', whyNot: '', opens: false, key: null, minded: false, holding: false },
          { label: '2', words: 'Inspect crate', whyNot: '', opens: false, key: null, minded: false, holding: false },
        ],
        said: '',
        keys: '1–8 or click: act',
        buttons: [],
        number: null,
      },
    });
    const useMenu = mountUseMenu(body, usePorts.intents, usePorts.projection, { bindings });
    const useBadges = Array.from(useMenu.element.querySelectorAll('.number')).map((el) => el.textContent);
    assert.deepEqual(useBadges, ['1', '2']);
    usePorts.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '1', code: 'Digit1' }));
    assert.equal(usePorts.claims.at(-1)?.data?.line, 0, 'Digit1 selects choice labeled 1');
    doc.dispatchEvent(new FakeEvent('keydown', { key: '2', code: 'Digit2' }));
    assert.equal(usePorts.claims.at(-1)?.data?.line, 1, 'Digit2 selects choice labeled 2');
    useMenu.dispose();

    // 3. Talk badges "1" and "2" match Digit1 -> topic 0 and Digit2 -> topic 1 even with swapped hotbar bindings.
    const talkPorts = createFakePorts({
      townOpen: 1,
      townSelected: 'inn',
      townSelectedName: "The Gull's Rest",
      townVisit: '1',
      townSpeaker: 'Mara',
      townRole: 'Innkeeper',
      townPortrait: '',
      townSpeech: 'Good evening.',
      townOutcome: '',
      townChoices: 'news|Ask for news|Local rumours|1||talk;meal|Take a warm meal|Restores food|1||service',
      worldsTalk: {
        who: '1:inn',
        title: 'Mara',
        chosen: 0,
        topics: [
          { id: 'news', label: '1', words: 'Ask for news', whyNot: '', asked: false },
          { id: 'meal', label: '2', words: 'Take a warm meal', whyNot: '', asked: false },
        ],
        said: '',
        keys: '1–9 or click: ask',
      },
    });
    const town = mountTown(body, talkPorts.ui, talkPorts.intents, talkPorts.projection, undefined, undefined);
    const talkBadges = Array.from(body.querySelectorAll('.wy-choice-num')).map((el) => el.textContent);
    assert.deepEqual(talkBadges, ['1', '2']);
    talkPorts.claims.length = 0;
    doc.dispatchEvent(new FakeEvent('keydown', { key: '1', code: 'Digit1' }));
    assert.equal(talkPorts.claims.at(-1)?.data?.id, 'news', 'Digit1 selects talk topic labeled 1');
    doc.dispatchEvent(new FakeEvent('keydown', { key: '2', code: 'Digit2' }));
    assert.equal(talkPorts.claims.at(-1)?.data?.id, 'meal', 'Digit2 selects talk topic labeled 2');
    town.dispose();
  } finally {
    globalThis.document = prevDoc;
    globalThis.window = prevWin;
    globalThis.HTMLElement = prevEl;
  }
});

test('Resting Words console (`mountWordsConsole` via `words-log.ts`) respects setCovered across play, menu, close, and Town with single acks (#13243 R13243-2)', async (t) => {
  const wordsLogPath = join(compiledRoot, 'words-log.js');
  const townPath = join(compiledRoot, 'town.js');
  const layersPath = join(compiledRoot, 'layers.js');
  if (!existsSync(wordsLogPath) || !existsSync(townPath)) {
    t.skip('Run pnpm run check:ui before resting Words console tests');
    return;
  }

  const { doc, body, win, FakeElement } = createMiniDom();
  const prevDoc = globalThis.document;
  const prevWin = globalThis.window;
  const prevEl = globalThis.HTMLElement;
  globalThis.document = doc;
  globalThis.window = win;
  globalThis.HTMLElement = FakeElement;

  try {
    const { mountWordsLog } = await import(pathToFileURL(wordsLogPath).href);
    const { mountTown } = await import(pathToFileURL(townPath).href);
    const { layers } = await import(pathToFileURL(layersPath).href);
    Object.assign(layers, {
      screen: false, ring: false, menu: false, options: false, title: false,
      town: false, use: false, developer: false, loading: false, scene: false,
    });

    const makeWords = (generation, last, entries) => ({
      generation,
      last,
      kept: 300,
      entries,
      open: false,
      atTheLine: false,
      waits: false,
      loads: false,
      doing: null,
      heldBy: null,
      script: null,
      offers: null,
      scroll: null,
    });

    const ports = createFakePorts({ townOpen: 0 });
    const fakeUi = { setCursorMode() {}, setInteractionMode() {}, focusGameplay() {} };
    let menuOpen = false;
    let townOpen = false;

    const wordsLog = mountWordsLog(ports.intents, ports.projection, {
      host: body,
      quietMs: 0,
    });
    const town = mountTown(body, fakeUi, ports.intents, ports.projection, undefined, wordsLog);

    const syncCoverage = () => {
      const covered = menuOpen;
      body.classList.toggle('is-town', townOpen);
      wordsLog.setCovered(covered);
      wordsLog.setUnlocked(!covered && townOpen);
    };
    layers.changed = () => {
      townOpen = layers.town;
      syncCoverage();
    };

    assert.ok(wordsLog.element !== null, 'mountWordsLog mounts the real .worlds-words resting console');
    assert.equal(wordsLog.element.classList.contains('worlds-words'), true);

    // 1. In play: resting log becomes visible when an entry arrives, with EXACTLY ONE `have` ack (no duplicates).
    ports.claims.length = 0;
    ports.pushProjection({
      townOpen: 0,
      worldsWords: makeWords(1, 1, [
        { number: 1, kind: 'notice', text: 'You light the lantern.', speaker: null, wrong: false },
      ]),
    });
    syncCoverage();
    assert.equal(wordsLog.element.hidden, false, 'resting log is visible in play');
    assert.equal(wordsLog.element.classList.contains('covered'), false, 'resting log is uncovered in play');
    assert.equal(wordsLog.element.classList.contains('unlocked'), false, 'resting log stays passive/locked in play');
    assert.ok(wordsLog.element.textContent.includes('You light the lantern.'), 'resting log renders entry text');
    const playAcks = ports.claims.filter((c) => c.intent === 'worlds.words');
    assert.deepEqual(playAcks, [{ intent: 'worlds.words', data: { act: 'have', generation: 1, last: 1, offerSeq: 0 } }],
      'resting console sends exactly one worlds.words have ack with zero duplicates');

    // 2. With a menu/pack open: setCovered(true) hides the resting log while new entries still buffer with single ack.
    menuOpen = true;
    syncCoverage();
    assert.equal(wordsLog.element.classList.contains('covered'), true, 'opening a menu covers the resting log');
    wordsLog.element.classList.add('quiet');
    ports.claims.length = 0;
    ports.pushProjection({
      townOpen: 0,
      worldsWords: makeWords(1, 2, [
        { number: 2, kind: 'deed', text: 'Packed 4 bandages.', speaker: null, wrong: false },
      ]),
    });
    const coveredAcks = ports.claims.filter((c) => c.intent === 'worlds.words');
    assert.deepEqual(coveredAcks, [{ intent: 'worlds.words', data: { act: 'have', generation: 1, last: 2, offerSeq: 0 } }],
      'entries arriving while covered send exactly one have ack');

    // 3. After closing the menu: setCovered(false) reveals and wakes the resting log with what arrived while covered.
    menuOpen = false;
    syncCoverage();
    assert.equal(wordsLog.element.classList.contains('covered'), false, 'closing menu uncovers the resting log');
    assert.equal(wordsLog.element.classList.contains('quiet'), false, 'uncovering wakes the resting log');
    assert.equal(wordsLog.element.hidden, false, 'resting log stays visible after closing menu');
    assert.ok(wordsLog.element.textContent.includes('Packed 4 bandages.'), 'entries received while covered show after close');

    // 4. During Town conversation: resting log remains uncovered & unlocked while Town keeps its transcript with single acks.
    ports.claims.length = 0;
    ports.pushProjection({
      townOpen: 1,
      townSelected: 'inn',
      townSelectedName: "The Gull's Rest",
      townVisit: '1',
      townSpeaker: 'Mara',
      townRole: 'Innkeeper',
      townPortrait: '',
      townSpeech: 'Warm soup by the hearth.',
      townOutcome: '',
      townChoices: 'news|Ask for news|Local rumours|1||talk',
      worldsTalk: {
        who: '1:inn',
        title: 'Mara',
        chosen: 0,
        topics: [{ id: 'news', label: '1', words: 'Ask for news', whyNot: '', asked: false }],
        said: '',
        keys: '1–9 or click: ask',
      },
      worldsWords: makeWords(1, 3, [
        { number: 3, kind: 'speech', text: 'Warm soup by the hearth.', speaker: 'Mara', wrong: false },
      ]),
    });
    assert.equal(town.isOpen(), true, 'Town conversation is open');
    assert.equal(body.classList.contains('is-town'), true, 'shell marks .is-town while Town is open so resting log docks clear of Town panel');
    assert.equal(wordsLog.element.classList.contains('covered'), false, 'resting log stays uncovered during Town conversation');
    assert.equal(wordsLog.element.classList.contains('unlocked'), true, 'resting log unlocks for scrolling during Town conversation');
    assert.ok(wordsLog.element.textContent.includes('Warm soup by the hearth.'), 'resting log shows Town speech');
    const townAcks = ports.claims.filter((c) => c.intent === 'worlds.words');
    assert.deepEqual(townAcks, [{ intent: 'worlds.words', data: { act: 'have', generation: 1, last: 3, offerSeq: 0 } }],
      'Town + resting console still emit exactly one worlds.words have ack');

    // Second Town reply verifies Town transcript preserves earlier speech alongside resting log.
    ports.claims.length = 0;
    ports.pushProjection({
      townOpen: 1,
      townSelected: 'inn',
      townSelectedName: "The Gull's Rest",
      townVisit: '1',
      townSpeaker: 'Mara',
      townRole: 'Innkeeper',
      townPortrait: '',
      townSpeech: 'The upriver ferry is overdue.',
      townOutcome: '',
      townChoices: 'news|Ask for news|Local rumours|1||talk',
      worldsTalk: {
        who: '1:inn',
        title: 'Mara',
        chosen: 0,
        topics: [{ id: 'news', label: '1', words: 'Ask for news', whyNot: '', asked: true }],
        said: '',
        keys: '1–9 or click: ask',
      },
      worldsWords: makeWords(1, 4, [
        { number: 4, kind: 'speech', text: 'The upriver ferry is overdue.', speaker: 'Mara', wrong: false },
      ]),
    });
    const townLog = body.querySelector('.wy-town-log');
    assert.equal(townLog.hidden, false, 'Town transcript renders earlier replies');
    assert.ok(townLog.textContent.includes('Warm soup by the hearth.'), 'Town transcript preserves greeting');
    assert.equal(ports.claims.filter((c) => c.intent === 'worlds.words').length, 1, 'second Town turn still sends single ack');

    // Leaving Town clears .is-town and returns resting log to passive locked play mode.
    ports.pushProjection({
      townOpen: 0,
      worldsWords: makeWords(1, 4, []),
    });
    assert.equal(town.isOpen(), false, 'Town conversation closes cleanly');
    assert.equal(body.classList.contains('is-town'), false, 'leaving Town removes .is-town so resting log returns to play dock');
    assert.equal(wordsLog.element.classList.contains('unlocked'), false, 'leaving Town re-locks resting log');

    town.dispose();
    wordsLog.dispose();
  } finally {
    globalThis.document = prevDoc;
    globalThis.window = prevWin;
    globalThis.HTMLElement = prevEl;
  }
});
