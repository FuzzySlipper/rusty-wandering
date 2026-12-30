import { readFileSync as read, writeFileSync as write, mkdirSync, existsSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { pathToFileURL, fileURLToPath } from "node:url";
import { sampleKey } from "./samples.mjs";
import { fittedLooks, portraits, signatures } from "./catalog.mjs";

const here = dirname(fileURLToPath(import.meta.url));
const json = (file) => JSON.parse(read(file));
const glb = (file) => read(file).toString("base64");
const figure = (id, angle = 0.32) => ({ id, mode: "figure", angle, tilt: 0, width: 362, height: 560 });
const item = (id, slot, mode = "cloth") => ({
  id,
  mode,
  slot,
  angle: 0.43,
  tilt: 0.12,
  width: 288,
  height: 288,
});

// Compare the same rest mesh at a fixed scale. These views belong to the
// identity, so adding a haircut, beard or hat needs no new studies.
export function studyShots(faces, fitted) {
  return faces.map((face) => ({
    files: [join(fitted, face.portrait)],
    views: ["skin", "sculpt", "profile"].map((kind) => ({
      ...figure(`study-${face.id}-${kind}`, kind === "profile" ? Math.PI / 2 : 0),
      width: 384,
      height: 384,
      eyes: face.eyes,
      radius: 0.184,
      clay: kind !== "skin",
    })),
  }));
}

export function portraitShots(faces, fitted) {
  return faces.flatMap((face) =>
    face.variants.map(({ photo, files, hat, dressed, facePaint, hairFit }) => ({
      files: files.map((file) => join(fitted, file)),
      facePaint: facePaint && join(fitted, facePaint),
      fabric: face.fabric && join(fitted, face.fabric),
      dye: face.dye,
      skin: face.skin,
      views: [
        ...Array.from({ length: 12 }, (_, i) => figure(i ? photo + "-" + i : photo, (Math.PI * i) / 6)),
        ...["blink", "open", "round"].map((pose) => ({ ...figure(photo + "-" + pose, 0), pose })),
      ].map((view) => ({
        ...view,
        width: 384,
        height: 384,
        eyes: face.eyes,
        hairFit,
        beardDrape: dressed ? face.kit.beardDrape : 0,
        radius: hat ? (hat === "stovepipe-hat" ? 0.294 : 0.247) : 0.204,
      })),
    }))
  );
}

// Only the eyes change here, so share one close view per colour and head
// across all the outfit, grooming and expression combinations.
export function eyeShots(faces, fitted, palette) {
  return faces.map((face) => ({
    files: [join(fitted, face.portrait)],
    views: Object.keys(palette).map((iris) => ({
      ...figure(`iris-${face.id}-${iris}`, 0),
      width: 420,
      height: 142,
      eyes: face.eyes + 0.039,
      radius: 0.0235,
      iris,
    })),
  }));
}

// Hold the face, outfit, dye and camera constant across a frame. Only
// the named target on the game cut changes. Clay uses Studio's export.
export function bodyShots(bodies, frames, fitted, masters) {
  return bodies.flatMap((body) => {
    const frame = frames.find((f) => f.id === body.frame);
    const [id, name, dye] = body.gender === "male" ? ["flannel", "hugh", "madder"] : ["day", "elsie", "heather"];
    const cut = frame.outfits.find((c) => c.id === id);
    const look = fittedLooks(frame, cut).find((l) => l.face === name && l.dye === dye);
    const shot = (pose, angle) => ({
      ...figure(body.views[pose], angle), heightM: 1.9, height: 920, width: 440, build: body.id,
    });
    return [{
      files: [look.town, cut.mesh, ...look.groom].map((file) => join(fitted, file)),
      fabric: cut.fabric && join(fitted, cut.fabric),
      skin: look.skin,
      dye: cut.dyes[dye],
      views: [shot("front", 0.055), shot("turn", 0.68), shot("side", Math.PI / 2), shot("back", Math.PI - 0.21)],
    }, {
      files: [join(masters, body.id + ".glb")],
      views: [shot("form", 0), shot("profile", Math.PI / 2)].map((v) => ({
        ...v, width: 524, rest: true, clay: true,
      })),
    }];
  });
}

export function notableShots(entries, fitted) {
  return entries.map(({ files, photo, skin, eyes, build, fabric, dye }) => ({
    files: files.map((file) => join(fitted, file)),
    skin, dye, fabric: fabric && join(fitted, fabric),
    views: [
      { ...figure(photo), build },
      { ...figure(photo + "-back", -2.65), build },
      { ...figure(photo + "-portrait", 0.11), build, width: 420, height: 420, eyes, radius: 0.242 },
    ],
  }));
}

export function shots(picks, pack, mesh, studies, wraps) {
  const jobs = [],
    cloth = new Set(),
    pieces = new Set();
  for (const pick of picks) {
    const key = sampleKey(pick),
      views = [];
    views.push(figure(key));
    if (pick.primary) views.push(figure(key + "-back", 2.78));
    for (const [slot, id] of Object.entries(pick.recipe.garmentTextures ?? {})) {
      if (cloth.has(id)) continue;
      cloth.add(id);
      views.push(item("cloth-" + id, slot));
    }
    // The native assembly includes the material, orientation and tint of each
    // accessory as worn. Several standalone sources omit secondary maps.
    for (const [slot, id] of Object.entries(pick.recipe.wardrobe)) {
      if (pieces.has(id)) continue;
      pieces.add(id);
      const view = item("piece-" + id, slot + "/" + id, "piece");
      if (slot === "hat") view.tilt = 0.26;
      if (slot === "pack") view.angle = 2.6;
      views.push(view);
    }
    jobs.push({ files: [join(mesh, key + ".glb")], views });
  }
  const fitted = join(pack, "../fitted");
  const { eyeColours } = json(join(fitted, "../looks.json"));
  for (const frame of json(join(fitted, "wardrobe.json")).frames) {
    jobs.push(...notableShots(signatures(frame), fitted));
    const faces = portraits(frame);
    jobs.push(...studyShots(faces, fitted), ...eyeShots(faces, fitted, eyeColours), ...portraitShots(faces, fitted));
    for (const cut of frame.outfits) {
      for (const look of fittedLooks(frame, cut)) {
        const key = look.photo;
        jobs.push({
          files: [look.town, cut.mesh, ...look.groom, ...look.gear].map((file) => join(fitted, file)),
          fabric: cut.fabric && join(fitted, cut.fabric),
          dye: cut.dyes[look.dye],
          skin: look.skin,
          views: [figure(key), figure(key + "-back", 2.78)],
        });
      }
    }
  }
  for (const id of studies) {
    jobs.push({ files: [join(mesh, id + ".glb")], views: [figure("study-" + id)] });
  }
  for (const wrap of wraps) {
    jobs.push({ files: [join(mesh, wrap.id + ".glb")], views: [item("cloth-" + wrap.texture, "cloak")] });
  }
  return jobs;
}

// These are isolated asset photographs. Keep the authoring dependencies off the game path.
async function browserFor(options) {
  const { chromium } = await import(options.driver ? pathToFileURL(resolve(options.driver)) : "playwright");
  return chromium.launch({
    executablePath: options.chrome,
    args: [
      "--enable-unsafe-swiftshader",
      "--use-gl=angle",
      "--use-angle=swiftshader",
      "--disable-dev-shm-usage",
    ],
  });
}

export async function printCatalog(file, destination, options) {
  const browser = await browserFor(options);
  try {
    const page = await browser.newPage({ viewport: { width: 2048, height: 1280 } });
    await page.goto(pathToFileURL(file).href);
    await page.evaluate(() => buildPaper());
    await page.pdf({
      path: join(destination, "Conversion.pdf"),
      preferCSSPageSize: true,
      printBackground: true,
    });
    await page.addStyleTag({ path: join(here, "sheet.css") });
    await page.evaluate(async () => {
      document.getElementById("source").click();
      document.querySelector("#desc").textContent =
        "Original MPFB2 references   /   Grouped by proposed pattern family   /   ★ Named wearer";
      await Promise.all(
        [...document.querySelectorAll("#items img")].map((img) => {
          img.loading = "eager";
          return img.decode();
        })
      );
    });
    await page.screenshot({ path: join(destination, "Outfits.png"), fullPage: true });
  } finally {
    await browser.close();
  }
}

export async function render(jobs, pack, destination, options) {
  const moduleRoot = resolve(options.three);
  mkdirSync(destination, { recursive: true });
  const browser = await browserFor(options);
  try {
    const page = await browser.newPage();
    page.on("pageerror", (e) => console.warn(e.message));
    page.on("console", (msg) => {
      if (msg.type() === "error") console.warn(msg.text().slice(0, 220));
    });
    // Supply Three's ES modules from the local install. No network or server.
    await page.route("**/*", (route) => {
      const path = new URL(route.request().url()).pathname;
      if (path === "/")
        return route.fulfill({
          contentType: "text/html",
          body: '<script type="importmap">{"imports":{"three":"/build/three.module.js"}}</script><script type="module" src="/studio.js"></script>',
        });
      const file = path === "/studio.js" ? join(here, "studio.js") : join(moduleRoot, path);
      return existsSync(file) ? route.fulfill({ path: file, contentType: "text/javascript" }) : route.abort();
    });
    await page.goto("http://wardrobe.local/");
    await page.waitForFunction(() => !!window.photograph);
    await page.evaluate((input) => window.installClips(input), glb(join(pack, "townsfolk.clips.glb")));
    const { eyeColours } = json(join(pack, "../looks.json"));
    const irises = Object.entries(eyeColours).map(([name, hex]) => [
      name,
      "data:image/png;base64," + glb(join(pack, "../fitted/eyes", hex.slice(1) + ".png")),
    ]);
    await page.evaluate((images) => window.installIrises(images), irises);
    // Consecutive recipes often change only the dye. Keep common pieces on
    // the turntable instead of transferring and skinning them again.
    let previous = new Set();
    for (const { files, views, dye, fabric, skin, facePaint } of jobs) {
      const missing = [...files, fabric, facePaint].find((file) => file && !existsSync(file));
      if (missing) {
        console.warn("Missing preview source", missing);
        continue;
      }
      const image = (path) => path && !previous.has(path) ? "data:image/png;base64," + glb(path) : null;
      const pictures = await page.evaluate((input) => window.photograph(input), {
        sources: files.map((file) => ({ file, bytes: previous.has(file) ? null : glb(file) })),
        fabric,
        atlas: image(fabric),
        facePaint,
        complexion: image(facePaint),
        views,
        dye,
        skin,
      });
      previous = new Set([...files, fabric, facePaint]);
      for (const [id, data] of Object.entries(pictures)) {
        if (data) write(join(destination, id + ".webp"), Buffer.from(data, "base64"));
        else console.warn("No geometry", id);
      }
      console.log("Rendered", views.map((v) => v.id).join(", "));
    }
  } finally {
    await browser.close();
  }
}
