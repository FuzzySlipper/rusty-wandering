// Ice (#11276): one look for frozen water and for the ice glazing a cave's formations. It is clear and glossy and has
// depth: it reads by what it reflects (the lantern, a glow, the sky), and through it shows what it holds (bubbles,
// cracks, a darker deep). It never glows by itself.
//
// Sheet ice (no keyword): a frozen pool's or lake's flat surface, drawn as an Engine water surface (MaterialWater) held
// still - no ripples, no foam - so the Engine gives it the water's reflection of the scene, its view of the bed through
// it and its darkening with depth. This stage adds what is frozen in it, each drawn at its own depth under the surface
// along the view ray (parallax): flat cracks where the sheet split, white bubbles, and patches of frost or scratched
// snow-dust on top, which are rougher and paler.
//   material.parameters[0]: xy the world frame's origin, wrapped (IceLook.Follow), so what is frozen in the ice stays put
//     as the frame moves; z frost coverage (0 none, 1 frosted all over); w unused.
//   The mesh's normal may carry data (the near water's fetch and swell), so displace_normal stands it up or down.
//
// GLAZE: ice over a formation's stone. The stone shows through, coarser (its texture's own mip, product_map_a), colder
// and darker, under a smooth, glossy skin that runs thicker down the piece in streaks, where it whitens with bubbles.
//   material.parameters[0]: x the texture's texels across (its width), y the mip the stone under the ice is read from,
//     z how much of the stone shows at the thinnest glaze (0..1), w the glaze's streaks per metre around a piece.
//   product_map_a: the stone texture.

#import rusty::types::Surface
#import rusty::view::frame
#import rusty::shade::standard_shade
#ifdef GLAZE
#import rusty::material::{material, product_map_a, product_sampler_a}
#else
#import rusty::types::Vertex
#import rusty::material::material
#endif

// --- The family: what every ice holds (kept equal across the two stages) ---
// The ice's own colour where it is thick and clear, and its frost (linear).
const ICE_CLEAR: vec3<f32> = vec3<f32>(0.3, 0.48, 0.6);
const ICE_FROST: vec3<f32> = vec3<f32>(0.82, 0.88, 0.92);
// Glossy, and rougher where frosted.
const ICE_ROUGHNESS: f32 = 0.05;
const FROST_ROUGHNESS: f32 = 0.42;
// Bubbles: pale specks, a share of the cells holding one, their radius in metres.
const BUBBLE_COLOUR: vec3<f32> = vec3<f32>(0.9, 0.95, 1.0);
const BUBBLE_SHARE: f32 = 0.16;
const BUBBLE_RADIUS_LEAST: f32 = 0.006;
const BUBBLE_RADIUS_MOST: f32 = 0.02;
// How much a bubble whitens what shows there, and how opaque it makes it.
const BUBBLE_STRENGTH: f32 = 0.85;
// Ice bends light: a thing this far under the surface shows displaced as though it were this share as deep.
const REFRACTED_DEPTH: f32 = 0.76;
// Inclusions fade between these distances from the eye (metres), before they shrink below a pixel and shimmer.
const DETAIL_NEAR: f32 = 14.0;
const DETAIL_FAR: f32 = 40.0;
const LUMA: vec3<f32> = vec3<f32>(0.2126, 0.7152, 0.0722);

fn hash2(c: vec2<i32>, salt: u32) -> f32 {
    var h = bitcast<u32>(c.x) * 374761393u + bitcast<u32>(c.y) * 668265263u + salt * 2246822519u;
    h = (h ^ (h >> 13u)) * 1274126177u;
    h = h ^ (h >> 16u);
    return f32(h & 0xffffu) / 65535.0;
}

fn smooth_noise(p: vec2<f32>, salt: u32) -> f32 {
    let i = vec2<i32>(floor(p));
    let f = fract(p);
    let u = f * f * (3.0 - 2.0 * f);
    let a = mix(hash2(i, salt), hash2(i + vec2<i32>(1, 0), salt), u.x);
    let b = mix(hash2(i + vec2<i32>(0, 1), salt), hash2(i + vec2<i32>(1, 1), salt), u.x);
    return mix(a, b, u.y);
}

// Bubbles on one layer: cells `cell` metres across, each holding at most one, at a jittered place.
fn bubbles(p: vec2<f32>, cell: f32, salt: u32) -> f32 {
    let q = p / cell;
    let c = vec2<i32>(floor(q));
    var most = 0.0;
    for (var j = -1; j <= 1; j++) {
        for (var i = -1; i <= 1; i++) {
            let n = c + vec2<i32>(i, j);
            if hash2(n, salt) > BUBBLE_SHARE {
                continue;
            }
            let at = vec2<f32>(n) + vec2<f32>(hash2(n, salt + 1u), hash2(n, salt + 2u));
            let radius = mix(BUBBLE_RADIUS_LEAST, BUBBLE_RADIUS_MOST, hash2(n, salt + 3u)) / cell;
            let d = length(q - at);
            // A bright rim and a fainter middle, as a gas bubble in ice shows.
            let disc = 1.0 - smoothstep(radius * 0.7, radius, d);
            let rim = smoothstep(radius * 0.35, radius * 0.85, d);
            most = max(most, disc * mix(0.45, 1.0, rim));
        }
    }
    return most;
}
// --- end of the family ---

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

