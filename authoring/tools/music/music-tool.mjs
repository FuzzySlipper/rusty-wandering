#!/usr/bin/env node
// Music authoring tool for Rusty Wandering (#11719):
//   node authoring/tools/music/music-tool.mjs scan   [--root DIR] [--validate]
//   node authoring/tools/music/music-tool.mjs pack   [--root DIR] [--scan] [--reencode]
//   node authoring/tools/music/music-tool.mjs status [--root DIR]
//
// Scans authoring/assets/music/masters/ for finished renders, probes durations via ffprobe,
// updates content/game/music/catalog.json (leaving loudness untouched at gainDb=0 by default),
// validates with DataCheck, encodes to Ogg Vorbis (-q:a 6, metadata stripped) in
// authoring/assets/music/encoded/, and packs local/data/music.rpak via `rusty pack-content`.
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const SCRIPT_DIR = path.dirname(fileURLToPath(import.meta.url));
const DEFAULT_ROOT = path.resolve(SCRIPT_DIR, '../../..');
const SUPPORTED_EXTS = new Set(['.wav', '.flac', '.mp3', '.ogg', '.opus']);

function parseArgs(argv) {
  const [cmd = 'status', ...rest] = argv;
  let root = DEFAULT_ROOT;
  let scanFirst = false;
  let reencode = false;
  let validate = true;
  for (let i = 0; i < rest.length; i++) {
    const arg = rest[i];
    if (arg === '--root' && rest[i + 1]) {
      root = path.resolve(rest[++i]);
    } else if (arg === '--scan') {
      scanFirst = true;
    } else if (arg === '--reencode') {
      reencode = true;
    } else if (arg === '--no-validate') {
      validate = false;
    } else if (arg === '--validate') {
      validate = true;
    } else {
      throw new Error(`Unknown argument: ${arg}`);
    }
  }
  return { cmd, root, scanFirst, reencode, validate };
}

function slugify(text) {
  return text
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '') || 'track';
}

function walkAudioFiles(dir) {
  if (!fs.existsSync(dir)) return [];
  const results = [];
  const visit = current => {
    for (const entry of fs.readdirSync(current, { withFileTypes: true })) {
      if (entry.name.startsWith('.')) continue;
      const full = path.join(current, entry.name);
      if (entry.isDirectory()) {
        visit(full);
      } else if (entry.isFile() && SUPPORTED_EXTS.has(path.extname(entry.name).toLowerCase())) {
        results.push(full);
      }
    }
  };
  visit(dir);
  results.sort((a, b) => a.localeCompare(b));
  return results;
}

function probeDurationSeconds(filePath) {
  const out = execFileSync(
    'ffprobe',
    ['-v', 'error', '-show_entries', 'format=duration', '-of', 'default=noprint_wrappers=1:nokey=1', filePath],
    { encoding: 'utf8' },
  ).trim();
  const duration = Number.parseFloat(out);
  if (!Number.isFinite(duration) || duration <= 0) {
    throw new Error(`ffprobe returned invalid duration '${out}' for ${filePath}`);
  }
  return Math.round(duration * 1000) / 1000;
}

function titleFromStem(stem) {
  return stem
    .replace(/[_-]+/g, ' ')
    .replace(/\s+/g, ' ')
    .trim()
    .replace(/\b\w/g, c => c.toUpperCase()) || stem;
}

function inferBucketFromRelativeMaster(relPath, buckets) {
  const parts = relPath.split('/').slice(0, -1);
  if (parts.length === 0) return null;
  if (parts[0] === 'region' && parts.length >= 3) {
    const id = `region:${parts[1]}/${parts[2]}`;
    return buckets[id] ? id : null;
  }
  if (parts.length >= 2) {
    const prefix = parts[0];
    const name = parts[1];
    const night = parts[2] === 'night' ? '/night' : '';
    const candidate = `${prefix}:${name}${night}`;
    if (buckets[candidate]) return candidate;
  }
  const colonDirect = parts[0];
  return buckets[colonDirect] ? colonDirect : null;
}

function pathsFor(root) {
  return {
    catalogPath: path.join(root, 'content/game/music/catalog.json'),
    mastersDir: path.join(root, 'authoring/assets/music/masters'),
    encodedDir: path.join(root, 'authoring/assets/music/encoded'),
    stageDir: path.join(root, 'local/build/music'),
    rpakPath: path.join(root, 'local/data/music.rpak'),
    dataCheckProj: path.join(root, 'authoring/tools/cms/DataCheck'),
    dataCheckDll: path.join(root, 'authoring/tools/cms/DataCheck/bin/Release/net10.0/DataCheck.dll'),
  };
}

