// Bedded rock (#11288): a canyon's walls coloured by the beds the canyon cut through.
//
// The walls draw one calm map (bedded-rock.png) blended with the ground beside them as terrain layers. This shader takes
// the share of bedded rock at a point from the blended alpha (the bedded map's alpha is 0, every other ground map's 1)
// and colours that share by the bed at the point's height: beds are laid by the world's height, not the wall's, so both
// walls of a canyon and its neighbours show the same beds at the same heights. The world origin never moves vertically,
// so the scene's height is the world's.
//
// The beds: the height is cut into formations a period tall, each holding a few beds whose thicknesses, hardness and
// colour come from a hash of the formation and the bed (CanyonStrata in C# lays the same beds). A bed's colour is one of
// the palette's eight (product_map_a, a row of eight texels); hard beds stand a little lighter, soft ones a little darker
// and redder, and a thin dark parting marks each bed's foot. Inside a bed faint laminations run every few metres, fading
// out as they shrink toward a pixel. Level ground on the rock (a ledge, a talus top) shows the beds' fallen dust, not the
// bands: one dusty colour.
//
// The map gives the detail: its value against its mean (parameters[2].xyz, linear) scales the bed's colour. Over it, in the
// world's space as the cave rock's shader does (cave-rock-detail.wgsl): a broad mottle, dark desert-varnish streaks running
// down steep faces, and a grain that bends the light a little, so a face reads as rock rather than a painted plane. Each
// fades out before it shrinks to a pixel. Up close a finer grit and grain take over, with the bed's thin laminae
// a hand apart (#11389), so a face at arm's length shows its stone rather than a smooth smear. (The frame origin moves the pattern when the world rebases, as it moves the caves'.)
//
// material.parameters[0]: x the formation's height (metres), y beds in a formation (1 to 8), z the strata's salt, w how
//   strongly the beds colour the rock (0 the map's own colour, 1 the beds').
// material.parameters[1]: x lamination spacing (metres), y lamination strength, z level ground from this normal y up,
//   w the rock's row in the palette (0 sandstone, 1 limestone).
// material.parameters[2]: xyz the map's mean colour (linear), w the parting's darkness.
// material.parameters[3]: xyz the dust colour (linear) level ground shows, w the grain's strength (0 none).
// product_map_a: the palette, a row of eight texels per rock (bedded-rock-palette.png).

#import rusty::types::Surface
#import rusty::material::{material, product_map_a, product_sampler_a}
#import rusty::shade::standard_shade

const MAX_BEDS: i32 = 8;
const PALETTE: f32 = 8.0;
const PALETTE_ROWS: f32 = 2.0;
// How far hard beds stand lighter and soft beds darker, in value.
const HARD_SOFT_APART: f32 = 0.08;

fn hash3(c: vec3<i32>) -> f32 {
    var h = bitcast<u32>(c.x) * 374761393u + bitcast<u32>(c.y) * 668265263u + bitcast<u32>(c.z) * 2246822519u;
    h = (h ^ (h >> 13u)) * 1274126177u;
    h = h ^ (h >> 16u);
    return f32(h & 0xffffu) / 65535.0;
}

// A bed's raw thickness: thin beds are common, thick ones rare (CanyonStrata.Raw).
fn raw(formation: i32, bed: i32, salt: i32) -> f32 {
    let h = hash3(vec3<i32>(formation, bed, salt));
    return 0.25 + 1.75 * h * h;
}

struct Bed {
    index: i32,
    bottom: f32,
    top: f32,
    hard: f32,
    colour: f32,
}

// The bed holding a height.
fn bed_at(y: f32, period: f32, count: i32, salt: i32) -> Bed {
    let formation = i32(floor(y / period));
    var total = 0.0;
    for (var i = 0; i < MAX_BEDS; i++) {
        if (i < count) { total += raw(formation, i, salt); }
    }
    let base = f32(formation) * period;
    var bottom = base;
    var found = Bed(count - 1, base, base + period, 0.0, 0.0);
    for (var i = 0; i < MAX_BEDS; i++) {
        if (i >= count) { break; }
        let top = bottom + period * raw(formation, i, salt) / total;
        if (y < top || i == count - 1) {
            found = Bed(i, bottom, top, step(0.45, hash3(vec3<i32>(formation, i, salt + 1))), hash3(vec3<i32>(formation, i, salt + 2)));
            break;
        }
        bottom = top;
    }
    return found;
}

fn value_noise(p: vec3<f32>) -> f32 {
    let i = vec3<i32>(floor(p));
    let f = fract(p);
    let u = f * f * (3.0 - 2.0 * f);
    let a = mix(hash3(i), hash3(i + vec3<i32>(1, 0, 0)), u.x);
    let b = mix(hash3(i + vec3<i32>(0, 1, 0)), hash3(i + vec3<i32>(1, 1, 0)), u.x);
    let c = mix(hash3(i + vec3<i32>(0, 0, 1)), hash3(i + vec3<i32>(1, 0, 1)), u.x);
    let d = mix(hash3(i + vec3<i32>(0, 1, 1)), hash3(i + vec3<i32>(1, 1, 1)), u.x);
    return mix(mix(a, b, u.y), mix(c, d, u.y), u.z);
}

