import assert from 'node:assert/strict';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import test from 'node:test';

const repoRoot = resolve(import.meta.dirname, '..', '..');
const uiRoot = join(repoRoot, 'src', 'ui');
const compiledRoot = join(uiRoot, 'generated', 'source');

/** Diagnostic-only modules mounted outside `.wy-hud` (allowed to use monospace/browser tools). */
const DIAGNOSTIC_FILES = new Set([
  'developer.ts',
  'actions.ts',
  'casting.ts',
  'observe.ts',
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

test('CSS stylesheets obey Servo compatibility rules (no :has() or ::backdrop)', () => {
  for (const file of cssFiles) {
    const body = readFileSync(join(uiRoot, file), 'utf8');
    const stripped = body.replace(/\/\*[\s\S]*?\*\//g, '');
    assert.ok(!/:has\s*\(/.test(stripped), `${file} must not use :has() (unsupported in Servo)`);
    assert.ok(!/::backdrop\b/.test(stripped), `${file} must not use ::backdrop (use --wy-scrim spread shadow)`);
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

test('scale.chooseScale fits 1080p, 1440p, 4K and respects bounds', async (t) => {
  const scalePath = join(compiledRoot, 'scale.js');
  if (!existsSync(scalePath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { chooseScale, DEFAULT_SCALE_RANGE } = await import(scalePath);
  assert.equal(chooseScale(1920, 1080, null, DEFAULT_SCALE_RANGE), 1);
  assert.equal(chooseScale(2560, 1440, null, DEFAULT_SCALE_RANGE), 1.333);
  assert.equal(chooseScale(3840, 2160, null, DEFAULT_SCALE_RANGE), 2);
  assert.equal(chooseScale(1920, 1080, 1.5, DEFAULT_SCALE_RANGE), 1.5);
  assert.equal(chooseScale(1920, 1080, 10, DEFAULT_SCALE_RANGE), 3);
  assert.equal(chooseScale(1920, 1080, 0.1, DEFAULT_SCALE_RANGE), 0.5);
  assert.equal(chooseScale(0, 0, null, DEFAULT_SCALE_RANGE), 1);
});

test('skin.skinProperty maps art-kit identities cleanly', async (t) => {
  const skinPath = join(compiledRoot, 'skin.js');
  if (!existsSync(skinPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { skinProperty } = await import(skinPath);
  assert.equal(skinProperty('ui.chrome.window.v1'), '--skin-chrome-window');
  assert.equal(skinProperty('ui.chrome.button.focus.v2'), '--skin-chrome-button-focus');
  assert.equal(skinProperty('not.a.skin'), null);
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

test('projection.ts runtime type guards validate statuses, mixed hotbar entries, and uiScale', async (t) => {
  const projPath = join(compiledRoot, 'projection.js');
  if (!existsSync(projPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { readProjectedStatuses, readProjectedHotbar, readProjectedUiScale } = await import(projPath);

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

  assert.equal(readProjectedUiScale({}), null);
  const autoScale = readProjectedUiScale({ uiScale: null, uiScaleRange: { minimum: 0.5, maximum: 3, step: 0.25 } });
  assert.equal(autoScale.chosen, null);
  assert.equal(autoScale.range.maximum, 3);
  const fixedScale = readProjectedUiScale({ uiScale: 1.5 });
  assert.equal(fixedScale.chosen, 1.5);
});

test('options partitions Game vs Video settings, formats Auto UI scale, and routes Lighting groups', async (t) => {
  const optsPath = join(compiledRoot, 'options.js');
  if (!existsSync(optsPath)) {
    t.skip('Run UI build before unit-testing compiled modules');
    return;
  }
  const { parseGameOptions, partitionGameOptions, formatOptionValue, videoGroupBelongsToTab } = await import(optsPath);
  const parsed = parseGameOptions({
    gameOptions: [
      'viewdistance|View distance|6|16|1|× 128 m|12|Far field.',
      'groundcover|Ground cover|128|384|32|m|256|Grass reach.',
      'fieldofview|Field of view|55|100|1|°|70|Vertical FOV.',
      'weathereffects|Weather effects|0|100|5|%|100|Rain & snow.',
      'uiscale|Interface scale|0|300|25|%|0|HUD scale.',
    ].join(';'),
  });
  const { game, video } = partitionGameOptions(parsed);
  assert.deepEqual(game.map((o) => o.id), ['fieldofview', 'weathereffects', 'uiscale']);
  assert.deepEqual(video.map((o) => o.id), ['viewdistance', 'groundcover']);
  assert.equal(formatOptionValue({ id: 'uiscale', unit: '%' }, 0), 'Auto');
  assert.equal(formatOptionValue({ id: 'uiscale', unit: '%' }, 125), '125%');
  assert.equal(formatOptionValue({ id: 'fieldofview', unit: '°' }, 70), '70°');
  assert.equal(videoGroupBelongsToTab('Display', 'video'), true);
  assert.equal(videoGroupBelongsToTab('Quality', 'video'), true);
  assert.equal(videoGroupBelongsToTab('World', 'video'), true);
  assert.equal(videoGroupBelongsToTab('Lighting', 'video'), false);
  assert.equal(videoGroupBelongsToTab('Lighting', 'lighting'), true);
  assert.equal(videoGroupBelongsToTab('Advanced', 'lighting'), true);
});
