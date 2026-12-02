// Far cliffs (#11246): the far field's steep rock, its stone map laid by each facet's own plane.
//
// The far field is an Engine heightfield of eight-metre cells. Its vertex normals are central differences over two cells,
// so on a canyon's cliff, which the metre ground climbs in a few metres, a facet standing near vertical carries normals
// leaning back toward the sky, and the standard triplanar blend weighs the top-down plane there: the stone map smeared
// down the face in stripes. This shader takes the plane each facet really faces (from the screen derivatives of its
// position) and samples the map triplanar by that, with the same planes, tile and sharpness the walking ground uses, so
// a far cliff reads as the near cliffs do. Only the colour changes; the light keeps the heightfield's normal.
//
// The position the map is laid in is the world's, not the scene's: the heightfield's uv is its vertex's world x and z in
// metres and its height is the world's, so the pattern stays put when the world origin moves.
//
// A canyon's far walls (#11288) draw the bedded rock's map banded by its beds, as bedded-rock.wgsl bands the near walls
// (the same beds at the same heights, the same palette), so the distance agrees with the near view.
//
// material.parameters[0]: x the map's tile width (metres), y the triplanar sharpness (plane weights are |n| to this).
// material.parameters[1]: the beds, as bedded-rock.wgsl's parameters[0] (w 0 for no beds: an ordinary far cliff).
// material.parameters[2]: xyz the map's mean colour (linear), w the rock's row in the palette (0 sandstone, 1 limestone).
// product_map_a: the stone map, as the walking ground's rock layer draws it (the bedded rock's map for a canyon's walls).
// product_map_b: the beds' palette, a row of eight texels per rock (bedded-rock-palette.png).

#import rusty::types::Surface
#import rusty::material::{material, product_map_a, product_sampler_a, product_map_b, product_sampler_b}
#import rusty::shade::standard_shade

const MAX_BEDS: i32 = 8;
const PALETTE: f32 = 8.0;
const PALETTE_ROWS: f32 = 2.0;
// How far hard beds stand lighter and soft beds darker, in value (bedded-rock.wgsl's).
const HARD_SOFT_APART: f32 = 0.08;

// The beds, as bedded-rock.wgsl lays them.
fn hash3(c: vec3<i32>) -> f32 {
    var h = bitcast<u32>(c.x) * 374761393u + bitcast<u32>(c.y) * 668265263u + bitcast<u32>(c.z) * 2246822519u;
    h = (h ^ (h >> 13u)) * 1274126177u;
    h = h ^ (h >> 16u);
    return f32(h & 0xffffu) / 65535.0;
}

fn raw(formation: i32, bed: i32, salt: i32) -> f32 {
    let h = hash3(vec3<i32>(formation, bed, salt));
    return 0.25 + 1.75 * h * h;
}

// The bed's palette colour and hardness (0 soft, 1 hard) at a height.
fn bed_colour(y: f32, period: f32, count: i32, salt: i32, row: f32) -> vec4<f32> {
    let formation = i32(floor(y / period));
    var total = 0.0;
    for (var i = 0; i < MAX_BEDS; i++) {
        if (i < count) { total += raw(formation, i, salt); }
    }
    var bottom = f32(formation) * period;
    var pick = vec2<f32>(0.0, 0.0);
    for (var i = 0; i < MAX_BEDS; i++) {
        if (i >= count) { break; }
        let top = bottom + period * raw(formation, i, salt) / total;
        if (y < top || i == count - 1) {
            pick = vec2<f32>(hash3(vec3<i32>(formation, i, salt + 2)), step(0.45, hash3(vec3<i32>(formation, i, salt + 1))));
            break;
        }
        bottom = top;
    }
    let column = floor(pick.x * PALETTE);
    let colour = textureSampleLevel(product_map_b, product_sampler_b, vec2<f32>((column + 0.5) / PALETTE, (row + 0.5) / PALETTE_ROWS), 0.0).rgb;
    return vec4<f32>(colour, pick.y);
}

// One plane's sample at a continuous tile coordinate: wrapped into the tile, with the continuous coordinate's
// derivatives, so a tile seam picks no other mip level and draws no line.
fn plane(tile: vec2<f32>) -> vec3<f32> {
    return textureSampleGrad(product_map_a, product_sampler_a, fract(tile), dpdx(tile), dpdy(tile)).rgb;
}

fn shade(surface: Surface) -> vec4<f32> {
    let look = material.parameters[0];
    var s = surface;
    let p = vec3<f32>(surface.uv.x, surface.world_position.y, surface.uv.y) / look.x;
    let across = cross(dpdx(surface.world_position), dpdy(surface.world_position));
    let n = normalize(across * sign(dot(across, surface.normal) + 1e-20));
    let raised = pow(abs(n), vec3<f32>(look.y));
    let weights = raised / max(raised.x + raised.y + raised.z, 1e-6);
    // The Engine's planes (rusty::surface triplanar_uvs): each in the texture basis of the cube face n points toward.
    let side = select(vec3<f32>(-1.0), vec3<f32>(1.0), n >= vec3<f32>(0.0));
    let colour = plane(vec2<f32>(p.z * side.x, -p.y)) * weights.x
        + plane(vec2<f32>(p.z, p.x * side.y)) * weights.y
        + plane(vec2<f32>(-p.x * side.z, -p.y)) * weights.z;
    var shaded = surface.tint.rgb * colour;
    let beds = material.parameters[1];
    if (beds.w > 0.0) {
        let mean = material.parameters[2];
        let bed = bed_colour(surface.world_position.y, beds.x, i32(beds.y), i32(beds.z), mean.w);
        let apart = HARD_SOFT_APART;
        let value = mix(vec3<f32>(1.0 - apart, 1.0 - apart * 1.25, 1.0 - apart * 1.4), vec3<f32>(1.0 + apart), bed.w);
        let detail = dot(colour, vec3<f32>(0.2126, 0.7152, 0.0722)) / max(dot(mean.xyz, vec3<f32>(0.2126, 0.7152, 0.0722)), 1e-4);
        shaded = mix(shaded, bed.rgb * value * detail, beds.w);
    }
    s.base = vec4<f32>(shaded, surface.base.a);
    return standard_shade(s);
}