// The mottle: cycles per metre of its broad and its fine part, and how far each moves the value.
const MOTTLE_BROAD: f32 = 0.08;
const MOTTLE_FINE: f32 = 0.4;
const MOTTLE_BROAD_AMOUNT: f32 = 0.14;
const MOTTLE_FINE_AMOUNT: f32 = 0.07;
// Varnish streaks: cycles per metre across a face and down it, where the noise starts and ends them, how dark at most.
const STREAK_ACROSS: f32 = 0.35;
const STREAK_DOWN: f32 = 0.035;
const STREAK_FROM: f32 = 0.6;
const STREAK_FULL: f32 = 0.82;
const STREAK_DARK: f32 = 0.3;
// The close detail (#11389): what a face shows at arm's length, where the broad parts are flat over the frame. A gritty
// mottle in two octaves (cycles per metre, how far each moves the value), and a fine grain that bends the light: cycles per
// metre of the base grain's pattern, and its share of the grain's strength.
const CLOSE_MOTTLE: f32 = 2.6;
const CLOSE_GRIT: f32 = 7.5;
const CLOSE_MOTTLE_AMOUNT: f32 = 0.16;
const CLOSE_GRIT_AMOUNT: f32 = 0.12;
// Fine laminae: the bed's own thin layers up close, this far apart on average (metres), each lighter or darker by up to
// this much; a thin dark parting under some of them (this share), at most this dark. Their thicknesses vary up and down
// the bed by up to this share of the spacing (the warp stays under one, so the layers keep their order), and they wander
// along the face by this share.
const LAMINA_SPACING: f32 = 0.14;
const LAMINA_AMOUNT: f32 = 0.1;
const LAMINA_PARTED: f32 = 0.45;
const LAMINA_PARTING: f32 = 0.14;
const LAMINA_THICKNESS: f32 = 0.9;
const LAMINA_WANDER: f32 = 0.35;
const CLOSE_GRAIN_SCALE: f32 = 4.0;
const CLOSE_GRAIN_SHARE: f32 = 0.9;
// The grain: cycles per metre along the beds and up them (the rock weathers into low horizontal ribs along its laminae),
// and the step its slope is read over (a share of its wavelength).
const GRAIN_ACROSS: f32 = 0.22;
const GRAIN_UP: f32 = 1.1;
const GRAIN_FREQUENCY: f32 = 1.1;
const GRAIN_STEP: f32 = 0.15;

// The surface bent along the grain's slope (its gradient, less the part along the normal), as the cave rock's grain.
fn grained(n: vec3<f32>, p: vec3<f32>, strength: f32) -> vec3<f32> {
    let q = p * vec3<f32>(GRAIN_ACROSS, GRAIN_UP, GRAIN_ACROSS);
    let e = GRAIN_STEP;
    let g = vec3<f32>(
        value_noise(q + vec3<f32>(e, 0.0, 0.0)) - value_noise(q - vec3<f32>(e, 0.0, 0.0)),
        value_noise(q + vec3<f32>(0.0, e, 0.0)) - value_noise(q - vec3<f32>(0.0, e, 0.0)),
        value_noise(q + vec3<f32>(0.0, 0.0, e)) - value_noise(q - vec3<f32>(0.0, 0.0, e))) / (2.0 * e);
    let along = g - n * dot(g, n);
    return normalize(n - along * strength);
}

fn luminance(c: vec3<f32>) -> f32 {
    return dot(c, vec3<f32>(0.2126, 0.7152, 0.0722));
}