function validateCatalog(paths, root, catalogJsonText) {
  if (!fs.existsSync(paths.dataCheckProj)) return;
  if (!fs.existsSync(paths.dataCheckDll)) {
    execFileSync('dotnet', ['build', paths.dataCheckProj, '-c', 'Release'], { cwd: root, stdio: 'pipe' });
  }
  const tmpFile = path.join(path.dirname(paths.catalogPath), '.catalog.validate.tmp.json');
  fs.writeFileSync(tmpFile, catalogJsonText, 'utf8');
  try {
    const out = execFileSync(
      'dotnet',
      [paths.dataCheckDll, path.join(root, 'content/game'), 'music/catalog.json', tmpFile],
      { cwd: root, encoding: 'utf8' },
    );
    const parsed = JSON.parse(out);
    if (Array.isArray(parsed.problems) && parsed.problems.length > 0) {
      throw new Error(`DataCheck rejected music/catalog.json:\n- ${parsed.problems.join('\n- ')}`);
    }
  } finally {
    fs.rmSync(tmpFile, { force: true });
  }
}

function readCatalog(paths) {
  if (!fs.existsSync(paths.catalogPath)) {
    throw new Error(`Missing catalog: ${paths.catalogPath}`);
  }
  return JSON.parse(fs.readFileSync(paths.catalogPath, 'utf8'));
}

function writeCatalogAtomic(paths, catalog, root, validate) {
  const text = JSON.stringify(catalog, null, 2) + '\n';
  if (validate) {
    validateCatalog(paths, root, text);
  }
  const tmp = `${paths.catalogPath}.tmp.${process.pid}`;
  fs.writeFileSync(tmp, text, 'utf8');
  fs.renameSync(tmp, paths.catalogPath);
}

function findMasterForTrack(trackId, track, mastersDir, discoveredByRel) {
  if (track.sourceFile) {
    const clean = track.sourceFile.replace(/^\/+/, '');
    const candidate = path.join(mastersDir, clean);
    if (fs.existsSync(candidate)) return candidate;
  }
  for (const [rel, full] of discoveredByRel.entries()) {
    const stemSlug = slugify(path.basename(rel, path.extname(rel)));
    if (stemSlug === trackId) return full;
  }
  return null;
}

function runScan(root, validate) {
  const paths = pathsFor(root);
  fs.mkdirSync(paths.mastersDir, { recursive: true });
  const catalog = readCatalog(paths);
  catalog.tracks ??= {};
  catalog.buckets ??= {};

  const files = walkAudioFiles(paths.mastersDir);
  const bySourceFile = new Map();
  for (const [id, track] of Object.entries(catalog.tracks)) {
    if (track.sourceFile) bySourceFile.set(track.sourceFile, id);
  }

  let added = 0;
  let updated = 0;
  let assigned = 0;

  for (const full of files) {
    const rel = path.relative(paths.mastersDir, full).split(path.sep).join('/');
    const stem = path.basename(full, path.extname(full));
    let trackId = bySourceFile.get(rel);
    if (!trackId) {
      const baseSlug = slugify(stem);
      trackId = baseSlug;
      let suffix = 2;
      while (catalog.tracks[trackId] && catalog.tracks[trackId].sourceFile !== rel) {
        trackId = `${baseSlug}-${suffix++}`;
      }
    }

    const durationSeconds = probeDurationSeconds(full);
    const existing = catalog.tracks[trackId];
    if (!existing) {
      catalog.tracks[trackId] = {
        title: titleFromStem(stem),
        file: `${trackId}.ogg`,
        durationSeconds,
        gainDb: 0,
        loopable: false,
        sourceFile: rel,
      };
      bySourceFile.set(rel, trackId);
      added++;
      console.log(`added track '${trackId}' (${durationSeconds.toFixed(2)}s) from ${rel}`);

      const inferredBucket = inferBucketFromRelativeMaster(rel, catalog.buckets);
      if (inferredBucket && !catalog.buckets[inferredBucket].tracks.includes(trackId)) {
        catalog.buckets[inferredBucket].tracks.push(trackId);
        assigned++;
        console.log(`assigned '${trackId}' -> ${inferredBucket}`);
      }
    } else {
      let changed = false;
      if (existing.durationSeconds !== durationSeconds) {
        existing.durationSeconds = durationSeconds;
        changed = true;
      }
      if (existing.sourceFile !== rel) {
        existing.sourceFile = rel;
        changed = true;
      }
      if (existing.gainDb === undefined) {
        existing.gainDb = 0;
        changed = true;
      }
      if (changed) updated++;
    }
  }

  if (added > 0 || updated > 0 || assigned > 0) {
    writeCatalogAtomic(paths, catalog, root, validate);
  } else if (validate) {
    validateCatalog(paths, root, JSON.stringify(catalog, null, 2) + '\n');
  }

  console.log(`SCAN complete: ${files.length} master(s), ${added} added, ${updated} updated, ${assigned} auto-assigned.`);
  return { catalog, files };
}

