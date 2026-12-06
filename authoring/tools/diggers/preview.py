"""Quick looks at the diggers' props (#11397): each GLB from its front at three quarters and a little above, in EEVEE
under a sun and sky, its textures nearest-filtered as the game draws them, with a 1.8 m post beside it for scale. For
iterating on shape and paint; the game is where a look is judged. Blender, headless.

usage: blender -b --factory-startup --python-exit-code 1 --python authoring/tools/diggers/preview.py -- OUT_DIR GLB [GLB ...]
       [--glow GLB ...]   pieces drawn emissive (a flame) beside the others in the same view, by name: X-glow goes with X
"""
import math
import sys
from pathlib import Path

import bpy
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:]
out = Path(args[0])
rest = args[1:]
glows = rest[rest.index("--glow") + 1:] if "--glow" in rest else []
pieces = rest[:rest.index("--glow")] if "--glow" in rest else rest
out.mkdir(parents=True, exist_ok=True)
POST_HEIGHT = 1.8

for path in pieces:
    name = Path(path).stem
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=path)
    for g in glows:
        if Path(g).stem.startswith(name.replace("-standard", "")) or Path(g).stem == f"{name}-glow":
            bpy.ops.import_scene.gltf(filepath=g)
            for o in bpy.context.selected_objects:
                for slot in o.material_slots:
                    m = slot.material
                    bsdf = m.node_tree.nodes.get("Principled BSDF")
                    if bsdf:
                        bsdf.inputs["Emission Color"].default_value = (0.7, 0.85, 1.0, 1)
                        bsdf.inputs["Emission Strength"].default_value = 6.0
    for m in bpy.data.materials:
        if m.node_tree:
            for n in m.node_tree.nodes:
                if n.type == "TEX_IMAGE":
                    n.interpolation = "Closest"
    meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
    lo = Vector((min(min((o.matrix_world @ Vector(c))[k] for c in o.bound_box) for o in meshes) for k in range(3)))
    hi = Vector((max(max((o.matrix_world @ Vector(c))[k] for c in o.bound_box) for o in meshes) for k in range(3)))
    centre, size = (lo + hi) / 2, (hi - lo).length
    # The scale post, beside the piece on its left.
    bpy.ops.mesh.primitive_cube_add(size=1, location=(lo.x - 0.6, centre.y, POST_HEIGHT / 2))
    post = bpy.context.object
    post.scale = (0.15, 0.15, POST_HEIGHT)
    grey = bpy.data.materials.new("post")
    grey.diffuse_color = (0.05, 0.05, 0.05, 1)
    post.data.materials.append(grey)
    bpy.ops.mesh.primitive_plane_add(size=size * 6, location=(centre.x, centre.y, 0))
    floor = bpy.context.object
    floor_mat = bpy.data.materials.new("floor")
    floor_mat.use_nodes = True
    floor_mat.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.25, 0.23, 0.21, 1)
    floor.data.materials.append(floor_mat)
    s = bpy.context.scene
    s.render.engine = "BLENDER_EEVEE"
    s.render.resolution_x, s.render.resolution_y = 900, 900
    s.view_settings.view_transform = "Standard"
    world = bpy.data.worlds.new("w")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs[0].default_value = (0.55, 0.6, 0.68, 1)
    world.node_tree.nodes["Background"].inputs[1].default_value = 0.8
    s.world = world
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(50), 0, math.radians(-40))
    s.collection.objects.link(sun)
    cam_data = bpy.data.cameras.new("cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = size * 1.05
    cam = bpy.data.objects.new("cam", cam_data)
    s.collection.objects.link(cam)
    s.camera = cam
    # The piece's front is glTF -z, which is Blender +y: look from there, at three quarters from the left, from above.
    yaw, pitch = math.radians(-35), math.radians(18)
    direction = Vector((math.sin(yaw) * math.cos(pitch), math.cos(yaw) * math.cos(pitch), math.sin(pitch)))
    cam.location = centre + direction * size * 3
    cam.rotation_euler = (-direction).to_track_quat("-Z", "Y").to_euler()
    s.render.filepath = str(out / f"{name}.png")
    bpy.ops.render.render(write_still=True)
    print("PREVIEW", s.render.filepath)
