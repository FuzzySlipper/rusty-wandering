// The live-lane client: one small program for driving a running CraftSurvive over its host's HTTP
// surface. It needs a host started with --live-debug (as `rusty dev` in .den-serve.json is), and
// takes the host's address from the environment, so it runs on any machine:
//
//   CRAFT_ORIGIN=http://127.0.0.1:<port> node scripts/live.mjs <command> [options]
//   (or CRAFT_PORT=<port>, with CRAFT_HOST defaulting to 127.0.0.1)
//
// Commands:
//   exec <debug command...>              run one debug command and print its answer
//   walk [--action walk-forward] [--steps 60] [--minimum 4]
//                                        hold the action's control as harness input over a known number
//                                        of simulation steps (the Engine's held time, so the result does
//                                        not depend on how fast the machine runs) and report the
//                                        distance walked; fails unless the player moved at least
//                                        --minimum metres and the product received the key events
//   discovery [--kind StandingStones]    stand at an unvisited place and check the journal noticed,
//                                        saved and counted it as a first visit
//   capture --until <regex> --out <file.rscene> [--readout craft.creatures.readout] [--keep none|ward|heal]
//           [--timeout 120] [--poll 100] [--hold yes|no] [--render <file.png>] [--width 1280] [--height 720]
//                                        poll a readout until the pattern matches, then snapshot the renderer at
//                                        once (#10924): a short state (a search, a display, a bite) is caught, the
//                                        player kept warded or healed meanwhile, time held while the frame renders;
//                                        --frame <file.png> also saves the live frame with its overlays (labels)
//   frame --out <file.png> [--overlays yes|no] [--width 1280] [--height 720]
//                                        the frame the runtime draws now, with the inspection overlays it shows
//                                        (craft.creature.labels): what an offline snapshot render cannot carry
//   cavewalk --from <mouth> --to <mouth> [--resume <stall.json>] [--back 4] [--limit 600] [--stuck 25]
//            [--out <dir>] [--world 19:551000]
//                                        walk a planned cave system from one mouth to another on held input in
//                                        real time, the product steering the view along the walker's way (#11219);
//                                        a walk that makes no progress for --stuck seconds writes a stall record,
//                                        the spot's report and its 3D dump to --out and exits 2 (#11226). With
//                                        --resume it starts at the record's spot (--back metres before it)
//                                        instead of the mouth, once the boxes and chunks there are resident
//
// Input goes through the Engine's harness lane (control/claim, runtime/input, control/release; see
// the Engine's playtest-inspection guide): it reaches the product exactly as a page's key would,
// without a page, and an attached page shows the input as held by this client.

const INPUT_CONTEXT = 'gameplay.default';
const CLAIM_LABEL = 'craft-live';
// A GPU-less CI runner can take several seconds an update: the lease covers a long hold and the wait
// for an update to see both key edges after it.
const LEASE_MS = '60000';
const INPUT_OBSERVATION_TIMEOUT_MS = 30000;
const INPUT_OBSERVATION_POLL_MS = 100;
// The Engine's fixed simulation rate, and the most held time one advance call is asked for: three
// steps, so one call stays well inside fetch's five-minute response limit on the GPU-less CI runner,
// where a step renders in software and has taken over forty seconds on the slowest runners.
const STEPS_PER_SECOND = 60;
const ADVANCE_CHUNK_MS = 50;
// Steps run after the release so the product sees it before the claim goes.
const RELEASE_STEPS = 6;
const DISCOVERY_WAIT_MS = 3000;
const JOURNAL_HEADER_BYTES = 32;
const JOURNAL_RECORD_BYTES = 51;

function origin() {
  if (process.env.CRAFT_ORIGIN) return process.env.CRAFT_ORIGIN.replace(/\/$/, '');
  if (process.env.CRAFT_PORT) return `http://${process.env.CRAFT_HOST ?? '127.0.0.1'}:${process.env.CRAFT_PORT}`;
  throw new Error('Set CRAFT_ORIGIN (or CRAFT_PORT) to the running host, for example CRAFT_ORIGIN=http://127.0.0.1:43123.');
}

async function exec(command) {
  const response = await fetch(`${origin()}/__rusty/product/runtime/debug/execute`, {
    method: 'POST', headers: { 'content-type': 'text/plain; charset=utf-8' }, body: command,
  });
  const text = await response.text();
  if (!response.ok) throw new Error(`${command} answered HTTP ${response.status}: ${text.slice(0, 200)} (is the host running with --live-debug?)`);
  return text.trim();
}

