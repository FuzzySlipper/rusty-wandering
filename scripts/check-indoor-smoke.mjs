#!/usr/bin/env node
// Headless live-runtime verification for indoor house & separate-cave smoke (#12339 R12339-1, R12339-3).
//
// Starts its own isolated `rusty dev --headless --live-debug` session on a free non-ephemeral port,
// stops it on exit, and quantitatively asserts all 4 admitted-time effects with ZERO manual
// SmokeSource or SmokePuff injections (sources=0):
//   1. Fire-driven ceiling-down stratification & visibility reduction in a timber-burning room
//   2. Doorway venting (SmokeVented > 0 after clearing a doorway in the room wall)
//   3. Sealed-fire oxygen starvation in an airtight stone chamber with timber fuel
//   4. Separate cave/dungeon session (DungeonSpace) fire-to-smoke via SetPlaces, optional PNG capture,
//      and clean teardown on `craft.dungeon.leave`
//
// Usage:
//   node scripts/check-indoor-smoke.mjs [--cave-proof /path/to/after-cave-fire-smoke.png] [--origin http://127.0.0.1:<port>]

import { spawn, spawnSync } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import net from 'node:net';
import path from 'node:path';

const BLOCK_STONE = 3;
const BLOCK_PLANKS = 9;
const PORT_LOW = 31000;
const PORT_HIGH = 32767;
const PROJECT = 'src/CraftSurvive.Game/CraftSurvive.Game.csproj';

function parseArgs(argv) {
  const opts = { caveProof: '', origin: '' };
  for (let i = 0; i < argv.length; i += 2) {
    const key = argv[i];
    const value = argv[i + 1];
    if (key === '--cave-proof') opts.caveProof = value;
    else if (key === '--origin') opts.origin = value.replace(/\/$/, '');
    else throw new Error(`Unknown option: ${key}`);
  }
  return opts;
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function findFreePort() {
  for (let attempt = 0; attempt < 80; attempt++) {
    const port = PORT_LOW + Math.floor(Math.random() * (PORT_HIGH - PORT_LOW + 1));
    const ok = await new Promise((resolve) => {
      const srv = net.createServer();
      srv.once('error', () => resolve(false));
      srv.listen(port, '127.0.0.1', () => {
        srv.close(() => resolve(true));
      });
    });
    if (ok) return port;
  }
  throw new Error('Could not find a free port in 31000..32767');
}

function assert(cond, message) {
  if (!cond) throw new Error(`ASSERTION FAILED: ${message}`);
}

async function exec(origin, command) {
  const res = await fetch(`${origin}/__rusty/product/runtime/debug/execute`, {
    method: 'POST',
    headers: { 'content-type': 'text/plain; charset=utf-8' },
    body: command,
  });
  const text = (await res.text()).trim();
  if (!res.ok) throw new Error(`${command} -> HTTP ${res.status}: ${text.slice(0, 240)}`);
  return text;
}

async function waitUpdates(origin, delta = 5, timeoutMs = 30000) {
  const readUpdates = async () => {
    const r = await exec(origin, 'craft.player.readout');
    const m = r.match(/updates=(\d+)/);
    return m ? Number(m[1]) : 0;
  };
  const start = await readUpdates();
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    const now = await readUpdates();
    if (now >= start + delta) return now;
    await sleep(200);
  }
  throw new Error(`Timed out waiting for ${delta} product updates`);
}

async function teleportAndSettle(origin, x, y, z) {
  const ans = await exec(origin, `craft.player.teleport ${x} ${y} ${z}`);
  if (ans.startsWith('arriving')) {
    const deadline = Date.now() + 90000;
    while (Date.now() < deadline) {
      await sleep(500);
      const where = await exec(origin, 'craft.player.where');
      if (!where.includes('arrival=[pending')) break;
    }
  }
  await waitUpdates(origin, 10);
}

function parseSmokeStatus(text) {
  const num = (re) => {
    const m = text.match(re);
    return m ? Number(m[1]) : 0;
  };
  const activePlaces = num(/activePlaces=(\d+)/);
  const total = num(/total=([\d.]+)g/);
  const added = num(/added=([\d.]+)g/);
  const vented = num(/vented=([\d.]+)g/);
  const settled = num(/settled=([\d.]+)g/);
  const heatKj = num(/heat=([\d.-]+)kJ/);
  const sourcesMatches = [...text.matchAll(/sources=(\d+)/g)].map((m) => Number(m[1]));
  const totalSources = sourcesMatches.reduce((a, b) => a + b, 0);
  const fireLinked = text.includes('fireLinked=True');
  const fogVolumes = text.includes('fogVolumes=True');
  const space = text.match(/space=([^\s]+)/)?.[1] ?? 'unknown';
  return { raw: text, activePlaces, total, added, vented, settled, heatKj, totalSources, fireLinked, fogVolumes, space };
}

