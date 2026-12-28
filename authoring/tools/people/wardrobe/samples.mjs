// Choose legible examples from actual game recipes. One per outfit and cut, then
// enough extra samples to show every finish that can occur on those outfits.
import { writeFileSync, mkdirSync } from "node:fs";
import { join } from "node:path";
import { execFileSync } from "node:child_process";

export const measurements = [
  "top",
  "neckline",
  "sleeveLength",
  "hemLength",
  "bottom",
  "cloak",
  "belt",
  "fit",
  "fullness",
];
export const shape = (recipe) => [recipe.gender, ...measurements.map((k) => recipe.params["outfit." + k])];
export const sampleKey = (item) => [item.archetype, item.ensemble, item.recipe.seed].join("__");

function score(recipe, ensemble) {
  // Lead with the named layer. Keep a distinctive hat or tool visible if possible.
  let points = 0;
  for (const slot of ["top", "bottom", "cloak"]) {
    const choices = ensemble[slot] ?? [];
    const index = choices.findIndex(
      (c) => c.style === recipe.params["outfit." + slot] && c.texture === recipe.garmentTextures?.[slot]
    );
    if (index >= 0) points += (slot === "cloak" ? 6 : 2) / (index + 1);
  }
  for (const [slot, choices] of Object.entries(ensemble.wardrobe ?? {})) {
    const id = recipe.wardrobe[slot];
    if (id) points += choices[0]?.id === id ? 1 : 0.25;
  }
  return points;
}

export function selectSamples(records, archetypes) {
  const picks = [],
    candidates = [],
    seen = new Set();
  const materials = (row) => Object.values(row.recipe.garmentTextures ?? {});
  const pick = (row) => {
    picks.push(row);
    materials(row).forEach((id) => seen.add(id));
  };
  for (const { archetype, ensemble, recipes } of records) {
    const definition = archetypes.find((a) => a.id === archetype)?.ensembles.find((e) => e.id === ensemble);
    if (!definition) continue;
    const rows = recipes.map((recipe) => ({ archetype, ensemble, recipe, score: score(recipe, definition) }));
    rows.sort((a, b) => b.score - a.score);
    const used = new Set();
    for (const row of rows) {
      const id = JSON.stringify(shape(row.recipe));
      if (!used.has(id)) {
        row.primary = !used.size;
        pick(row);
        used.add(id);
      } else candidates.push(row);
    }
  }
  // Prefer samples which cover multiple missing fabrics.
  for (const needed of [3, 2, 1]) {
    for (const row of candidates) {
      if (materials(row).filter((id) => !seen.has(id)).length >= needed) {
        row.extra = true;
        pick(row);
      }
    }
  }
  return picks.sort((a, b) => Number(!a.primary) - Number(!b.primary));
}

// These wraps are still in the texture library, but no sampled resident wears
// them. Dress an authoring mannequin using each texture's own shell. Never
// include these examples in counts of selectable cuts or in resident recipes.
export function displayWraps(textures, picks) {
  const seen = new Set(picks.flatMap((p) => Object.values(p.recipe.garmentTextures ?? {})));
  const stand = picks.find((p) => p.recipe.params["outfit.cloak"] === "long");
  if (!stand) return [];
  return textures
    .filter((t) => !seen.has(t.id) && t.shell?.startsWith("cloak:"))
    .map((t) => {
      const recipe = structuredClone(stand.recipe);
      const style = t.shell.slice("cloak:".length);
      recipe.params["outfit.cloak"] = style;
      recipe.garmentTextures.cloak = t.id;
      if (style === "poncho") recipe.garmentTextures.poncho = t.id;
      recipe.garmentTints ??= {};
      if (t.tintable) recipe.garmentTints.cloak = t.defaultTint ?? "#837a6d";
      else delete recipe.garmentTints.cloak;
      return { id: "wrap-" + t.id, texture: t.id, recipe };
    });
}

export function exportSamples(picks, studies, cli, pack, folder) {
  mkdirSync(folder, { recursive: true });
  for (const item of [...picks, ...studies]) {
    const name = item.id ?? sampleKey(item);
    const prefix = join(folder, name);
    const json = JSON.stringify(item.recipe);
    writeFileSync(prefix + ".json", json);
    const output = execFileSync(
      cli,
      [
        "export",
        join(pack, "base"),
        prefix + ".json",
        prefix + ".glb",
        "--overlay",
        join(pack, "overlay"),
        "--clip-pack",
        join(pack, "townsfolk.clips.glb"),
        "--lod",
        "medium",
      ],
      { encoding: "utf8" }
    );
    writeFileSync(prefix + ".log", output);
    console.log("Assembled", name);
  }
}