async function post(path, body) {
  const response = await fetch(`${origin()}${path}`, {
    method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body),
  });
  const text = await response.text();
  const result = text.length > 0 ? JSON.parse(text) : {};
  if (!response.ok || result.accepted === false) throw new Error(`${path} refused: ${text.slice(0, 300)}`);
  return result;
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const ARRIVAL_POLL_MS = 1000;
const ARRIVAL_TIMEOUT_MS = 600000;

// A teleport far away answers arriving while its ground is made ready (#11390); this waits until the player has moved.
async function teleport(x, y, z) {
  const answer = await exec(`craft.player.teleport ${x} ${y} ${z}`);
  if (!answer.startsWith('arriving')) return answer;
  const deadline = Date.now() + ARRIVAL_TIMEOUT_MS;
  while (Date.now() < deadline) {
    await sleep(ARRIVAL_POLL_MS);
    const where = await exec('craft.player.where');
    if (!where.includes('arrival=[pending')) return where.match(/arrival=\[(.*)\]$/)?.[1] ?? where;
  }
  throw new Error(`the teleport to ${x},${y},${z} was still arriving after ${ARRIVAL_TIMEOUT_MS / 1000} s`);
}
const observe = async () => JSON.parse(await exec('playtest.observe'));
const field = (readout, name) => readout.match(new RegExp(`${name}=([^\\s;]+)`))?.[1];

function options(argv, defaults) {
  const result = { ...defaults };
  for (let index = 0; index < argv.length; index += 2) {
    const name = argv[index].replace(/^--/, '');
    if (!(name in defaults)) throw new Error(`unknown option --${name}`);
    result[name] = typeof defaults[name] === 'number' ? Number(argv[index + 1]) : argv[index + 1];
  }
  return result;
}

/** Runs exactly this many simulation steps of held time, in bounded advances. */
async function advance(steps) {
  let remaining = (steps * 1000) / STEPS_PER_SECOND;
  while (remaining > 0) {
    const ms = Math.min(ADVANCE_CHUNK_MS, remaining);
    await exec(`engine.time.advance ${ms}`);
    remaining -= ms;
  }
}

/**
 * Holds one action's control for a number of simulation steps through the harness lane, then gives
 * input back. Time is held (manual mode) for the hold, so the walk covers the same steps on any
 * machine, and the previous time mode is restored after.
 */
async function hold(key, steps, initialKeyEvents) {
  const before = JSON.parse(await exec('engine.time'));
  await exec('engine.time.mode manual');
  const held = async () => ({ step: BigInt(JSON.parse(await exec('engine.time')).simulationStep), updates: Number(field(await exec('craft.player.readout'), 'updates')) });
  const start = await held();
  const presentation = JSON.parse(await exec('engine.renderer.presentation'));
  let claim = await post('/__rusty/product/runtime/control/claim', { runtime: presentation.runtime, label: CLAIM_LABEL, leaseMs: LEASE_MS });
  let binding = claim.binding;
  let sequence = BigInt(claim.nextInputSequence);
  const send = async (edge) => {
    const result = await post('/__rusty/product/runtime/input', {
      batch: [{ runtime: binding, sequence: String(sequence), context: INPUT_CONTEXT, fact: { kind: 'key', code: key, edge } }],
    });
    sequence = result.nextInputSequence !== undefined ? BigInt(result.nextInputSequence) : sequence + 1n;
    binding = result.binding ?? binding;
  };
  try {
    await send('pressed');
    await advance(steps);
    await send('released');
    await advance(RELEASE_STEPS);
    // A queued input receipt is not product consumption. Keep the claim until both
    // edges reach an update: releasing it first clears queued input on a slow host.
    const deadline = Date.now() + INPUT_OBSERVATION_TIMEOUT_MS;
    let observed = await observe();
    while (observed.keyEvents - initialKeyEvents < 2) {
      if (Date.now() >= deadline) throw new Error('timed out waiting for the product to observe both key edges');
      await sleep(INPUT_OBSERVATION_POLL_MS);
      observed = await observe();
    }
    const end = await held();
    return { ...observed, stepsRun: Number(end.step - start.step), updates: end.updates - start.updates };
  } finally {
    await post('/__rusty/product/runtime/control/release', { runtime: binding });
    if (before.mode !== 'manual') await exec(`engine.time.mode ${before.mode}`);
  }
}