function parseSmokeSample(text) {
  const num = (re) => {
    const m = text.match(re);
    return m ? Number(m[1]) : 0;
  };
  return {
    raw: text,
    inside: text.includes('inside=True'),
    solid: text.includes('solid=True'),
    smoke: num(/smoke=([\d.]+)g\/m3/),
    warmth: num(/warmth=([\d.-]+)K/),
    steam: num(/steam=([\d.]+)g\/m3/),
    draught: num(/draught=([\d.]+)m\/s/),
  };
}

function parseSmokeLine(text) {
  const num = (re) => {
    const m = text.match(re);
    return m ? Number(m[1]) : 0;
  };
  return {
    raw: text,
    smoke: num(/smoke=([\d.]+)g\/m2/),
    steam: num(/steam=([\d.]+)g\/m2/),
    seen: num(/seen=([\d.]+)/),
  };
}

function parseFireReadout(text) {
  const num = (re) => {
    const m = text.match(re);
    return m ? Number(m[1]) : 0;
  };
  return {
    raw: text,
    space: text.match(/space=([^\s]+)/)?.[1] ?? 'unknown',
    burning: num(/burning=(\d+)/),
    mw: num(/mw=([\d.]+)/),
    caught: num(/caught=(\d+)/),
    burnt: num(/burnt=(\d+)/),
    atRest: text.includes('atRest=True'),
  };
}

async function buildBox(origin, bx, by, bz, sx, sy, sz, shellMaterial) {
  // Floor and roof plates
  await exec(origin, `craft.build.plate ${bx} ${by} ${bz} ${sx} ${sz} ${shellMaterial}`);
  await exec(origin, `craft.build.plate ${bx} ${by + sy - 1} ${bz} ${sx} ${sz} ${shellMaterial}`);
  // North & south walls (along X)
  await exec(origin, `craft.build.wall ${bx} ${by + 1} ${bz} ${sx} ${sy - 2} ${shellMaterial}`);
  await exec(origin, `craft.build.wall ${bx} ${by + 1} ${bz + sz - 1} ${sx} ${sy - 2} ${shellMaterial}`);
  // West & east walls (along Z, course by course)
  for (let y = by + 1; y <= by + sy - 2; y++) {
    await exec(origin, `craft.build.plate ${bx} ${y} ${bz + 1} 1 ${sz - 2} ${shellMaterial}`);
    await exec(origin, `craft.build.plate ${bx + sx - 1} ${y} ${bz + 1} 1 ${sz - 2} ${shellMaterial}`);
  }
}

async function captureFrame(origin, outPath) {
  const res = await fetch(`${origin}/__rusty/product/runtime/frames/capture?overlays=0&width=1280&height=720`);
  if (!res.ok) throw new Error(`Frame capture HTTP ${res.status}: ${(await res.text()).slice(0, 200)}`);
  const bytes = Buffer.from(await res.arrayBuffer());
  const pngIdx = bytes.indexOf(Buffer.from([0x89, 0x50, 0x4e, 0x47]));
  assert(pngIdx >= 0, 'Frame capture did not contain a PNG payload');
  await mkdir(path.dirname(outPath), { recursive: true });
  await writeFile(outPath, bytes.subarray(pngIdx));
}

