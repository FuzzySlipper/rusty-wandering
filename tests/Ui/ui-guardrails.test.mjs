import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { registerHooks } from 'node:module';
import { homedir } from 'node:os';
import { join, resolve } from 'node:path';
import test from 'node:test';
import { pathToFileURL } from 'node:url';

const repoRoot = resolve(import.meta.dirname, '..', '..');
const uiRoot = join(repoRoot, 'src', 'ui');
const compiledRoot = join(uiRoot, 'generated', 'source');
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

/** Diagnostic-only modules mounted outside `.wy-hud` (allowed to use monospace/browser tools). */
const DIAGNOSTIC_FILES = new Set([
  'developer.ts',
  'actions.ts',
  'casting.ts',
  'hud.ts',
  'dom.ts',
]);

const gameUiTsFiles = readdirSync(uiRoot)
  .filter((name) => name.endsWith('.ts') && !DIAGNOSTIC_FILES.has(name));

const cssFiles = readdirSync(uiRoot)
  .filter((name) => name.endsWith('.css'));

test('central stylesheets and bundled static woff2 fonts exist', () => {
  for (const sheet of ['tokens.css', 'layout.css', 'skin.css']) {
    assert.ok(existsSync(join(uiRoot, sheet)), `Missing required stylesheet src/ui/${sheet}`);
  }

  const tokens = readFileSync(join(uiRoot, 'tokens.css'), 'utf8');
  const fontUrls = [...tokens.matchAll(/url\(['"]?(fonts\/[^'")]+)['"]?\)/g)].map((m) => m[1]);
  assert.ok(fontUrls.length >= 6, 'Expected at least 6 static .woff2 font weights declared in tokens.css');

  for (const rel of fontUrls) {
    const full = join(uiRoot, rel);
    assert.ok(existsSync(full), `Missing bundled font file src/ui/${rel}`);
    const bytes = readFileSync(full);
    assert.equal(bytes.subarray(0, 4).toString('ascii'), 'wOF2', `Font ${rel} must be a valid woff2 binary`);
  }

  const fontDir = join(uiRoot, 'fonts');
  const licenses = readdirSync(fontDir).filter((name) => name.endsWith('-OFL.txt'));
  assert.ok(licenses.length >= 3, 'Expected SIL OFL license files alongside bundled fonts');
});

