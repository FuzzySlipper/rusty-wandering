import assert from "node:assert/strict";
import test from "node:test";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { open } from "../fit-glb.mjs";
import { beardSurface } from "../gear/beard-surface.js";

const project = fileURLToPath(new URL("../../../../", import.meta.url));
const styles = join(project, "content/game/people/fitted");
const studies = join(project, "authoring/assets/parahuman-work/metahuman-tailoring");
const json = (path) => JSON.parse(readFileSync(path));
const originals = new Map();
for (const group of ["fitted-faces", "named-cast"]) {
  const plan = join(studies, group, "gear.json");
  for (const { id, facial } of json(plan).grooming)
    if (facial) originals.set(id, join(dirname(plan), facial.file));
}

// From the same direction as the portrait camera, does a triangle cover a
// point between the lips? Ignore hair behind the point on the underside of the jaw.
function obscured(indices, position, [x, y, z]) {
  for (let i = 0; i < indices.length; i += 3) {
    const a = 3 * indices[i],
      b = 3 * indices[i + 1],
      c = 3 * indices[i + 2];
    const ax = position[a],
      bx = position[b],
      cx = position[c];
    if (x < Math.min(ax, bx, cx) || x > Math.max(ax, bx, cx)) continue;
    const ay = position[a + 1],
      by = position[b + 1],
      cy = position[c + 1];
    if (y < Math.min(ay, by, cy) || y > Math.max(ay, by, cy)) continue;
    const det = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
    if (!det) continue;
    const r = ((x - ax) * (cy - ay) - (y - ay) * (cx - ax)) / det;
    const s = ((y - ay) * (bx - ax) - (x - ax) * (by - ay)) / det;
    if (
      r >= 0 &&
      s >= 0 &&
      r + s <= 1 &&
      position[a + 2] * (1 - r - s) + position[b + 2] * r + position[c + 2] * s >= z
    )
      return true;
  }
  return false;
}

const mouths = [
  [0, 0],
  [0.4, 0],
  [0, 0.23],
  [0.4, 0.23],
];
const catalog = json(join(styles, "wardrobe.json"));
for (const frame of catalog.frames) {
  for (const face of [...frame.faces, ...frame.notables]) {
    const beards = face.beards.filter((s) => s !== "none" && s !== "shadow");
    const painted = face.beards.includes("shadow");
    if (!beards.length && !painted) continue;
    test(`fitted facial hair follows ${face.id}'s speaking head without masking the mouth`, () => {
      const raw = open(originals.get(face.id));
      const skin = beardSurface({ doc: raw.j, read: raw.get });
      for (const tier of ["town", "portrait"]) {
        const head = open(join(styles, face[tier] ?? face.id + "-" + tier + ".glb"));
        const names = head.j.meshes.find((m) => m.name === "face").extras.targetNames;
        assert.deepEqual(names, skin.targets, tier);
        if (painted) {
          const shadow = readFileSync(join(styles, "groom", face.id + "-shadow-" + tier + ".png"));
          const clean = head.image(0);
          assert.deepEqual(shadow.subarray(0, 24), clean.subarray(0, 24), tier + " atlas size");
          assert.ok(!shadow.equals(clean), tier + " needs its own brushwork");
        }
      }
      const aperture = Array.from({ length: 53 }, (_, i) => {
        const x = i * 2 - 52;
        return [skin.sample(x, 574), skin.sample(x, 596)];
      });
      for (const name of beards) {
        const file = open(join(styles, "groom", face.id + "-" + name + ".glb"));
        const piece = file.mesh("Character");
        assert.equal(piece.mat.name, name);
        const draped = name === "long" || name === "bushy";
        const expected = draped ? [...skin.targets, "beard_drape"] : skin.targets;
        assert.deepEqual(file.j.meshes[piece.node.mesh].extras.targetNames, expected);
        const deltas = piece.p.targets.map((t) => file.get(t.POSITION));
        if (draped) {
          const lift = deltas.at(-1);
          assert.ok(lift.every(Number.isFinite) && lift.some((v) => v > 0));
          const seam = skin.sample(0, 575).skin.y;
          for (let i = 0; i < lift.length; i += 3) {
            if (piece.POSITION[i + 1] >= seam - 0.02)
              assert.equal(Math.hypot(lift[i], lift[i + 1], lift[i + 2]), 0, "neckwear moved the mouth");
          }
        }
        const jaw = skin.targets.indexOf("mouth_open"),
          lips = skin.targets.indexOf("mouth_oh");
        assert.ok(
          deltas[jaw].some((v) => v !== 0),
          name
        );
        for (const [opening, round] of mouths) {
          const p = piece.POSITION.map((x, i) => x + opening * deltas[jaw][i] + round * deltas[lips][i]);
          assert.ok(p.every(Number.isFinite), name);
          const covers = aperture.some(([top, bottom]) => {
            const point = ["x", "y", "z"].map((k) => {
              const move = (v) => v.skin[k] + opening * v.motion[jaw][k] + round * v.motion[lips][k];
              return (move(top) + move(bottom)) / 2;
            });
            return obscured(piece.tris, p, point);
          });
          assert.ok(!covers, `${name} reaches the lip seam at open=${opening}, round=${round}`);
        }
      }
    });
  }
}