async function startSession() {
  const port = await findFreePort();
  const instance = `indoor-smoke-check-${process.pid}`;
  const origin = `http://127.0.0.1:${port}`;
  const logs = [];
  const child = spawn(
    'rusty',
    ['dev', '--project', PROJECT, '--instance', instance, '--headless', '--live-debug', '--bind-host', '127.0.0.1', '--port', String(port)],
    { stdio: ['ignore', 'pipe', 'pipe'] },
  );
  child.stdout.on('data', (chunk) => logs.push(chunk.toString()));
  child.stderr.on('data', (chunk) => logs.push(chunk.toString()));

  const deadline = Date.now() + 180000;
  let ready = false;
  while (Date.now() < deadline) {
    if (child.exitCode !== null) {
      throw new Error(`rusty dev exited early (${child.exitCode}):\n${logs.join('').slice(-2000)}`);
    }
    try {
      const res = await fetch(`${origin}/product-bootstrap.json`);
      if (res.ok) {
        const text = await res.text();
        if (text.includes('"id":"rusty-wandering"')) {
          ready = true;
          break;
        }
      }
    } catch {
      // still booting
    }
    await sleep(500);
  }
  if (!ready) {
    throw new Error(`Timed out waiting for rusty dev at ${origin}:\n${logs.join('').slice(-2000)}`);
  }

  // Dismiss title screen and wait for live updates.
  for (let i = 0; i < 60; i++) {
    await exec(origin, 'craft.menu.title off').catch(() => {});
    try {
      const r = await exec(origin, 'craft.player.readout');
      const m = r.match(/updates=(\d+)/);
      if (m && Number(m[1]) > 0) break;
    } catch {
      // wait
    }
    await sleep(500);
  }
  await waitUpdates(origin, 15);
  return { origin, port, child, instance };
}

async function stopSession(session) {
  if (!session) return;
  try {
    spawnSync('rusty', ['dev', 'stop', String(session.port)], { stdio: 'ignore', timeout: 10000 });
  } catch {
    // ignore
  }
  if (session.child && session.child.exitCode === null) {
    session.child.kill('SIGINT');
    await sleep(1000);
    if (session.child.exitCode === null) session.child.kill('SIGKILL');
  }
}

