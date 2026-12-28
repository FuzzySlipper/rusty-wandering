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
  const types = await sdkTypes();
  // Sync pinned Rusty Worlds TypeScript sources (`src/ui/worlds/`) after restore imports RustyWorlds.targets.
  await run('dotnet', ['msbuild', project, '-t:CopyRustyWorldsUi', '-nologo', '-v:quiet'], { cwd: repositoryRoot });
  // Emit into gitignored src/ui/generated/source so unit tests always run against current sources, never stale JS.
  await compileUi(types, { check: false });
  await run(process.execPath, ['--test', join(repositoryRoot, 'tests', 'Ui', 'ui-guardrails.test.mjs'), join(repositoryRoot, 'tests', 'Ui', 'developer-tools.test.mjs')], { cwd: repositoryRoot });
} catch (error) {
  process.stderr.write(`${error.stdout ?? ''}${error.stderr ?? ''}${error.message}\n`);
  process.exit(1);
}
