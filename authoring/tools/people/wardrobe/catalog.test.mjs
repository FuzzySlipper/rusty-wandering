import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import { fileURLToPath } from "node:url";
import { catalog, csv, readCatalog } from "./catalog.mjs";
import { selectSamples, displayWraps } from "./samples.mjs";
import { bodyShots, eyeShots, studyShots, notableShots, portraitShots } from "./render.mjs";
import { open } from "../fit-glb.mjs";
import { townLimits, townShape } from "../town-faces.mjs";

const project = fileURLToPath(new URL("../../../../", import.meta.url));
const source = readCatalog(
  project + "content/game/people",
  project + "authoring/assets/characters",
  fileURLToPath(new URL("plan.json", import.meta.url))
);

test("every adult profile has an exact fitted cut for every preferred ensemble", () => {
  for (const [id, profile] of Object.entries(source.profiles)) {
    assert.ok(profile.preferredEnsembles.length, id);
    for (const gender of profile.genders) {
      const frame = source.frames.find((f) => f.gender === gender);
      for (const outfit of profile.preferredEnsembles) {
        assert.ok(frame.outfits.some((c) => c.ensemble === outfit && c.profiles.includes(id)), id + "/" + outfit);
      }
    }
  }
  for (const o of catalog(source, []).outfits) assert.ok(o.fitted.length, o.id);
});

test("named looks use their own heads, the pinned ensemble, and gear on the matching rig", () => {
  const root = project + "content/game/people/fitted/";
  const { notables, bodies, faces } = catalog(source, []);
  assert.deepEqual(notables.map((n) => n.id).sort(), source.notables.map((n) => n.id).sort());
  for (const n of notables) {
    const spec = source.notables.find((s) => n.id === s.id);
    assert.equal(n.ensemble, spec.ensemble);
    assert.equal(n.gender, spec.gender);
    const frame = source.frames.find((f) => f.gender === n.gender);
    assert.ok(frame.outfits.find((cut) => cut.id === n.cut).profiles.includes(spec.lookProfile));
    assert.ok(!faces.some((face) => face.id === n.face));
    assert.ok(bodies.some((b) => b.id === n.build && b.gender === n.gender));
    const [job] = notableShots([n], root);
    assert.ok(job.views.every((v) => v.build === n.build));
    const motions = open(root + frame.id + ".clips.glb").j;
    assert.deepEqual(motions.animations.map((a) => a.name).sort(), ["fall", "flinch"]);
    for (const file of [...job.files, root + n.face + "-town.glb"]) {
      const part = open(file).j;
      const joints = new Set(part.skins[0].joints.map((i) => part.nodes[i].name));
      for (const clip of motions.animations)
        for (const channel of clip.channels) assert.ok(joints.has(motions.nodes[channel.target.node].name), file);
    }
  }
});

test("the plan accounts for every staged outfit once and proposes the right body frame", () => {
  const expected = source.archetypes.flatMap((a) => a.ensembles.map((e) => e.id));
  const members = source.plan.families.flatMap((g) => Object.keys(g.outfits));
  assert.deepEqual(members.sort(), expected.sort());
  assert.equal(new Set(members).size, members.length);
  for (const family of source.plan.families) {
    assert.ok(source.plan.passes[family.pass - 1]);
    for (const [id, [, brief, base = family.base]] of Object.entries(family.outfits)) {
      const arch = source.archetypes.find((a) => a.ensembles.some((e) => e.id === id));
      assert.ok(brief);
      assert.ok(
        source.frames.some((f) => f.gender === arch.base.gender && f.outfits.some((o) => o.id === base)),
        id
      );
    }
  }
});

