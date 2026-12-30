import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join, resolve } from "node:path";
import { BufferAttribute, BufferGeometry, Color } from "three";
import { buildHat, hatRoom } from "@studio/kernel/hatter";
import { readSkull, pressUnder, bandHeight } from "@studio/kernel/skull";
import { readFigure, paintFigure, readPaintSettings } from "@studio/paint/index";
import { mapTexels } from "@studio/paint/texels";
import { encodePng } from "@studio/skin/png";
import { bind, joint, open, save } from "./part.js";
import { hair } from "./groom.js";
import { growCut } from "./hairlines.js";
import { looseFit } from "./loose-hair.js";
import { scalpPaint } from "./scalp.js";
import { winterCap, winterStyle, paintWinter } from "./winter.js";
import { bonnet, cap, capSeat } from "./millinery.js";

const json = (file) => JSON.parse(readFileSync(file));
const rgb = (hex) => new Color(hex).getRGB(new Color(), "srgb").toArray();

// Use the painted source before either light copy. The same block then
// sits on the same crown in town and in dialogue.
export function measure(source) {
  const { doc } = source;
  const node = doc.nodes.find((n) => n.name === "Character");
  const face = doc.meshes[node.mesh].primitives[0];
  const points = source.read(face.attributes.POSITION);
  const eye = node.extras.eyeAnchorRest;
  let y = eye[1];
  for (let i = 1; i < points.length; i += 3) y = Math.max(y, points[i]);
  const crown = [0, y, 0];
  const skull = readSkull({
    skinPositions: points,
    topology: { skinTri: source.read(face.indices) },
    landmarks: { crown },
    eyeL: { center: eye },
    eyeR: { center: eye },
  });
  return skull;
}

// The straw braid circles the brim and runs in courses up the crown.
// Lay the rows out in metres so they meet again across the UV seam.
function straw(skull, spec, map, rgba) {
  const seat = hatRoom(skull, spec);
  for (let i = 0; i < map.count; i++) {
    const x = map.pos[3 * i] - skull.centre[0],
      z = map.pos[3 * i + 2] - skull.centre[2];
    const rise = map.pos[3 * i + 1] - bandHeight(skull, seat, map.pos[3 * i + 2]);
    const turn = Math.atan2(x, z) / (2 * Math.PI);
    const course = (Math.abs(map.nrm[3 * i + 1]) > 0.62 ? Math.hypot(x, z) : rise) / (0.006 * skull.size);
    const part = course - Math.floor(course);
    const over = Math.cos(2 * Math.PI * (turn * 84 + Math.abs(part - 0.5) + Math.floor(course) * 0.5));
    const shade = (part < 0.24 ? 0.83 : 1.05) * (over > 0 ? 1.06 : 0.95);
    for (let c = 0; c < 3; c++) {
      const j = map.at[i] * 4 + c;
      rgba[j] = Math.min(255, Math.round(rgba[j] * shade));
    }
  }
}

async function paintHat(skull, parts, spec) {
  const surfaces = parts.slice(0, spec.peak ? 3 : 2).map((part, i) => ({
    id: part.name,
    kind: i === 2 ? "leather" : "cloth",
    formed: true,
    slot: i === 0 ? "hat" : "trim",
    positions: part.positions,
    uv: part.uvs,
    index: part.indices,
    color: rgb([spec.cloth, spec.band, spec.peak][i]),
  }));
  const { eyeY, size, high } = skull,
    crownY = eyeY + high;
  const frame = {
    eyeL: [0.032 * size, eyeY, 0],
    eyeR: [-0.032 * size, eyeY, 0],
    crownY,
    heightM: crownY,
    groundY: 0,
    limbs: [],
    hair: [0, 0, 0],
    haired: true,
  };
  const figure = await readFigure({ surfaces, frame });
  const edge = 512;
  // Deposit the brush on a grid in rest space. Keep the ribbon finer
  // than the crown so the narrow edge binding and bow stay legible.
  surfaces.forEach((s, i) => {
    const map = mapTexels(s, figure.reliefs[i], s.kind === "leather" ? edge / 2 : edge);
    const pitch = (i ? 0.002 : spec.straw ? 0.00175 : 0.0045) * size;
    for (let k = 0; k < map.pos.length; k++) map.pos[k] = pitch * (Math.floor(map.pos[k] / pitch) + 0.5);
    figure.maps.set(s.id, map);
  });
  const settings = readPaintSettings({
    schema: "parahuman-paint/1",
    style: "oil",
    seed: spec.seed,
    garments: spec.print && { hat: { print: spec.print } },
    dials: { size: 0.74, contrast: 1.06, form: 0.93, breaks: 1.11, wear: 0.68, folds: 0.94, dirt: 0.18 },
  });
  const painted = await paintFigure(figure, settings, { wearSize: edge, sliceMs: 5000 });
  if (winterStyle(spec)) paintWinter(spec, painted.surfaces, figure.maps);
  if (spec.straw) straw(skull, spec, figure.maps.get(surfaces[0].id), painted.surfaces[0].rgba);
  return painted.surfaces.map(({ size, rgba }) => ({
    mimeType: "image/png",
    bytes: encodePng({ width: size, height: size, data: rgba, channels: 4 }),
  }));
}