fn shade(surface: Surface) -> vec4<f32> {
    let beds = material.parameters[0];
    let look = material.parameters[1];
    let mean = material.parameters[2];
    let dust = material.parameters[3];
    var s = surface;
    let rock = clamp(1.0 - surface.base.a, 0.0, 1.0) * beds.w;
    if (rock <= 0.0) {
        s.base = vec4<f32>(surface.base.rgb, 1.0);
        return standard_shade(s);
    }

    let y = surface.world_position.y;
    let bed = bed_at(y, beds.x, i32(beds.y), i32(beds.z));
    let column = floor(bed.colour * PALETTE);
    var colour = textureSampleLevel(product_map_a, product_sampler_a, vec2<f32>((column + 0.5) / PALETTE, (look.w + 0.5) / PALETTE_ROWS), 0.0).rgb;
    // Hard beds stand lighter, soft ones darker and a little redder.
    let apart = HARD_SOFT_APART;
    colour *= mix(vec3<f32>(1.0 - apart, 1.0 - apart * 1.25, 1.0 - apart * 1.4), vec3<f32>(1.0 + apart), bed.hard);

    // Laminations: faint lines every few metres inside the bed, gone before they shrink to a pixel.
    let spacing = look.x;
    let fade = clamp(1.0 - fwidth(y) * 3.0 / spacing, 0.0, 1.0);
    let lamination = abs(fract((y - bed.bottom) / spacing) - 0.5) * 2.0;
    colour *= 1.0 - look.y * fade * smoothstep(0.85, 1.0, lamination) * (0.5 + 0.5 * hash3(vec3<i32>(bed.index, i32(floor((y - bed.bottom) / spacing)), 7)));

    // The parting at the bed's foot: a thin dark line, softened with distance.
    let parting = clamp(1.0 - (y - bed.bottom) / max(0.6, fwidth(y) * 1.5), 0.0, 1.0);
    colour *= 1.0 - mean.w * parting;

    // The map's own detail: its value against its mean.
    let detail = luminance(surface.base.rgb) / max(luminance(mean.xyz), 1e-4);
    colour *= detail;

    // The mottle and the streaks, in the world's space, gone before they shrink to a pixel.
    let p = surface.world_position;
    let size = length(fwidth(p));
    let broad = clamp(1.0 - size * MOTTLE_BROAD * 2.0, 0.0, 1.0);
    let fine = clamp(1.0 - size * MOTTLE_FINE * 2.0, 0.0, 1.0);
    colour *= 1.0 + MOTTLE_BROAD_AMOUNT * broad * (value_noise(p * MOTTLE_BROAD + vec3<f32>(31.0, 7.0, 3.0)) * 2.0 - 1.0)
        + MOTTLE_FINE_AMOUNT * fine * (value_noise(p * MOTTLE_FINE) * 2.0 - 1.0);
    // Up close, grit: the stone's grains and pits, gone before they shrink to a pixel.
    let close_mottle = clamp(1.0 - size * CLOSE_MOTTLE * 2.0, 0.0, 1.0);
    let close_grit = clamp(1.0 - size * CLOSE_GRIT * 2.0, 0.0, 1.0);
    colour *= 1.0 + CLOSE_MOTTLE_AMOUNT * close_mottle * (value_noise(p * CLOSE_MOTTLE + vec3<f32>(5.0, 17.0, 11.0)) * 2.0 - 1.0)
        + CLOSE_GRIT_AMOUNT * close_grit * (value_noise(p * CLOSE_GRIT + vec3<f32>(13.0, 3.0, 29.0)) * 2.0 - 1.0);
    // Up close, the bed's thin laminae: bands about a hand apart and of uneven thickness, each its own shade, wandering a
    // little along the face, a thin parting under some; gone before they shrink to a pixel, and not on level rock (its dust
    // covers them).
    let lamina_fade = clamp(1.0 - fwidth(y) * 4.0 / LAMINA_SPACING, 0.0, 1.0) * (1.0 - smoothstep(look.z - 0.2, look.z, surface.normal.y));
    if (lamina_fade > 0.0) {
        let wander = (value_noise(vec3<f32>(p.x, 0.0, p.z) * 0.7) * 2.0 - 1.0) * LAMINA_WANDER;
        let u = (y - bed.bottom) / LAMINA_SPACING;
        let lamina_at = u + LAMINA_THICKNESS * value_noise(vec3<f32>(u * 0.5, f32(bed.index) * 7.0, 3.0)) + wander;
        let lamina = i32(floor(lamina_at));
        let shade_of = hash3(vec3<i32>(bed.index, lamina, 23)) * 2.0 - 1.0;
        let parted = hash3(vec3<i32>(bed.index, lamina, 29));
        let parting = LAMINA_PARTING * step(1.0 - LAMINA_PARTED, parted) * parted * smoothstep(0.82, 0.97, fract(lamina_at));
        colour *= 1.0 + lamina_fade * (LAMINA_AMOUNT * shade_of - parting);
    }
    let steep = 1.0 - smoothstep(0.35, 0.7, abs(surface.normal.y));
    let streak = smoothstep(STREAK_FROM, STREAK_FULL, value_noise(vec3<f32>(p.x * STREAK_ACROSS, p.y * STREAK_DOWN, p.z * STREAK_ACROSS)));
    colour *= 1.0 - STREAK_DARK * streak * steep * clamp(1.0 - size * STREAK_ACROSS * 2.0, 0.0, 1.0);

    // Level ground on the rock shows the beds' dust, not their bands.
    let level = smoothstep(look.z, min(look.z + 0.15, 1.0), surface.normal.y);
    colour = mix(colour, dust.xyz * detail, level);

    s.base = vec4<f32>(mix(surface.base.rgb, colour, rock), 1.0);
    let grain = dust.w * rock * clamp(1.0 - size * GRAIN_FREQUENCY * 2.0, 0.0, 1.0);
    if (grain > 0.0) { s.normal = grained(surface.normal, p, grain); }
    // And the same grain, finer, at arm's length: the face's small ribs and pits catch the light.
    let close_grain = dust.w * CLOSE_GRAIN_SHARE * rock * clamp(1.0 - size * GRAIN_UP * CLOSE_GRAIN_SCALE * 2.0, 0.0, 1.0);
    if (close_grain > 0.0) { s.normal = grained(s.normal, p * CLOSE_GRAIN_SCALE + vec3<f32>(19.0, 0.0, 23.0), close_grain); }
    return standard_shade(s);
}