test("count a shared cut once, keep its finishes distinct and keep display-only wraps out of coverage", () => {
  const archetype = "wy-townswoman";
  const recipe = (seed, top, sleeve, hat) => ({
    gender: "female",
    seed,
    params: { "outfit.top": "shirt", "outfit.sleeveLength": sleeve, "outfit.cloak": "long" },
    garmentTextures: { top },
    wardrobe: { hat },
  });
  const plain = recipe(1, "wy-sage-bodice-blouse", 1, "poke-bonnet");
  const second = recipe(2, "wy-calico-blouse", 1, "mob-cap");
  const short = recipe(3, "wy-sage-bodice-blouse", 0.55, "poke-bonnet");
  const inputs = [
    { archetype, ensemble: "field-naturalist", recipes: [plain, second, short] },
    { archetype, ensemble: "parlor-spencer", recipes: [plain] },
  ];
  const model = catalog(source, inputs);
  assert.equal(model.cuts.length, 2);
  assert.deepEqual(
    model.cuts
      .find((c) => c.dimensions.sleeveLength === 1)
      .examples.map((e) => e.outfit)
      .sort(),
    ["field-naturalist", "parlor-spencer"]
  );
  const field = model.outfits.find((o) => o.id === "field-naturalist");
  assert.equal(field.cuts.length, 2);
  assert.equal(field.pins[0].name, "Helen Kestrel");
  assert.equal(model.gear.find((g) => g.id === "mob-cap").used.length, 1);
  assert.equal(model.cloth.find((t) => t.id === "wy-calico-blouse").used.length, 1);
  const picks = selectSamples(inputs, source.archetypes);
  assert.equal(picks.filter((p) => p.primary).length, 2);
  assert.ok(picks.some((p) => p.recipe.garmentTextures.top === "wy-calico-blouse"));
  const reserve = { id: "example", shell: "cloak:poncho", tintable: false };
  const [wrap] = displayWraps([reserve], picks);
  assert.equal(wrap.recipe.params["outfit.cloak"], "poncho");
  assert.equal(wrap.recipe.garmentTextures.poncho, "example");
  assert.equal(plain.params["outfit.cloak"], "long");
});

test("linked outfits offer their own frame, profiles and wearable recipes independently of starting fits", () => {
  const model = catalog(source, []);
  const linked = model.fits.filter((f) => f.ensemble);
  for (const cut of linked) {
    const row = model.outfits.find((o) => o.id === cut.ensemble);
    assert.ok(row?.fitted.includes(cut.id), cut.id);
    assert.equal(cut.gender, row.gender);
    assert.ok(
      cut.profiles.every((id) => row.profiles.includes(id)),
      cut.id
    );
    assert.ok(
      cut.looks.some(
        (l) => l.recipe === model.plan.startingFits[cut.id].recipe && l.portrait && l.town && cut.dyes[l.dye]
      ),
      cut.id
    );
  }
  for (const id of ["forge", "butcher", "inn", "market", "pinafore"]) {
    assert.ok(
      linked.some((cut) => cut.id === id),
      id
    );
  }
  const smith = model.outfits.find((o) => o.id === "forge-leather-apron");
  assert.equal(smith.fitted.includes("forge"), true);
  assert.equal(smith.fitted.includes("butcher"), false);
});

test("the outfits CSV preserves commas, quotes, newlines and absent fields", () => {
  assert.equal(
    csv([["a,b", 'say "hi"', undefined, "more\nlines"]]),
    '"a,b","say ""hi""","","more\nlines"\r\n'
  );
});

test("uniforms can be tried on every wearer without entering civilian profiles", () => {
  const uniforms = catalog(source, []).fits.filter((f) => f.service);
  const photos = new Set();
  const plans = project + "authoring/assets/parahuman-work/metahuman-tailoring/colours/gear.json";
  const { service } = JSON.parse(readFileSync(plans));
  assert.deepEqual(uniforms.map((cut) => cut.id).sort(), Object.keys(service).sort());
  for (const cut of uniforms) {
    const frame = source.frames.find((f) => f.id === cut.frame);
    const plan = service[cut.id];
    assert.deepEqual(cut.profiles, []);
    assert.equal(cut.service, plan.branch);
    assert.equal(cut.mesh, plan.base + ".glb");
    assert.equal(cut.fabric, plan.fabric ?? cut.id + ".png");
    assert.deepEqual(cut.looks.map((l) => l.face), frame.faces.map((f) => f.id));
    for (const look of cut.looks) {
      assert.equal(look.kit.hat, plan.hat);
      assert.equal(look.kit.carry, cut.id + "-kit");
      assert.equal(look.recipe, [look.face, cut.id, plan.dye, "issue"].join("/"));
      assert.ok(!photos.has(look.photo), look.photo);
      photos.add(look.photo);
    }
  }
});

