# Pictures of a model from a few sides, without opening Blender's window (to compare a generated model with its light copy).
#
#   "E:/SteamLibrary/steamapps/common/Blender/blender.exe" --background --factory-startup \
#       --python render_views.py -- <model.glb|.fbx|.obj> <out prefix> [size px=640] [samples=24]
#
# Writes <out prefix>_front.png, _side.png, _back.png (transparent background). The model is centred and its largest
# side scaled to 0.7 m, as shield_optimize.py does, so two models of the same thing come out the same size.
import bpy, sys, os, math
import numpy as np
from mathutils import Vector, Matrix

argv = sys.argv[sys.argv.index('--') + 1:]
src, prefix = os.path.abspath(argv[0]), os.path.abspath(argv[1])
px = int(argv[2]) if len(argv) > 2 else 640
samples = int(argv[3]) if len(argv) > 3 else 24

bpy.ops.wm.read_factory_settings(use_empty=True)
ext = os.path.splitext(src)[1].lower()
if ext in ('.glb', '.gltf'):
    bpy.ops.import_scene.gltf(filepath=src)
elif ext == '.fbx':
    bpy.ops.import_scene.fbx(filepath=src)
else:
    bpy.ops.wm.obj_import(filepath=src)

meshes = [o for o in bpy.context.scene.objects if o.type == 'MESH']
pivot = bpy.data.objects.new('pivot', None)
bpy.context.scene.collection.objects.link(pivot)
co = []
for o in meshes:
    a = np.empty(len(o.data.vertices) * 3, dtype=np.float32)
    o.data.vertices.foreach_get('co', a)
    a = a.reshape(-1, 3)
    m = np.array(o.matrix_world)
    co.append(a @ m[:3, :3].T + m[:3, 3])
co = np.vstack(co)
lo, hi = co.min(axis=0), co.max(axis=0)
k = 0.7 / float((hi - lo).max())
centre = Vector(((lo + hi) / 2).tolist())
for o in meshes:
    o.matrix_world = Matrix.Scale(k, 4) @ Matrix.Translation(-centre) @ o.matrix_world
    o.parent = pivot
    o.matrix_parent_inverse = pivot.matrix_world.inverted()

scene = bpy.context.scene
scene.render.engine = 'CYCLES'
scene.cycles.device = 'CPU'
scene.cycles.samples = samples
scene.cycles.use_denoising = True
scene.render.resolution_x = scene.render.resolution_y = px
scene.render.film_transparent = True
scene.view_settings.view_transform = 'Standard'

world = bpy.data.worlds.new('w')
world.use_nodes = True
world.node_tree.nodes['Background'].inputs['Color'].default_value = (0.42, 0.42, 0.45, 1)
world.node_tree.nodes['Background'].inputs['Strength'].default_value = 1.0
scene.world = world

cam_data = bpy.data.cameras.new('cam')
cam_data.type = 'ORTHO'
cam_data.ortho_scale = 0.86
cam = bpy.data.objects.new('cam', cam_data)
scene.collection.objects.link(cam)
cam.location = (0, -3, 0.55)
cam.rotation_euler = (math.radians(90 - math.degrees(math.atan2(0.55, 3))), 0, 0)
scene.camera = cam

sun_data = bpy.data.lights.new('sun', 'SUN')
sun_data.energy = 3.2
sun_data.angle = math.radians(8)
sun = bpy.data.objects.new('sun', sun_data)
scene.collection.objects.link(sun)
sun.rotation_euler = (math.radians(55), 0, math.radians(-35))

for tag, yaw in (('front', -28), ('side', 90), ('back', 152)):
    pivot.rotation_euler = (0, 0, math.radians(yaw))
    scene.render.filepath = f'{prefix}_{tag}.png'
    bpy.ops.render.render(write_still=True)
print('RENDER_VIEWS done', prefix)
