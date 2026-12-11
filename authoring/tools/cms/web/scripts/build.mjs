// Builds the plugins (dist/*.mjs, tracked) and the tests, compiling the shared Asset Studio packages (#11517) from an
// asset-studio checkout's sources: @asset-studio/plugin-kit, viewer-block, viewer-atlas and viewer-relief.
//
//   node scripts/build.mjs            the plugins, minified
//   node scripts/build.mjs --watch    the plugins, rebuilt on change, with source maps
//   node scripts/build.mjs --tests    the tests, built for node and run
//   node scripts/build.mjs --link     only link the checkout
//   node scripts/build.mjs --check    link it and type-check (tsc)
//
// The checkout is ASSET_STUDIO_ROOT, else ~/dev/asset-studio. It is linked as node_modules/.asset-studio, which
// tsconfig.json's paths read, and every @asset-studio/NAME import is bundled from packages/NAME/src. `three` is always
// this package's own, so the plugins and the shared viewers draw with one copy of it. Each plugin bundle names the
// asset-studio commit it was built from.
import { build, context } from 'esbuild';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const web = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const root = path.resolve(process.env.ASSET_STUDIO_ROOT || path.join(os.homedir(), 'dev', 'asset-studio'));
const packages = path.join(root, 'packages');
const link = path.join(web, 'node_modules', '.asset-studio');
const PLUGINS = ['world', 'towns', 'globe', 'inspector'];
const TESTS = ['relief', 'townBlocks', 'towns', 'reviews'];

if (!fs.existsSync(path.join(packages, 'plugin-kit', 'src', 'index.ts'))) {
  console.error(`No asset-studio checkout at ${root} (packages/plugin-kit is missing): set ASSET_STUDIO_ROOT.`);
  process.exit(1);
}
fs.mkdirSync(path.dirname(link), { recursive: true });
if (!fs.existsSync(link) || fs.realpathSync(link) !== fs.realpathSync(root)) {
  fs.rmSync(link, { force: true });
  fs.symlinkSync(root, link, 'dir');
}
if (process.argv.includes('--link')) process.exit(0);

// The type check: tsc over this package, which reads the shared packages' sources through the link. They are held to
// this package's rules too, except that an unused declaration in them is theirs to tidy (TS6133, TS6192, TS6196, TS6198),
// so those are reported but do not fail the check.
if (process.argv.includes('--check')) {
  const tsc = path.join(web, 'node_modules', 'typescript', 'bin', 'tsc');
  let output = '';
  try {
    output = execFileSync(process.execPath, [tsc, '--noEmit', '--pretty', 'false'], { cwd: web, encoding: 'utf8' });
  } catch (err) {
    output = `${err.stdout ?? ''}${err.stderr ?? ''}`;
  }
  const UNUSED = /error TS(6133|6192|6196|6198):/;
  const lines = output.split('\n').filter(Boolean);
  const theirs = line => UNUSED.test(line) && (line.includes('asset-studio/packages/') || line.includes('.asset-studio/'));
  for (const line of lines.filter(theirs)) console.warn(`upstream, not failing: ${line}`);
  const ours = lines.filter(line => !theirs(line));
  for (const line of ours) console.error(line);
  process.exit(ours.some(line => /error TS\d+/.test(line)) ? 1 : 0);
}

const alias = { three: path.join(web, 'node_modules', 'three') };
for (const name of fs.readdirSync(packages)) {
  const index = path.join(packages, name, 'src', 'index.ts');
  if (fs.existsSync(index)) alias[`@asset-studio/${name}`] = index;
}

function upstream() {
  const git = (...args) => execFileSync('git', ['-C', root, ...args], { encoding: 'utf8' }).trim();
  try {
    const dirty = git('status', '--porcelain', '--', 'packages/plugin-kit', 'packages/viewer-block', 'packages/viewer-atlas', 'packages/viewer-relief') !== '';
    return `${git('rev-parse', '--short=12', 'HEAD')}${dirty ? '+dirty' : ''}`;
  } catch {
    return 'unknown';
  }
}

const shared = { bundle: true, format: 'esm', target: 'es2022', alias, jsx: 'automatic', jsxImportSource: 'preact', loader: { '.css': 'text' }, logLevel: 'warning' };

if (process.argv.includes('--tests')) {
  await build({
    ...shared,
    entryPoints: TESTS.map(name => path.join(web, 'test', `${name}.test.mjs`)),
    platform: 'node',
    outdir: path.join(web, 'node_modules', '.cache', 'cms-tests'),
  });
  // Each file runs its node:test cases when run (node --test skips anything under node_modules).
  for (const name of TESTS) execFileSync(process.execPath, [path.join(web, 'node_modules', '.cache', 'cms-tests', `${name}.test.js`)], { stdio: 'inherit' });
  process.exit(0);
}

const watch = process.argv.includes('--watch');
const options = {
  ...shared,
  entryPoints: PLUGINS.map(name => path.join(web, 'src', name, 'plugin.tsx')),
  splitting: true,
  outbase: path.join(web, 'src'),
  entryNames: '[dir]',
  chunkNames: 'chunk-[hash]',
  outExtension: { '.js': '.mjs' },
  outdir: path.join(web, 'dist'),
  banner: { js: `/* @asset-studio ${upstream()} */` },
  minify: !watch,
  sourcemap: watch,
};
if (watch) {
  await (await context(options)).watch();
} else {
  fs.rmSync(path.join(web, 'dist'), { recursive: true, force: true });
  await build(options);
}