test("each fitted hat has one pattern and cannot be replaced by a scaled mesh on rebuild", () => {
  const plans = project + "authoring/assets/parahuman-work/metahuman-tailoring/";
  const gear = (name) => JSON.parse(readFileSync(plans + "fitted-" + name + "/gear.json"));
  const patterns = gear("hats");
  const overlays = ["jackets", "weather", "faces"].map((name) => gear(name).headwear);
  for (const { blockedHats, issuedHats = [], bonnets } of source.frames) {
    const blocks = [...blockedHats, ...issuedHats];
    for (const id of [...blocks, ...bonnets]) {
      assert.ok(!overlays.some((pieces) => pieces[id]), id);
      assert.equal(Boolean(patterns.blocks[id]), blocks.includes(id), id);
      assert.equal(Boolean(patterns.bonnets[id]), bonnets.includes(id), id);
      assert.ok(!(blocks.includes(id) && bonnets.includes(id)), id);
    }
  }
});

test("winter hats fit both frames and only the coonskin cap has a walking tail", () => {
  for (const frame of source.frames) {
    for (const hat of ["knit-watchcap", "fur-cap", "coonskin-cap"]) {
      assert.ok(frame.blockedHats.includes(hat), hat);
      for (const face of frame.faces) {
        const file = `content/game/people/fitted/gear/${face.id}-${hat}.glb`;
        const bytes = readFileSync(project + file);
        const model = JSON.parse(bytes.subarray(20, 20 + bytes.readUInt32LE(12)));
        const tip = model.nodes.findIndex((n) => n.name === "tail");
        assert.equal(tip >= 0, hat === "coonskin-cap", file);
        if (tip < 0) continue;
        assert.ok(model.nodes.find((n) => n.name === "head").children.includes(tip), file);
        assert.ok(model.skins[0].joints.includes(tip), file);
        const walk = model.animations.find((clip) => clip.name === "Walk");
        assert.ok(
          walk.channels.some(({ target }) => target.node === tip && target.path === "translation"),
          file
        );
      }
    }
  }
});

test("each outerwear recipe uses the wearer's head and neck fittings and the coat's own harness", () => {
  const model = catalog(source, []);
  const shots = new Set();
  for (const row of model.outfits.filter((o) => o.pass === 3 || o.pass === 4)) {
    assert.ok(row.fitted.length, row.id);
    for (const cut of model.fits.filter((f) => f.ensemble === row.id)) {
      const { faces, bonnets } = source.frames.find((f) => f.id === cut.frame);
      assert.equal(cut.looks.length, faces.length * cut.kits.length * Object.keys(cut.dyes).length);
      for (const look of cut.looks) {
        assert.ok(!shots.has(look.photo), look.photo);
        shots.add(look.photo);
        assert.ok(look.recipe.endsWith("/" + look.kit.id));
        const fit = bonnets.includes(look.kit.hat) ? "-" + faces.find((f) => f.id === look.face).hair[0] : "";
        assert.ok(look.gear.includes("gear/" + look.face + "-" + look.kit.hat + fit + ".glb"));
        if (look.kit.neck) assert.ok(look.gear.includes("gear/" + look.face + "-" + look.kit.neck + ".glb"));
        if (look.kit.glasses)
          assert.ok(look.gear.includes("gear/" + look.face + "-" + look.kit.glasses + ".glb"));
        if (look.kit.carry) assert.ok(look.gear.includes("gear/" + look.kit.carry + ".glb"));
      }
    }
  }
  const surveyor = model.fits.find((f) => f.id === "surveyor");
  assert.ok(surveyor.looks.some((l) => l.kit.carry === "field-pack"));
  assert.ok(surveyor.looks.some((l) => l.kit.carry === "survey-bag"));
  const wayfarer = model.fits.find((f) => f.id === "wayfarer");
  assert.ok(wayfarer.looks.some((l) => l.gear.length === 4 && l.gear.includes("gear/wayfarer-pack.glb")));
});

