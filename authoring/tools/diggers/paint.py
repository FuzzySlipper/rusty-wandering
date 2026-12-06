"""The plain paint of a digger prop (#11397), from its geometry: UV charts at a uniform density on a square master (as the
dungeon kit's kit_paint.py lays them, in asset-pipeline legacy/experiments/dungeon-kit), then a Cycles emission bake of
each material, which the Qwen repaint (build.sh) replaces on the views it sees and keeps where it does not:
  bronze   cast bronze, olive brown with green patina in broad patches (light enough that a lit view reads as metal)
  wood     grey-brown hardwood, its grain a stretched noise along the piece's height
  leather  dark oiled leather
  stone    dressed grey-tan stone (cooler and darker than the Ancients' pale bone stone)
  shard    the pale Ancient ceramic shard a torch burns
  glow     a flame's pale blue-white (drawn emissive in game)
Blender, headless.

usage: blender -b --factory-startup --python-exit-code 1 --python authoring/tools/diggers/paint.py -- IN.glb OUT.glb OUT.png
       [--density 128] [--size 2048] [--margin 6]
"""
import argparse
import math
import sys

import bmesh
import bpy

ap = argparse.ArgumentParser()
ap.add_argument("src")
ap.add_argument("out")
ap.add_argument("png")
ap.add_argument("--density", type=float, default=128.0)
ap.add_argument("--size", type=int, default=2048)
ap.add_argument("--margin", type=float, default=6.0)
args = ap.parse_args(sys.argv[sys.argv.index("--") + 1:])

# Linear colours: each material's mass colour and the second colour its broad noise mixes towards.
PAINT = {
    "bronze": ((0.13, 0.11, 0.045), (0.065, 0.12, 0.075), 1.6),
    "wood": ((0.15, 0.11, 0.075), (0.09, 0.07, 0.05), 3.0),
    "leather": ((0.05, 0.028, 0.015), (0.03, 0.018, 0.01), 6.0),
    "stone": ((0.3, 0.26, 0.2), (0.22, 0.19, 0.15), 0.8),
    "shard": ((0.72, 0.7, 0.62), (0.6, 0.58, 0.52), 8.0),
    "glow": ((0.75, 0.88, 1.0), (0.75, 0.88, 1.0), 1.0),
}

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=args.src)
meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
bpy.ops.object.select_all(action="DESELECT")
for o in meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
if len(meshes) > 1:
    bpy.ops.object.join()
obj = bpy.context.view_layer.objects.active
bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
bm = bmesh.new()
bm.from_mesh(obj.data)
bmesh.ops.triangulate(bm, faces=bm.faces)
bm.to_mesh(obj.data)
bm.free()

# UVs at a uniform density, packed without rescaling.
bpy.ops.object.mode_set(mode="EDIT")
bpy.ops.mesh.select_all(action="SELECT")
bpy.ops.uv.smart_project(angle_limit=math.radians(55), island_margin=0.0, area_weight=0.0, scale_to_bounds=False)
bpy.ops.object.mode_set(mode="OBJECT")
me = obj.data
uv = me.uv_layers.active.data
area3 = sum(p.area for p in me.polygons)
area2 = 0.0
for p in me.polygons:
    a, b, c = (uv[i].uv for i in p.loop_indices[:3])
    area2 += abs((b - a).cross(c - a)) / 2
scale = math.sqrt(area3 / area2) * args.density / args.size
for loop in uv:
    loop.uv = loop.uv * scale
bpy.ops.object.mode_set(mode="EDIT")
bpy.ops.mesh.select_all(action="SELECT")
bpy.ops.uv.pack_islands(rotate=True, scale=False, margin_method="FRACTION", margin=args.margin / args.size)
bpy.ops.object.mode_set(mode="OBJECT")
xs = [loop.uv.x for loop in me.uv_layers.active.data]
ys = [loop.uv.y for loop in me.uv_layers.active.data]
if max(xs) > 1.0001 or max(ys) > 1.0001:
    raise SystemExit(f"charts do not fit: {max(xs):.3f} x {max(ys):.3f}")

image = bpy.data.images.new("bake", args.size, args.size, alpha=False)

for slot in obj.material_slots:
    m = slot.material
    m.use_nodes = True
    nt = m.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    emit = nt.nodes.new("ShaderNodeEmission")
    nt.links.new(emit.outputs[0], out.inputs["Surface"])
    target = nt.nodes.new("ShaderNodeTexImage")
    target.image = image
    nt.nodes.active = target
    coords = nt.nodes.new("ShaderNodeTexCoord")
    key = next((k for k in PAINT if m.name.startswith(k)), "bronze")
    base, other, freq = PAINT[key]
    vector = coords.outputs["Object"]
    if key == "wood":
        # Grain: the noise stretched along the height.
        mapping = nt.nodes.new("ShaderNodeMapping")
        mapping.inputs["Scale"].default_value = (6.0, 6.0, 0.4)
        nt.links.new(vector, mapping.inputs["Vector"])
        vector = mapping.outputs[0]
    noise = nt.nodes.new("ShaderNodeTexNoise")
    noise.inputs["Scale"].default_value = freq
    noise.inputs["Detail"].default_value = 2.0
    nt.links.new(vector, noise.inputs["Vector"])
    ramp = nt.nodes.new("ShaderNodeValToRGB")
    ramp.color_ramp.elements[0].position, ramp.color_ramp.elements[1].position = 0.4, 0.62
    ramp.color_ramp.elements[0].color = (*base, 1)
    ramp.color_ramp.elements[1].color = (*other, 1)
    nt.links.new(noise.outputs["Fac"], ramp.inputs[0])
    nt.links.new(ramp.outputs[0], emit.inputs["Color"])

scene = bpy.context.scene
scene.render.engine = "CYCLES"
scene.cycles.samples = 4
scene.cycles.device = "CPU"
scene.render.bake.margin = 4
bpy.ops.object.select_all(action="DESELECT")
obj.select_set(True)
bpy.context.view_layer.objects.active = obj
bpy.ops.object.bake(type="EMIT")
image.filepath_raw = args.png
image.file_format = "PNG"
image.save()

painted = bpy.data.materials.new("painted")
painted.use_nodes = True
tex = painted.node_tree.nodes.new("ShaderNodeTexImage")
tex.image = bpy.data.images.load(args.png)
painted.node_tree.links.new(tex.outputs[0], painted.node_tree.nodes["Principled BSDF"].inputs["Base Color"])
obj.data.materials.clear()
obj.data.materials.append(painted)
bpy.ops.object.shade_smooth_by_angle(angle=math.radians(40))
bpy.ops.export_scene.gltf(filepath=args.out, export_format="GLB", use_selection=True, export_yup=True)
print("PAINTED", args.out, len(me.polygons), "triangles")