async function walk(argv) {
  const { action, steps, minimum } = options(argv, { action: 'walk-forward', steps: 60, minimum: 4 });
  await exec('craft.menu.title off').catch(() => {});
  const control = JSON.parse(await exec(`playtest.action ${action}`));
  if (!control.available) throw new Error(`${action}: ${control.reason}`);
  const before = await observe();
  const after = await hold(control.key, steps, before.keyEvents);
  const distance = Math.hypot(after.feet.x - before.feet.x, after.feet.z - before.feet.z);
  const keyEvents = after.keyEvents - before.keyEvents;
  const report = { action, key: control.key, steps, stepsRun: after.stepsRun, updates: after.updates, distance: Number(distance.toFixed(3)), keyEvents, before: before.feet, after: after.feet };
  console.log(JSON.stringify(report));
  if (keyEvents < 2) throw new Error(`the product received ${keyEvents} key events, so the movement is not attributable to input`);
  if (distance < minimum) throw new Error(`walked ${distance.toFixed(3)} m, less than --minimum ${minimum}`);
}

/**
 * Saves the frame the runtime draws now as a PNG (#10926), with the inspection overlays it shows when asked: the
 * creature labels live there, and an offline snapshot render does not carry overlays. The runtime answers a small
 * RSF1 header before the PNG; the header's frame facts come back in the X-Rusty-Frame-* response headers.
 */
async function saveFrame(out, overlays = true, width = 1280, height = 720) {
  const response = await fetch(`${origin()}/__rusty/product/runtime/frames/capture?overlays=${overlays ? 1 : 0}&width=${width}&height=${height}`);
  if (!response.ok) throw new Error(`frame capture answered HTTP ${response.status}: ${(await response.text()).slice(0, 200)}`);
  const bytes = Buffer.from(await response.arrayBuffer());
  const png = bytes.indexOf(Buffer.from([0x89, 0x50, 0x4e, 0x47]));
  if (png < 0) throw new Error('the frame capture held no PNG');
  const { writeFile } = await import('node:fs/promises');
  await writeFile(out, bytes.subarray(png));
  return { out, overlays: response.headers.get('x-rusty-frame-overlays') };
}

async function frame(argv) {
  const o = options(argv, { out: '', overlays: 'yes', width: 1280, height: 720 });
  if (!o.out) throw new Error('frame needs --out <file.png>');
  console.log(JSON.stringify(await saveFrame(o.out, o.overlays === 'yes', o.width, o.height)));
}

/** The scene renderer of the pinned pair's runtime pack, unless RUSTY_SCENE_RENDER names one. */
async function sceneRenderer() {
  if (process.env.RUSTY_SCENE_RENDER) return process.env.RUSTY_SCENE_RENDER;
  const { readFile } = await import('node:fs/promises');
  const props = await readFile(new URL('../Directory.Build.props', import.meta.url), 'utf8');
  const pin = props.match(/<RustyEnginePackageVersion>([^<]+)</)?.[1];
  if (!pin) throw new Error('no RustyEnginePackageVersion in Directory.Build.props; set RUSTY_SCENE_RENDER');
  return `${process.env.HOME}/.cache/rusty-engine/pairs/${pin}/runtime-pack/bin/rusty-scene-render`;
}

/**
 * Waits for a state and snapshots it (#10924). Polls a readout (by default every creature) until the pattern matches,
 * keeping the player warded or healed while it waits if asked, then takes the renderer's snapshot straight away. With
 * --hold yes, time is held (manual mode) from the match until the frame is rendered, so the player is not bitten to
 * death while a slow render runs; --render writes the PNG with the pair's rusty-scene-render.
 */
