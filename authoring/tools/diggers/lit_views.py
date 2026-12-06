"""Lit views of a painted digger prop (#11397) from view_paint.py's own cameras, for Qwen to repaint: the piece in its
current paint under a soft key and fill (lit_N.png), and the same light on plain white (shade_N.png), whose ratio takes
the light back out of a repaint. The dungeon kit's shaded_views.py (asset-pipeline legacy/experiments/dungeon-kit) with
the light following each camera, a soft key from its upper left: the kit's views are all lit from glTF +z, where a digger
prop faces glTF -z and stands free, and a face left in shadow comes back from Qwen invented. Blender, headless.
usage: blender -b --factory-startup --python-exit-code 1 --python authoring/tools/diggers/lit_views.py -- PAINTED.glb WORK"""
import json
import math
import sys
from pathlib import Path

import bpy
from mathutils import Matrix

src, work = sys.argv[sys.argv.index("--") + 1:][:2]
work = Path(work)
meta = json.loads((work / "cameras.json").read_text())
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=src)
meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
s = bpy.context.scene
s.render.engine = "CYCLES"
s.cycles.samples = 32
s.cycles.device = "CPU"
s.view_settings.view_transform = "Standard"
s.render.film_transparent = True
world = bpy.data.worlds.new("w")
world.use_nodes = True
world.node_tree.nodes["Background"].inputs[1].default_value = 0.35
s.world = world
# A soft key from above the camera's left, a weaker fill from its right: (tilt, turn from the camera's yaw, energy). At yaw 0
# the camera looks from Blender -y, as the kit's views are lit.
LIGHTS = ((50, -35, 3.0), (70, 60, 1.0))
suns = []
for tilt, turn, energy in LIGHTS:
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
    sun.data.energy, sun.data.angle = energy, math.radians(25)
    s.collection.objects.link(sun)
    suns.append((sun, tilt, turn))
cam_data = bpy.data.cameras.new("cam")
cam_data.type = "ORTHO"
cam = bpy.data.objects.new("cam", cam_data)
s.collection.objects.link(cam)
s.camera = cam
white = bpy.data.materials.new("white")
white.use_nodes = True
white.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = (0.8, 0.8, 0.8, 1)
white.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 1.0
painted = {o: [slot.material for slot in o.material_slots] for o in meshes}
for o in meshes:
    for m in painted[o]:
        if m and m.node_tree and "Principled BSDF" in m.node_tree.nodes:
            m.node_tree.nodes["Principled BSDF"].inputs["Roughness"].default_value = 1.0
for c in meta["cameras"]:
    for sun, tilt, turn in suns:
        sun.rotation_euler = (math.radians(tilt), 0, math.radians(turn + c["yaw_deg"]))
    cam.matrix_world = Matrix(c["matrix_world"])
    cam_data.ortho_scale = c["ortho_scale"]
    s.render.resolution_x = s.render.resolution_y = c["size"]
    for name, use_white in (("lit", False), ("shade", True)):
        for o in meshes:
            for i, slot in enumerate(o.material_slots):
                slot.material = white if use_white else painted[o][i]
        s.render.filepath = str(work / f"{name}_{c['index']}.png")
        bpy.ops.render.render(write_still=True)
    print("SHADED", c["index"])