// A swept feather tucked into the bow of the riding hat. Follow the
// outside of the ribbon at its leftmost point, including on smaller heads.
function plume(rig, skull, spec, ribbon) {
  const { size, centre } = skull;
  let left = 0;
  for (let i = 0; i < ribbon.positions.length; i += 3) {
    if (ribbon.uvs[(i / 3) * 2 + 1] < 0.25) left = Math.max(left, ribbon.positions[i]);
  }
  const bottom = bandHeight(skull, hatRoom(skull, spec), centre[2]) + 0.01 * size;
  const xyz = [],
    colors = [],
    tri = [],
    rows = 30;
  for (let i = 0; i <= rows; i++) {
    const t = i / rows,
      x = left + size * (0.003 + 0.042 * t + 0.028 * t * t),
      y = bottom + size * (0.205 * t - 0.127 * t * t),
      z = centre[2] - size * (0.042 * t + 0.076 * t * t);
    const span = 0.015 * size * Math.sin(Math.PI * t) ** 0.65;
    for (const across of [-1, -0.16, -0.046, 0.046, 0.16, 1]) {
      const edge = Math.abs(across) === 1;
      const cut = edge && (i + (across > 0 ? 3 : 0)) % 9 === 0;
      const distance = across * span * (cut ? 0.61 : 1);
      xyz.push(x + distance, y - distance * (1 - t) + (edge ? 0.172 : 0) * span, z + distance * 0.6);
      const ink =
        Math.abs(across) < 0.05
          ? 0x846544
          : t > 0.88
            ? 0xc29758
            : Math.floor((t + 0.018 * across) * 10) % 3 === 1
              ? 0x306056
              : 0x162d2b;
      colors.push(...new Color(ink).toArray());
    }
    if (i) for (let k = i * 6; k < i * 6 + 5; k++) tri.push(k - 6, k - 5, k, k, k - 5, k + 1);
  }
  const shape = new BufferGeometry();
  shape.setAttribute("position", new BufferAttribute(Float32Array.from(xyz), 3));
  shape.setAttribute("color", new BufferAttribute(Float32Array.from(colors), 3));
  shape.setIndex(tri);
  shape.computeVertexNormals();
  bind(shape, joint(rig, "head"));
  return {
    shape,
    material: {
      name: "riding plume",
      doubleSided: true,
      pbrMetallicRoughness: { metallicFactor: 0, roughnessFactor: 0.85 },
    },
  };
}

export async function hat(rig, skull, spec, locks) {
  const parts = locks
    ? bonnet(skull, locks, spec)
    : winterStyle(spec)
      ? winterCap(skull, spec)
      : spec.peak
        ? cap(skull, spec)
        : buildHat(skull, spec);
  const pictures = await paintHat(skull, parts, spec);
  const items = parts.map((part, i) => {
    const shape = new BufferGeometry();
    shape.setAttribute("position", new BufferAttribute(part.positions, 3));
    shape.setAttribute("normal", new BufferAttribute(part.normals, 3));
    shape.setAttribute("uv", new BufferAttribute(part.uvs, 2));
    shape.setAttribute("color", new BufferAttribute(part.colors, 3));
    shape.setIndex(Array.from(part.indices));
    const head = joint(rig, "head");
    bind(
      shape,
      spec.swing && part.swingWeight
        ? (index) => {
            const share = part.swingWeight(index);
            return [
              [head, 1 - share],
              [rig.doc.skins[0].joints.length, share],
            ];
          }
        : head
    );
    const picture = pictures[i];
    const smooth = part.name === "brass" || part.name === "peak";
    const tint = part.tint ? [...new Color(part.tint).toArray(), 1] : [0.025, 0.017, 0.012, 1];
    const material = {
      name: part.name,
      doubleSided: true,
      pbrMetallicRoughness: {
        metallicFactor: part.name === "brass" ? 0.45 : 0,
        roughnessFactor: smooth ? 0.57 : i === 0 ? (spec.roughness ?? 0.92) : 0.95,
        ...(picture ? { baseColorTexture: { index: 0 } } : { baseColorFactor: tint }),
      },
    };
    return { shape, material, picture };
  });
  if (spec.plume) items.push(plume(rig, skull, spec, parts[1]));
  return items;
}

function hairPoints(items) {
  const points = [];
  for (const { shape } of items) {
    const p = shape.attributes.position;
    for (let i = 0; i < p.count; i++) points.push([p.getX(i), p.getY(i), p.getZ(i)]);
  }
  return points;
}

