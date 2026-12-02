// Cave streams (#11277): shallow water running over a cave's floors, drawn as a glossy blended film with this stage. Underground the only light is the lantern's and the cave's own, so the water has to show its
// movement in what that light shows: strong ripples carried along by the current, so the lantern's highlight breaks and
// slides on them, and pale streaks of froth and silt drawn out along the current, which the light picks out as they run.
// Nothing here glows: the streaks are pale stuff in the water, lit like the rest.
//
// The mesh uv carries the current in metres a second (CaveStreams); the vertex alpha fades the sheet at the stream's edges.
// product_map_b: the water's ripple normal map (CaveStreams binds the near water's).
// material.parameters[0]: x a study's view (0 the look), y the ripples' strength (times RIPPLE_STRENGTH and FINE_STRENGTH),
//   z the streaks' strength, w where the streaks begin (of the noise's range; STREAK_FROM by default).
#import rusty::types::Surface
#import rusty::view::frame
#import rusty::material::{material, product_map_b, product_sampler_b}
#import rusty::shade::standard_shade

// Ripples: the map's repeat in metres, how strongly it tilts the surface, and a finer, stiller second scale.
const RIPPLE_METRES: f32 = 1.6;
const RIPPLE_STRENGTH: f32 = 0.9;
const FINE_METRES: f32 = 0.55;
const FINE_STRENGTH: f32 = 0.45;
// The two crossfaded advections each run this long before they reset (seconds): long enough to read as flow, short
// enough that a bend in the current does not stretch the pattern.
const FLOW_CYCLE_SECONDS: f32 = 3.0;
// Streaks: how long and how narrow (metres) along and across the current, where they begin and are full (of a noise's
// range), their colour (linear) and how much they whiten and cover the water.
const STREAK_LENGTH: f32 = 1.2;
const STREAK_WIDTH: f32 = 0.09;
const STREAK_FROM: f32 = 0.58;
const STREAK_FULL: f32 = 0.8;
const STREAK_COLOUR: vec3<f32> = vec3<f32>(0.78, 0.8, 0.74);
const STREAK_STRENGTH: f32 = 0.7;
const STREAK_ROUGHNESS: f32 = 0.5;
// A current slower than this (m/s) is too slow to draw out streaks.
const STREAK_LEAST_CURRENT: f32 = 0.05;
// A lattice hash on integer cells (as kit-stone.wgsl's): exact however far the stream lies from the frame's origin, where a
// sine hash of a large argument loses its precision and goes flat.
fn hash2(c: vec2<i32>, salt: u32) -> f32 {
    var h = bitcast<u32>(c.x) * 374761393u + bitcast<u32>(c.y) * 668265263u + salt * 2246822519u;
    h = (h ^ (h >> 13u)) * 1274126177u;
    h = h ^ (h >> 16u);
    return f32(h & 0xffffu) / 65535.0;
}

fn noise(p: vec2<f32>) -> f32 {
    let i = vec2<i32>(floor(p));
    let f = fract(p);
    let u = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash2(i, 7u), hash2(i + vec2<i32>(1, 0), 7u), u.x),
        mix(hash2(i + vec2<i32>(0, 1), 7u), hash2(i + vec2<i32>(1, 1), 7u), u.x), u.y);
}

// --- Specular anti-aliasing (#11326; kept equal in ice.wgsl, cave-stream.wgsl and kit-stone.wgsl) ---
// A glossy surface whose normal turns quickly across a pixel (ripples, beads, texel facets, a thin formation's curve) puts
// its whole lantern highlight on single pixels, which flash on and off as the normal or the view moves; tone mapping
// compresses such a peak but cannot spread it. So the highlight's lobe is widened by how far the normal turns across this
// pixel, from its screen derivatives (Kaplanyan and Hoffman's geometric specular anti-aliasing, as Filament has it): the
// peak spreads over the pixels it would have touched, and a surface whose normal turns slowly keeps its gloss.
// How much of the normal's turn across a pixel counts as variance, and the most the lobe may widen (in alpha squared).
const SPECULAR_AA_VARIANCE: f32 = 0.25;
const SPECULAR_AA_MOST: f32 = 0.18;