test("everyday fabrics preserve the original ensembles and share the settled garment across dyes", () => {
  const model = catalog(source, []);
  const everyday = model.outfits.filter((o) => o.pass === 2);
  assert.ok(everyday.length);
  for (const row of everyday) {
    assert.ok(row.fitted.length, row.id);
    for (const id of row.fitted) {
      const fit = model.fits.find((f) => f.id === id);
      assert.ok(Object.keys(fit.dyes).length >= 3, id);
      assert.ok(
        model.fits.some((f) => f.mesh === fit.mesh && f.frame === fit.frame && !f.fabric),
        id
      );
      assert.equal(new Set(fit.looks.map((l) => l.photo)).size, fit.looks.length);
    }
  }
  const day = model.fits.filter((f) => f.ensemble === "parlor-day-dress");
  assert.equal(new Set(day.map((f) => f.mesh)).size, 1);
  assert.ok(new Set(day.map((f) => f.fabric)).size >= 4);
});

test("town studies stay inside the facial controls for both source fits", () => {
  const dir = project + "authoring/assets/parahuman-work/metahuman-tailoring/face-variety/";
  const { faces, townFacePools } = catalog(source, []);
  const participants = townFacePools.flatMap((p) => p.faces);
  assert.equal(participants.length, new Set(participants).size);
  assert.ok(townFacePools.every((p) => p.weight > 0 && p.faces.length));
  for (const id of participants) assert.ok(faces.some((f) => f.id === id), id);
  for (const { id } of JSON.parse(readFileSync(dir + "cast.json"))) {
    const face = faces.find((f) => f.id === id);
    assert.ok(face.townPool, id);
    const { recipe } = face.study.character;
    assert.deepEqual(townShape(recipe), recipe, id);
    const other = JSON.parse(readFileSync(dir + id + "-alt/identity.character.json"));
    assert.deepEqual(other, face.study.character, id);
  }
});

test("generated cuts keep the crown covered except for thinning and balding", () => {
  const root = project + "content/game/people/fitted/groom/";
  const { cuts } = JSON.parse(readFileSync(
    project + "authoring/assets/parahuman-work/metahuman-tailoring/fitted-faces/gear.json"
  ));
  for (const frame of source.frames) {
    const exposed = frame.scalpCuts ?? [];
    for (const face of frame.faces) {
      const styles = face.hair.filter(name => cuts[name]);
      if (face.age === "elder" && frame.gender === "male") {
        assert.ok(styles.some(name => exposed.includes(name)), face.id);
        assert.ok(face.hair.some(name => !exposed.includes(name)), face.id);
      }
      for (const style of styles) {
        const key = root + face.id + "-" + style;
        const bare = open(key + ".glb"), pressed = open(key + "-hat.glb");
        const layer = (file, mode) =>
          file.j.meshes[0].primitives.find(p => file.j.materials[p.material].alphaMode === mode);
        const locks = file => file.get(layer(file, "MASK").attributes.POSITION);
        const normal = locks(bare), hat = locks(pressed);
        assert.equal(normal.length, hat.length, key);
        assert.ok(normal.some((v, i) => v !== hat[i]), key);
        const cap = layer(bare, "BLEND");
        const p = bare.get(cap.attributes.POSITION), colour = bare.get(cap.attributes.COLOR_0);
        // Sample a small disc just behind the top of the head. Check the
        // undercoat, since loose ends can sweep across bare skin.
        let covered = false;
        for (let i = 0; i < p.length / 3; i++) {
          if (colour[4 * i + 3] > 0.35 && p[3 * i + 1] > face.eyes + 0.05 &&
              Math.hypot(p[3 * i], p[3 * i + 2] + 0.02) < 0.026) covered = true;
        }
        assert.equal(covered, !cuts[style].fringe && !cuts[style].crown, key);
        if (cuts[style].dressing) {
          const height = (positions) => {
            let high = -Infinity;
            for (let k = 1; k < positions.length; k += 3) high = Math.max(high, positions[k]);
            return high;
          };
          for (const bonnet of frame.bonnets) {
            const file = `${face.id}-${bonnet}-${style}.glb`;
            const shell = open(project + "content/game/people/fitted/gear/" + file);
            const cloth = shell.j.meshes[0].primitives[0];
            assert.ok(height(shell.get(cloth.attributes.POSITION)) > height(normal), file);
          }
        }
      }
    }
  }
});

