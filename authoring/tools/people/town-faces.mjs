import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";

// Bounds on Studio edits relative to the chosen head, not absolute dimensions.
// Use the preset's vault. Hair, hairline and brows can change its apparent height.
export const townLimits = {
  skullWidth: 0, skullHeight: 0, skullBack: 0, forehead: 0,
  earHeight: 2, earSize: 5, earFlare: 4,
  socketSpacing: 2.2, socketHeight: 1.6, socketDepth: 1.8, socketWidth: 1.4,
  eyeTilt: 4, eyeSize: 5, lidOpening: 0.75, browHeight: 2.4, browDepth: 1.8,
  bridge: 1.8, noseWidth: 1.8, noseLength: 1.5, noseTip: 1.4, tipAngle: 4,
  mouthWidth: 3, mouthHeight: 1.5, muzzle: 1.3, upperLip: 16, lowerLip: 17,
  cheekWidth: 2.8, cheekHeight: 2.6, cheekDepth: 2, jawWidth: 2.2,
  chinDepth: 1.2, chinLength: 1.2,
  malar: 4, buccal: 5, jowl: 4, temple: 1, underEye: 1, browPad: 1,
  drape: 1, masseter: 3, submental: 4, neckPad: 0,
};

// A long bridge, projecting tip and downward angle compound in profile.
// Constrain them together without flattening the authored ratios.
const groups = [
  ["bridge", "noseLength", "noseTip", "tipAngle"],
  ["jawWidth", "chinLength", "chinDepth", "masseter"],
  ["cheekWidth", "cheekHeight", "cheekDepth"],
  ["socketDepth", "browDepth", "browPad"],
];

export function townShape(input) {
  const result = {};
  for (const [key, limit] of Object.entries(townLimits)) {
    const low = key === "drape" ? 0 : -limit;
    result[key] = Math.max(low, Math.min(limit, input[key] ?? 0)) || 0;
  }
  for (const keys of groups) {
    const length = Math.hypot(...keys.map((k) => result[k] / townLimits[k]));
    if (length > 1.25) {
      for (const key of keys) {
        // Round toward zero so applying the policy twice is stable.
        result[key] = Math.trunc(result[key] * (1.25 / length) * 100) / 100 || 0;
      }
    }
  }
  return result;
}

// Only adapt the copy being prepared for the town pool. A named character's
// original file can still be loaded in Studio with its full range of edits.
if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const character = JSON.parse(readFileSync(process.argv[2]));
  character.recipe = townShape(character.recipe);
  process.stdout.write(JSON.stringify(character, null, 2) + "\n");
}