#ifndef GLAZE
// The sheet's cracks: the edges between flat plates of a Voronoi lattice `cell` metres across, `width` metres wide.
fn cracks(p: vec2<f32>, cell: f32, width: f32, salt: u32) -> f32 {
    let q = p / cell;
    let c = vec2<i32>(floor(q));
    var first = 1e9;
    var second = 1e9;
    var nearest = vec2<f32>(0.0);
    var other = vec2<f32>(0.0);
    for (var j = -1; j <= 1; j++) {
        for (var i = -1; i <= 1; i++) {
            let n = c + vec2<i32>(i, j);
            let at = vec2<f32>(n) + vec2<f32>(hash2(n, salt), hash2(n, salt + 1u));
            let d = dot(q - at, q - at);
            if d < first {
                second = first;
                other = nearest;
                first = d;
                nearest = at;
            } else if d < second {
                second = d;
                other = at;
            }
        }
    }
    // The distance to the bisector between the two nearest plate centres.
    let mid = (nearest + other) * 0.5;
    let across = normalize(other - nearest);
    let edge = abs(dot(q - mid, across)) * cell;
    return 1.0 - smoothstep(width * 0.4, width, edge);
}

// Where along the view a thing `depth` metres under the surface shows, given the view's slant (to the eye, unit).
fn under(p: vec2<f32>, view: vec3<f32>, depth: f32) -> vec2<f32> {
    return p - view.xz / max(view.y, 0.25) * depth * REFRACTED_DEPTH;
}

// The plates (cracks deep in the sheet), the fine cracks near its top, and three layers of bubbles.
const PLATE_METRES: f32 = 2.6;
const PLATE_DEPTH: f32 = 0.16;
const PLATE_CRACK_WIDTH: f32 = 0.014;
const FINE_METRES: f32 = 0.7;
const FINE_DEPTH: f32 = 0.035;
const FINE_CRACK_WIDTH: f32 = 0.01;
// Fine cracks spread only in patches: their mask's scale (metres) and threshold.
const FINE_PATCH_METRES: f32 = 3.1;
const FINE_PATCH_FROM: f32 = 0.55;
const BUBBLE_DEPTHS: vec3<f32> = vec3<f32>(0.03, 0.1, 0.24);
const BUBBLE_CELLS: vec3<f32> = vec3<f32>(0.09, 0.13, 0.2);
// How much a crack whitens what shows there, and how opaque it makes it.
const CRACK_STRENGTH: f32 = 0.8;
// A crack runs only part of a plate's edge and fades in and out along it: its run's scale (metres) and where it shows.
const CRACK_RUN_METRES: f32 = 0.9;
const CRACK_RUN_FROM: f32 = 0.3;
const CRACK_RUN_FULL: f32 = 0.7;
// Frost lies in patches this many metres across; its edge is soft over this share.
const FROST_METRES: f32 = 1.9;
const FROST_SOFT: f32 = 0.12;
// The surface's slow undulation (melted and refrozen): its scale in metres and its slope, so reflections waver a little.
const SWELL_METRES: f32 = 2.3;
const SWELL_SLOPE: f32 = 0.035;

fn displace(vertex: Vertex) -> vec3<f32> {
    return vertex.world_position;
}

// The sheet lies flat: up, or down for a surface's underside (the mesh normal's sign).
fn displace_normal(vertex: Vertex) -> vec3<f32> {
    return vec3<f32>(0.0, select(-1.0, 1.0, vertex.normal.y >= 0.0), 0.0);
}