// The roughness to shade with for this normal (the final shading normal) and this roughness. Call it in uniform control flow.
fn antialiased_roughness(normal: vec3<f32>, roughness: f32) -> f32 {
    let across = dpdx(normal);
    let down = dpdy(normal);
    let widen = min(2.0 * SPECULAR_AA_VARIANCE * (dot(across, across) + dot(down, down)), SPECULAR_AA_MOST);
    let alpha = roughness * roughness;
    return sqrt(sqrt(clamp(alpha * alpha + widen, 0.0, 1.0)));
}
// --- end of specular anti-aliasing ---

fn ripple(uv: vec2<f32>) -> vec2<f32> {
    return textureSample(product_map_b, product_sampler_b, uv).xy * 2.0 - 1.0;
}

// The two advections' phases now and their weights: each fades out before it resets.
struct Phases {
    a: f32,
    b: f32,
    weight: f32,
}

fn phases(time: f32, offset: f32) -> Phases {
    let a = fract(time / FLOW_CYCLE_SECONDS + offset);
    let b = fract(a + 0.5);
    return Phases(a, b, 1.0 - abs(2.0 * a - 1.0));
}

// Streaks at a point, in the current's own frame: long along it, narrow across it.
fn streaks(p: vec2<f32>, way: vec2<f32>) -> f32 {
    let across = vec2<f32>(-way.y, way.x);
    let q = vec2<f32>(dot(p, way) / STREAK_LENGTH, dot(p, across) / STREAK_WIDTH);
    return noise(q) * 0.7 + noise(q * vec2<f32>(2.3, 1.7) + vec2<f32>(5.0, 9.0)) * 0.3;
}

fn shade(surface: Surface) -> vec4<f32> {
    var s = surface;
    let current = surface.uv;
    let speed = length(current);
    let way = current / max(speed, 1e-4);
    let p = surface.world_position.xz;
    let time = frame.time.x;
    let offset = noise(p * 0.21);
    let ph = phases(time, offset);
    let travelled_a = current * ph.a * FLOW_CYCLE_SECONDS;
    let travelled_b = current * ph.b * FLOW_CYCLE_SECONDS;

    // Ripples carried along by the current.
    let broad = ripple((p - travelled_a) / RIPPLE_METRES) * ph.weight + ripple((p - travelled_b) / RIPPLE_METRES + 0.37) * (1.0 - ph.weight);
    let fine = ripple((p - travelled_a * 1.3) / FINE_METRES + 0.61) * ph.weight + ripple((p - travelled_b * 1.3) / FINE_METRES + 0.13) * (1.0 - ph.weight);
    let slope = (broad * RIPPLE_STRENGTH + fine * FINE_STRENGTH) * material.parameters[0].y;
    s.normal = normalize(normalize(surface.normal) + vec3<f32>(slope.x, 0.0, slope.y));

    // Streaks drawn out along the current, carried with it.
    let running = smoothstep(STREAK_LEAST_CURRENT, STREAK_LEAST_CURRENT * 4.0, speed);
    let streak_field = streaks(p - travelled_a, way) * ph.weight + streaks(p - travelled_b + vec2<f32>(3.1, 1.7), way) * (1.0 - ph.weight);
    let begin = material.parameters[0].w;
    let streak = smoothstep(begin, begin + (STREAK_FULL - STREAK_FROM), streak_field) * material.parameters[0].z * running;
    // A study's views (CaveStreams.Tune): the current, the streaks' field, the sheet's cover, the water stage alone.
    let view_mode = i32(material.parameters[0].x + 0.5);
    if view_mode == 1 { return vec4<f32>(speed, 0.0, 0.0, 1.0); }
    if view_mode == 2 { return vec4<f32>(vec3<f32>(streak_field), 1.0); }
    if view_mode == 3 { return vec4<f32>(vec3<f32>(surface.base.a), 1.0); }
    if view_mode == 4 { return standard_shade(surface); }
    let edge = surface.base.a;
    s.base = vec4<f32>(mix(s.base.rgb, STREAK_COLOUR * surface.tint.rgb, streak), max(s.base.a, streak * edge));
    s.roughness = antialiased_roughness(s.normal, mix(s.roughness, STREAK_ROUGHNESS, streak));
    return standard_shade(s);
}