test("stacking nose edits or jaw edits stays within a shared budget", () => {
  for (const sign of [-1, 1]) {
    const strong = Object.fromEntries(Object.keys(townLimits).map((key) => [key, sign * 20]));
    const fit = townShape(strong);
    assert.deepEqual(townShape(fit), fit);
    for (const key of ["skullWidth", "skullHeight", "skullBack", "forehead"]) assert.equal(fit[key], 0);
    for (const key of ["bridge", "noseTip", "tipAngle", "jawWidth", "chinLength", "chinDepth"])
      assert.ok(Math.abs(fit[key]) < townLimits[key]);
    assert.equal(fit.mouthWidth, sign * townLimits.mouthWidth);
    assert.equal(townShape({ noseTip: 0.6 }).noseTip, 0.6);
  }
});

test("body studies use the approved pair of fixed frames and separate height and build draws", () => {
  const { bodies, plan } = catalog(source, []);
  const { builds, heights, frames } = plan.bodies;
  assert.deepEqual(bodies.map((b) => b.id).sort(), source.library.approved.slice().sort());
  assert.equal(new Set(bodies.map((b) => b.id)).size, 2 * builds.length);
  const means = {};
  for (const mix of ["urban", "mixed", "rural"]) {
    for (const choices of [builds, heights]) {
      assert.ok(choices.every((c) => c[mix] > 0));
      assert.equal(choices.reduce((sum, c) => sum + c[mix], 0), 100);
    }
    means[mix] = heights.reduce((sum, h) => sum + h.offsetCm * h[mix], 0) / 100;
    const normal = builds.filter((b) => ["lean", "average", "firm", "soft"].includes(b.id));
    assert.ok(normal.reduce((sum, b) => sum + b[mix], 0) >= 90);
    assert.equal(builds.find((b) => b.id === "average")[mix], Math.max(...builds.map((b) => b[mix])));
  }
  assert.ok(means.urban < means.mixed && means.mixed < means.rural);
  assert.equal(means.mixed, 0);
  assert.ok(frames.m_med_nrw.centreCm > frames.f_med_nrw.centreCm);
  for (const b of bodies) {
    assert.equal(b.body.frame, b.gender === "male" ? "m_med_nrw" : "f_med_nrw");
    assert.equal(b.body.recipe.waistCinch, 0);
    for (const h of heights) {
      const scale = (b.centreCm + h.offsetCm) / (100 * b.statureM);
      assert.ok(scale > 0.9 && scale < 1.12);
    }
  }
});

test("withdrawing a Studio body removes it from Wardrobe and identifies the missing fit", () => {
  const library = { ...source.library, approved: source.library.approved.filter((id) => id !== "m-soft") };
  const { bodies, warnings } = catalog({ ...source, library }, []);
  assert.ok(!bodies.some((b) => b.id === "m-soft"));
  assert.ok(warnings.some((w) => w.includes("m-soft")));
});

test("each published build can move every cut, strap and neck layer on its frame", () => {
  const { bodies, plan } = catalog(source, []);
  const root = project + "content/game/people/fitted/";
  const game = JSON.parse(readFileSync(root + "bodies.json"));
  assert.deepEqual(game.heights, plan.bodies.heights);
  for (const frame of source.frames) {
    const builds = bodies.filter((b) => b.frame === frame.id);
    const keys = builds.map((b) => b.id);
    const sizes = game.frames[frame.id];
    assert.equal(sizes.statureM, builds[0].statureM);
    assert.equal(sizes.centreCm, builds[0].centreCm);
    assert.deepEqual(sizes.builds, builds.map((b) => {
      const { urban, mixed, rural } = plan.bodies.builds.find((row) => row.id === b.kind);
      return { key: b.id, urban, mixed, rural };
    }));
    const pieces = new Set(frame.outfits.map((c) => c.mesh));
    for (const kit of frame.outfits.flatMap((c) => c.kits ?? [])) {
      if (kit.carry) pieces.add("gear/" + kit.carry + ".glb");
      if (kit.neck) for (const face of frame.faces) pieces.add("gear/" + face.id + "-" + kit.neck + ".glb");
    }
    for (const path of pieces) {
      const file = open(root + path);
      for (const mesh of file.j.meshes) {
        assert.deepEqual(mesh.extras?.targetNames, keys, path);
        for (const part of mesh.primitives) {
          assert.equal(part.targets.length, keys.length, path);
          const count = file.j.accessors[part.attributes.POSITION].count;
          for (const target of part.targets) assert.equal(file.j.accessors[target.POSITION].count, count, path);
        }
      }
    }
  }
  for (const job of bodyShots(bodies, source.frames, root, "masters").filter((job) => !job.views[0].rest)) {
    const mesh = open(job.files[1]).j.meshes[0];
    for (const view of job.views) assert.ok(mesh.extras.targetNames.includes(view.build));
  }
});