export async function exportHats(plan, folder, fitted, outfits, destination, filter) {
  const figures = resolve(folder, plan.figures);
  const { grooming, cuts = {}, hairLays } = json(join(figures, "gear.json"));
  const hairOnly = filter.includes("--hairlines") || filter.includes("--loose");
  const looseOnly = filter.includes("--loose");
  filter = filter.filter((id) => id !== "--hairlines" && id !== "--loose");
  const groomDir = join(outfits, "groom");
  mkdirSync(destination, { recursive: true });
  mkdirSync(groomDir, { recursive: true });
  for (const frame of json(join(fitted, "wardrobe.json")).frames) {
    const { blockedHats, bonnets } = frame;
    // Named wearers have their own source figures and only need the hat
    // attached to their signature outfit.
    const named = plan.named && frame.notables;
    for (const { id, hair: stylesForFace, kit, cut } of named || frame.faces) {
      const newCuts = stylesForFace.filter((name) => cuts[name] && (!looseOnly || cuts[name].style === "loose"));
      if (hairOnly && !newCuts.length) continue;
      const pinned = named && frame.outfits.find((o) => o.id === cut)?.kits?.find((k) => k.id === kit)?.hat;
      const wanted = (h) => !filter.length || filter.includes(id) || filter.includes(h);
      const selected = [...blockedHats, ...(frame.issuedHats ?? [])].filter((h) => wanted(h) && (!named || pinned === h));
      const sewn = bonnets.filter((h) => wanted(h) && (!named || pinned === h));
      if (!selected.length && !sewn.length) continue;
      const rig = open(join(named ? outfits : fitted, id + "-portrait.glb"));
      const { styles, facial } = grooming.find((g) => g.id === id);
      const source = open(join(figures, Object.values(styles)[0].file));
      const skull = measure(source);
      for (const name of hairOnly ? [] : selected) {
        save(
          join(destination, id + "-" + name + ".glb"),
          rig,
          await hat(rig, skull, plan.blocks[name]),
          plan.blocks[name].swing
        );
      }
      // The issued blocks fit the existing pressed hair.
      if (!sewn.length && !selected.some((h) => blockedHats.includes(h))) continue;
      if (newCuts.some((name) => frame.scalpCuts?.includes(name))) {
        const outfit = json(join(figures, facial.brush, "atelier.outfit.json"));
        const original = open(join(figures, facial.file));
        for (const tier of ["town", "portrait"]) {
          const head = tier === "portrait" ? rig : open(join(fitted, id + "-town.glb"));
          const paint = await scalpPaint(original, head, skull, facial, outfit);
          writeFileSync(join(groomDir, id + "-scalp-" + tier + ".png"), paint);
        }
      }
      // Measure the complete, unpressed style before fitting the bonnet.
      const grown = new Map();
      for (const name of newCuts) {
        const spec = cuts[name];
        const base = spec.dressing || spec.style === "loose"
          ? Object.values(styles).find((style) => style.brush && !style.wrap)
          : styles.short;
        const head = open(join(figures, base.file));
        const lay = spec.style === "loose" ? looseFit(fitted, skull, head, spec, id, hairLays) : null;
        const items = growCut(head, skull, hair(head, join(figures, base.brush)), { ...spec, ...lay }, facial?.seed ?? 0);
        save(join(groomDir, id + "-" + name + ".glb"), head, items, lay?.swing);
        grown.set(name, { head, items, swing: lay?.swing });
      }
      if (sewn.length) {
        for (const style of hairOnly ? newCuts : stylesForFace) {
          const locks = hairPoints(grown.get(style)?.items ?? hair(open(join(figures, styles[style].file))));
          for (const name of sewn) {
            const spec = { ...plan.bonnets[name], raised: cuts[style]?.dressing === "coil" };
            const parts = await hat(rig, skull, spec, locks);
            save(join(destination, id + "-" + name + "-" + style + ".glb"), rig, parts);
          }
        }
      }
      if (!selected.length) continue;
      // One pressed copy per haircut clears the lowest and closest band
      // offered on this frame. Never flatten the uncovered hairstyle.
      const seats = blockedHats.map((h) =>
        plan.blocks[h].peak || winterStyle(plan.blocks[h]) ? capSeat(skull) : hatRoom(skull, plan.blocks[h])
      );
      const min = (k) => Math.min(...seats.map((s) => s[k]));
      const seat = { front: min("front"), back: min("back"), room: min("room") };
      const jobs = hairOnly ? newCuts : [...Object.keys(styles), ...newCuts];
      for (const style of jobs) {
        const base = styles[style];
        const head = grown.get(style)?.head ?? open(join(figures, base.file));
        const items = grown.get(style)?.items ?? hair(head, base.brush && join(figures, base.brush), base.wrap);
        const long = cuts[style]?.style === "loose" || (!grown.has(style) && /braid|loose/.test(style));
        for (const { shape } of items) {
          pressUnder(skull, seat, shape.attributes.position.array, long ? 0.034 : 0.05, long ? 0.012 : 0.016);
        }
        save(join(groomDir, id + "-" + style + "-hat.glb"), head, items, grown.get(style)?.swing);
      }
    }
  }
}