test('CSS stylesheets obey Servo compatibility rules (no :has() or ::backdrop) and ban browser fallback fonts (#11782 R11782-4)', () => {
  const bannedCssFonts = [
    /\bsystem-ui\b/,
    /\bui-monospace\b/,
    /-apple-system/,
    /BlinkMacSystemFont/,
    /\bSegoe UI\b/,
    /\bRoboto\b/,
    /\bHelvetica Neue\b/,
    /\bArial\b/,
  ];
  for (const file of cssFiles) {
    const body = readFileSync(join(uiRoot, file), 'utf8');
    const stripped = body.replace(/\/\*[\s\S]*?\*\//g, '');
    assert.ok(!/:has\s*\(/.test(stripped), `${file} must not use :has() (unsupported in Servo)`);
    assert.ok(!/::backdrop\b/.test(stripped), `${file} must not use ::backdrop (use --wy-scrim spread shadow)`);
    for (const pattern of bannedCssFonts) {
      assert.ok(!pattern.test(stripped), `${file} must not use banned browser font ${pattern}`);
    }
  }
});

test('game UI TypeScript modules contain no browser-y patterns or inline visual dumps', () => {
  const forbidden = [
    { pattern: /\bsystem-ui\b/, label: 'system-ui font' },
    { pattern: /\bui-monospace\b/, label: 'ui-monospace font' },
    { pattern: /\.title\s*=/, label: 'native HTML title attribute (use data-tooltip)' },
    { pattern: /<title>/i, label: 'SVG/HTML <title> tooltip' },
    { pattern: /\bdraggable\b/, label: 'native HTML5 drag (use pointer events)' },
    { pattern: /\bwindow\.(alert|confirm|prompt|open)\b/, label: 'native browser dialog/popup API' },
    { pattern: /target=["']_blank["']/, label: 'external target=_blank link' },
    { pattern: /Close the browser tab/i, label: 'browser-tab copy' },
    { pattern: /\.style\.cssText\s*=/, label: 'inline style.cssText dump (use layout.css/skin.css classes)' },
    { pattern: /backdrop-filter/, label: 'web backdrop-filter blur' },
  ];

  for (const file of gameUiTsFiles) {
    const body = readFileSync(join(uiRoot, file), 'utf8');
    const stripped = body.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');
    for (const rule of forbidden) {
      assert.ok(!rule.pattern.test(stripped), `src/ui/${file} contains forbidden ${rule.label}`);
    }
  }
});

test('floating HUD toolbar buttons and minimap stay purged', () => {
  const devBody = readFileSync(join(uiRoot, 'developer.ts'), 'utf8');
  assert.ok(!devBody.includes("button('Dev tools"), 'developer.ts must not mount a floating HUD Dev tools button');

  const worldBody = readFileSync(join(uiRoot, 'world.ts'), 'utf8');
  assert.ok(!worldBody.includes("button('World')"), 'world.ts must not mount a floating HUD World button');

  const screensBody = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  assert.ok(!screensBody.includes("button('Pack (I)')"), 'screens.ts must not mount a floating HUD Pack button');
  assert.ok(!screensBody.includes("button('Journal (M)')"), 'screens.ts must not mount a floating HUD Journal button');
  assert.ok(!screensBody.includes('MINIMAP_PIXELS'), 'screens.ts must not draw a HUD minimap');

  const titleBody = readFileSync(join(uiRoot, 'title.ts'), 'utf8');
  assert.ok(!titleBody.includes("'CraftSurvive'"), 'title.ts must not display the internal CraftSurvive subtitle');
});

test('Engine options menu replaces custom options.ts, range.ts, scale.ts, and GameOptionsStore.cs (#12646)', () => {
  assert.equal(existsSync(join(uiRoot, 'options.ts')), false, 'src/ui/options.ts is deleted');
  assert.equal(existsSync(join(uiRoot, 'range.ts')), false, 'src/ui/range.ts is deleted');
  assert.equal(existsSync(join(uiRoot, 'scale.ts')), false, 'src/ui/scale.ts is deleted');
  assert.equal(existsSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Options/GameOptionsStore.cs')), false, 'GameOptionsStore.cs is deleted');

  const mainSrc = readFileSync(join(uiRoot, 'main.ts'), 'utf8');
  const navSrc = readFileSync(join(uiRoot, 'navigation.ts'), 'utf8');
  const tokensCss = readFileSync(join(uiRoot, 'tokens.css'), 'utf8');
  assert.match(mainSrc, /from '@rusty-engine\/options-menu'/, 'main.ts uses @rusty-engine/options-menu');
  assert.match(navSrc, /from '@rusty-engine\/screen-navigation'/, 'navigation.ts uses @rusty-engine/screen-navigation for all surfaces');
  assert.match(mainSrc, /navigation:\s*navigation\.engine/, 'main.ts shares navigation.engine with mountOptionsMenu');
  assert.match(mainSrc, /Lighting:\s*'lighting'/, 'main.ts places Lighting group on the lighting tab');
  assert.match(mainSrc, /tabs:\s*\['game',\s*'video',\s*'lighting',\s*'sound',\s*'controls'\]/, 'main.ts exposes all 5 options tabs');
  assert.match(tokensCss, /--rusty-options-background:/, 'tokens.css themes --rusty-options-* custom properties');
  assert.match(tokensCss, /--rusty-options-accent:/, 'tokens.css themes --rusty-options-accent');
});

test('skin.skinProperty and icon rule generation bind all three semantic icon hooks (#11782 R11782-1)', async (t) => {
  const skinPath = join(compiledRoot, 'skin.js');
  if (!existsSync(skinPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { skinProperty, skinIconName, buildSkinIconRules } = await import(skinPath);
  assert.equal(skinProperty('ui.chrome.window.v1'), '--skin-chrome-window');
  assert.equal(skinProperty('ui.chrome.button.focus.v2'), '--skin-chrome-button-focus');
  assert.equal(skinProperty('not.a.skin'), null);
  assert.equal(skinIconName('ui.icon.torch.v1'), 'torch');
  assert.equal(skinIconName('ui.chrome.window.v1'), null);
  const rules = buildSkinIconRules(['torch']);
  assert.ok(rules.includes('[data-icon="torch"] { --icon: var(--skin-icon-torch); }'));
  assert.ok(rules.includes('[data-status-icon="torch"] { --status-icon: var(--skin-icon-torch); }'));
  assert.ok(rules.includes('[data-equip-slot="torch"] { --equip-icon: var(--skin-icon-torch); }'));
});

test('compass math maps world bearings onto the 180-degree horizon cleanly', async (t) => {
  const compassPath = join(compiledRoot, 'compass.js');
  if (!existsSync(compassPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { compassOffset, bearingDegrees, wrapDegrees } = await import(compassPath);
  assert.equal(wrapDegrees(360), 0);
  assert.equal(wrapDegrees(270), -90);
  assert.equal(bearingDegrees(0, -10), 0); // North (-Z)
  assert.equal(bearingDegrees(10, 0), 90); // East (+X)
  assert.equal(bearingDegrees(0, 10), 180); // South (+Z)
  assert.equal(bearingDegrees(-10, 0), 270); // West (-X)
  assert.equal(compassOffset(0, 0), 50);
  assert.equal(compassOffset(90, 0), 100);
  assert.equal(compassOffset(270, 0), 0);
  assert.equal(compassOffset(180, 0), null); // Behind player
});

test('hotbar parses both inventory-backed items and structured mixed entries', async (t) => {
  const hotbarPath = join(compiledRoot, 'hotbar.js');
  if (!existsSync(hotbarPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { readHotbarEntries, readModeCue } = await import(hotbarPath);
  const adapted = readHotbarEntries({
    hotbarSlots: 3,
    packItems: '0|torch|Torch|4|light;2|rations|Rations|2|food',
  });
  assert.equal(adapted.length, 3);
  assert.equal(adapted[0].kind, 'item');
  assert.equal(adapted[0].label, 'Torch');
  assert.equal(adapted[0].count, 4);
  assert.equal(adapted[1].kind, 'empty');
  assert.equal(adapted[2].use, 'food');

  const mixed = readHotbarEntries({
    hotbarSlots: 2,
    hotbarEntries: [
      { slot: 0, kind: 'technique', id: 'lunge', label: 'Lunge', chargeShare: 0.5, usable: true },
      { slot: 1, kind: 'formula', id: 'spark', label: 'Spark', usable: false, refusal: 'No fluid' },
    ],
  });
  assert.equal(mixed[0].kind, 'technique');
  assert.equal(mixed[0].chargeShare, 0.5);
  assert.equal(mixed[1].usable, false);
  assert.equal(mixed[1].refusal, 'No fluid');

  assert.equal(readModeCue({}), null);
  assert.equal(readModeCue({ building: 'Floor (Timber)' })?.title, 'Building');
  assert.equal(readModeCue({ guideline: 'Fade-ribbon fraying line!' })?.tone, 'danger');
});

test('status badge synthesis reads both structured statuses and legacy survival tracks', async (t) => {
  const overlayPath = join(compiledRoot, 'overlay.js');
  if (!existsSync(overlayPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { readStatusBadges } = await import(overlayPath);
  const legacy = readStatusBadges({ sporeMark: 12.2, chill: 70, wetness: 40, weather: 'Rain', sheltered: 1, satiety: 10 });
  assert.deepEqual(legacy.map((b) => b.id), ['spore-mark', 'chill', 'weather', 'hunger']);
  assert.equal(legacy[0].detail, '13s');
  assert.equal(legacy[1].tone, 'danger');

  const structured = readStatusBadges({
    statuses: [{ id: 'seized', name: 'Seized', severity: 'danger', secondsRemaining: 5 }],
  });
  assert.equal(structured.length, 1);
  assert.equal(structured[0].label, 'Seized');
  assert.equal(structured[0].detail, '5s');
});

test('command radial bearing selector maps clockwise sectors from top', async (t) => {
  const radialPath = join(compiledRoot, 'command-radial.js');
  if (!existsSync(radialPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { radialIndexAt } = await import(radialPath);
  assert.equal(radialIndexAt(0, 0, 8, 40), null); // inside centre deadzone
  assert.equal(radialIndexAt(0, -100, 8, 40), 0); // straight up
  assert.equal(radialIndexAt(100, 0, 8, 40), 2); // right (east)
  assert.equal(radialIndexAt(0, 100, 8, 40), 4); // down (south)
  assert.equal(radialIndexAt(-100, 0, 8, 40), 6); // left (west)
});

test('character sheet status synthesis provides tooltip explanations and supports structured #11091 payloads', async (t) => {
  const charPath = join(compiledRoot, 'character.js');
  if (!existsSync(charPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { readDetailedStatuses } = await import(charPath);
  const legacy = readDetailedStatuses({ sporeMark: 9.1, chill: 30, wetness: 50, weather: 'Rain', sheltered: 0, satiety: 0, footing: 'ice' });
  assert.deepEqual(legacy.map((s) => s.id), ['spore-mark', 'chill', 'wet', 'hunger', 'footing']);
  assert.ok(legacy[0].tooltip.includes('wash it off in water'));
  assert.equal(legacy[3].tone, 'danger');

  const structured = readDetailedStatuses({
    statuses: [{ id: 'numbed', name: 'Numbed', severity: 'warn', secondsRemaining: 14, description: 'Hands stiff from ruin shock.' }],
  });
  assert.equal(structured.length, 1);
  assert.equal(structured[0].name, 'Numbed');
  assert.ok(structured[0].tooltip.includes('Hands stiff from ruin shock.'));
});

test('fieldcraft parses recipe book entries cleanly', async (t) => {
  const fieldcraftPath = join(compiledRoot, 'fieldcraft.js');
  if (!existsSync(fieldcraftPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { parseRecipes } = await import(fieldcraftPath);
  const parsed = parseRecipes({ recipeBook: 'torch|Torch|2|Timber*1+Resin*1|1;bandage|Bandage|1|Cloth*2|0' });
  assert.equal(parsed.length, 2);
  assert.equal(parsed[0].makes, 'Torch');
  assert.equal(parsed[0].count, 2);
  assert.equal(parsed[0].ready, true);
  assert.deepEqual(parsed[0].inputs, [{ name: 'Timber', count: 1 }, { name: 'Resin', count: 1 }]);
  assert.equal(parsed[1].ready, false);
});

test('projection.ts runtime type guards validate statuses, mixed hotbar entries, and dynamic prompt device (#12646)', async (t) => {
  const projPath = join(compiledRoot, 'projection.js');
  if (!existsSync(projPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { readProjectedStatuses, readProjectedHotbar, readProjectedPrompt } = await import(projPath);

  assert.equal(readProjectedStatuses({}), null);
  const statuses = readProjectedStatuses({
    statuses: [
      { id: 'seized', name: 'Seized', icon: 'seized', severity: 'danger', secondsRemaining: null, strength: 0.4, description: 'Held fast.' },
      { id: 'bad', name: 'UnknownSeverity', severity: 'bogus', secondsRemaining: 5, strength: 2.5, description: 'Clamped.' },
      'ignored-non-object',
    ],
  });
  assert.equal(statuses.length, 2);
  assert.equal(statuses[0].strength, 0.4);
  assert.equal(statuses[1].severity, 'neutral');
  assert.equal(statuses[1].strength, 1);

  assert.equal(readProjectedHotbar({}), null);
  const hotbar = readProjectedHotbar({
    hotbarEntries: [
      { slot: 0, kind: 'item', id: 'torch', label: 'Torch', use: 'light', count: 3, usable: true, refusal: '' },
      { slot: 1, kind: 'formula', id: 'spark', label: 'Spark', use: 'formula', count: 0, usable: false, refusal: 'No fluid' },
    ],
  });
  assert.equal(hotbar.length, 2);
  assert.equal(hotbar[1].kind, 'formula');
  assert.equal(hotbar[1].usable, false);

  const prompt = readProjectedPrompt({
    prompt: { action: 'talk', label: 'Talk to Mara', verb: 'Talk to', target: 'Mara', detail: 'Inn', keyboardKey: 'G', controllerButton: 'Y', activeKey: 'Y', device: 'controller' },
  });
  assert.equal(prompt?.activeKey, 'Y');
  assert.equal(prompt?.device, 'controller');
});

test('C#-produced ProductUiProjection JSON snapshot satisfies every TS structured reader (#11785 R11785-8)', async (t) => {
  const projPath = join(compiledRoot, 'projection.js');
  const overlayPath = join(compiledRoot, 'overlay.js');
  const charPath = join(compiledRoot, 'character.js');
  const hotbarPath = join(compiledRoot, 'hotbar.js');
  if (!existsSync(projPath) || !existsSync(overlayPath) || !existsSync(charPath) || !existsSync(hotbarPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }

  const obsProj = join(repoRoot, 'tests/Observation/Observation.csproj');
  const rawJson = execFileSync('dotnet', ['run', '--project', obsProj, '-c', 'Release', '--', '--dump-ui-snapshot'], { cwd: repoRoot, encoding: 'utf8' });
  const snapshot = JSON.parse(rawJson.trim());

  const {
    readProjectedStatuses,
    readProjectedHotbar,
    readProjectedPrompt,
    readProjectedCharacter,
    readProjectedOutcomeLog,
    readProjectedCompassMarkers,
    readProjectedRadialContext,
    readProjectedSlotDropRules,
    readProjectedEquipment,
    readProjectedEquipmentSummary,
  } = await import(projPath);
  const { readStatusBadges, formatPromptView } = await import(overlayPath);
  const { readDetailedStatuses } = await import(charPath);
  const { readHotbarEntries } = await import(hotbarPath);

  // Statuses (including Exhausted)
  const statuses = readProjectedStatuses(snapshot);
  assert.ok(statuses !== null && statuses.some((s) => s.id === 'exhausted'), 'C# snapshot carries Exhausted status');
  const hudBadges = readStatusBadges(snapshot);
  assert.ok(hudBadges.some((b) => b.id === 'exhausted' && b.glyph === 'EX'), 'HUD renders Exhausted badge from C# snapshot');
  const charStatuses = readDetailedStatuses(snapshot);
  assert.ok(charStatuses.some((s) => s.id === 'exhausted' && s.glyph === 'EX'), 'Character Sheet renders Exhausted status from C# snapshot');

  // Mixed hotbarEntries (item, formula, action, technique, empty)
  const hotbar = readProjectedHotbar(snapshot);
  assert.ok(hotbar !== null);
  assert.deepEqual(hotbar.map((e) => e.kind), ['item', 'formula', 'action', 'technique', 'empty']);
  const renderedHotbar = readHotbarEntries(snapshot);
  assert.equal(renderedHotbar[1].kind, 'formula');
  assert.equal(renderedHotbar[1].label, 'Spark');
  assert.equal(renderedHotbar[2].kind, 'action');
  assert.equal(renderedHotbar[2].label, 'Rest');

  // Equipment, EquipmentSummary, and SlotDropRules.equipSlot (#11804)
  const dropRules = readProjectedSlotDropRules(snapshot);
  assert.equal(dropRules?.get(5)?.equipSlot, 'body', 'C# snapshot projects equipSlot=body for Oilskin Greatcoat');
  const eqSlots = readProjectedEquipment(snapshot);
  assert.equal(eqSlots?.length, 6, 'C# snapshot projects all 6 equipment slots');
  assert.equal(eqSlots?.find((s) => s.slotId === 'main-hand')?.itemId, 'blade');
  assert.deepEqual([...(eqSlots?.find((s) => s.slotId === 'main-hand')?.unequipTargets ?? [])], [1, 2, 3]);
  assert.equal(eqSlots?.find((s) => s.slotId === 'off-hand')?.armour, 5);
  assert.equal(eqSlots?.find((s) => s.slotId === 'off-hand')?.unequipTargets.size, 0);
  const eqSummary = readProjectedEquipmentSummary(snapshot);
  assert.deepEqual(eqSummary, { armour: 5, guardBonus: 6, warmth: 12, waterproof: 20, weapon: 'Frontier Blade' });

  // Unified contextual prompt with keyboard vs controller cue switching
  const prompt = readProjectedPrompt(snapshot);
  assert.ok(prompt !== null);
  assert.deepEqual(formatPromptView(prompt, 'keyboard'), { key: 'E', label: 'Talk to Mara', detail: "The Gull's Rest" });
  assert.deepEqual(formatPromptView(prompt, 'controller'), { key: 'X', label: 'Talk to Mara', detail: "The Gull's Rest" });

  // Structured Character Sheet, live attributes & Calendar (#11785 R11785-1, R11785-10)
  const character = readProjectedCharacter(snapshot);
  assert.ok(character !== null);
  assert.equal(character.level, 3);
  assert.equal(character.experience, 340);
  assert.equal(character.nextLevelExperience, 600);
  assert.ok(Array.isArray(character.attributes) && character.attributes.length === 4, 'character.attributes exposes live C# attributes');
  assert.equal(character.attributes[0].name, 'Might');
  assert.equal(character.attributes[0].value, '7');
  assert.equal(character.calendar?.year, 2);
  assert.equal(character.calendar?.season, 'Autumn');
  assert.equal(character.calendar?.day, 92);

  // Monotonic outcomeLog preserving identical consecutive refusals
  const outcomes = readProjectedOutcomeLog(snapshot);
  assert.ok(outcomes !== null && outcomes.length === 2);
  assert.notEqual(outcomes[0].id, outcomes[1].id);
  assert.equal(outcomes[0].text, outcomes[1].text);

  // Dynamic prompt device & activeKey follow C# PlayerControls.OnController (#12646)
  assert.equal(snapshot.promptDevice, 'keyboard');
  assert.equal(prompt.device, 'keyboard');
  assert.equal(prompt.activeKey, 'E');
  assert.deepEqual(formatPromptView(prompt), { key: 'E', label: 'Talk to Mara', detail: "The Gull's Rest" });

  // Compass markers include sled, camp, waypoint, AND 4-field DiscoveryModule POIs (#11783 R11783-3, R11783-7)
  const markers = readProjectedCompassMarkers(snapshot);
  assert.ok(markers !== null);
  assert.ok(markers.some((m) => m.kind === 'sled' && m.x === 42 && m.z === -18));
  assert.ok(markers.some((m) => m.kind === 'camp'));
  assert.ok(markers.some((m) => m.kind === 'waypoint'));
  assert.ok(markers.some((m) => m.kind === 'cave' && m.label === 'Cave mouth' && m.x === 80 && m.z === -40));

  // Command Radial context carries place and C#-owned refusal reason (#11783 R11783-5)
  const radialCtx = readProjectedRadialContext(snapshot);
  assert.ok(radialCtx !== null);
  assert.equal(radialCtx.place, "The Gull's Rest");
  assert.equal(radialCtx.restAllowed, false);
  assert.equal(radialCtx.restReason, 'Hostile creature 12 m away');
});

test('canAcceptSlotDrop matches InventorySlots.PlanMove rules and rejects invalid split targets (#11784 R11784-5)', async (t) => {
  const slotsPath = join(compiledRoot, 'slots.js');
  if (!existsSync(slotsPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { canAcceptSlotDrop } = await import(slotsPath);
  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  assert.match(screensSrc, /SCREEN_TABS:.*'system'/, 'System tab is inside unified Player Menu tab cycle (#11784 R11784-4)');

  const torch = { slot: 0, id: 'torch', name: 'Torch', count: 4, use: 'light' };
  const ration = { slot: 1, id: 'ration', name: 'Ration', count: 2, use: 'food' };
  const moreTorch = { slot: 2, id: 'torch', name: 'Torch', count: 10, use: 'light' };
  const fullTorch = { slot: 3, id: 'torch', name: 'Torch', count: 99, use: 'light' };
  const held = new Map([[0, torch], [1, ration], [2, moreTorch], [3, fullTorch]]);

  const whole = { item: torch, count: 0 };
  const split = { item: torch, count: 2 };

  // Source slot is never valid
  assert.equal(canAcceptSlotDrop(held, whole, 0), false);
  assert.equal(canAcceptSlotDrop(held, split, 0), false);

  // Empty slot accepts both whole and split
  assert.equal(canAcceptSlotDrop(held, whole, 4), true);
  assert.equal(canAcceptSlotDrop(held, split, 4), true);

  // Same-item slot accepts when under stack limit, rejects when full
  assert.equal(canAcceptSlotDrop(held, split, 2), true);
  assert.equal(canAcceptSlotDrop(held, split, 3), false);

  // Different-item slot accepts whole-stack swap, REJECTS partial split
  assert.equal(canAcceptSlotDrop(held, whole, 1), true);
  assert.equal(canAcceptSlotDrop(held, split, 1), false);
});

test('Shared Rusty Worlds Pack & Hotbar replace custom drag.ts and transfer.ts inside 5-tab Player Menu (#13110)', () => {
  assert.equal(existsSync(join(uiRoot, 'drag.ts')), false, 'retired src/ui/drag.ts is deleted (#13110)');
  assert.equal(existsSync(join(uiRoot, 'transfer.ts')), false, 'retired src/ui/transfer.ts is deleted (#13110)');

  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  const projSrc = readFileSync(join(uiRoot, 'projection.ts'), 'utf8');
  const layoutCss = readFileSync(join(uiRoot, 'layout.css'), 'utf8');
  const csprojSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/CraftSurvive.Game.csproj'), 'utf8');
  const screenCs = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Inventory/WanderingPackScreen.cs'), 'utf8');

  assert.match(screensSrc, /from '\.\/worlds\/worlds-pack\.js'/, 'screens.ts imports shared worlds-pack.ts');
  assert.match(screensSrc, /from '\.\/worlds\/worlds-hotbar\.js'/, 'screens.ts imports shared worlds-hotbar.ts');
  assert.match(screensSrc, /mountPack\(packMountHost,[\s\S]*?inside:\s*true[\s\S]*?onto:\s*worldsHotbar/, 'screens.ts embeds mountPack inside Player Menu wired onto worldsHotbar');
  assert.match(screensSrc, /mountWorldsHotbar\(dialog,/, 'screens.ts mounts worldsHotbar inside <dialog> top layer so pointer drags reach hotbar slots');
  assert.doesNotMatch(screensSrc, /Permanently discard/, 'Pack uses recoverable Drop to ground bag rather than permanent-discard confirm (#13108)');
  assert.match(projSrc, /readProjectedWorldsPack/, 'projection.ts validates worldsPack');
  assert.match(projSrc, /readProjectedWorldsHotbar/, 'projection.ts validates worldsHotbar');
  assert.match(layoutCss, /\.worlds-pack\.inside/, 'layout.css styles embedded .worlds-pack.inside with Frontier Ledger tokens');
  assert.match(layoutCss, /\.worlds-hotbar\s+\.panel/, 'layout.css styles .worlds-hotbar panel');
  assert.match(csprojSrc, /Include="worlds\.pack"\s+Value="payload:worlds\.pack\.v1"/, 'CraftSurvive.Game.csproj declares worlds.pack intent');
  assert.match(csprojSrc, /Include="worlds\.hotbar"\s+Value="payload:worlds\.hotbar\.v1"/, 'CraftSurvive.Game.csproj declares worlds.hotbar intent');
  assert.match(screenCs, /new PackLayout\(PackColumns, PackPlaceCount\)\s*\{\s*SortsFrom = InventorySlots\.HotbarSlots\s*\}/, 'WanderingPackScreen preserves hotbar slots 0..8 during pack sort');
  assert.match(screenCs, /InventorySlots\.CanEquip/, 'WanderingPackScreen enforces #11804 carry-capacity equip rules');
  assert.match(screenCs, /InventorySlots\.CanFitLoadDelta/, 'WanderingPackScreen enforces #11804 carry-capacity unequip rules');
});

test('pickAssignHotbarSlot skips formula/action-bound hotbar slots and falls back cleanly (#11784 R11784-8)', async (t) => {
  const slotsPath = join(compiledRoot, 'slots.js');
  if (!existsSync(slotsPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { pickAssignHotbarSlot } = await import(slotsPath);
  const torch = { slot: 0, id: 'torch', name: 'Torch', count: 4, use: 'light' };
  const held = new Map([[0, torch]]);
  const entries = [
    { slot: 0, kind: 'item', id: 'torch', label: 'Torch', use: 'light' },
    { slot: 1, kind: 'formula', id: 'spark', label: 'Spark', use: 'formula' },
    { slot: 2, kind: 'action', id: 'rest', label: 'Rest', use: 'action' },
    { slot: 3, kind: 'empty', id: '', label: '', use: 'material' },
  ];
  // Must skip slot 0 (item), slot 1 (formula), and slot 2 (action), choosing truly empty slot 3.
  assert.equal(pickAssignHotbarSlot(4, held, entries, 1), 3);

  // When every hotbar slot holds either an item or a binding, falls back to the selected slot (C# clears prior binding on move).
  const fullEntries = [
    { slot: 0, kind: 'item', id: 'torch', label: 'Torch', use: 'light' },
    { slot: 1, kind: 'formula', id: 'spark', label: 'Spark', use: 'formula' },
    { slot: 2, kind: 'action', id: 'rest', label: 'Rest', use: 'action' },
  ];
  assert.equal(pickAssignHotbarSlot(3, held, fullEntries, 1), 1);
});

test('Drop lays items into ground bags without permanent-discard confirm and key-checks Pack actions (#12779, #13108, #13110)', () => {
  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  const packCs = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Inventory/WanderingPackScreen.cs'), 'utf8');
  const worldsPackTs = readFileSync(join(uiRoot, 'worlds', 'worlds-pack.ts'), 'utf8');
  assert.doesNotMatch(screensSrc, /Permanently discard/, 'Drop lays items on the ground in a recoverable bag instead of permanently discarding (#13108)');
  assert.match(packCs, /inventory\.Drop\(slot,[\s\S]*?item\.Id\)/, 'WanderingPackScreen Drop passes expected item.Id for #12779 protection');
  assert.match(worldsPackTs, /carries:/, 'worlds-pack.ts sends carried lot key on put and use actions (#12779)');
});

test('Pack and Hotbar emit data-icon hooks and shell wires applySkin (#11782 R11782-5)', () => {
  const slotsSrc = readFileSync(join(uiRoot, 'slots.ts'), 'utf8');
  const hotbarSrc = readFileSync(join(uiRoot, 'hotbar.ts'), 'utf8');
  const shellSrc = readFileSync(join(uiRoot, 'shell.ts'), 'utf8');
  assert.match(slotsSrc, /cell\.dataset\.icon = item\.id/, 'Pack/Hotbar slots emit data-icon for items');
  assert.match(hotbarSrc, /cell\.dataset\.icon = entry\.id/, 'HUD hotbar slots emit data-icon for entries');
  assert.match(shellSrc, /applySkin\(/, 'mountShell connects applySkin to document root');
});

test('Developer Tools suspends all modal surfaces including Casting Ring and Command Radial (#11782 R11782-6)', () => {
  const mainSrc = readFileSync(join(uiRoot, 'main.ts'), 'utf8');
  assert.match(mainSrc, /castingRing\.setSuspended\(suspended\)/, 'Casting Ring suspends when Developer Tools or blocking modals open');
  assert.match(mainSrc, /commandRadial\.setSuspended\(suspended\)/, 'Command Radial suspends when Developer Tools or blocking modals open');
});

test('Player Menu shortcuts ignore World Map and never leak layers.screen (#11784 R11784-12)', () => {
  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  assert.match(screensSrc, /isBlockedByWorldOrTitle\(\)/, 'screens.ts checks worldMapOpen / menuTitle before opening');
  assert.doesNotMatch(screensSrc, /openLayer\('screen', true\)/, 'selectTab must never unconditionally set layers.screen true after draw()');
});

test('Icon-only skin kits retain default title plate and panel backgrounds (#11782 R11782-8)', () => {
  const css = readFileSync(join(uiRoot, 'skin.css'), 'utf8');
  const ts = readFileSync(join(uiRoot, 'skin.ts'), 'utf8');
  assert.doesNotMatch(css, /\[data-skin\]\s+\.wy-frame-title/, 'title background must not blank on generic [data-skin]');
  assert.doesNotMatch(css, /\[data-skin\]\s+\.wy-panel/, 'panel background must not blank on generic [data-skin]');
  assert.match(ts, /--skin-chrome-title.*--skin-title-face/, 'title face override gated on --skin-chrome-title');
  assert.match(ts, /--skin-chrome-panel.*--skin-panel-face/, 'panel face override gated on --skin-chrome-panel');
});

test('Developer Tools does not open behind blocking decision dialogs (#11782 R11782-9)', () => {
  const mainSrc = readFileSync(join(uiRoot, 'main.ts'), 'utf8');
  assert.match(mainSrc, /isDeveloperBlocked\s*=\s*\(\)\s*=>[\s\S]*confirm\.open\(\)[\s\S]*world\.hasEvent\(\)/, 'blocking confirm and travel-event dialogs prevent Developer Tools opening behind them');
});

test('Hotbar bind picker opts out of directional stepping so controller navigation never overwrites bindings (#11785 R11785-14)', () => {
  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  const navSrc = readFileSync(join(uiRoot, 'navigation.ts'), 'utf8');
  assert.match(screensSrc, /bindSelect\.dataset\.noStep = ''/, 'hotbar bind select marks data-no-step');
  assert.match(navSrc, /select\[data-no-step\]/, 'navigation.ts intercepts arrow keys on closed data-no-step selects so native select never mutates');
});

test('Two-sided Sled & container transfers surface status notices through shared worlds-pack.ts (#11784 R11784-14, #13110)', () => {
  const packCs = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Inventory/WanderingPackScreen.cs'), 'utf8');
  const worldsPackTs = readFileSync(join(uiRoot, 'worlds', 'worlds-pack.ts'), 'utf8');
  assert.match(worldsPackTs, /role', 'status'/, 'worlds-pack.ts renders status banner with status live role');
  assert.match(packCs, /TransferFromSledToSlot/, 'WanderingPackScreen delegates sled takes to InventoryModule.TransferFromSledToSlot');
  assert.match(packCs, /TransferSlotToSled/, 'WanderingPackScreen delegates sled stows to InventoryModule.TransferSlotToSled');
  assert.match(packCs, /lastSaid = outcome/, 'WanderingPackScreen publishes transfer refusals and partial-fit messages into said');
});

test('World Map HUD documents controller waypoint and camera controls (#11784 R11784-13)', () => {
  const worldSrc = readFileSync(join(uiRoot, 'world.ts'), 'utf8');
  assert.match(worldSrc, /Right Stick/, 'World Map help documents Right Stick waypoint/camera steering');
  assert.match(worldSrc, /LT\/RT/, 'World Map help documents LT/RT zoom');
});

test('Button-only skin kit preserves idle and selected Player Menu tab fills (#11782 R11782-10)', () => {
  const css = readFileSync(join(uiRoot, 'skin.css'), 'utf8');
  const ts = readFileSync(join(uiRoot, 'skin.ts'), 'utf8');
  assert.match(css, /\[role="tab"\][\s\S]*?var\(--skin-tab-face, var\(--surface-chrome-inset\)\)/, 'idle tab uses --skin-tab-face, not --skin-button-face');
  assert.match(css, /\[role="tab"\]\[aria-selected="true"\][\s\S]*?border-image:\s*var\(--skin-chrome-tab-active, none\)\s+var\(--skin-chrome-tab-active-slice, 100%\)\s+fill\s*\/\s*var\(--skin-chrome-tab-active-width, var\(--border-control\)\)\s+stretch/, 'active tab uses its own slice and width with fill (#11782 R11782-12)');
  assert.match(css, /\[role="tab"\]\[aria-selected="true"\][\s\S]*?var\(--skin-tab-active-face, var\(--surface-chrome-raised\)\)/, 'selected tab uses --skin-tab-active-face');
  assert.match(ts, /--skin-chrome-tab.*--skin-tab-face/, 'skin.ts gates --skin-tab-face on --skin-chrome-tab');
  assert.match(ts, /--skin-chrome-tab-active.*--skin-tab-active-face/, 'skin.ts gates --skin-tab-active-face on --skin-chrome-tab-active');
});

test('Developer Tools rechecks blocking decisions after catalog fetch and keeps suspended dialogs behind pending travel decisions (#11782 R11782-11, R11782-13, #13098 R13098-1)', () => {
  const devSrc = readFileSync(join(uiRoot, 'developer.ts'), 'utf8');
  const mainSrc = readFileSync(join(uiRoot, 'main.ts'), 'utf8');
  assert.match(devSrc, /await baseLink\.catalog\(\);[\s\S]*?if \(isBlocked\?\.\(\)\) return;[\s\S]*?await menu\.toggle\(\);/, 'toggle gates isBlocked after async catalog fetch BEFORE Worlds mounts or takes focus');
  assert.match(devSrc, /focusGame:\s*\(\)\s*=>\s*\{[\s\S]*?!shellOpen \|\| \(!layers\.menu/, 'focusGame does not unsuspend modals on outside clicks while the shell stays open');
  assert.doesNotMatch(devSrc, /focusGame:\s*\(\)\s*=>\s*\{[^}]*onOpenChange/, 'focusGame never clears modal suspension via onOpenChange');
  assert.match(mainSrc, /isDeveloperBlocked\(\)[\s\S]*?developer\.close\(\)/, 'main.ts closes Developer Tools if a blocking modal arrives while active');
  assert.match(mainSrc, /const suspended = devOpen \|\| isOptionsOpen\(\) \|\| world\.hasEvent\(\) \|\| loading\.isOpen\(\)/, 'suspended dialogs stay behind active Options, travel events, and loading modals');
});

test('Command Radial omits retired prototype Build Mode and compass suppresses overworld markers underground (#11783 R11783-12, #12727)', () => {
  const radialSrc = readFileSync(join(uiRoot, 'command-radial.ts'), 'utf8');
  const compassSrc = readFileSync(join(uiRoot, 'compass.ts'), 'utf8');
  assert.doesNotMatch(radialSrc, /id: 'build-mode'/, 'retired prototype Build Mode command is absent from Command Radial (#12727)');
  assert.doesNotMatch(radialSrc, /action: 'buildmode'/, 'retired buildmode UI payload claim is absent from Command Radial (#12727)');
  assert.match(compassSrc, /dungeonState.*=== 'inside'/, 'compass suppresses overworld markers inside separate spaces');
});

test('Shared worlds-pack.ts preserves chosen quantity in Search across refusals and clamps to available count (#11784 R11784-15, #13110)', () => {
  const worldsPackTs = readFileSync(join(uiRoot, 'worlds', 'worlds-pack.ts'), 'utf8');
  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  assert.match(worldsPackTs, /act:\s*'more',\s*many:\s*-1/, 'worlds-pack.ts exposes quantity decrement button');
  assert.match(worldsPackTs, /act:\s*'more',\s*many:\s*1/, 'worlds-pack.ts exposes quantity increment button');
  assert.match(screensSrc, /handlePackKey/, 'screens.ts wires keyboard navigation for worlds-pack/hotbar');
  assert.match(screensSrc, /handlePackButton/, 'screens.ts wires controller navigation for worlds-pack/hotbar');
});

test('Slot skin states fall back to base nine-slice and use focus/invalid geometry when supplied (#11782 R11782-14)', () => {
  const css = readFileSync(join(uiRoot, 'skin.css'), 'utf8');
  const ts = readFileSync(join(uiRoot, 'skin.ts'), 'utf8');
  assert.doesNotMatch(css, /border-image-source:\s*var\(--skin-chrome-/, 'no state rule may blank a base nine-slice with bare border-image-source: none');
  assert.match(css, /\.wy-slot:is\(\.is-selected[\s\S]*?border-image:\s*var\(--skin-chrome-slot-focus, var\(--skin-chrome-slot, none\)\)\s+var\(--skin-chrome-slot-focus-slice, var\(--skin-chrome-slot-slice, 100%\)\)\s+fill\s*\/\s*var\(--skin-chrome-slot-focus-width, var\(--skin-chrome-slot-width, 2px\)\)\s+stretch/, 'selected slot falls back to base slot nine-slice and uses focus geometry when supplied');
  assert.match(ts, /--skin-chrome-slot-focus.*--skin-slot-focus-face/, 'skin.ts gates --skin-slot-focus-face on --skin-chrome-slot-focus');
});

test('Unified Player Menu dialog switches cleanly across wide, narrow, and full-screen sizes (#11784 R11784-16)', () => {
  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  assert.match(screensSrc, /if \(tab === 'journal'\) return 'full'/, 'Journal & Local Map uses full-screen dialog size');
  assert.match(screensSrc, /if \(tab === 'system' && systemSubPage !== 'debug'\) return 'narrow'/, 'System navigation/new-world uses narrow dialog size');
  assert.match(screensSrc, /dialog\.dataset\.size = screenDialogSize\(activeTab, systemSubPage\)/, 'draw updates dialog data-size on every tab switch');
  assert.match(screensSrc, /dialog\.dataset\.size = screenDialogSize\('system', next\)/, 'showSystemPage updates dialog data-size on sub-page switch');

  const layoutCss = readFileSync(join(uiRoot, 'layout.css'), 'utf8');
  assert.match(layoutCss, /\.wy-screen-dialog\[data-size="narrow"\]/, 'layout.css defines narrow Player Menu dialog size');
  assert.match(layoutCss, /\.wy-screen-dialog\[data-size="wide"\]/, 'layout.css defines wide Player Menu dialog size');
  assert.match(layoutCss, /\.wy-screen-dialog\[data-size="full"\]/, 'layout.css defines full-screen Player Menu dialog size');
});

test('Overflowing Journal rows are controller-reachable via focus navigation and LT/RT paging (#11784 R11784-17, R11784-18)', () => {
  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  const mainSrc = readFileSync(join(uiRoot, 'main.ts'), 'utf8');
  assert.match(screensSrc, /row\.tabIndex = 0;[\s\S]*?journal-place-/, 'Journal rows are focusable via D-pad and Left Stick');
  assert.match(screensSrc, /pageScroll\s*=\s*\(direction: -1 \| 1\)/, 'screens.ts exposes pageScroll for LT/RT and PgUp/PgDn paging');
  assert.match(screensSrc, /if \(active && !isVisibleInDialog\(active, view\)\)[\s\S]*?next\.focus\(\{ preventScroll: true \}\)[\s\S]*?active\.blur\(\)/, 'pageScroll moves focus to a visible control or blurs offscreen focus so A never clicks offscreen buttons');
  assert.match(mainSrc, /name: 'screens'[\s\S]*?page: screens\.pageScroll[\s\S]*?pageHint: screens\.pageHint/, 'main.ts wires page and pageHint onto the screens navigation surface');
});

test('Outcome feed bounds queued entries to prevent backlog stalls (#11785 R11785-19)', () => {
  const overlaySrc = readFileSync(join(uiRoot, 'overlay.ts'), 'utf8');
  assert.match(overlaySrc, /while \(pendingEntries\.length > 6\) pendingEntries\.shift\(\)/, 'overlay caps pendingEntries to the 6-entry C# outcome window');
});

test('Command Radial offers contextual Talk command when C# projects a town keeper prompt (#11785 R11785-21)', () => {
  const radialSrc = readFileSync(join(uiRoot, 'command-radial.ts'), 'utf8');
  assert.match(radialSrc, /prompt\?\.action === 'talk'[\s\S]*?claim\(\{ action: 'talk' \}\)/, 'mouse-accessible Command Radial surfaces Talk when facing a keeper');
});

test('Set home confirmation omits raw world coordinates from player chrome (#11784 R11784-19)', () => {
  const mapPlacesSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/MapPlaces.cs'), 'utf8');
  assert.doesNotMatch(mapPlacesSrc, /here\.X:F0.*here\.Y:F0/, 'SetHomeAtParty must not emit raw X/Z coordinates into worldMessage');
});

test('Confirmed New Expedition blocks old world via loading modal while worldPreparing is active (#11784 R11784-20)', () => {
  const loadingSrc = readFileSync(join(uiRoot, 'loading.ts'), 'utf8');
  const worldSrc = readFileSync(join(uiRoot, 'world.ts'), 'utf8');
  const layoutCss = readFileSync(join(uiRoot, 'layout.css'), 'utf8');
  assert.match(loadingSrc, /number\(values, 'worldPreparing'\) === 1/, 'loading dialog activates on worldPreparing === 1');
  assert.match(loadingSrc, /number\(values, 'worldWeatherPreparing'\) === 1/, 'loading dialog activates opaque cover on worldWeatherPreparing === 1 (#12358 R12358-1)');
  assert.match(loadingSrc, /dialog\.dataset\.cover = 'opaque'/, 'weather arrival sets opaque cover attribute on loading dialog');
  assert.match(layoutCss, /\.wy-loading-dialog\[data-cover="opaque"\][^}]*--wy-modal-scrim:\s*var\(--surface-chrome-solid\)/, 'opaque cover uses solid chrome scrim without ::backdrop');
  assert.match(worldSrc, /closeBtn\.disabled = !hasWorld \|\| preparing/, 'World Map disables Explore here while preparing');
});

test('Character Sheet labels player defeats accurately rather than as foes defeated (#11785 R11785-22)', () => {
  const charSrc = readFileSync(join(uiRoot, 'character.ts'), 'utf8');
  assert.doesNotMatch(charSrc, /Foes Defeated/, 'player defeat count must not be labelled Foes Defeated');
  assert.match(charSrc, /addFact\('Times Defeated'/, 'player defeat count is labelled Times Defeated');
  assert.match(charSrc, /\(Max\)/, 'Character Sheet indicates max level when nextLevelExperience is omitted (#11785 R11785-23)');
});

test('Navigation delegates tab stepping ([ / ]), panel scrolling (PgUp / PgDn), and all surfaces to @rusty-engine/screen-navigation (#11784 R11784-21, #12646 R12646-2)', () => {
  const navSrc = readFileSync(join(uiRoot, 'navigation.ts'), 'utf8');
  const mainSrc = readFileSync(join(uiRoot, 'main.ts'), 'utf8');
  assert.match(navSrc, /from '@rusty-engine\/screen-navigation'/, 'navigation.ts wraps @rusty-engine/screen-navigation');
  assert.match(navSrc, /mountScreenNavigation\(/, 'navigation.ts mounts @rusty-engine/screen-navigation');
  assert.match(navSrc, /tab:\s*surface\.panel/, 'navigation.ts wires surface.panel to screen-navigation tab stepping');
  assert.match(navSrc, /page:\s*surface\.page/, 'navigation.ts wires surface.page to screen-navigation paging');
  assert.match(mainSrc, /navigation:\s*navigation\.engine/, 'main.ts shares the same Engine ScreenNavigation owner with mountOptionsMenu');
});

test('Gamepad Y / Select in locked gameplay requests Command Radial via C# radialOpenSequence (#11783 R11783-13, #12727 R12727-1)', () => {
  const controlsSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Actions/WanderingControls.cs'), 'utf8');
  const productSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/CraftSurviveProduct.cs'), 'utf8');
  const radialSrc = readFileSync(join(uiRoot, 'command-radial.ts'), 'utf8');
  assert.match(controlsSrc, /Radial\s*=\s*new[\s\S]*?ControllerButton\.Button3/, 'C# WanderingControls binds gamepad Y (Button3) to Radial');
  assert.match(controlsSrc, /RadialSelect\s*=\s*new[\s\S]*?ControllerButton\.Button8/, 'C# WanderingControls binds gamepad Select (Button8) to RadialSelect');
  assert.match(productSrc, /actions\.OpenRadial\s*=\s*RequestRadialOpen/, 'CraftSurviveProduct routes shared WanderingActions radial open to RequestRadialOpen');
  assert.match(radialSrc, /number\(latest, 'radialOpenSequence'\)[\s\S]*?openSeq > lastOpenSeq[\s\S]*?open\('button', true\)/, 'command-radial.ts opens on radialOpenSequence increment');
  assert.match(radialSrc, /consumeToggleButton/, 'command-radial.ts guards against same-press toggle bounce on opening');
});

test('Modal dialogs keep fixed top-layer positioning for Servo (no position: relative override)', () => {
  const layoutCss = readFileSync(join(uiRoot, 'layout.css'), 'utf8');
  assert.doesNotMatch(layoutCss, /\.wy-screen-dialog\s*\{[^}]*position:\s*relative/, '.wy-screen-dialog must not override dialog:modal fixed positioning');
  assert.doesNotMatch(layoutCss, /\.wy-menu-dialog\s*\{[^}]*position:\s*relative/, '.wy-menu-dialog must not override dialog:modal fixed positioning');
});

test('Closed data-no-step hotbar bind select intercepts arrow and typeahead keys without firing change (#11785 R11785-24)', () => {
  const navSrc = readFileSync(join(uiRoot, 'navigation.ts'), 'utf8');
  const selectSrc = readFileSync(join(uiRoot, 'select-list.ts'), 'utf8');
  assert.match(navSrc, /select\[data-no-step\]/, 'navigation.ts intercepts arrow and page keys on closed data-no-step selects via engine.capture');
  assert.match(selectSrc, /select\.dataset\.noStep !== undefined[\s\S]*?event\.preventDefault\(\)/, 'select-list.ts blocks closed Home/End/Page/typeahead mutation on data-no-step selects');
});

test('Command Radial and Player Menu shortcuts read live PlayerOptions bindings rather than hardcoded keys (#12646 R12646-4, R12646-5)', () => {
  const radialSrc = readFileSync(join(uiRoot, 'command-radial.ts'), 'utf8');
  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  const mainSrc = readFileSync(join(uiRoot, 'main.ts'), 'utf8');
  assert.doesNotMatch(radialSrc, /COMMAND_RADIAL_KEY\s*=\s*'KeyX'/, 'command-radial.ts must not hardcode KeyX');
  assert.doesNotMatch(radialSrc, /event\.button !== 1/, 'command-radial.ts must not hardcode middle-click');
  assert.match(radialSrc, /bindings\.matchesKey\(RADIAL_ACTIONS/, 'command-radial.ts matches keyboard open/release via live bindings');
  assert.match(radialSrc, /bindings\.matchesMouse\(RADIAL_ACTIONS/, 'command-radial.ts matches mouse open via live bindings');
  assert.match(mainSrc, /liveBindings\.matchesButton\(RADIAL_ACTIONS/, 'main.ts matches controller radial open/release via live bindings');
  assert.doesNotMatch(screensSrc, /PACK_KEY\s*=\s*'KeyI'/, 'screens.ts must not hardcode Pack/Character/Fieldcraft/Journal keys');
  assert.match(screensSrc, /SCREEN_SHORTCUTS[\s\S]*?'pack'[\s\S]*?'character'[\s\S]*?'fieldcraft'[\s\S]*?'journal'/, 'screens.ts lists all four screen shortcut actions');
  assert.match(screensSrc, /bindings\.matchesKey\(tab/, 'screens.ts routes keyboard screen shortcuts through live bindings');
  assert.match(screensSrc, /bindings\.matchesMouse\(tab/, 'screens.ts routes mouse screen shortcuts through live bindings (#12646 R12646-7)');
  assert.match(screensSrc, /bindings\.matchesButton\(tab/, 'screens.ts routes controller screen shortcuts through live bindings (#12646 R12646-7)');
  assert.match(mainSrc, /screens\.handleShortcutButton\(button\)/, 'main.ts dispatches controller screen shortcuts to screens (#12646 R12646-7)');
});

test('Command Radial supports hold-steer-release on gamepad Y and keyboard X+arrows and gates Undo Build (#11783 R11783-14, R11783-15, R11783-16, R11783-17)', () => {
  const navSrc = readFileSync(join(uiRoot, 'navigation.ts'), 'utf8');
  const mainSrc = readFileSync(join(uiRoot, 'main.ts'), 'utf8');
  const radialSrc = readFileSync(join(uiRoot, 'command-radial.ts'), 'utf8');
  const actionSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Actions/PlayerActionModule.cs'), 'utf8');
  const piecesSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Building/BuildPieceModule.cs'), 'utf8');
  assert.match(navSrc, /fact\.edge === 'released'[\s\S]*?onButtonRelease/, 'navigation.ts dispatches controller-button released edges');
  assert.match(mainSrc, /onButtonRelease:[\s\S]*?commandRadial\.releaseToggleButton\(\)/, 'main.ts forwards radial button release to commandRadial');
  assert.match(radialSrc, /dialog\.addEventListener\(DIRECTION_EVENT,[\s\S]*?steered = true/, 'keyboard arrow / D-pad / stick navigation marks radial as steered for hold-release');
  assert.doesNotMatch(radialSrc, /POINTER_SETTLE_MS/, 'fast mouse steering during X hold must not be dropped by a settling timer (#11783 R11783-17)');
  assert.match(radialSrc, /id: 'undo-build'[\s\S]*?available: intents !== undefined && undoAllowed[\s\S]*?reason: undoAllowed \? '' : undoReason/, 'Undo Build reflects C# undoAllowed and refusal reason');
  assert.match(radialSrc, /id: 'ready-weapon'[\s\S]*?claim\(\{ action: 'ready-weapon' \}\)/, 'Command Radial exposes Ready / Put Away Weapon for controller players (#12728)');
  assert.match(radialSrc, /id: 'light-charge'[\s\S]*?claim\(\{ action: 'light-charge' \}\)/, 'Command Radial Field Tools exposes Light Charge (#13111)');
  assert.match(radialSrc, /id: 'throw-charge'[\s\S]*?claim\(\{ action: 'throw-charge' \}\)/, 'Command Radial Field Tools exposes Throw Charge (#13111)');
  assert.match(radialSrc, /id: 'place-keg'[\s\S]*?claim\(\{ action: 'place-keg' \}\)/, 'Command Radial Field Tools exposes Place Powder Keg (#13111)');
  assert.match(piecesSrc, /TryUndoLast\(out string message\)/, 'BuildPieceModule supports undoing player-placed Build Mode pieces (#11783 R11783-16)');
  assert.match(actionSrc, /player\.Pieces is \{ CanUndo: true \} pieces && pieces\.TryUndoLast/, 'Undo Build prefers BuildPieceModule Build Mode pieces over debug stamps');
});

test('Developer Tools use shared RustyWorlds.Developing menu, overlays, and timings without legacy observe.ts (#13098)', () => {
  const devSrc = readFileSync(join(uiRoot, 'developer.ts'), 'utf8');
  const productSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/CraftSurviveProduct.cs'), 'utf8');
  const pagesSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Debugging/WanderingDeveloperPages.cs'), 'utf8');
  assert.ok(!existsSync(join(uiRoot, 'observe.ts')), 'legacy src/ui/observe.ts is removed in favor of shared DeveloperPages');
  assert.ok(!existsSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Debugging/DebugOverlayHost.cs')), 'legacy DebugOverlayHost.cs is removed in favor of RustyWorlds.Developing.Overlays');
  assert.ok(!existsSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Debugging/DebugOverlayDebugModule.cs')), 'legacy DebugOverlayDebugModule.cs is removed in favor of OverlaysDebugModule');
  assert.match(devSrc, /from '\.\/worlds\/worlds-developer\.js'/, 'developer.ts mounts shared worlds-developer.ts');
  assert.match(devSrc, /mountDeveloperMenu/, 'developer.ts invokes mountDeveloperMenu');
  assert.match(devSrc, /\.worlds-developer__opener\s*\{\s*display:\s*none\s*!important;/, 'developer.ts hides floating Worlds opener button to obey #11782 HUD rules');
  assert.match(productSrc, /new OverlaysDebugModule\(debugOverlays\)/, 'CraftSurviveProduct registers shared OverlaysDebugModule');
  assert.match(productSrc, /new SlowDebugModule\(updateTimings\)/, 'CraftSurviveProduct registers shared SlowDebugModule');
  assert.match(productSrc, /new BlowsDebugModule\(/, 'CraftSurviveProduct registers shared BlowsDebugModule (#13109)');
  assert.match(productSrc, /new WorldsMenuDebugModule\(BuildDeveloperPages\)/, 'CraftSurviveProduct registers shared MenuDebugModule');
  assert.match(pagesSrc, /EveryGamesPages\.OverlaysOf\(overlays\)/, 'WanderingDeveloperPages includes shared Overlays page');
  assert.match(pagesSrc, /EveryGamesPages\.Slow\(timings\)/, 'WanderingDeveloperPages includes shared Slow moments page');
  assert.match(pagesSrc, /EveryGamesPages\.Blows\(readStrikeLog\)/, 'WanderingDeveloperPages includes shared Blows page (#13109)');
  const weaponCatalogSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Combat/WeaponCatalog.cs'), 'utf8');
  assert.doesNotMatch(weaponCatalogSrc, /class MeleeSwingMachine/, 'prototype MeleeSwingMachine is retired in favor of WanderingFighting (#13109)');
});

test('RustyWorlds v0.1.114-dev Escape/Back, CommandsPage, TalkPage, WordsPage, and PageLines.Panel wiring stays intact (#13195, #13243)', () => {
  const mainSrc = readFileSync(join(uiRoot, 'main.ts'), 'utf8');
  const screensSrc = readFileSync(join(uiRoot, 'screens.ts'), 'utf8');
  const devSrc = readFileSync(join(uiRoot, 'developer.ts'), 'utf8');
  const useMenuSrc = readFileSync(join(uiRoot, 'use-menu.ts'), 'utf8');
  const townSrc = readFileSync(join(uiRoot, 'town.ts'), 'utf8');
  const wordsLogSrc = readFileSync(join(uiRoot, 'words-log.ts'), 'utf8');
  const layoutCss = readFileSync(join(uiRoot, 'layout.css'), 'utf8');
  const csprojSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/CraftSurvive.Game.csproj'), 'utf8');
  const pagesSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Debugging/WanderingDeveloperPages.cs'), 'utf8');

  // 1. Unified Escape / Back via worlds-escape.ts mounted ahead of navigation & interaction
  assert.match(mainSrc, /from '\.\/worlds\/worlds-escape\.js'/, 'main.ts imports worlds-escape.ts');
  assert.ok(mainSrc.indexOf('mountEscape(') > 0 && mainSrc.indexOf('mountEscape(') < mainSrc.indexOf('mountNavigation('),
    'mountEscape is mounted ahead of mountNavigation');
  assert.ok(mainSrc.indexOf('mountEscape(') < mainSrc.indexOf('mountInteraction('),
    'mountEscape is mounted ahead of mountInteraction');
  assert.doesNotMatch(devSrc, /const CLOSE_KEY = 'Escape'/, 'developer.ts delegates Escape closing to unified mountEscape');
  assert.match(screensSrc, /worldsHotbar\.back\(\)/, 'screens.ts delegates Hotbar Back to worldsHotbar.back() (act: "back")');
  assert.match(screensSrc, /worldsPack\.back\(\)/, 'screens.ts delegates Pack Back to worldsPack.back() (act: "back")');

  // 2. Unified radial CommandsPage / worlds-commands.ts + live Search + intents in csproj
  const thingsSrc = readFileSync(join(repoRoot, 'src/CraftSurvive.Game/Modules/Things/WorldThingsModule.cs'), 'utf8');
  assert.match(csprojSrc, /Include="worlds\.commands"\s+Value="payload:worlds\.commands\.v1"/, 'CraftSurvive.Game.csproj declares worlds.commands intent');
  assert.match(csprojSrc, /Include="worlds\.talk"\s+Value="payload:worlds\.talk\.v1"/, 'CraftSurvive.Game.csproj declares worlds.talk intent');
  assert.match(csprojSrc, /Include="worlds\.words"\s+Value="payload:worlds\.words\.v1"/, 'CraftSurvive.Game.csproj declares worlds.words intent');
  assert.match(useMenuSrc, /from '\.\/worlds\/worlds-commands\.js'/, 'use-menu.ts wraps shared worlds-commands.ts');
  assert.match(layoutCss, /\.worlds-commands\s+\.ring/, 'layout.css skins .worlds-commands ring with Frontier Ledger tokens');
  assert.match(thingsSrc, /Search\s*=\s*worldSearch/, 'WorldThingsModule wires live container Search onto UseKey (#13243 R13243-1)');
  assert.match(thingsSrc, /Radial\.OfUses\([\s\S]*?search:\s*worldSearch/, 'WorldThingsModule passes live Search to Radial.OfUses for Take › and Number… (#13243 R13243-1)');

  // 3. Portrait-preserving Town adapter over TalkPage + resting mountWordsConsole with setCovered
  assert.match(townSrc, /viewport\.anchor\(anchor,\s*portraitWindow\)/, 'town.ts preserves 3D parahuman portrait cutout via viewport.anchor');
  assert.match(townSrc, /TALK_INTENT/, 'town.ts routes conversation choices and back through worlds.talk');
  assert.match(townSrc, /aria-disabled/, 'town.ts keeps unavailable topics focusable via aria-disabled');
  assert.match(wordsLogSrc, /mountWordsConsole/, 'words-log.ts mounts shared resting mountWordsConsole (#13243 R13243-2)');
  assert.match(wordsLogSrc, /WORDS_INTENT/, 'words-log.ts acknowledges WordsPage incremental TextLog via worlds.words');
  assert.match(mainSrc, /shell\.classList\.toggle\('is-town',\s*inTown\)/, 'main.ts marks .wy-hud.is-town while Town is open so resting log docks clear of Town dialogue (#13243 R13243-3)');
  assert.match(mainSrc, /wordsLog\.setCovered\(covered\)/, 'main.ts wires setCovered coverage to screens and menus (#13243 R13243-2)');
  assert.match(mainSrc, /wordsLog\.setUnlocked\(!covered\s*&&\s*inTown\)/, 'main.ts leaves resting log visible and unlocked during Town conversation (#13243 R13243-2)');
  assert.match(layoutCss, /\.wy-hud\s+\.worlds-words/, 'layout.css skins .worlds-words resting log with Frontier Ledger tokens');
  assert.match(layoutCss, /\.wy-hud\.is-town\s+\.worlds-words\s*\{[\s\S]*?top:\s*4\.25rem;[\s\S]*?bottom:\s*auto;/, 'layout.css docks resting log below compass during Town conversation (#13243 R13243-3)');
  assert.match(layoutCss, /\.wy-hud\.is-town\s+\.worlds-words\.passive\s*\{[\s\S]*?max-height:\s*min\(9\.5rem,\s*20vh\)/, 'layout.css bounds resting log height during Town conversation (#13243 R13243-3)');
  assert.match(layoutCss, /\.wy-town-inner\s*\{[\s\S]*?max-height:\s*calc\(100vh\s*-\s*15\.25rem\)/, 'layout.css caps Town panel height so resting log and Town dialogue never overlap at 1280x720 (#13243 R13243-3)');

  // 4. Structured developer menu panels via PageLines.Panel
  assert.match(pagesSrc, /page\.Panel\(/, 'WanderingDeveloperPages emits structured PageLines.Panel blocks');
  assert.match(pagesSrc, /How to play now/, 'WanderingDeveloperPages includes live "How to play now" panel');

  // 5. Screen focus lifetime & latched ScreenStick navigation wiring (#13264 R13264-1)
  const navSrc = readFileSync(join(uiRoot, 'navigation.ts'), 'utf8');
  assert.match(navSrc, /screenStickOwned/, 'navigation.ts gates raw stick axes on C# screenStickOwned projection');
  assert.match(navSrc, /screenStickX[\s\S]*?screenStickY/, 'navigation.ts routes C# latched ScreenStick into mountScreenNavigation');
  assert.match(mainSrc, /action:\s*'menu-screen-focus'/, 'main.ts reports UI-owned screen focus open/switch/close via menu-screen-focus');
});
