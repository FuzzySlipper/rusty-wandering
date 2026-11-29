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
// material.parameters[0]: x the map's tile width (metres), y the triplanar sharpness (plane weights are |n| to this).
// product_map_a: the stone map, as the walking ground's rock layer draws it.

#import rusty::types::Surface
#import rusty::material::{material, product_map_a, product_sampler_a}
#import rusty::shade::standard_shade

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
    s.base = vec4<f32>(surface.tint.rgb * colour, surface.base.a);
    return standard_shade(s);
}