fn shade(surface: Surface) -> vec4<f32> {
    var s = surface;
    let p = surface.world_position.xz + material.parameters[0].xy;
    let to_eye = frame.camera.xyz - surface.world_position;
    let distance_to_eye = length(to_eye);
    let view = to_eye / max(distance_to_eye, 1e-4);
    let detail = 1.0 - smoothstep(DETAIL_NEAR, DETAIL_FAR, distance_to_eye);
    let up = select(-1.0, 1.0, surface.normal.y >= 0.0);

    // What is frozen in it, each at its own depth along the view.
    var white = 0.0;
    if detail > 0.0 {
        let runs = smoothstep(CRACK_RUN_FROM, CRACK_RUN_FULL, smooth_noise(p / CRACK_RUN_METRES, 13u));
        let plates = cracks(under(p, view, PLATE_DEPTH), PLATE_METRES, PLATE_CRACK_WIDTH, 11u) * runs;
        let spread = smoothstep(FINE_PATCH_FROM, FINE_PATCH_FROM + 0.15, smooth_noise(p / FINE_PATCH_METRES, 17u));
        let fine = cracks(under(p, view, FINE_DEPTH), FINE_METRES, FINE_CRACK_WIDTH, 23u) * spread;
        var bubbled = 0.0;
        // Copied to vars: a constant vector is not indexed by a loop's counter.
        var depths = BUBBLE_DEPTHS;
        var cells = BUBBLE_CELLS;
        for (var k = 0; k < 3; k++) {
            // Deeper bubbles fade into the ice.
            let fade = 1.0 - f32(k) * 0.28;
            bubbled = max(bubbled, bubbles(under(p, view, depths[k]), cells[k], 31u + u32(k) * 7u) * fade);
        }
        white = max(max(plates, fine) * CRACK_STRENGTH, bubbled * BUBBLE_STRENGTH) * detail;
    }

    // Frost on top: rougher and paler, in patches.
    let coverage = material.parameters[0].z;
    let frost_field = smooth_noise(p / FROST_METRES, 41u) * 0.7 + smooth_noise(p / (FROST_METRES * 0.31), 43u) * 0.3;
    let frost = smoothstep(1.0 - coverage - FROST_SOFT, 1.0 - coverage + FROST_SOFT, frost_field) * step(0.001, coverage);

    // The Engine's water stage has already tinted the base by the depth behind it (its shallow colour is ICE_CLEAR,
    // IceLook); whiten it where something is frozen in or lies on top, and make that part opaque.
    var rgb = mix(s.base.rgb, BUBBLE_COLOUR * dot(s.tint.rgb, LUMA), white);
    rgb = mix(rgb, ICE_FROST * dot(s.tint.rgb, LUMA), frost);
    s.base = vec4<f32>(rgb, max(s.base.a, max(white, frost)));
    s.roughness = mix(ICE_ROUGHNESS, FROST_ROUGHNESS, frost);

    // A gentle swell, so what the ice reflects wavers as it does on real ice.
    let slope = vec2<f32>(smooth_noise(p / SWELL_METRES, 51u), smooth_noise(p / SWELL_METRES, 53u)) * 2.0 - 1.0;
    s.normal = normalize(vec3<f32>(0.0, up, 0.0) + vec3<f32>(slope.x, 0.0, slope.y) * SWELL_SLOPE * (1.0 - frost));
    s.roughness = antialiased_roughness(s.normal, s.roughness);
    return standard_shade(s);
}
#endif

#ifdef GLAZE
// The glaze runs down a piece: streaks around it (by its bearing from the piece's axis, approximated by world xz), thicker
// low on drips; its thickness ranges between these shares.
const GLAZE_THIN: f32 = 0.35;
const GLAZE_THICK: f32 = 1.0;
// The stone under the ice: darker and colder (multiplied, linear).
const UNDER_ICE: vec3<f32> = vec3<f32>(0.55, 0.68, 0.8);
// The glaze's bubbles: smaller cells than a sheet's, packed where it is thick.
const GLAZE_BUBBLE_CELL: f32 = 0.05;
// The glaze where it is thick: the ice colour at this many times the stone's brightness under it.
const GLAZE_GAIN: f32 = 2.6;

fn shade(surface: Surface) -> vec4<f32> {
    let glaze = material.parameters[0];
    var s = surface;
    let world = surface.world_position;
    let n = normalize(surface.normal);
    let distance_to_eye = distance(frame.camera.xyz, world);
    let detail = 1.0 - smoothstep(DETAIL_NEAR, DETAIL_FAR, distance_to_eye);

    // How thick the ice is here: streaks that run down the surface (they vary across it, barely along it).
    let around = vec2<f32>(world.x + world.z, world.y * 0.12) * glaze.w;
    let streak = smooth_noise(around, 61u) * 0.65 + smooth_noise(around * 2.7, 67u) * 0.35;
    // Ice gathers on what faces down and sideways (drips freeze as they run off), less on tops.
    let gathers = mix(1.0, 0.6, smoothstep(0.3, 0.9, n.y));
    let thick = clamp(mix(GLAZE_THIN, GLAZE_THICK, streak) * gathers, 0.0, 1.0);

    // The stone under it: its broad colour only (the texture's coarser mip), colder and darker.
    let tint = max(surface.tint.rgb, vec3<f32>(0.001));
    let stone = textureSampleLevel(product_map_a, product_sampler_a, surface.uv, glaze.y).rgb * tint * UNDER_ICE;
    let shows = mix(glaze.z, 0.0, thick);
    var rgb = mix(ICE_CLEAR * dot(stone, LUMA) * GLAZE_GAIN, stone, shows);

    // Bubbles frozen in the thicker glaze, read across the surface's dominant plane.
    let a = abs(n);
    let plane = select(select(world.xy, world.zy, a.x >= a.z), world.xz, a.y >= a.x && a.y >= a.z);
    let bubbled = bubbles(plane, GLAZE_BUBBLE_CELL, 71u) * smoothstep(0.55, 0.9, thick) * detail;
    rgb = mix(rgb, BUBBLE_COLOUR * max(dot(rgb, LUMA) * 1.8, 0.05), bubbled * BUBBLE_STRENGTH);

    s.base = vec4<f32>(rgb, surface.base.a);
    // A smooth skin: the stone's own texel facets are under it, so the surface normal is the piece's.
    s.normal = n;
    s.roughness = antialiased_roughness(s.normal, mix(ICE_ROUGHNESS * 2.0, ICE_ROUGHNESS, thick));
    return standard_shade(s);
}
#endif