async function capture(argv) {
  const o = options(argv, { until: '', out: '', readout: 'craft.creatures.readout', keep: 'none', timeout: 120, poll: 100, hold: 'yes', render: '', frame: '', width: 1280, height: 720, frames: 3 });
  if (!o.until || (!o.out && !o.frame)) throw new Error('capture needs --until <regex> and --out <file.rscene> or --frame <file.png>');
  const pattern = new RegExp(o.until);
  const started = Date.now();
  let readout = '';
  let polls = 0;
  while (true) {
    if (o.keep !== 'none' && polls % 10 === 0) await exec(o.keep === 'ward' ? 'craft.player.ward' : 'craft.player.heal');
    readout = await exec(o.readout);
    polls++;
    if (pattern.test(readout)) break;
    if (Date.now() - started > o.timeout * 1000) throw new Error(`no match for /${o.until}/ in ${o.timeout} s (${polls} polls); last: ${readout.slice(0, 300)}`);
    await sleep(o.poll);
  }

  const before = o.hold === 'yes' ? JSON.parse(await exec('engine.time')) : null;
  if (before) await exec('engine.time.mode manual');
  try {
    const matched = readout.split(/\s*\|\s*/).filter((part) => pattern.test(part));
    const report = { waitedMs: Date.now() - started, polls, matched };
    if (o.frame) report.frame = await saveFrame(o.frame, true, o.width, o.height);
    if (o.out) {
      report.snapshot = (await exec(`engine.renderer.snapshot ${o.out}`)).slice(0, 200);
      report.out = o.out;
    }
    if (o.render && o.out) {
      const { execFile } = await import('node:child_process');
      const renderer = await sceneRenderer();
      await new Promise((resolve, reject) => execFile(renderer, [o.out, o.render, '--width', String(o.width), '--height', String(o.height), '--frames', String(o.frames)],
        { maxBuffer: 1 << 24 }, (error, stdout, stderr) => (error ? reject(new Error(`${renderer} failed: ${stderr || error.message}`)) : resolve(stdout))));
      report.png = o.render;
    }
    console.log(JSON.stringify(report));
  } finally {
    if (before && before.mode !== 'manual') await exec(`engine.time.mode ${before.mode}`);
  }
}

async function discovery(argv) {
  const { kind } = options(argv, { kind: 'StandingStones' });
  // The journal looks around every few steps; let it catch up with wherever the player already is.
  await sleep(DISCOVERY_WAIT_MS);
  const before = await exec('craft.discovery.readout');
  const firstVisits = Number(field(before, 'firstVisits'));
  const rows = (await exec(`craft.discovery.find ${kind} 4096`)).split('; ');
  const unvisited = rows.map((row) => row.match(/@(-?\d+),(-?\d+) d=[\d.]+ ground=(-?\d+) known=(\w+)/)).find((match) => match && match[4] === 'none');
  if (!unvisited) throw new Error(`no unvisited ${kind} within reach: ${rows.slice(0, 3).join('; ')}`);
  const [, x, z, ground] = unvisited.map(Number);
  console.log(`standing at the ${kind} at ${x},${z} (ground ${ground})`);
  await teleport(x + 0.5, ground + 3, z + 0.5);
  await sleep(DISCOVERY_WAIT_MS);
  const after = await exec('craft.discovery.readout');
  console.log(after);
  const places = Number(field(after, 'places'));
  const stored = field(after, 'stored')?.split('/');
  const failures = [];
  if (Number(field(after, 'firstVisits')) !== firstVisits + 1) failures.push(`firstVisits went ${firstVisits} -> ${field(after, 'firstVisits')}, not up by one`);
  if (stored?.[0] !== 'True') failures.push('the journal is not stored');
  else if (Number(stored[1]) !== JOURNAL_HEADER_BYTES + JOURNAL_RECORD_BYTES * places) failures.push(`the stored journal is ${stored[1]} bytes for ${places} places`);
  if (!['absent', 'restored'].includes(field(after, 'restore')) && !field(after, 'restore')?.startsWith('discarded')) failures.push('restore does not say what it did');
  if (failures.length > 0) throw new Error(failures.join('; '));
}

// --- cavewalk (#11219, #11226) ---------------------------------------------------------------------------------------

const CAVEWALK_POLL_MS = 500;
const CAVEWALK_SETUP_TIMEOUT_MS = 300000;
const CAVEWALK_RESUME_TIMEOUT_MS = 120000;
const CAVEWALK_RESTORE_WAIT_MS = 15000;
// A walk stopped this long jumps as a player would at a lip, and still stopped after a jump, takes hold to climb.
const CAVEWALK_STOPPED_MS = 1500;
const CAVEWALK_PROGRESS_METRES = 0.3;
const CAVEWALK_ARRIVED_METRES = 2;
const CAVEWALK_TAP_MS = 150;
// A swimmer whose steering point ahead stands this far below them holds the dive (crouch) until it no longer does (#11485).
const CAVEWALK_DIVE_BELOW_METRES = 0.5;

