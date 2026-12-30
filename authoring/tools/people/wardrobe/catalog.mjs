import { existsSync, readFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { measurements, sampleKey, selectSamples, shape } from "./samples.mjs";

const json = (path) => JSON.parse(readFileSync(path, "utf8"));
const unique = (items) => [...new Set(items.filter(Boolean))];
const fields = (item) => Object.entries(item ?? {});
const variants = (recipes, field) => unique(recipes.flatMap((r) => Object.values(r[field] ?? {})));
const garmentSlots = ["top", "bottom", "cloak"];

function grooming(frame, face, kit, hair = face.hair[0], beard = face.beards[0]) {
  const part = (name) => "groom/" + face.id + "-" + name + ".glb";
  if (face.wrapHair === hair && kit?.neck) hair += "-wrap";
  if (frame.blockedHats.includes(kit?.hat) || frame.issuedHats?.includes(kit?.hat)) hair += "-hat";
  return [part(hair), ...(["none", "shadow"].includes(beard) ? [] : [part(beard)])];
}

function accessories(frame, face, kit, hair = face.hair[0]) {
  const hat = frame.bonnets.includes(kit?.hat) ? kit.hat + "-" + hair : kit?.hat;
  const gear = [hat, kit?.glasses, kit?.neck]
    .filter(Boolean)
    .map((id) => "gear/" + face.id + "-" + id + ".glb");
  if (kit?.carry) gear.push("gear/" + kit.carry + ".glb");
  return gear;
}

// Only fit the signature kit on a private head. These heads do not take
// part in the general face × garment × hat permutations.
export function signatures(frame) {
  return frame.notables.map((face) => {
    const cut = frame.outfits.find((o) => o.id === face.cut);
    const kit = face.glasses ? { glasses: face.glasses } : cut.kits?.find((k) => k.id === face.kit);
    return {
      id: face.notable, face: face.id, gender: frame.gender, ensemble: cut.ensemble, cut: cut.id,
      build: face.build, heightCm: face.heightCm, skin: face.skin, eyes: face.eyes,
      photo: "notable-" + face.id, dye: cut.dyes[face.dye], fabric: cut.fabric,
      files: [face.id + "-portrait.glb", cut.mesh, ...grooming(frame, face, kit), ...accessories(frame, face, kit)],
    };
  });
}

// Every fitting uses an authored outfit for the shoulders. Switching
// headwear keeps the same fabric, skin, pose and painted identity.
export function portraits(frame) {
  return frame.faces.flatMap((face) => {
    const [cutId, dye, kitId] = face.preview.split("/");
    const cut = frame.outfits.find((c) => c.id === cutId);
    const look = fittedLooks(frame, cut).find(
      (l) => l.face === face.id && l.dye === dye && l.kit.id === kitId
    );
    const variants = [];
    const hats = unique([look.kit.hat, ...frame.blockedHats, ...frame.bonnets]);
    for (const hair of face.hair)
      for (const beard of face.beards)
        for (const hat of [null, ...hats]) {
          const kit = hat ? { ...look.kit, hat } : null;
          const override = hat && hat !== look.kit.hat ? "+" + hat : "";
          const defaultStyle = face.hair[0] === hair && face.beards[0] === beard;
          const token = defaultStyle ? face.id : [face.id, hair, beard].join("+");
          const recipe = [token, cut.id, dye, (kit?.id ?? "bare") + override].join("/");
          const photo = "portrait-" + recipe.replaceAll("/", "-").replaceAll("+", "-");
          variants.push({
            hair,
            beard,
            hairFit: kit?.hairFit ?? cut.hairFit,
            facePaint: frame.scalpCuts?.includes(hair) ? `groom/${face.id}-scalp-portrait.png`
              : beard === "shadow" ? `groom/${face.id}-shadow-portrait.png` : undefined,
            hat,
            dressed: !!hat,
            recipe,
            photo,
            files: [
              face.portrait,
              cut.mesh,
              ...grooming(frame, face, kit, hair, beard),
              ...accessories(frame, face, kit, hair),
            ],
          });
        }
    return {
      ...face,
      name: face.id[0].toUpperCase() + face.id.slice(1),
      frame: frame.id,
      gender: frame.gender,
      cut: cut.id,
      dye: cut.dyes[dye],
      fabric: cut.fabric,
      kit: look.kit,
      hats,
      variants,
      photo: variants[0].photo,
    };
  });
}

// Keep both the browser recipe and the files used by its photograph together.
// Headwear follows a face, while a bag is fitted to one settled coat.
export function fittedLooks(frame, cut) {
  return frame.faces.flatMap((face) =>
    (cut.kits ?? [null]).flatMap((kit) => {
      const gear = accessories(frame, face, kit);
      return Object.keys(cut.dyes).map((dye) => {
        const key = [face.id, cut.id, dye, kit?.id].filter(Boolean);
        return {
          face: face.id,
          dye,
          town: face.town,
          portrait: face.portrait,
          groom: grooming(frame, face, kit),
          skin: face.skin,
          kit,
          gear,
          photo: "fit-" + key.join("-"),
          recipe: key.join("/"),
        };
      });
    })
  );
}
const words = (id) =>
  id
    .replace(/^wy[_-]/, "")
    .replace(/_[mf]$/, "")
    .replace(/-tintable$/, "")
    .replaceAll(/[-_]/g, " ");

// The staged overlay, not an earlier studio export or a contact sheet, drives the game.
export function readCatalog(people, characters, planFile) {
  const overlay = join(people, "parahuman/overlay");
  const manifest = json(join(overlay, "manifest.json"));
  const archetypes = manifest.files
    .filter((f) => /^archetypes\/[^/]+\.json$/.test(f.path))
    .map((f) => json(join(overlay, f.path)));
  const studies = existsSync(characters)
    ? readdirSync(characters)
        .sort()
        .flatMap((id) => {
          const path = join(characters, id, "parahuman.json");
          return existsSync(path) ? [{ id, recipe: json(path) }] : [];
        })
    : [];
  // Each hair bake sits next to the Studio character and outfit used for
  // that fit. Keep those authoring inputs out of the runtime catalog.
  const fits = join(characters, "../parahuman-work/metahuman-tailoring/fitted-faces");
  const plan = join(fits, "gear.json");
  const shapes = {};
  if (existsSync(plan)) {
    for (const { id, styles } of json(plan).grooming) {
      const source = Object.values(styles).find((cut) => cut.brush);
      if (!source) continue;
      const recipe = join(fits, source.brush, "identity.character.json");
      const outfit = join(fits, source.brush, "atelier.outfit.json");
      if (existsSync(recipe) && existsSync(outfit)) {
        shapes[id] = { character: json(recipe), outfit: json(outfit) };
      }
    }
  }
  const wardrobe = json(join(people, "fitted/wardrobe.json"));
  const looks = json(join(people, "looks.json"));
  return {
    library: json(join(people, "../../../parahuman-bodies.json")),
    shapes,
    archetypes,
    studies,
    plan: json(planFile),
    textures: json(join(overlay, manifest.garmentsIndex)).textures,
    pieces: json(join(overlay, manifest.wardrobeIndex)).pieces,
    frames: wardrobe.frames,
    townFacePools: wardrobe.townFacePools,
    profiles: looks.profiles,
    eyeColours: looks.eyeColours,
    roles: json(join(people, "roles.json")).roles,
    notables: json(join(people, "notables.json")).notables,
  };
}

// The Studio project owns the meshes and editable recipes. The Wardrobe
// only adds casting weights and photographs of the clothes fitted to each.
function bodyCards({ library, plan }, warnings) {
  const approved = new Set(library.approved);
  return ["man", "woman"].flatMap((slot) =>
    plan.bodies.builds.flatMap((build) => {
      const id = build[slot];
      const body = library.custom.find((b) => b.key === id);
      if (!body || !approved.has(id)) {
        warnings.push("Body Library has no approved custom body for " + id);
        return [];
      }
      const frame = plan.bodies.frames[body.frame];
      if (!frame || frame.gender !== (slot === "man" ? "male" : "female")) {
        warnings.push("Check the frame before casting " + id);
        return [];
      }
      const photo = "body-" + id;
      return [{
        id, ...frame, frame: body.frame, name: body.name,
        kind: build.id, label: build.label, body, photo,
        views: Object.fromEntries(["front", "turn", "side", "back", "form", "profile"].map((view) => [view, photo + "-" + view])),
      }];
    })
  );
}

export function catalog(source, records) {
  const { archetypes, studies, textures, pieces, profiles, roles, notables, frames, plan } = source;
  const warnings = [],
    cuts = new Map(),
    outfits = [],
    assignments = new Map();
  for (const group of plan.families) {
    for (const [id, [name, brief, base = group.base]] of fields(group.outfits)) {
      if (assignments.has(id)) warnings.push("Two proposed families for " + id);
      assignments.set(id, { name, brief, group: group.id, pass: group.pass, base });
    }
  }

  const picks = selectSamples(records, archetypes);
  const fits = frames.flatMap((frame) =>
    frame.outfits.map((cut) => ({
      ...cut,
      frame: frame.id,
      gender: frame.gender,
      looks: fittedLooks(frame, cut),
    }))
  );

  for (const arch of archetypes)
    for (const e of arch.ensembles) {
      const key = e.id,
        match = (row) => row.ensemble === key && row.archetype === arch.id;
      const examples = picks.filter((p) => match(p) && !p.extra);
      const recipes = records.find(match)?.recipes ?? [];
      const lookIds = fields(profiles)
        .filter(
          ([, p]) =>
            p.archetype === arch.id &&
            (p.preferredEnsembles?.length ? p.preferredEnsembles.includes(key) : e.weight > 0)
        )
        .map(([id]) => id);
      const pins = notables
        .filter((p) => p.ensemble === key && profiles[p.lookProfile]?.archetype === arch.id)
        .map((p) => ({
          id: p.id,
          name: p.givenName + " " + p.surname,
          role: p.role,
          profile: p.lookProfile,
        }));
      const proposed = assignments.get(key);
      if (!proposed) warnings.push("Unassigned outfit " + key);
      if (proposed && !fits.some((f) => f.id === proposed.base && f.gender === arch.base.gender))
        warnings.push("Missing compatible starting fit for " + key);
      if (!recipes.length) warnings.push("No recipe samples for " + key);
      const cloth = variants(recipes, "garmentTextures");
      const gear = variants(recipes, "wardrobe");
      const offered = garmentSlots.flatMap((slot) => (e[slot] ?? []).map((choice) => ({ ...choice, slot })));
      const omitted = offered.filter((c) => c.texture && !cloth.includes(c.texture));
      const colors = arch.colorways.filter((c) => !e.colorways?.length || e.colorways.includes(c.id));
      const sampleCuts = examples.map((example) => {
        const tuple = shape(example.recipe),
          signature = JSON.stringify(tuple);
        if (!cuts.has(signature))
          cuts.set(signature, {
            id: signature,
            gender: tuple[0],
            dimensions: Object.fromEntries(measurements.map((m, i) => [m, tuple[i + 1]])),
            examples: [],
          });
        const entry = { outfit: key, photo: sampleKey(example), recipe: example.recipe };
        cuts.get(signature).examples.push(entry);
        return { cut: signature, photo: entry.photo };
      });
      outfits.push({
        id: key,
        name: words(key),
        label: e.label,
        archetype: arch.id,
        gender: arch.base.gender,
        tags: e.tags,
        profiles: lookIds,
        fitted: fits.filter((f) => f.ensemble === key && f.gender === arch.base.gender).map((f) => f.id),
        pins,
        cloth,
        gear,
        colors,
        offered,
        omitted,
        options: e.wardrobe,
        cuts: sampleCuts,
        photo: sampleCuts[0]?.photo,
        ...proposed,
      });
    }

  const outfitMap = new Map(outfits.map((x) => [x.id, x]));
  for (const cut of fits.filter((f) => f.ensemble)) {
    const row = outfitMap.get(cut.ensemble);
    if (!row?.fitted.includes(cut.id) || !row.profiles.some((p) => cut.profiles.includes(p)))
      warnings.push("Check the ensemble and profiles on " + cut.id);
  }
  for (const [id, guide] of fields(plan.startingFits)) {
    if (!fits.some((f) => f.id === id && f.looks.some((l) => l.recipe === guide.recipe)))
      warnings.push("Missing starting fit " + guide.recipe);
  }
  for (const key of assignments.keys())
    if (!outfitMap.has(key)) warnings.push("Retired or missing outfit " + key);
  for (const p of notables)
    if (p.ensemble && !outfits.some((o) => o.pins.some((n) => n.id === p.id)))
      warnings.push("Unresolved named look " + p.id);
  for (const [id, p] of fields(profiles))
    for (const key of p.preferredEnsembles ?? []) {
      if (outfitMap.get(key)?.archetype !== p.archetype)
        warnings.push("Unresolved profile preference " + id + " / " + key);
    }

  const references = studies.map(({ id, recipe }) => ({
    id,
    name: words(id),
    gender: recipe.gender,
    photo: "study-" + id,
    recipe,
    group: plan.families.find((g) => g.studies.includes(id.replace(/^wy_/, "")))?.id,
    cloth: unique(Object.values(recipe.garmentTextures ?? {})),
    gear: unique(Object.values(recipe.wardrobe ?? {})),
  }));

  function asset(item, type) {
    const isCloth = type === "cloth";
    const used = outfits.filter((o) => o[type].includes(item.id)).map((o) => o.id);
    const related = references.filter((r) => r[type].includes(item.id)).map((r) => r.id);
    const omitted = isCloth
      ? outfits.filter((o) => o.omitted.some((c) => c.texture === item.id)).map((o) => o.id)
      : [];
    const sample = picks.find((p) =>
      Object.values(p.recipe[isCloth ? "garmentTextures" : "wardrobe"] ?? {}).includes(item.id)
    );
    const held =
      !used.length &&
      omitted.length &&
      outfits.some((o) => o.omitted.some((c) => c.texture === item.id && c.style === "poncho"));
    const status = used.length
      ? "Sampled"
      : held
        ? "Held back"
        : omitted.length
          ? "Not sampled"
          : "Outside ensembles";
    return {
      id: item.id,
      name: words(item.id),
      label: item.label,
      tags: item.tags,
      slot: item.slot,
      kind: item.garment ?? item.slot,
      file: item.file,
      tintable: !!item.tintable,
      tint: item.defaultTint,
      status,
      used,
      related,
      omitted,
      source: sample?.ensemble,
      sample: sample && sampleKey(sample),
      photo: (isCloth ? "cloth-" : "piece-") + item.id,
    };
  }
  const cloth = textures.map((t) => asset(t, "cloth"));
  const gear = pieces.map((t) => asset(t, "gear"));
  for (const item of [...outfits, ...references])
    for (const [list, base] of [
      ["cloth", cloth],
      ["gear", gear],
    ]) {
      for (const id of item[list])
        if (!base.some((a) => a.id === id)) warnings.push(item.id + " references unknown " + id);
    }
  const profilesById = fields(profiles).map(([id, p]) => ({
    id,
    name: p.label,
    archetype: p.archetype,
    genders: p.genders,
    tags: p.matchTags,
    wealths: p.wealths,
    outfits: outfits.filter((o) => o.profiles.includes(id)).map((o) => o.id),
    fits: fits.filter((f) => f.profiles.includes(id) && p.genders.includes(f.gender)).map((f) => f.id),
    // These are scores' inputs, not a deterministic assignment of a job to an outfit.
    roles: fields(roles).flatMap(([role, r]) => {
      if (r.lookProfiles?.length) return r.lookProfiles.includes(id) ? [{ role, explicit: true }] : [];
      const shared = (r.wardrobeTags ?? []).filter((tag) => p.matchTags?.includes(tag));
      return shared.length ? [{ role, shared }] : [];
    }),
  }));
  return {
    warnings,
    outfits,
    cuts: [...cuts.values()],
    cloth,
    gear,
    fits,
    townFacePools: source.townFacePools,
    bodies: bodyCards(source, warnings),
    notables: frames.flatMap(signatures).map((fit) => {
      const spec = notables.find((n) => n.id === fit.id);
      return { ...fit, name: spec.givenName + " " + spec.surname, kind: spec.role, label: spec.summary };
    }),
    eyeColours: source.eyeColours,
    faces: frames.flatMap(portraits).map((face) => {
      const study = source.shapes?.[face.id];
      return {
        ...face,
        study,
        baseFace: study?.character.first ?? face.name,
        skinTone: study?.outfit.params["style.skinTone"],
        townPool: source.townFacePools.find((pool) => pool.faces.includes(face.id))?.id,
      };
    }),
    profiles: profilesById,
    studies: references,
    plan,
    archetypes: archetypes.map((a) => ({
      id: a.id,
      name: a.label,
      colorways: a.colorways,
      pools: a.wardrobePools,
    })),
    roles: fields(roles).map(([id, r]) => ({
      id,
      name: r.name,
      tags: r.wardrobeTags,
      profiles: r.lookProfiles,
    })),
    sampleCount: records.reduce((n, r) => n + r.recipes.length, 0),
  };
}

const escapeCell = (value) => '"' + String(value ?? "").replaceAll('"', '""') + '"';
export function csv(rows) {
  return rows.map((row) => row.map(escapeCell).join(",")).join("\r\n") + "\r\n";
}
export function sheets(model) {
  return {
    Outfits: [
      [
        "Outfit",
        "Archetype",
        "Label",
        "Family",
        "Pass",
        "Starting cut",
        "Fitted cuts",
        "Preserve",
        "Profiles",
        "Named looks",
        "Cut count",
        "Garment textures",
        "Wearables",
        "Colourways",
        "Unsampled textures",
      ],
      ...model.outfits.map((o) => [
        o.id,
        o.archetype,
        o.label,
        o.group,
        o.pass,
        o.base,
        o.fitted.join(" | "),
        o.brief,
        o.profiles.join(" | "),
        o.pins.map((n) => n.name).join(" | "),
        o.cuts.length,
        o.cloth.join(" | "),
        o.gear.join(" | "),
        o.colors.map((c) => c.id).join(" | "),
        o.omitted.map((t) => t.texture).join(" | "),
      ]),
    ],
    Cuts: [
      ["Gender", ...measurements, "Outfits"],
      ...model.cuts.map((c) => [
        c.gender,
        ...measurements.map((m) => c.dimensions[m]),
        c.examples.map((e) => e.outfit).join(" | "),
      ]),
    ],
    Pieces: [
      ["ID", "Kind", "Slot", "Label", "Dyeable", "Status", "Used by", "Held or unsampled", "Studies", "File"],
      ...[...model.cloth, ...model.gear].map((t) => [
        t.id,
        t.kind,
        t.slot,
        t.label,
        t.tintable,
        t.status,
        t.used.join(" | "),
        t.omitted.join(" | "),
        t.related.join(" | "),
        t.file,
      ]),
    ],
  };
}