test("the town and portrait heads bind both eyes to the same paint slot", () => {
  const { faces, eyeColours } = catalog(source, []);
  const paints = Object.values(eyeColours);
  assert.equal(new Set(paints).size, paints.length);
  const root = project + "content/game/people/fitted/";
  for (const hex of paints) {
    const texture = readFileSync(root + "eyes/" + hex.slice(1) + ".png");
    assert.equal(texture.toString("ascii", 1, 4), "PNG");
  }
  const jobs = eyeShots(faces, root, eyeColours);
  for (const [i, face] of faces.entries()) {
    assert.deepEqual(jobs[i].views.map((view) => view.iris), Object.keys(eyeColours));
    for (const path of [face.portrait, face.town]) {
      const g = open(root + path);
      assert.equal(g.j.materials[1].name, "eyes", path);
      const eyes = g.j.meshes.flatMap((mesh) => mesh.primitives).filter((p) => p.material === 1);
      assert.equal(eyes.length, 1, path);
      const positions = g.get(eyes[0].attributes.POSITION);
      const sides = new Set();
      for (const v of g.get(eyes[0].indices)) {
        assert.ok(Math.abs(positions[v * 3 + 1] - face.eyes) < 0.019, path);
        sides.add(Math.sign(positions[v * 3]));
      }
      assert.deepEqual(sides, new Set([-1, 1]), path);
    }
  }
});

test("each face study keeps the fitted frame, scale and eye height across materials and views", () => {
  const { faces } = catalog(source, []);
  const jobs = studyShots(faces, "");
  const ids = new Set();
  for (const [i, face] of faces.entries()) {
    const { character, outfit } = face.study;
    assert.equal(character.bodies[0].frame, face.frame);
    assert.equal(character.first, face.baseFace);
    assert.equal(outfit.params["style.skinTone"], face.skinTone);
    assert.deepEqual(jobs[i].files, [face.portrait]);
    const [skin, front, profile] = jobs[i].views;
    assert.deepEqual([skin.clay, front.clay, profile.clay], [false, true, true]);
    assert.deepEqual([skin.angle, front.angle, profile.angle], [0, 0, Math.PI / 2]);
    for (const view of jobs[i].views) {
      assert.equal(view.eyes, face.eyes);
      assert.equal(view.radius, skin.radius);
      assert.ok(!ids.has(view.id), view.id);
      ids.add(view.id);
    }
  }
});

test("a portrait uses its own head, skin and grooming with the same shoulder layers as town", () => {
  const model = catalog(source, []);
  const images = new Set();
  assert.equal(model.faces.length, source.frames.flatMap((f) => f.faces).length);
  for (const face of model.faces) {
    const fit = model.fits.find((f) => f.id === face.cut);
    const look = fit.looks.find((l) => l.recipe === face.id + "/" + face.preview);
    assert.equal(fit.frame, face.frame);
    assert.deepEqual(look.skin, face.skin);
    const { blockedHats, bonnets, scalpCuts = [] } = source.frames.find((f) => f.id === face.frame);
    assert.deepEqual(face.hats, [...new Set([look.kit.hat, ...blockedHats, ...bonnets])]);
    assert.equal(face.variants.length, face.hair.length * face.beards.length * (1 + face.hats.length));
    assert.equal(face.photo, face.variants[0].photo);
    for (const option of face.variants) {
      assert(!images.has(option.photo));
      images.add(option.photo);
      const [token, cut, dye, kit] = option.recipe.split("/");
      assert.equal(cut, fit.id);
      assert.ok(fit.dyes[dye]);
      const swapped = option.hat && option.hat !== face.kit.hat;
      const kitName = swapped ? face.kit.id + "+" + option.hat : face.kit.id;
      assert.equal(kit, option.dressed ? kitName : "bare");
      const [id, hair = face.hair[0], beard = face.beards[0]] = token.split("+");
      assert.deepEqual([id, hair, beard], [face.id, option.hair, option.beard]);
      const wrap = face.wrapHair === hair && option.dressed && face.kit.neck;
      const pressed = blockedHats.includes(option.hat);
      const crown = bonnets.includes(option.hat) ? "-" + hair : "";
      const gear = [`gear/${id}-${option.hat}${crown}.glb`, ...look.gear.slice(1)];
      const paint = scalpCuts.includes(hair) ? "scalp" : beard === "shadow" ? "shadow" : null;
      assert.equal(option.facePaint, paint ? `groom/${id}-${paint}-portrait.png` : undefined);
      assert.deepEqual(option.files, [
        face.portrait,
        fit.mesh,
        `groom/${id}-${hair}${wrap ? "-wrap" : ""}${pressed ? "-hat" : ""}.glb`,
        ...(["none", "shadow"].includes(beard) ? [] : [`groom/${id}-${beard}.glb`]),
        ...(option.dressed ? gear : []),
      ]);
    }
    assert.deepEqual(face.variants[1].files, [look.portrait, fit.mesh, ...look.groom, ...look.gear]);
  }
});

