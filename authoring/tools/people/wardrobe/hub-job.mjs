// The Hub launches project tools at the active checkout, with a service PATH.
import { execFileSync } from "node:child_process";
import { existsSync } from "node:fs";
import { homedir, hostname } from "node:os";
import { delimiter, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const mode = process.argv[2];
const env = process.env;
const studio = env.ASSET_STUDIO_ROOT;
const dotnet = env.DOTNET_ROOT || join(homedir(), ".dotnet");
env.PATH = [env.PATH, dotnet, join(homedir(), ".local/bin")].join(delimiter);

const args = [fileURLToPath(new URL("build.mjs", import.meta.url))];
const full = mode === "all";
if (full || mode === "fitted" || mode === "bodies") {
  const three = env.WARDROBE_THREE || (studio && join(studio, "packages/parahuman/node_modules/three"));
  if (!three || !existsSync(three)) {
    console.error("No Three.js package found. Set ASSET_STUDIO_ROOT or WARDROBE_THREE on the Hub.");
    process.exit(1);
  }
  if (mode === "bodies") args.push("--bodies", studio);
  else args.push(full ? "--render" : "--fitted");
  args.push("--three", three);
  if (full) {
    const built = studio && resolve(studio, "../rusty-parahuman/target/release/parahuman");
    args.push("--cli", env.PARAHUMAN_CLI || (built && existsSync(built) ? built : "parahuman"));
  }
}
// The LAN Hub already has Playwright's JS driver as part of the browser tools.
let driver = env.WARDROBE_PLAYWRIGHT;
if (!driver) {
  try {
    driver = execFileSync(
      "python3",
      [
        "-c",
        "from pathlib import Path; import playwright; print(Path(playwright.__file__).parent/'driver/package/index.mjs')",
      ],
      { encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }
    ).trim();
  } catch {
    /* A local Node installation can supply the driver too. */
  }
}
if (driver && existsSync(driver)) args.push("--driver", driver);
if (env.WARDROBE_CHROME) args.push("--chrome", env.WARDROBE_CHROME);
if ((driver && existsSync(driver)) || hasPlaywright()) args.push("--print");
else console.warn("Playwright not found. Keeping the previous print sheets.");
function hasPlaywright() {
  try {
    import.meta.resolve("playwright");
    return true;
  } catch {
    return false;
  }
}
const tool = join(homedir(), ".local/bin/art-tools");
const report = mode !== "index" && existsSync(tool);
const invocation = [process.execPath, ...args];
if (report)
  invocation.unshift(
    tool,
    "usage",
    "run",
    "--host",
    hostname().split(".")[0],
    "--owner",
    "wandering-wardrobe",
    "--project",
    "rusty-craftsurvive",
    "--purpose",
    full ? "Rebuild all wardrobe previews" : mode === "bodies" ? "Publish town bodies" : "Refresh fitted looks",
    "--"
  );
console.log("Refreshing wardrobe in", env.ASSET_STUDIO_PROJECT || process.cwd());
try {
  execFileSync(invocation[0], invocation.slice(1), { stdio: "inherit" });
} catch (e) {
  console.error(e.message);
  process.exitCode = e.status || 1;
}
