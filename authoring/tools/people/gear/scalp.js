// The original Firmer skin includes the dark colour under the old haircut.
// On heads with hair loss, paint the exposed crown with the same skin brush.
// Each runtime head has its own UV layout. Paint in that layout so the lower
// face, eyes, neck and all the speaking shapes stay exactly as authored.
import { readFigure, paintFigure, readPaintSettings } from "@studio/paint/index";
import { rimOf, behindRim } from "@studio/paint/hairline";
import { decodePng, encodePng } from "@studio/skin/png";
import { ease } from "@studio/kernel/skull";

export async function scalpPaint(source, fitted, skull, facial, outfit) {
  const { doc } = source;
  const cap = doc.meshes[doc.nodes.find((n) => n.name === "hair.scalp").mesh].primitives[0];
  const distance = behindRim(rimOf(source.read(cap.attributes.POSITION), source.read(cap.indices)));
  const part = fitted.doc.meshes.find((m) => m.name === "face").primitives[0];
  const texture = fitted.doc.materials[part.material].pbrMetallicRoughness.baseColorTexture.index;
  const image = fitted.doc.images[fitted.doc.textures[texture].source];
  const atlas = decodePng(fitted.chunk(image.bufferView));
  const tone = outfit.params["style.skinTone"];
  const skin = {
    id: "skin",
    kind: "skin",
    positions: fitted.read(part.attributes.POSITION),
    uv: fitted.read(part.attributes.TEXCOORD_0),
    index: fitted.read(part.indices),
    color: [1, 3, 5].map((i) => parseInt(tone.slice(i, i + 2), 16) / 255),
  };
  const { eyeY, high, size } = skull;
  const eye = doc.nodes.find((n) => n.name === "Character").extras.eyeAnchorRest;
  const frame = {
    eyeL: [0.032 * size, eyeY, eye[2]],
    eyeR: [-0.032 * size, eyeY, eye[2]],
    eyeRadius: 0.0127 * size,
    crownY: eyeY + high,
    groundY: 0,
    heightM: eyeY + high,
    limbs: [],
    masculine: 1,
    haired: false,
    hair: facial.tint,
    mouthY: facial.mouthY,
    upperLipY: facial.upperLipY,
    lowerLipY: facial.mouthY - 0.004 * size,
    noseTipY: facial.mouthY + 0.035 * size,
    chinY: facial.chinY,
  };
  const figure = await readFigure({ surfaces: [skin], frame });
  const settings = readPaintSettings(outfit.paint);
  settings.dials.crop = 0;
  const edge = 512;
  const painted = await paintFigure(figure, settings, { skinSize: edge, sliceMs: 5000 });
  const map = figure.maps.get(skin.id);
  const { rgba } = painted.surfaces[0];
  const step = atlas.width / edge;
  const mask = new Float32Array(edge * edge);
  for (let i = 0; i < map.count; i++) {
    const at = map.at[i],
      p = map.pos.subarray(i * 3, i * 3 + 3);
    if (p[1] < eyeY - 0.035) continue;
    const mix = ease(-0.023, -0.009, distance(p)) * ease(eyeY - 0.03, eyeY + 0.015, p[1]);
    if (mix > 0) mask[at] = mix;
  }
  for (let at = 0; at < mask.length; at++) {
    if (!mask[at]) continue;
    const x = (at % edge) * step,
      y = Math.floor(at / edge) * step;
    for (let v = 0; v < step; v++)
      for (let u = 0; u < step; u++) {
        const j = ((y + v) * atlas.width + x + u) * atlas.channels;
        for (let c = 0; c < 3; c++)
          atlas.data[j + c] = Math.round(atlas.data[j + c] * (1 - mask[at]) + rgba[at * 4 + c] * mask[at]);
      }
  }
  return encodePng(atlas);
}