async function runTests(origin, caveProofPath) {
  const report = {};

  // Ensure clear calm overworld start and discover ground elevation near player.
  await exec(origin, 'craft.smoke.clear');
  await exec(origin, 'craft.chem.reset');
  await exec(origin, 'craft.chem.wind 0 0');
  const whereText = await exec(origin, 'craft.player.where');
  const feetMatch = whereText.match(/feet=([-\d.]+),([-\d.]+),([-\d.]+)/);
  assert(feetMatch, `Could not parse player feet from: ${whereText}`);
  const px = Math.floor(Number(feetMatch[1]));
  const py = Math.floor(Number(feetMatch[2]));
  const pz = Math.floor(Number(feetMatch[3]));

  // =========================================================================
  // TEST 1 & 2: Fire-driven ceiling-down filling + doorway venting (sources=0)
  // =========================================================================
  // Build an elevated stone-shell room (9x6x7, interior air 7x4x5 = 140 m^3) high in open air, clearing any prior blocks first.
  const bx = px + 6;
  const by = py + 18;
  const bz = pz - 3;
  await exec(origin, `craft.build.dig ${bx} ${by + 5} ${bz} 9 7 6`);
  await buildBox(origin, bx, by, bz, 9, 6, 7, BLOCK_STONE);
  // Put a 3x1x2 stack of burnable Planks inside on the west floor of the room.
  await exec(origin, `craft.build.plate ${bx + 2} ${by + 1} ${bz + 2} 3 2 ${BLOCK_PLANKS}`);
  await waitUpdates(origin, 10);

  // Ignite strictly via engine.Fire (ZERO craft.smoke.source / craft.smoke.puff / craft.smoke.place!).
  await exec(origin, `craft.chem.ignite.at ${bx + 3.5} ${by + 1.8} ${bz + 3.0}`);
  await exec(origin, `craft.chem.flare ${bx + 3.5} ${by + 1.8} ${bz + 3.0} 1.5 250000`);

  let fillStatus = null;
  let ceilingSample = null;
  let floorSample = null;
  let sightLine = null;
  for (let i = 0; i < 45; i++) {
    await sleep(500);
    const s = parseSmokeStatus(await exec(origin, 'craft.smoke.status'));
    if (s.activePlaces > 0 && s.added > 5 && s.total > 2) {
      const ceil = parseSmokeSample(await exec(origin, `craft.smoke.sample ${bx + 6.5} ${by + 4.5} ${bz + 3.5}`));
      const flr = parseSmokeSample(await exec(origin, `craft.smoke.sample ${bx + 6.5} ${by + 1.5} ${bz + 3.5}`));
      const line = parseSmokeLine(await exec(origin, `craft.smoke.line ${bx + 1.5} ${by + 4.3} ${bz + 1.5} ${bx + 7.5} ${by + 4.3} ${bz + 5.5}`));
      fillStatus = s;
      ceilingSample = ceil;
      floorSample = flr;
      sightLine = line;
      if (ceil.smoke > flr.smoke && ceil.smoke > 0.05 && line.seen < 0.9) break;
    }
  }

  assert(fillStatus !== null, 'Room fire never created an active smoke place with fire-driven smoke');
  assert(fillStatus.totalSources === 0, `Expected sources=0 (fire-driven only), got ${fillStatus.totalSources}: ${fillStatus.raw}`);
  assert(fillStatus.fireLinked, `Expected fireLinked=True: ${fillStatus.raw}`);
  assert(fillStatus.added > 0 && fillStatus.total > 0, `Expected fire-driven added>0 and total>0: ${fillStatus.raw}`);
  assert(ceilingSample.inside && !ceilingSample.solid, `Ceiling probe not in room air: ${ceilingSample.raw}`);
  assert(floorSample.inside && !floorSample.solid, `Floor probe not in room air: ${floorSample.raw}`);
  assert(ceilingSample.smoke > floorSample.smoke && ceilingSample.smoke > 0.05,
    `Expected ceiling smoke (${ceilingSample.smoke}) > floor smoke (${floorSample.smoke})`);
  assert(sightLine.seen < 0.9, `Expected upper-room visibility Seen < 0.9, got ${sightLine.seen}: ${sightLine.raw}`);

  report.ceilingDownFill = {
    sources: fillStatus.totalSources,
    fireLinked: fillStatus.fireLinked,
    addedGrams: fillStatus.added,
    totalGrams: fillStatus.total,
    ceilingSmokeGPerM3: ceilingSample.smoke,
    floorSmokeGPerM3: floorSample.smoke,
    ceilingWarmthK: ceilingSample.warmth,
    floorWarmthK: floorSample.warmth,
    upperRoomSeen: sightLine.seen,
  };
  console.log('PASS Test 1 (Fire-driven ceiling-down fill):', JSON.stringify(report.ceilingDownFill));

  // TEST 2: Open a 2x3 doorway in the east wall and verify smoke vents out (SmokeVented > 0).
  const ventedBefore = fillStatus.vented;
  await exec(origin, 'craft.chem.wind 3.5 0');
  await exec(origin, `craft.build.dig ${bx + 8} ${by + 3} ${bz + 2} 1 3 3`);
  // Also open a small intake on the west wall so wind sweeps through cleanly, or doorway alone: doorway alone vents!
  let ventStatus = null;
  for (let i = 0; i < 40; i++) {
    await sleep(500);
    const s = parseSmokeStatus(await exec(origin, 'craft.smoke.status'));
    ventStatus = s;
    if (s.vented > ventedBefore + 1.0) break;
  }
  assert(ventStatus !== null && ventStatus.vented > ventedBefore && ventStatus.vented > 0,
    `Expected doorway venting SmokeVented > ${ventedBefore}, got ${ventStatus?.vented}: ${ventStatus?.raw}`);

  report.doorwayVenting = {
    sources: ventStatus.totalSources,
    ventedBeforeGrams: ventedBefore,
    ventedAfterGrams: ventStatus.vented,
    totalGrams: ventStatus.total,
  };
  console.log('PASS Test 2 (Doorway venting):', JSON.stringify(report.doorwayVenting));

  // =========================================================================
  // TEST 3: Sealed-fire starvation (airtight stone box, sources=0)
  // =========================================================================
  await exec(origin, 'craft.smoke.clear');
  await exec(origin, 'craft.chem.reset');
  await exec(origin, 'craft.chem.wind 0 0');
  await waitUpdates(origin, 6);

  // Tight sealed stone chamber: exterior 5x5x5 -> interior 3x3x3 = 27 m^3 (minus 6 Planks = 21 m^3 air -> ~31 MJ O2 budget).
  // Built high in open air and pre-cleared so repeated runs on the same save are 100% hermetic.
  const sx = px - 12;
  const sy = py + 18;
  const sz = pz - 3;
  await exec(origin, `craft.build.dig ${sx} ${sy + 4} ${sz} 5 5 5`);
  await buildBox(origin, sx, sy, sz, 5, 5, 5, BLOCK_STONE);
  const fuel1 = await exec(origin, `craft.build.plate ${sx + 1} ${sy + 1} ${sz + 1} 2 2 ${BLOCK_PLANKS}`);
  const fuel2 = await exec(origin, `craft.build.plate ${sx + 1} ${sy + 2} ${sz + 1} 2 1 ${BLOCK_PLANKS}`);
  assert(!fuel1.startsWith('refused') && !fuel2.startsWith('refused'), `Sealed room fuel placement refused: ${fuel1} | ${fuel2}`);
  // Create the VoxelPlace before lighting so Fire.SetPlaces tracks air depletion from t=0 (still sources=0!).
  await exec(origin, `craft.smoke.place ${sx + 2.5} ${sy + 2.5} ${sz + 2.5}`);
  await waitUpdates(origin, 15);

  // Light in the air cell right above the floor planks and beside the vertical plank face (sx+2, sy+2, sz+2 is air).
  // The 5 s timed torch expires at t=5 s, after which the sealed chamber's 21 m^3 of oxygen governs whether the fire lives or starves.
  await exec(origin, `craft.chem.ignite.at ${sx + 2.0} ${sy + 2.15} ${sz + 2.5}`);
  await exec(origin, `craft.chem.flare ${sx + 2.0} ${sy + 2.15} ${sz + 2.5} 1.6 400000`);

  let peakFire = { burning: 0, mw: 0, caught: 0, burnt: 0, atRest: true };
  let finalFire = null;
  let starvedSmoke = null;
  let starved = false;
  for (let i = 0; i < 120; i++) {
    await sleep(500);
    const f = parseFireReadout(await exec(origin, 'craft.chem.readout'));
    const s = parseSmokeStatus(await exec(origin, 'craft.smoke.status'));
    if (f.mw > peakFire.mw || f.burning > peakFire.burning) {
      peakFire = f;
    }
    finalFire = f;
    starvedSmoke = s;
    // Wait until after the 5 s ignition torch has expired (i >= 14 -> ~7 s) before declaring starvation.
    if (peakFire.burning > 0 && peakFire.mw > 0.1 && i >= 14) {
      if (f.burning === 0 || f.atRest || f.mw <= peakFire.mw * 0.25) {
        starved = true;
        break;
      }
    }
  }

  assert(peakFire.burning > 0 && peakFire.mw > 0.1, `Sealed timber fire never caught: peak=${JSON.stringify(peakFire)} final=${JSON.stringify(finalFire)}`);
  assert(starvedSmoke !== null && starvedSmoke.totalSources === 0 && starvedSmoke.added > 0,
    `Expected fire-driven smoke inside sealed room: ${starvedSmoke?.raw}`);
  assert(starved, `Expected sealed fire to starve below 25% peak MW or extinguish: peak=${JSON.stringify(peakFire)} final=${JSON.stringify(finalFire)}`);
  assert(finalFire.burnt < 6, `Expected fire to starve before consuming all 6 Planks (burnt=${finalFire.burnt})`);

  report.sealedFireStarvation = {
    sources: starvedSmoke.totalSources,
    peakBurning: peakFire.burning,
    peakMw: peakFire.mw,
    finalBurning: finalFire.burning,
    finalMw: finalFire.mw,
    finalAtRest: finalFire.atRest,
    finalBurnt: finalFire.burnt,
    smokeAddedGrams: starvedSmoke.added,
    smokeVentedGrams: starvedSmoke.vented,
  };
  console.log('PASS Test 3 (Sealed-fire starvation):', JSON.stringify(report.sealedFireStarvation));

  // Clean up overworld smoke & fire before entering separate cave.
  await exec(origin, 'craft.smoke.clear');
  await exec(origin, 'craft.chem.reset');

  // =========================================================================
  // TEST 4: Separate cave/dungeon session (DungeonSpace) fire-to-smoke (R12339-1)
  // =========================================================================
  const entrances = await exec(origin, 'craft.discovery.find dungeonentrance 4000');
  const entMatch = entrances.match(/([-\d]+),([-\d]+)/);
  assert(entMatch, `Could not find a DungeonEntrance within 4000 m: ${entrances}`);
  const ex = Number(entMatch[1]);
  const ez = Number(entMatch[2]);
  await teleportAndSettle(origin, ex, 200, ez);

  await exec(origin, 'craft.dungeon.approach k');
  const enterAns = await exec(origin, 'craft.dungeon.enter');
  let insideCave = false;
  for (let i = 0; i < 120; i++) {
    await sleep(500);
    const dr = await exec(origin, 'craft.dungeon.readout');
    if (dr.includes('state=Inside')) {
      insideCave = true;
      break;
    }
  }
  assert(insideCave, `Failed to enter DungeonSpace (enter answered: ${enterAns})`);
  await waitUpdates(origin, 10);

  const idleCaveSmoke = parseSmokeStatus(await exec(origin, 'craft.smoke.status'));
  assert(idleCaveSmoke.space === 'separate-cave' && idleCaveSmoke.activePlaces === 0,
    `Expected idle separate-cave with 0 places before lighting fire: ${idleCaveSmoke.raw}`);

  // Start a cave campfire via session-matched engine.Fire with ZERO manual SmokeSource/SmokePuff!
  const campfireAns = await exec(origin, 'craft.chem.campfire.here');
  assert(campfireAns.includes('separate engine.Fire'), `Expected separate engine.Fire campfire: ${campfireAns}`);

  let caveSmoke = null;
  let caveFire = null;
  for (let i = 0; i < 50; i++) {
    await sleep(500);
    caveFire = parseFireReadout(await exec(origin, 'craft.chem.readout'));
    caveSmoke = parseSmokeStatus(await exec(origin, 'craft.smoke.status'));
    if (caveSmoke.activePlaces > 0 && caveSmoke.added > 1.0 && caveSmoke.total > 0.5) {
      break;
    }
  }

  assert(caveFire !== null && caveFire.space === 'separate' && (caveFire.burning > 0 || caveFire.caught > 0),
    `Expected active separate-session cave engine.Fire: ${caveFire?.raw}`);
  assert(caveSmoke !== null && caveSmoke.space === 'separate-cave' && caveSmoke.activePlaces >= 1,
    `Expected active separate-cave smoke place: ${caveSmoke?.raw}`);
  assert(caveSmoke.totalSources === 0, `Expected cave smoke sources=0 (fire-driven only): ${caveSmoke.raw}`);
  assert(caveSmoke.fireLinked, `Expected cave smoke fireLinked=True: ${caveSmoke.raw}`);
  assert(caveSmoke.added > 0 && caveSmoke.total > 0, `Expected cave smoke added>0 and total>0: ${caveSmoke.raw}`);

  if (caveProofPath) {
    // Wait a couple extra frames so volumetric fog + flames render visibly in the cave.
    await sleep(1500);
    await captureFrame(origin, caveProofPath);
  }

  // Leave the separate dungeon session and verify clean teardown with zero stale places or crashes.
  const leaveAns = await exec(origin, 'craft.dungeon.leave');
  await waitUpdates(origin, 10);
  const afterLeaveSmoke = parseSmokeStatus(await exec(origin, 'craft.smoke.status'));
  assert(afterLeaveSmoke.activePlaces === 0 && !afterLeaveSmoke.fogVolumes,
    `Expected clean teardown after craft.dungeon.leave (${leaveAns}): ${afterLeaveSmoke.raw}`);

  report.caveFireToSmoke = {
    campfire: campfireAns,
    fireSpace: caveFire.space,
    fireBurning: caveFire.burning,
    fireMw: caveFire.mw,
    fireCaught: caveFire.caught,
    smokeSpace: caveSmoke.space,
    sources: caveSmoke.totalSources,
    fireLinked: caveSmoke.fireLinked,
    addedGrams: caveSmoke.added,
    totalGrams: caveSmoke.total,
    heatKj: caveSmoke.heatKj,
    afterLeaveActivePlaces: afterLeaveSmoke.activePlaces,
    afterLeaveFogVolumes: afterLeaveSmoke.fogVolumes,
    proofPath: caveProofPath || null,
  };
  console.log('PASS Test 4 (Separate cave fire-to-smoke & teardown):', JSON.stringify(report.caveFireToSmoke));
  return report;
}

const opts = parseArgs(process.argv.slice(2));
let session = null;
try {
  let origin = opts.origin;
  if (!origin) {
    session = await startSession();
    origin = session.origin;
    console.log(`Started isolated headless session at ${origin}`);
  }
  const report = await runTests(origin, opts.caveProof);
  console.log('ALL INDOOR SMOKE CHECKS PASSED');
  console.log(JSON.stringify(report, null, 2));
} finally {
  await stopSession(session);
}
