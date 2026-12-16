// Type-checks the DOM companion against the pinned Engine pair's product-UI declarations.
import { execFile } from 'node:child_process';
import { join, resolve } from 'node:path';
import { promisify } from 'node:util';
import { compileUi } from './ui-tsc.mjs';

const repositoryRoot = resolve(import.meta.dirname, '..');
const project = join(repositoryRoot, 'src', 'CraftSurvive.Game', 'CraftSurvive.Game.csproj');
const run = promisify(execFile);

// The SDK declares where its types are; restoring the product makes the property resolve.
async function sdkTypes() {
  const read = async () => (await run('dotnet', ['msbuild', project, '-getProperty:RustyEngineProductUiTypes'], { cwd: repositoryRoot })).stdout.trim();
  const types = await read();
  if (types.length > 0) return types;
  await run('dotnet', ['restore', project], { cwd: repositoryRoot });
  return read();
}

try {
  // Emit into gitignored src/ui/generated/source so unit tests always run against current sources, never stale JS.
  await compileUi(await sdkTypes(), { check: false });
  await run(process.execPath, ['--test', join(repositoryRoot, 'tests', 'Ui', 'ui-guardrails.test.mjs')], { cwd: repositoryRoot });
} catch (error) {
  process.stderr.write(`${error.stdout ?? ''}${error.stderr ?? ''}${error.message}\n`);
  process.exit(1);
}
