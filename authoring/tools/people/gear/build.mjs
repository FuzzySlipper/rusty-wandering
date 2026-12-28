// Work against Studio's existing glTF reader and Three.js installation.
import { resolve, join } from "node:path";
import { fileURLToPath } from "node:url";

const [studio, source, outfits, output, ...pieces] = process.argv.slice(2);
const here = fileURLToPath(new URL(".", import.meta.url));
const { build } = await import(resolve(studio, "node_modules/esbuild/lib/main.js"));
const lib = resolve(studio, "packages/parahuman");
const result = await build({
  entryPoints: [join(here, "fit.js")],
  bundle: true,
  write: false,
  platform: "node",
  format: "esm",
  nodePaths: [join(lib, "node_modules")],
  alias: { "@studio": join(lib, "src") },
});
const { fit } = await import(
  "data:text/javascript;base64," + Buffer.from(result.outputFiles[0].contents).toString("base64")
);
await fit(
  resolve(here, "../../../../content/game/people"),
  resolve(source),
  resolve(outfits),
  resolve(output),
  pieces
);