/** Polls a debug command until its answer matches, or fails after the timeout with the last answer. */
async function until(command, pattern, timeoutMs, pollMs = 2000) {
  const started = Date.now();
  let answer = '';
  while (Date.now() - started < timeoutMs) {
    answer = await exec(command);
    if (pattern.test(answer)) return answer;
    await sleep(pollMs);
  }
  throw new Error(`${command} did not answer ${pattern} in ${timeoutMs / 1000} s: ${answer.slice(0, 300)}`);
}

/** The golden-seed world, the planned system held and the way laid from one mouth to another; the player outside the entry. */
async function caveSetup(world, from, to, beforeWay = async () => {}) {
  const began = Date.now();
  const phase = (name) => console.log(`  ${name} at ${((Date.now() - began) / 1000).toFixed(1)} s`);
  const [seed, size] = world.split(':');
  // A host just started may answer before its saved world is restored: give the restore a moment before making the world anew.
  const wanted = new RegExp(`seed=${seed};size=${size}`);
  const restored = await until('craft.world.map', wanted, CAVEWALK_RESTORE_WAIT_MS, CAVEWALK_POLL_MS).then(() => true, () => false);
  if (!restored) {
    await exec(`craft.world.create ${seed} ${size}`);
    await until('craft.world.map', wanted, CAVEWALK_SETUP_TIMEOUT_MS);
    phase('world created');
  }
  await exec('craft.world.view close');
  await exec('craft.world.hour 11');
  await exec(`craft.cave.plan goto:${from}`);
  await until('craft.cave.plan status', /boxes=/, CAVEWALK_SETUP_TIMEOUT_MS, CAVEWALK_POLL_MS);
  phase('system held');
  console.log((await exec(`craft.cave.plan goto:${from}`)).slice(0, 200));
  await beforeWay(phase);
  const way = await until(`craft.cave.plan way:${from}:${to}`, /^way/, CAVEWALK_SETUP_TIMEOUT_MS, CAVEWALK_POLL_MS);
  phase('way laid');
  console.log(way);
  return way;
}

/** Writes the stall record, the spot's report and its dump (the report and the dump read where the player stands). */
async function writeStall(out, record) {
  const { mkdirSync, writeFileSync } = await import('node:fs');
  mkdirSync(out, { recursive: true });
  const why = await exec('craft.cave.why here');
  record.why = why;
  // The way itself (steering points, the walker's cells and moves) and the walker's expectation at the stall: a resume lays
  // the way again and compares it with this one.
  const way = JSON.parse(await exec('craft.cave.way here'));
  record.expected = way.expected ?? null;
  record.way = { length: way.length, steering: way.steering, walker: way.walker ?? null };
  writeFileSync(`${out}/stall.json`, JSON.stringify(record, null, 2));
  writeFileSync(`${out}/why.txt`, why + '\n');
  writeFileSync(`${out}/spot.json`, await exec('craft.cave.dump here'));
  console.log(`stall record, report and dump in ${out}\n${why}`);
}

/** Whether a way laid now is the one a stall record holds: the walker's cells and moves, and the steering points. */
function sameWay(recorded, now) {
  if (!recorded) return { same: false, why: 'the record holds no way (recorded before #11226 kept it)' };
  const cells = (w) => JSON.stringify(w?.walker?.cells ?? []);
  if (cells(recorded) !== cells(now)) {
    const a = recorded.walker?.cells ?? [], b = now.walker?.cells ?? [];
    const first = a.findIndex((c, i) => JSON.stringify(c) !== JSON.stringify(b[i]));
    return { same: false, why: `walker cells ${a.length} then, ${b.length} now, first differing at ${first < 0 ? Math.min(a.length, b.length) : first}` };
  }
  if (JSON.stringify(recorded.steering) !== JSON.stringify(now.steering)) return { same: false, why: `steering way ${recorded.length} m then, ${now.length} m now` };
  return { same: true };
}