test("portrait turns and speech poses use the selected skin and collar", () => {
  const { faces } = catalog(source, []);
  const root = project + "content/game/people/fitted/";
  for (const face of faces) {
    const jobs = portraitShots([face], root);
    for (const [i, option] of face.variants.entries()) {
      const job = jobs[i];
      assert.equal(job.facePaint, option.facePaint && root + option.facePaint);
      const frame = source.frames.find(f => f.id === face.frame);
      const cut = frame.outfits.find(c => c.id === face.cut);
      const lay = (option.dressed && face.kit.hairFit) || cut.hairFit;
      assert.ok(job.views.every(v => v.hairFit === lay), option.recipe);
      const drape = option.dressed ? (face.kit.beardDrape ?? 0) : 0;
      assert.ok(job.views.every(v => (v.beardDrape ?? 0) === drape), option.recipe);
    }
  }
});

test("loose cuts carry the body and clothing fits and swing only below the head", () => {
  const root = project + "content/game/people/fitted/";
  const { cuts, hairLays } = JSON.parse(readFileSync(
    project + "authoring/assets/parahuman-work/metahuman-tailoring/fitted-faces/gear.json"
  ));
  const frame = source.frames.find(f => f.gender === "female");
  const requested = frame.outfits.flatMap(c => [c.hairFit, ...(c.kits ?? []).map(k => k.hairFit)]);
  assert.deepEqual(new Set(requested.filter(Boolean)), new Set(Object.keys(hairLays)));
  const builds = open(root + "day.glb").j.meshes[0].extras.targetNames;
  for (const face of frame.faces) for (const style of face.hair) {
    if (cuts[style]?.style !== "loose") continue;
    for (const suffix of ["", "-hat"]) {
      const id = face.id + "-" + style + suffix;
      const g = open(root + "groom/" + id + ".glb");
      const mesh = g.j.meshes[0];
      const prim = mesh.primitives[0];
      const p = g.get(prim.attributes.POSITION);
      const targets = mesh.extras.targetNames;
      assert.deepEqual(targets, [...builds, ...Object.keys(hairLays)], id);
      const walk = g.j.animations.find(a => a.name === "Walk");
      const tip = g.j.nodes.findIndex(n => n.name === "hairTips");
      const channel = walk.channels.find(c => c.target.node === tip && c.target.path === "translation");
      const motion = g.get(walk.samplers[channel.sampler].output);
      assert.ok(motion.some(x => Math.abs(x) > 0.001), id);
      const bones = g.get(prim.attributes.JOINTS_0), shares = g.get(prim.attributes.WEIGHTS_0);
      const joint = g.j.skins[0].joints.indexOf(tip);
      let free = 0;
      for (let i = 0; i < bones.length; i++) {
        if (bones[i] !== joint || shares[i] === 0) continue;
        assert.ok(p[3 * Math.floor(i / 4) + 1] < face.eyes, id + " swings at the scalp");
        free++;
      }
      assert.ok(free > 0, id);
      for (const layer of Object.keys(hairLays)) {
        const delta = g.get(prim.targets[targets.indexOf(layer)].POSITION);
        assert.ok(delta.some(value => Math.abs(value) > 0.001), id + "/" + layer);
      }
    }
  }
});
