/**
 * The relief view's grounds (#11263). An influences export's rule-off elevation (`RULE.off.elevation.f32`) is not a
 * height: it is how far the continent's broad ground moves with the rule switched off (the variant's broad elevation
 * minus the game's, InfluenceExport.cs). The export keeps no absolute broad elevation, so the switched-off ground is
 * the game's ground at the same pixels moved by that difference: both sides then share the same fine detail and differ
 * by exactly the rule's change.
 */

/** The ground with a rule switched off: the game's ground plus the rule's off difference, pixel by pixel. */
export function switchedOff(ground: Float32Array, offDifference: Float32Array): Float32Array {
  if (ground.length !== offDifference.length) throw new Error(`The rule's off difference has ${offDifference.length} pixels, the ground ${ground.length}.`);
  const off = new Float32Array(ground.length);
  for (let i = 0; i < ground.length; i++) off[i] = ground[i] + offDifference[i];
  return off;
}

/** What a rule does to the ground (on − off): the off difference negated. */
export function ruleEffect(offDifference: Float32Array): Float32Array {
  const effect = new Float32Array(offDifference.length);
  for (let i = 0; i < offDifference.length; i++) effect[i] = 0 - offDifference[i];
  return effect;
}

/** A walked relief tile's off-map marker (golden-seed ReliefExport.OffMap). */
export const RELIEF_OFF_MAP = -32768;

/**
 * A walked relief tile (#11264) as heights: the exporter stores side² int16 metres, each row as differences to the sample
 * west of it (the first as is), wrapping in int16. Off-map samples keep the marker.
 */
export function decodeReliefTile(buffer: ArrayBuffer, side: number): Float32Array {
  const deltas = new Int16Array(buffer);
  if (deltas.length !== side * side) throw new Error(`A relief tile has ${deltas.length} samples, not ${side}².`);
  const heights = new Float32Array(deltas.length);
  const running = new Int16Array(1);
  for (let row = 0; row < side; row++) {
    running[0] = 0;
    for (let column = 0; column < side; column++) {
      const at = row * side + column;
      running[0] += deltas[at];
      heights[at] = running[0];
    }
  }
  return heights;
}