async function cavewalk(argv) {
  const o = options(argv, { from: 4, to: 3, resume: '', back: 4, limit: 600, stuck: 25, out: '', world: '19:551000' });
  const record = o.resume ? JSON.parse((await import('node:fs')).readFileSync(o.resume, 'utf8')) : null;
  const [from, to] = record ? [record.from, record.to] : [o.from, o.to];
  const started = Date.now();
  // A resume asks for the stall's own box first (held at the spot while it generates, is admitted and dressed), and lays the
  // way while the way's other boxes follow.
  const atSpot = record?.feet && record?.heading !== undefined
    ? async (phase) => {
      await exec(`craft.cave.resume at:${record.feet.x},${record.feet.y},${record.feet.z},${record.heading}`);
      let waiting = '';
      await until('craft.cave.resume status', { test: (answer) => {
        const now = answer.match(/waiting: ([^;]*)/)?.[1] ?? '';
        if (now !== waiting) phase(`  waiting: ${(waiting = now) || 'nothing'}`);
        return /ready=True/.test(answer);
      } }, CAVEWALK_RESUME_TIMEOUT_MS, CAVEWALK_POLL_MS);
      phase('at the stall');
    }
    : undefined;
  await caveSetup(record?.world ?? o.world, from, to, atSpot);
  if (record) {
    // The way laid now against the record's: the same walker cells and steering points mean `along` is the same place.
    const now = JSON.parse(await exec('craft.cave.way -'));
    const same = sameWay(record.way, now);
    console.log(`  the way laid now ${same.same ? 'matches the record' : `differs from the record: ${same.why}`}`);
    const along = Math.max(0, record.along - o.back);
    if (!same.same && !record.feet) throw new Error('the way differs from the record and the record has no feet to resume at');
    await exec(same.same ? `craft.cave.resume along:${along}` : `craft.cave.resume at:${record.feet.x},${record.feet.y},${record.feet.z},${record.heading}`);
    console.log(await until('craft.cave.resume status', /ready=True/, CAVEWALK_RESUME_TIMEOUT_MS, CAVEWALK_POLL_MS));
    console.log(`  resumed at ${((Date.now() - started) / 1000).toFixed(1)} s`);
    if (record.expected && record.feet) {
      // The walker's expectation at the recorded stall, read again on the way laid now.
      const now = JSON.parse(await exec(`craft.cave.way ${record.feet.x},${record.feet.y},${record.feet.z},${record.heading}`)).expected;
      const was = record.expected;
      const describe = (e) => e ? `cell ${e.cell} ${e.move}, next ${e.nextMove ?? '-'} ${e.nextRise ?? ''}${e.climb ? `, climb ${e.climb.pitch} m at cell ${e.climb.cell}` : ''}` : 'none';
      const agree = JSON.stringify(was.climb ?? null) === JSON.stringify(now?.climb ?? null) && was.cell === now?.cell;
      console.log(`  the walker's expectation at the stall: recorded ${describe(was)}; now ${describe(now)}${agree ? ' (the same)' : ' - DIFFERENT'}`);
    }
  }
  console.log(`set up in ${((Date.now() - started) / 1000).toFixed(1)} s`);
  const out = o.out || `authoring/assets/traversal-spots/M${from}-M${to}-${new Date().toISOString().replace(/[:.]/g, '-')}`;

  const forward = JSON.parse(await exec('playtest.action walk-forward'));
  const jump = JSON.parse(await exec('playtest.action jump'));
  const climbKey = JSON.parse(await exec('playtest.action climb'));
  const diveKey = JSON.parse(await exec('playtest.action dive'));
  if (!forward.available) throw new Error(`walk-forward: ${forward.reason}`);
  console.log(await exec('craft.cave.steer in'));
  const presentation = JSON.parse(await exec('engine.renderer.presentation'));
  const claim = await post('/__rusty/product/runtime/control/claim', { runtime: presentation.runtime, label: 'craft-cave-walk', leaseMs: String((o.limit + 30) * 1000) });
  let binding = claim.binding;
  let sequence = BigInt(claim.nextInputSequence);
  const send = async (code, edge) => {
    const result = await post('/__rusty/product/runtime/input', { batch: [{ runtime: binding, sequence: String(sequence), context: INPUT_CONTEXT, fact: { kind: 'key', code, edge } }] });
    sequence = result.nextInputSequence !== undefined ? BigInt(result.nextInputSequence) : sequence + 1n;
    binding = result.binding ?? binding;
  };
  const tap = async (code) => {
    await send(code, 'pressed');
    await sleep(CAVEWALK_TAP_MS);
    await send(code, 'released');
  };
  const walking = Date.now();
  let lastProgress = -1e9, progressAt = Date.now(), stoppedSince = Date.now(), jumps = 0, climbs = 0, dives = 0, stuckJumps = 0, samples = 0;
  let diving = false;
  let outcome = 'limit';
  let last = {};
  try {
    await send(forward.key, 'pressed');
    while ((Date.now() - walking) / 1000 < o.limit) {
      await sleep(CAVEWALK_POLL_MS);
      const readout = await exec('craft.cave.readout');
      const [along, length] = (field(readout, 'along') ?? '0/0m').replace('m', '').split('/').map(Number);
      const off = Number(readout.match(/off=([0-9.]+)m/)?.[1] ?? 0);
      const seen = await observe();
      last = { along, length, off, feet: seen.feet, heading: seen.yawDegrees, depth: field(readout, 'depth'), cave: field(readout, 'within') };
      // In water, the way going down ahead: dive for it, held while it still goes down.
      const rise = Number(readout.match(/rise=(-?[0-9.]+)m/)?.[1] ?? 0);
      const swimming = /water=True/.test(readout);
      const dive = diveKey.available && swimming && rise < -CAVEWALK_DIVE_BELOW_METRES;
      if (dive !== diving) {
        await send(diveKey.key, dive ? 'pressed' : 'released');
        diving = dive;
        if (dive) dives++;
      }
      const line = `${((Date.now() - walking) / 1000).toFixed(1)}s along=${along.toFixed(1)}/${length}m off=${off.toFixed(1)}m rise=${rise.toFixed(1)}m${swimming ? ' swimming' : ''}${diving ? ' diving' : ''} depth=${last.depth} within=${last.cave} admitted=${field(readout, 'admitted')} dressed=${field(readout, 'dressed')}`;
      if (samples++ % 4 === 0) console.log(line);
      if (length > 0 && along >= length - CAVEWALK_ARRIVED_METRES) {
        outcome = 'reached';
        console.log(`reached: ${line}`);
        break;
      }

      const progress = along - off;
      if (Math.abs(progress - lastProgress) > CAVEWALK_PROGRESS_METRES) {
        lastProgress = progress;
        progressAt = stoppedSince = Date.now();
        stuckJumps = 0;
      } else if (Date.now() - progressAt > o.stuck * 1000) {
        outcome = 'stalled';
        console.log(`stalled: no progress for ${o.stuck} s: ${line}`);
        break;
      } else if (Date.now() - stoppedSince > CAVEWALK_STOPPED_MS) {
        if (stuckJumps < 1) {
          await tap(jump.key);
          jumps++;
          stuckJumps++;
        } else {
          await tap(climbKey.available ? climbKey.key : 'key-e');
          climbs++;
          stuckJumps = 0;
        }
        stoppedSince = Date.now();
      }
    }
  } finally {
    await send(forward.key, 'released');
    if (diving) await send(diveKey.key, 'released');
    await sleep(400);
    await post('/__rusty/product/runtime/control/release', { runtime: binding });
    await exec('craft.cave.steer off');
  }

  console.log(`walked ${((Date.now() - walking) / 1000).toFixed(1)} s: ${outcome}, jumps=${jumps}, climbs=${climbs}, dives=${dives}`);
  if (outcome === 'stalled') {
    await writeStall(out, {
      kind: 'traversal-stall', version: 1, world: record?.world ?? o.world, from, to, along: last.along, wayLength: last.length, off: last.off,
      feet: last.feet, heading: last.heading, depth: last.depth, box: last.cave, jumps, climbs, dives, stuckSeconds: o.stuck, resumedFrom: o.resume || null,
      at: new Date().toISOString(),
    });
    process.exitCode = 2;
  }
}

const [command, ...rest] = process.argv.slice(2);
const commands = {
  exec: async (argv) => console.log(await exec(argv.join(' '))),
  walk,
  discovery,
  capture,
  frame,
  cavewalk,
};
try {
  if (!(command in commands)) throw new Error(`usage: node scripts/live.mjs <${Object.keys(commands).join('|')}> [options]`);
  await commands[command](rest);
} catch (error) {
  console.error(error.message);
  process.exit(1);
}