function encodeMasterToOgg(masterPath, encodedPath, reencode) {
  fs.mkdirSync(path.dirname(encodedPath), { recursive: true });
  const ext = path.extname(masterPath).toLowerCase();
  const partial = `${encodedPath}.partial.${process.pid}`;
  try {
    if (ext === '.ogg' && !reencode) {
      fs.copyFileSync(masterPath, partial);
    } else {
      // Untouched loudness by default; strip metadata for deterministic container packing.
      execFileSync(
        'ffmpeg',
        ['-nostdin', '-hide_banner', '-loglevel', 'error', '-y', '-i', masterPath, '-map_metadata', '-1', '-c:a', 'libvorbis', '-q:a', '6', '-f', 'ogg', partial],
        { stdio: 'inherit' },
      );
    }
    fs.renameSync(partial, encodedPath);
  } catch (err) {
    fs.rmSync(partial, { force: true });
    throw err;
  }
}

function runPack(root, scanFirst, reencode, validate) {
  if (scanFirst) {
    runScan(root, validate);
  }
  const paths = pathsFor(root);
  const catalog = readCatalog(paths);
  if (validate) {
    validateCatalog(paths, root, JSON.stringify(catalog, null, 2) + '\n');
  }

  const tracks = Object.entries(catalog.tracks ?? {});
  if (tracks.length === 0) {
    console.log('PACK skipped: catalog.json has 0 tracks; music stays silent until tracks are added.');
    return;
  }

  const discoveredByRel = new Map();
  for (const full of walkAudioFiles(paths.mastersDir)) {
    const rel = path.relative(paths.mastersDir, full).split(path.sep).join('/');
    discoveredByRel.set(rel, full);
  }

  fs.rmSync(paths.stageDir, { recursive: true, force: true });
  fs.mkdirSync(paths.stageDir, { recursive: true });
  fs.mkdirSync(path.dirname(paths.rpakPath), { recursive: true });

  let encodedCount = 0;
  let reusedCount = 0;
  for (const [trackId, track] of tracks) {
    const outFile = track.file.replace(/^\/+/, '');
    const encodedPath = path.join(paths.encodedDir, outFile);
    const masterPath = findMasterForTrack(trackId, track, paths.mastersDir, discoveredByRel);

    const needsEncode =
      reencode ||
      !fs.existsSync(encodedPath) ||
      (masterPath !== null && fs.statSync(masterPath).mtimeMs > fs.statSync(encodedPath).mtimeMs);

    if (needsEncode) {
      if (!masterPath) {
        throw new Error(`Missing master for track '${trackId}' (expected ${track.sourceFile || trackId}) and no cached encode at ${encodedPath}`);
      }
      encodeMasterToOgg(masterPath, encodedPath, reencode);
      encodedCount++;
      console.log(`encoded ${outFile} from ${path.relative(root, masterPath)}`);
    } else {
      reusedCount++;
    }

    const stagedPath = path.join(paths.stageDir, outFile);
    fs.mkdirSync(path.dirname(stagedPath), { recursive: true });
    fs.copyFileSync(encodedPath, stagedPath);
  }

  execFileSync('rusty', ['pack-content', paths.stageDir, '--output', paths.rpakPath], { cwd: root, stdio: 'inherit' });
  console.log(`PACK built ${path.relative(root, paths.rpakPath)} (${tracks.length} tracks: ${encodedCount} encoded, ${reusedCount} cached).`);
}

function runStatus(root) {
  const paths = pathsFor(root);
  const catalog = readCatalog(paths);
  const buckets = Object.values(catalog.buckets ?? {});
  const populated = buckets.filter(b => Array.isArray(b.tracks) && b.tracks.length > 0).length;
  const tracks = Object.entries(catalog.tracks ?? {});
  const masters = walkAudioFiles(paths.mastersDir);
  const hasRpak = fs.existsSync(paths.rpakPath);
  const rpakBytes = hasRpak ? fs.statSync(paths.rpakPath).size : 0;
  console.log(
    `Music status: ${tracks.length} catalog track(s), ${populated}/${buckets.length} bucket(s) populated, ` +
    `${masters.length} master(s) in ${path.relative(root, paths.mastersDir)}, ` +
    `rpak=${hasRpak ? `${path.relative(root, paths.rpakPath)} (${rpakBytes} B)` : 'absent'}`,
  );
}

try {
  const opts = parseArgs(process.argv.slice(2));
  if (opts.cmd === 'scan') {
    runScan(opts.root, opts.validate);
  } else if (opts.cmd === 'pack') {
    runPack(opts.root, opts.scanFirst, opts.reencode, opts.validate);
  } else if (opts.cmd === 'status') {
    runStatus(opts.root);
  } else {
    throw new Error(`Unknown subcommand '${opts.cmd}'. Expected scan | pack | status.`);
  }
} catch (error) {
  console.error(`music-tool: ${error instanceof Error ? error.message : String(error)}`);
  process.exit(1);
}
